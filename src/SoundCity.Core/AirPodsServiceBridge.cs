// Adapted from FPNDev/wpods (GPL-3.0, commit 30dc36d) for SoundCity (GPL-3.0), December 2026.
// Modified: SoundCity service names, PID-verified pipe client, and elevated setup/uninstall helpers.

using System.Buffers.Binary;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace SoundCity.Core;

public enum AirPodsBridgeStatus
{
    NotInstalled,
    Stopped,
    Starting,
    Running,
    NativeGuard,
    Unsupported,
}

public sealed record AirPodsBridgeInfo(AirPodsBridgeStatus Status, string Detail);

/// <summary>
/// Connects to SoundCityAirPodsService over local PID-verified named pipes and manages
/// explicit user-consented elevated setup / uninstall (keeping Secure Boot on and Test Mode off).
/// </summary>
public static class AirPodsServiceBridge
{
    public const string ServiceName = "SoundCityAirPodsService";
    public const string AapPipeName = "SoundCity.AirPods.Aap";
    public const string StatusPipeName = "SoundCity.AirPods.Service";

    public const byte MsgAapData = 0x00;
    public const byte MsgAapEnded = 0x01;
    public const byte MsgAapOpenResult = 0x02;
    public const byte MsgStatus = 0x20;
    public const byte MsgRetry = 0x21;

    private const int ErrorSuccess = 0;
    private const int ErrorFileNotFound = 2;
    private const int ErrorAccessDenied = 5;
    private const int ErrorBrokenPipe = 109;
    private const int ErrorSemTimeout = 121;
    private const int ErrorPipeBusy = 231;
    private const int ErrorInvalidData = 13;

    public static string ServiceExecutablePath =>
        Path.Combine(AppContext.BaseDirectory, "SoundCity.AirPodsService.exe");

    public static bool IsServiceBinaryPresent => File.Exists(ServiceExecutablePath);

