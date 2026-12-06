using System.Buffers.Binary;
using System.IO.Pipes;

namespace SoundCity.Core;

/// <summary>
/// Active bidirectional Apple Accessory Protocol (AAP) session over SoundCityAirPodsService's L2CAP pipe.
/// Sends verified hardware settings and emits immutable UI snapshots on every device update.
/// </summary>
public sealed class AirPodsAapSession : IAsyncDisposable
{
    private const int ReadBufferSize = 65536;
    private const uint HeartRatePeriodUs = 1_000_000;
    private static readonly TimeSpan WriteTimeout = TimeSpan.FromSeconds(5);

    private readonly NamedPipeClientStream pipe;
    private readonly AirPodsAapState state;
    private readonly Lock stateLock = new();
    private readonly SemaphoreSlim writeGate = new(1, 1);
    private readonly CancellationTokenSource life = new();
    private readonly byte[] readBuffer = new byte[1 + ReadBufferSize];
    private Task readLoop = Task.CompletedTask;
    private CancellationTokenSource? heartRateCts;
    private byte heartRateSeq;
    private bool disposed;

    public event Action<AirPodsAapSnapshot>? SnapshotChanged;
    public event Action<int>? Ended;

    public AirPodsAapSession(DeviceProfile profile, NamedPipeClientStream pipe)
    {
        this.pipe = pipe;
        state = new AirPodsAapState(profile) { Connected = true };
    }

