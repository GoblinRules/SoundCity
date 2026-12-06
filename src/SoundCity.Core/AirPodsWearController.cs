using Windows.Media.Control;

namespace SoundCity.Core;

public interface IMediaPlaybackTransport
{
    Task<bool> PauseAsync();
    Task<bool> ResumeAsync();
}

/// <summary>Controls active Windows media sessions via GlobalSystemMediaTransportControls.</summary>
public sealed class WindowsMediaTransport : IMediaPlaybackTransport
{
    private readonly SemaphoreSlim gate = new(1, 1);
    private string? pausedSourceAppId;

    public async Task<bool> PauseAsync()
    {
        await gate.WaitAsync();
        try
        {
            var manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            var session = FindPlayingSession(manager);
            if (session is null) return false;
            var paused = await session.TryPauseAsync();
            if (paused) pausedSourceAppId = session.SourceAppUserModelId;
            return paused;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return false;
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task<bool> ResumeAsync()
    {
        await gate.WaitAsync();
        try
        {
            if (string.IsNullOrEmpty(pausedSourceAppId)) return false;
            var targetId = pausedSourceAppId;
            pausedSourceAppId = null;

            var manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
            var sessions = manager.GetSessions();
            // Do not resume if another app is already actively playing.
            foreach (var candidate in sessions)
            {
                if (candidate.GetPlaybackInfo()?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing)
                    return false;
            }

            GlobalSystemMediaTransportControlsSession? target = null;
            foreach (var candidate in sessions)
            {
                if (string.Equals(candidate.SourceAppUserModelId, targetId, StringComparison.OrdinalIgnoreCase))
                {
                    target = candidate;
                    break;
                }
            }

            if (target?.GetPlaybackInfo()?.PlaybackStatus != GlobalSystemMediaTransportControlsSessionPlaybackStatus.Paused)
                return false;

            return await target.TryPlayAsync();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return false;
        }
        finally
        {
            gate.Release();
        }
    }

    private static GlobalSystemMediaTransportControlsSession? FindPlayingSession(GlobalSystemMediaTransportControlsSessionManager manager)
    {
        var current = manager.GetCurrentSession();
        if (current?.GetPlaybackInfo()?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing)
            return current;

        foreach (var session in manager.GetSessions())
        {
            if (session.GetPlaybackInfo()?.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing)
                return session;
        }
        return null;
    }
}

public enum WearPlaybackAction { None, Paused, Resumed }

/// <summary>
/// Pauses Windows media when earbuds leave the ear and resumes only sessions paused by SoundCity.
/// Requires two consecutive out-of-ear readings to filter single-packet BLE noise.
/// </summary>
public sealed class AirPodsWearController(IMediaPlaybackTransport? transport = null)
{
    private const int RemovalDebounceCount = 2;
    private readonly IMediaPlaybackTransport media = transport ?? new WindowsMediaTransport();
    private readonly SemaphoreSlim gate = new(1, 1);

    private bool? lastStableWorn;
    private bool? lastOneAirPodMode;
    private int pendingRemovalCount;
    private bool pausedByController;

    public async Task<WearPlaybackAction> ObserveAsync(
        AirPodsReading reading,
        bool isConnected,
        AirPodsFeatureSettings settings)
    {
        await gate.WaitAsync();
        try
        {
            if (!isConnected || !settings.AutoPauseOnRemoval)
            {
                ResetLocked();
                return WearPlaybackAction.None;
            }

            if (lastOneAirPodMode != settings.OneAirPodPlayback)
            {
                lastOneAirPodMode = settings.OneAirPodPlayback;
                lastStableWorn = null;
                pendingRemovalCount = 0;
            }

            var worn = settings.OneAirPodPlayback ? reading.InEarCount >= 1 : reading.InEarCount >= 2;

            if (lastStableWorn is null)
            {
                lastStableWorn = worn;
                pendingRemovalCount = 0;
                return WearPlaybackAction.None;
            }

            if (worn == lastStableWorn.Value)
            {
                pendingRemovalCount = 0;
                return WearPlaybackAction.None;
            }

            if (!worn)
            {
                pendingRemovalCount++;
                if (pendingRemovalCount < RemovalDebounceCount)
                    return WearPlaybackAction.None;

                pendingRemovalCount = 0;
                lastStableWorn = false;
                if (await media.PauseAsync())
                {
                    pausedByController = true;
                    return WearPlaybackAction.Paused;
                }
                return WearPlaybackAction.None;
            }

            pendingRemovalCount = 0;
            lastStableWorn = true;
            if (pausedByController)
            {
                pausedByController = false;
                if (await media.ResumeAsync())
                    return WearPlaybackAction.Resumed;
            }

            return WearPlaybackAction.None;
        }
        finally
        {
            gate.Release();
        }
    }

    public void Reset()
    {
        gate.Wait();
        try { ResetLocked(); }
        finally { gate.Release(); }
    }

    private void ResetLocked()
    {
        lastStableWorn = null;
        lastOneAirPodMode = null;
        pendingRemovalCount = 0;
        pausedByController = false;
    }
}

/// <summary>Triggers the floating battery popup when the charging case lid opens without repeating while open.</summary>
public sealed class AirPodsCasePopupGate
{
    public static readonly TimeSpan Cooldown = TimeSpan.FromSeconds(15);
    private bool initialized;
    private bool lastLidOpen;
    private byte lastSwitchCount;
    private DateTimeOffset lastShownAt = DateTimeOffset.MinValue;

    public bool ShouldShow(AirPodsReading reading, DateTimeOffset now, bool enabled)
    {
        if (!enabled)
        {
            Reset();
            return false;
        }

        var hasCaseBattery = reading.Case.Percent is not null;
        if (!initialized)
        {
            initialized = true;
            lastLidOpen = reading.LidOpen;
            lastSwitchCount = reading.LidSwitchCount;
            return false;
        }

        var lidJustOpened = !lastLidOpen && reading.LidOpen;
        var switchIncrementedWhileOpen = reading.LidOpen && reading.LidSwitchCount != lastSwitchCount;
        lastLidOpen = reading.LidOpen;
        lastSwitchCount = reading.LidSwitchCount;

        if (!hasCaseBattery || (!lidJustOpened && !switchIncrementedWhileOpen))
            return false;

        if (now >= lastShownAt && now - lastShownAt < Cooldown)
            return false;

        lastShownAt = now;
        return true;
    }

    public void Reset()
    {
        initialized = false;
        lastLidOpen = false;
        lastSwitchCount = 0;
    }
}