    public static AirPodsBridgeInfo QueryStatus()
    {
        if (!TryQueryServiceProcess(out bool installed, out bool running, out _))
            return new(AirPodsBridgeStatus.NotInstalled, "SoundCity AirPods Bluetooth Bridge is not installed.");
        if (!installed)
            return new(AirPodsBridgeStatus.NotInstalled, "SoundCity AirPods Bluetooth Bridge is not installed.");
        if (!running)
            return new(AirPodsBridgeStatus.Stopped, "SoundCity AirPods Bluetooth Bridge is stopped.");

        using var pipe = ConnectPipe(StatusPipeName, out int error);
        if (pipe is null)
            return new(AirPodsBridgeStatus.Starting, error == ErrorFileNotFound ? "Starting Bluetooth bridge…" : $"Connecting to bridge (error {error})…");

        try
        {
            byte[] buffer = new byte[512];
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(2));
            int n = ReadMessageAsync(pipe, buffer, cts.Token).GetAwaiter().GetResult();
            if (n >= 2 && buffer[0] == MsgStatus)
                return ParseStatusMessage(buffer.AsSpan(0, n));
        }
        catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException)
        {
        }
        return new(AirPodsBridgeStatus.Starting, "Starting Bluetooth bridge…");
    }

    public static AirPodsBridgeInfo ParseStatusMessage(ReadOnlySpan<byte> message)
    {
        if (message.Length < 2 || message[0] != MsgStatus)
            return new(AirPodsBridgeStatus.Starting, "Waiting for bridge status…");
        string detail = message.Length > 2 ? Encoding.UTF8.GetString(message[2..]) : "";
        return message[1] switch
        {
            0 => new(AirPodsBridgeStatus.Starting, string.IsNullOrWhiteSpace(detail) ? "Taking over USB Bluetooth adapter…" : detail),
            1 => new(AirPodsBridgeStatus.Running, "Bluetooth AAP bridge is active (Secure Boot on, no Test Mode)."),
            2 => new(AirPodsBridgeStatus.NativeGuard, "Bridge automatically restored Windows' Bluetooth driver after repeated failures."),
            3 => new(AirPodsBridgeStatus.Unsupported, detail switch
            {
                "usbip-missing" => "Microsoft-signed usbip-win2 driver is not installed yet.",
                "not-usb" => "This PC's Bluetooth adapter is not USB-attached (UART/SDIO), which cannot be proxied.",
                "none" => "No compatible USB Bluetooth adapter was found.",
                _ => string.IsNullOrWhiteSpace(detail) ? "No compatible USB Bluetooth adapter was found." : detail,
            }),
            _ => new(AirPodsBridgeStatus.Starting, detail),
        };
    }

    public static bool SendRetry()
    {
        using var pipe = ConnectPipe(StatusPipeName, out _);
        if (pipe is null) return false;
        try
        {
            pipe.Write([MsgRetry]);
            return true;
        }
        catch (IOException) { return false; }
    }

    public static NamedPipeClientStream? OpenAapChannel(ulong bluetoothAddress, out int error)
    {
        var pipe = ConnectPipe(AapPipeName, out error);
        if (pipe is null) return null;
        try
        {
            Span<byte> hello = stackalloc byte[10];
            hello[0] = (byte)'A';
            hello[1] = (byte)'P';
            BinaryPrimitives.WriteUInt64LittleEndian(hello[2..], bluetoothAddress);
            pipe.Write(hello);
            byte[] reply = new byte[16];
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            int count = pipe.ReadAsync(reply, cts.Token).AsTask().GetAwaiter().GetResult();
            error = count == 0 ? ErrorBrokenPipe
                : count == 5 && reply[0] == MsgAapOpenResult ? BinaryPrimitives.ReadInt32LittleEndian(reply.AsSpan(1))
                : ErrorInvalidData;
        }
        catch (OperationCanceledException) { error = ErrorSemTimeout; }
        catch (IOException e) { error = e.HResult & 0xFFFF; }

        if (error == ErrorSuccess) return pipe;
        pipe.Dispose();
        return null;
    }

    public static async Task<BluetoothActionResult> RunElevatedCommandAsync(string argument, string actionLabel, CancellationToken cancellationToken = default)
    {
        var exe = ServiceExecutablePath;
        if (!File.Exists(exe))
            return new(false, "SoundCity.AirPodsService.exe was not found next to SoundCity.exe.");

        try
        {
            var psi = new ProcessStartInfo(exe, argument)
            {
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden,
            };
            using var process = Process.Start(psi);
            if (process is null)
                return new(false, $"Could not start {actionLabel}.");
            await process.WaitForExitAsync(cancellationToken);
            return process.ExitCode == 0
                ? new(true, $"{actionLabel} completed.")
                : new(false, $"{actionLabel} exited with code {process.ExitCode}. Check C:\\ProgramData\\SoundCity\\airpods-service\\logs for details.");
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 1223)
        {
            return new(false, $"{actionLabel} was cancelled at the Windows administrator prompt.");
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not OutOfMemoryException)
        {
            return new(false, $"{actionLabel} failed: {ex.Message}");
        }
    }

    public static async Task<int> ReadMessageAsync(PipeStream pipe, byte[] buffer, CancellationToken cancel)
    {
        int total = 0;
        do
        {
            if (total == buffer.Length) throw new InvalidDataException("Bridge message exceeded buffer.");
            int n = await pipe.ReadAsync(buffer.AsMemory(total), cancel).ConfigureAwait(false);
            if (n == 0) return 0;
            total += n;
        }
        while (!pipe.IsMessageComplete);
        return total;
    }

    private static NamedPipeClientStream? ConnectPipe(string pipeName, out int error)
    {
        string path = @"\\.\pipe\" + pipeName;
        const uint GenericReadWrite = 0xC0000000;
        const uint OpenExisting = 3;
        const uint FlagOverlapped = 0x40000000;
        const uint SecurityQosPresent = 0x00100000;
        const uint SecurityAnonymous = 0x00000000;

        SafePipeHandle handle = CreateFile(path, GenericReadWrite, 0, IntPtr.Zero, OpenExisting, FlagOverlapped | SecurityQosPresent | SecurityAnonymous, IntPtr.Zero);
        error = handle.IsInvalid ? Marshal.GetLastWin32Error() : ErrorSuccess;
        if (error == ErrorPipeBusy && WaitNamedPipe(path, 2000))
        {
            handle.Dispose();
            handle = CreateFile(path, GenericReadWrite, 0, IntPtr.Zero, OpenExisting, FlagOverlapped | SecurityQosPresent | SecurityAnonymous, IntPtr.Zero);
            error = handle.IsInvalid ? Marshal.GetLastWin32Error() : ErrorSuccess;
        }

        if (error == ErrorSuccess && !VerifyPipeBelongsToService(handle))
            error = ErrorAccessDenied;

        if (error != ErrorSuccess)
        {
            handle.Dispose();
            return null;
        }

        var client = new NamedPipeClientStream(PipeDirection.InOut, isAsync: true, isConnected: true, handle);
        try
        {
            client.ReadMode = PipeTransmissionMode.Message;
            return client;
        }
        catch (IOException e)
        {
            client.Dispose();
            error = e.HResult & 0xFFFF;
            return null;
        }
    }

    private static bool VerifyPipeBelongsToService(SafePipeHandle pipe)
    {
        if (!GetNamedPipeServerProcessId(pipe, out uint serverPid) || serverPid == 0)
            return false;
        return TryQueryServiceProcess(out bool installed, out bool running, out uint servicePid)
            && installed && running && servicePid == serverPid;
    }

    private static bool TryQueryServiceProcess(out bool installed, out bool running, out uint pid)
    {
        installed = false; running = false; pid = 0;
        IntPtr scm = OpenSCManager(null, null, 0x0001);
        if (scm == IntPtr.Zero) return false;
        try
        {
            IntPtr service = OpenService(scm, ServiceName, 0x0004);
            if (service == IntPtr.Zero) return true; // SCM reachable, service not installed.
            installed = true;
            try
            {
                uint[] status = new uint[9];
                if (!QueryServiceStatusEx(service, 0, status, (uint)(status.Length * sizeof(uint)), out _))
                    return false;
                // status[1] = dwCurrentState (4 = SERVICE_RUNNING), status[7] = dwProcessId.
                running = status[1] == 4;
                pid = status[7];
                return true;
            }
            finally { CloseServiceHandle(service); }
        }
        finally { CloseServiceHandle(scm); }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint processId);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr OpenSCManager(string? machine, string? database, uint access);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern IntPtr OpenService(IntPtr scm, string name, uint access);

    [DllImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool QueryServiceStatusEx(IntPtr service, int level, [Out] uint[] buffer, uint size, out uint needed);

    [DllImport("advapi32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseServiceHandle(IntPtr handle);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern SafePipeHandle CreateFile(string path, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WaitNamedPipe(string name, uint timeoutMs);
}