    public AirPodsAapSnapshot CurrentSnapshot
    {
        get { lock (stateLock) return state.Snapshot(); }
    }

    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        readLoop = Task.Run(ReadLoopAsync, CancellationToken.None);
        await SendPacketAsync(AirPodsAapProtocol.Handshake, cancellationToken);
        await Task.Delay(120, cancellationToken);
        await SendPacketAsync(AirPodsAapProtocol.FeatureFlags, cancellationToken);
        await Task.Delay(80, cancellationToken);
        await SendPacketAsync(AirPodsAapProtocol.RequestNotifications(earDetection: true), cancellationToken);
        EmitSnapshot();
    }

    public Task SetListeningModeAsync(AapListeningMode mode) =>
        SendSettingAsync(AirPodsAapProtocol.ListeningModeId, (byte)mode);

    public Task SetOneBudAncAsync(bool on) =>
        SendSettingAsync(AirPodsAapProtocol.OneBudAncId, AirPodsAapProtocol.Bool(on));

    public Task SetAllowOffAsync(bool on) =>
        SendSettingAsync(AirPodsAapProtocol.AllowOffId, AirPodsAapProtocol.Bool(on));

    public Task SetConversationAwarenessAsync(bool on) =>
        SendSettingAsync(AirPodsAapProtocol.ConversationAwarenessId, AirPodsAapProtocol.Bool(on));

    public Task SetPersonalizedVolumeAsync(bool on) =>
        SendSettingAsync(AirPodsAapProtocol.PersonalizedVolumeId, AirPodsAapProtocol.Bool(on));

    public Task SetMicSideAsync(AapMicSide side) =>
        SendSettingAsync(AirPodsAapProtocol.MicSideId, (byte)side);

    public Task SetPressSpeedAsync(AapPressSpeed speed) =>
        SendSettingAsync(AirPodsAapProtocol.PressSpeedId, (byte)speed);

    public Task SetHoldDurationAsync(AapHoldDuration duration) =>
        SendSettingAsync(AirPodsAapProtocol.HoldDurationId, (byte)duration);

    public Task SetStemModesAsync(AapStemModes modes)
    {
        if (!AirPodsAapProtocol.IsValidStemModes(modes))
            throw new ArgumentException("Choose at least two listening modes for press-and-hold cycling.", nameof(modes));
        return SendSettingAsync(AirPodsAapProtocol.StemModesId, (byte)modes);
    }

    public Task SetToneVolumeAsync(byte volume)
    {
        byte clamped = Math.Min(volume, (byte)100);
        return SendAndApplySettingAsync(AirPodsAapProtocol.ToneVolume(clamped));
    }

    public async Task SetHearingAidAsync(bool on)
    {
        await SendAndApplySettingAsync(AirPodsAapProtocol.HearingAid(on));
        bool assistNeeded;
        lock (stateLock)
            assistNeeded = on || state.MediaAssistCalls == true || state.MediaAssistMedia == true;
        await SendSettingAsync(AirPodsAapProtocol.HearingAssistId, AirPodsAapProtocol.Bool(assistNeeded));
    }

    public async Task SetMediaAssistAsync(bool calls, bool media)
    {
        byte[]? record;
        lock (stateLock) record = state.MediaAssistRecord;
        if (record is null)
            throw new InvalidOperationException("Media Assist requires hearing settings configured on an iPhone or iPad first.");

        var packet = AirPodsAapProtocol.MediaAssist(record, calls, media);
        await SendPacketAsync(packet, life.Token);
        bool assistNeeded;
        lock (stateLock)
        {
            state.SetMediaAssist(packet);
            assistNeeded = calls || media || state.HearingAidEnabled;
        }
        await SendSettingAsync(AirPodsAapProtocol.HearingAssistId, AirPodsAapProtocol.Bool(assistNeeded));
        EmitSnapshot();
    }

    public async Task SetHeartRateAsync(bool enabled)
    {
        heartRateCts?.Cancel();
        heartRateCts?.Dispose();
        heartRateCts = null;

        if (!enabled)
        {
            lock (stateLock)
            {
                state.HeartRateStatus = AapHeartRateStatus.Off;
                state.HeartRateBpm = null;
            }
            EmitSnapshot();
            return;
        }

        var localCts = CancellationTokenSource.CreateLinkedTokenSource(life.Token);
        heartRateCts = localCts;
        lock (stateLock)
        {
            state.HeartRateStatus = AapHeartRateStatus.Starting;
            state.HeartRateBpm = null;
        }
        EmitSnapshot();

        _ = Task.Run(async () =>
        {
            try
            {
                await SendPacketAsync(AirPodsAapProtocol.HeartRateConnectService0, localCts.Token);
                await Task.Delay(120, localCts.Token);
                await SendPacketAsync(AirPodsAapProtocol.HeartRateCapabilitiesService0, localCts.Token);
                await Task.Delay(120, localCts.Token);
                await SendPacketAsync(AirPodsAapProtocol.HeartRateConnectService4, localCts.Token);
                await Task.Delay(120, localCts.Token);
                await SendPacketAsync(AirPodsAapProtocol.HeartRateCapabilitiesService4, localCts.Token);
                await Task.Delay(120, localCts.Token);
                await SendPacketAsync(AirPodsAapProtocol.HeartRatePowerOn, localCts.Token);
                await Task.Delay(180, localCts.Token);

                foreach (byte service in new[] { AirPodsAapProtocol.HeartRateService, AirPodsAapProtocol.HeartRateLegacyService })
                {
                    if (localCts.IsCancellationRequested) return;
                    byte seq = ++heartRateSeq;
                    await SendPacketAsync(AirPodsAapProtocol.HeartRateStream(seq, service, HeartRatePeriodUs), localCts.Token);
                    await Task.Delay(TimeSpan.FromSeconds(8), localCts.Token);
                    lock (stateLock)
                    {
                        if (state.HeartRateStatus == AapHeartRateStatus.Streaming) return;
                    }
                }

                lock (stateLock)
                {
                    if (state.HeartRateStatus == AapHeartRateStatus.Starting)
                        state.HeartRateStatus = AapHeartRateStatus.NoReading;
                }
                EmitSnapshot();
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                lock (stateLock) state.HeartRateStatus = AapHeartRateStatus.Failed;
                EmitSnapshot();
            }
        }, CancellationToken.None);
    }

    private Task SendSettingAsync(byte id, byte value) =>
        SendAndApplySettingAsync(AirPodsAapProtocol.Setting(id, value));

    private async Task SendAndApplySettingAsync(byte[] packet)
    {
        await SendPacketAsync(packet, life.Token);
        bool changed;
        lock (stateLock) changed = AirPodsAapProtocol.ApplySetting(packet, state);
        if (changed) EmitSnapshot();
    }

    private async Task SendPacketAsync(byte[] packet, CancellationToken cancellationToken)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(life.Token, cancellationToken);
        linked.CancelAfter(WriteTimeout);
        await writeGate.WaitAsync(linked.Token).ConfigureAwait(false);
        try
        {
            await pipe.WriteAsync(packet, linked.Token).ConfigureAwait(false);
        }
        finally
        {
            writeGate.Release();
        }
    }

    private async Task ReadLoopAsync()
    {
        int endError = 0;
        try
        {
            while (!life.IsCancellationRequested)
            {
                int n = await AirPodsServiceBridge.ReadMessageAsync(pipe, readBuffer, life.Token).ConfigureAwait(false);
                if (n == 0) break;

                byte kind = readBuffer[0];
                if (kind == AirPodsServiceBridge.MsgAapData && n > 1)
                {
                    bool changed;
                    lock (stateLock) changed = AirPodsAapProtocol.Apply(readBuffer.AsSpan(1, n - 1), state);
                    if (changed) EmitSnapshot();
                }
                else if (kind == AirPodsServiceBridge.MsgAapEnded)
                {
                    endError = n >= 5 ? BinaryPrimitives.ReadInt32LittleEndian(readBuffer.AsSpan(1)) : 0;
                    break;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or OperationCanceledException or InvalidDataException)
        {
        }
        finally
        {
            lock (stateLock) state.Connected = false;
            EmitSnapshot();
            Ended?.Invoke(endError);
        }
    }

    private void EmitSnapshot() => SnapshotChanged?.Invoke(CurrentSnapshot);

    public async ValueTask DisposeAsync()
    {
        if (disposed) return;
        disposed = true;
        heartRateCts?.Cancel();
        heartRateCts?.Dispose();
        life.Cancel();
        try { await pipe.DisposeAsync().ConfigureAwait(false); } catch { }
        try { await readLoop.ConfigureAwait(false); } catch { }
        writeGate.Dispose();
        life.Dispose();
    }
}
