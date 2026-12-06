using System.Runtime.InteropServices;

namespace SoundCity.Core;

/// <summary>
/// Streams shared-mode WASAPI silence to a specific Bluetooth stereo endpoint so A2DP
/// stays awake between sounds, preventing wake-up latency and initial audio clipping.
/// </summary>
public sealed class LowLatencyAudioKeepAlive : IDisposable
{
    private const int ShareModeShared = 0;
    private const uint BufferFlagSilent = 2;
    private const long BufferDurationHns = 1_000_000; // 100 ms

    private readonly object gate = new();
    private CancellationTokenSource? cts;
    private Thread? worker;
    private string? activeEndpointId;
    private bool disposed;

    public bool IsRunning
    {
        get { lock (gate) return worker is { IsAlive: true }; }
    }

    public string? ActiveEndpointId
    {
        get { lock (gate) return activeEndpointId; }
    }

    public bool Start(string endpointId)
    {
        if (string.IsNullOrWhiteSpace(endpointId)) return false;
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (worker is { IsAlive: true } && string.Equals(activeEndpointId, endpointId, StringComparison.OrdinalIgnoreCase))
                return true;

            StopLocked();
            var localCts = new CancellationTokenSource();
            cts = localCts;
            activeEndpointId = endpointId;

            var ready = new ManualResetEventSlim(false);
            var started = false;
            var thread = new Thread(() => RunLoop(endpointId, localCts.Token, ok =>
            {
                started = ok;
                ready.Set();
            }))
            {
                IsBackground = true,
                Name = "SoundCity-LowLatencyKeepAlive"
            };
            thread.SetApartmentState(ApartmentState.MTA);
            worker = thread;
            thread.Start();

            ready.Wait(TimeSpan.FromSeconds(2));
            ready.Dispose();
            if (!started)
                StopLocked();
            return started;
        }
    }

    public void Stop()
    {
        lock (gate) StopLocked();
    }

    public void Dispose()
    {
        lock (gate)
        {
            disposed = true;
            StopLocked();
        }
    }

    private void StopLocked()
    {
        var oldCts = cts;
        var oldWorker = worker;
        cts = null;
        worker = null;
        activeEndpointId = null;

        try { oldCts?.Cancel(); } catch { }
        if (oldWorker is { IsAlive: true } && !ReferenceEquals(oldWorker, Thread.CurrentThread))
        {
            try { oldWorker.Join(TimeSpan.FromSeconds(1)); } catch { }
        }
        oldCts?.Dispose();
    }

    private void RunLoop(string endpointId, CancellationToken token, Action<bool> signalReady)
    {
        IMMDeviceEnumerator? enumerator = null;
        IMMDevice? device = null;
        IAudioClient? audioClient = null;
        IAudioRenderClient? renderClient = null;
        var mixFormat = IntPtr.Zero;
        var signaled = false;

        try
        {
            enumerator = (IMMDeviceEnumerator)new MMDeviceEnumerator();
            if (enumerator.GetDevice(endpointId, out device) < 0 || device is null)
            {
                signalReady(false); signaled = true; return;
            }
            if (device.GetState(out var state) < 0 || state != 1)
            {
                signalReady(false); signaled = true; return;
            }

            var audioClientIid = typeof(IAudioClient).GUID;
            if (device.Activate(ref audioClientIid, 23, IntPtr.Zero, out var clientObj) < 0 || clientObj is not IAudioClient client)
            {
                signalReady(false); signaled = true; return;
            }
            audioClient = client;

            if (audioClient.GetMixFormat(out mixFormat) < 0 || mixFormat == IntPtr.Zero)
            {
                signalReady(false); signaled = true; return;
            }
            if (audioClient.Initialize(ShareModeShared, 0, BufferDurationHns, 0, mixFormat, IntPtr.Zero) < 0)
            {
                signalReady(false); signaled = true; return;
            }
            if (audioClient.GetBufferSize(out var bufferFrames) < 0 || bufferFrames == 0)
            {
                signalReady(false); signaled = true; return;
            }

            var renderIid = typeof(IAudioRenderClient).GUID;
            if (audioClient.GetService(ref renderIid, out var renderObj) < 0 || renderObj is not IAudioRenderClient render)
            {
                signalReady(false); signaled = true; return;
            }
            renderClient = render;

            if (renderClient.GetBuffer(bufferFrames, out _) >= 0)
                renderClient.ReleaseBuffer(bufferFrames, BufferFlagSilent);

            if (audioClient.Start() < 0)
            {
                signalReady(false); signaled = true; return;
            }

            signalReady(true);
            signaled = true;

            while (!token.IsCancellationRequested)
            {
                if (token.WaitHandle.WaitOne(35)) break;
                if (audioClient.GetCurrentPadding(out var padding) < 0) break;
                if (padding >= bufferFrames) continue;
                var available = bufferFrames - padding;
                if (available == 0) continue;
                if (renderClient.GetBuffer(available, out _) < 0) break;
                if (renderClient.ReleaseBuffer(available, BufferFlagSilent) < 0) break;
            }

            try { audioClient.Stop(); } catch { }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            if (!signaled) signalReady(false);
        }
        finally
        {
            if (mixFormat != IntPtr.Zero) Marshal.FreeCoTaskMem(mixFormat);
            Release(renderClient);
            Release(audioClient);
            Release(device);
            Release(enumerator);
            lock (gate)
            {
                if (ReferenceEquals(worker, Thread.CurrentThread))
                    activeEndpointId = null;
            }
        }
    }

    private static void Release(object? value) { if (value is not null && Marshal.IsComObject(value)) Marshal.ReleaseComObject(value); }

    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] private class MMDeviceEnumerator { }
    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int flow, uint state, out IntPtr collection);
        [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IMMDevice device);
        [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice device);
        [PreserveSig] int RegisterEndpointNotificationCallback(IntPtr callback);
        [PreserveSig] int UnregisterEndpointNotificationCallback(IntPtr callback);
    }
    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, uint context, IntPtr parameters, [MarshalAs(UnmanagedType.IUnknown)] out object result);
        [PreserveSig] int OpenPropertyStore(uint access, out IntPtr store);
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int GetState(out uint state);
    }
    [ComImport, Guid("1CB9AD4C-DBFA-4c32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioClient
    {
        [PreserveSig] int Initialize(int shareMode, uint streamFlags, long hnsBufferDuration, long hnsPeriodicity, IntPtr format, IntPtr audioSessionGuid);
        [PreserveSig] int GetBufferSize(out uint numBufferFrames);
        [PreserveSig] int GetStreamLatency(out long hnsLatency);
        [PreserveSig] int GetCurrentPadding(out uint numPaddingFrames);
        [PreserveSig] int IsFormatSupported(int shareMode, IntPtr format, out IntPtr closestMatch);
        [PreserveSig] int GetMixFormat(out IntPtr deviceFormat);
        [PreserveSig] int GetDevicePeriod(out long defaultDevicePeriod, out long minimumDevicePeriod);
        [PreserveSig] int Start();
        [PreserveSig] int Stop();
        [PreserveSig] int Reset();
        [PreserveSig] int SetEventHandle(IntPtr eventHandle);
        [PreserveSig] int GetService(ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object service);
    }
    [ComImport, Guid("F294ACFC-3146-4483-A7BF-ADDCA7C260E2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioRenderClient
    {
        [PreserveSig] int GetBuffer(uint numFramesRequested, out IntPtr data);
        [PreserveSig] int ReleaseBuffer(uint numFramesWritten, uint flags);
    }
}
