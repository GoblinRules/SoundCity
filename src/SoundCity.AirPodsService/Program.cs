// Adapted from FPNDev/wpods (GPL-3.0, commit 30dc36d) for SoundCity (GPL-3.0), December 2026.
// Modified: SoundCity service entry point plus pinned SHA-256 verified usbip-win2 --setup flow.

using System.Diagnostics;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.ServiceProcess;
using Microsoft.Win32;
using SoundCity.AirPodsService;

return args.FirstOrDefault() switch
{
    "--setup" => ServiceSetup.SetupAndInstall(),
    "--install" => ServiceSetup.Install(start: !args.Contains("--no-start")),
    "--stop" => ServiceSetup.Stop(keepAdapter: true),
    "--uninstall" => ServiceSetup.Uninstall(),
    "--restore-native" => Engine.RestoreNative() ? 0 : 1,
    "--replug" => RadioDriver.Find(out _) is { } radio && RadioDriver.CyclePort(radio) ? 0 : 1,
    "--guard" => Guard(),
    "--status" => ServiceSetup.Status(),
    null => RunService(),
    _ => Usage(),
};

static int Guard()
{
    Log.Warn("guard", "the service failed repeatedly: restoring native Windows Bluetooth driver");
    Engine.GuardTripped = true;
    bool restored = Engine.RestoreNative();
    try
    {
        using var sc = new ServiceController(ServiceSetup.Name);
        sc.Start();
    }
    catch (InvalidOperationException e)
    {
        Log.Warn("guard", $"service not restarted: {e.Message}");
    }
    return restored ? 0 : 1;
}

static int RunService()
{
    ServiceBase.Run(new SoundCityAirPodsWindowsService());
    return 0;
}

static int Usage()
{
    Console.Error.WriteLine("usage: SoundCity.AirPodsService.exe [--setup | --install | --stop | --uninstall | --restore-native | --replug | --guard | --status]");
    return 2;
}

internal sealed class SoundCityAirPodsWindowsService : ServiceBase
{
    private Engine? _engine;

    public SoundCityAirPodsWindowsService()
    {
        ServiceName = ServiceSetup.Name;
        CanShutdown = true;
        CanStop = true;
        CanHandlePowerEvent = true;
    }

    protected override bool OnPowerEvent(PowerBroadcastStatus powerStatus)
    {
        switch (powerStatus)
        {
            case PowerBroadcastStatus.Suspend:
                _engine?.OnSuspend();
                break;
            case PowerBroadcastStatus.ResumeSuspend or PowerBroadcastStatus.ResumeAutomatic:
                _engine?.OnResume();
                break;
        }
        return true;
    }

    protected override void OnStart(string[] args)
    {
        Log.Info("service", $"start SoundCityAirPodsService {typeof(SoundCityAirPodsWindowsService).Assembly.GetName().Version}");
        Timing.BeginPeriod();
        _engine = new Engine();
        _engine.Start();
    }

    protected override void OnStop()
    {
        Log.Info("service", "stop");
        RequestAdditionalTime(30000);
        _engine?.Stop(restoreNative: !Engine.KeepAdapterOnStop);
        Timing.EndPeriod();
    }

    protected override void OnShutdown()
    {
        Log.Info("service", "shutdown");
        _engine?.Stop(restoreNative: false);
        Timing.EndPeriod();
    }
}

internal static partial class Timing
{
    private static int _active;

    [LibraryImport("winmm.dll")]
    private static partial uint timeBeginPeriod(uint period);

    [LibraryImport("winmm.dll")]
    private static partial uint timeEndPeriod(uint period);

    public static void BeginPeriod()
    {
        if (Interlocked.Exchange(ref _active, 1) != 0)
        {
            return;
        }
        uint result = timeBeginPeriod(1);
        if (result != 0)
        {
            Interlocked.Exchange(ref _active, 0);
            Log.Warn("service", $"timeBeginPeriod(1) returned {result}");
        }
    }

    public static void EndPeriod()
    {
        if (Interlocked.Exchange(ref _active, 0) != 0)
        {
            _ = timeEndPeriod(1);
        }
    }
}

internal static class ServiceSetup
{
    public const string Name = "SoundCityAirPodsService";
    private const string UsbipVersion = "0.9.8.1";
    private const string UsbipUrl = "https://github.com/vadimgrn/usbip-win2/releases/download/v.0.9.8.1/USBip-0.9.8.1-x64.exe";
    private const string UsbipSha256 = "38CAD6D4432B52D5BB9409D9AD03B72FDFFC4ADA4CD3A48FBECA1A2752A8518A";

    private static string Exe => Environment.ProcessPath!;

    /// <summary>Ensures Microsoft-signed usbip-win2 is installed (pinned SHA-256), then registers and starts the service.</summary>
    public static int SetupAndInstall()
    {
        if (!UsbIpServer.ClientInstalled)
        {
            int usbipResult = InstallPinnedUsbIp();
            if (usbipResult != 0 && !UsbIpServer.ClientInstalled)
                return usbipResult;
        }
        return Install(start: true);
    }

    private static int InstallPinnedUsbIp()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "SoundCity-usbip-" + Guid.NewGuid().ToString("N"));
        string installerPath = Path.Combine(tempDir, $"USBip-{UsbipVersion}-x64.exe");
        try
        {
            Directory.CreateDirectory(tempDir);
            using (var http = new HttpClient { Timeout = TimeSpan.FromMinutes(3) })
            {
                http.DefaultRequestHeaders.UserAgent.ParseAdd("SoundCity/0.3");
                using var stream = http.GetStreamAsync(UsbipUrl).GetAwaiter().GetResult();
                using var file = File.Create(installerPath);
                stream.CopyTo(file);
            }

            string actualHash;
            using (var file = File.OpenRead(installerPath))
                actualHash = Convert.ToHexString(SHA256.HashData(file));
            if (!string.Equals(actualHash, UsbipSha256, StringComparison.OrdinalIgnoreCase))
            {
                Console.Error.WriteLine($"usbip-win2 SHA-256 mismatch: expected {UsbipSha256}, got {actualHash}");
                return 3;
            }

            var psi = new ProcessStartInfo(installerPath, "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART")
            {
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            using var proc = Process.Start(psi);
            if (proc is null) return 4;
            proc.WaitForExit();
            if (proc.ExitCode is not (0 or 3010))
            {
                Console.Error.WriteLine($"usbip-win2 installer exited with code {proc.ExitCode}");
                return proc.ExitCode;
            }
            return 0;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            Console.Error.WriteLine($"usbip-win2 setup failed: {ex.Message}");
            return 5;
        }
        finally
        {
            try { if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true); } catch { }
        }
    }

    public static int Install(bool start)
    {
        string bin = $"\"{Exe}\"";
        bool exists = ServiceController.GetServices().Any(s => s.ServiceName == Name);
        int r = Sc(exists ? "config" : "create", Name, "binPath=", bin, "start=", "auto", "obj=", "LocalSystem", "DisplayName=", "SoundCity AirPods Bluetooth Bridge");
        if (r != 0) return r;
        Sc("description", Name, "Bridges USB Bluetooth L2CAP AAP channels for SoundCity AirPods controls while keeping Windows Secure Boot on.");
        if (Sc("failure", Name, "reset=", "600", "actions=", "restart/1000/restart/5000/run/0", "command=", $"{bin} --guard") != 0
            || Sc("failureflag", Name, "1") != 0)
            return 1;

        Engine.GuardTripped = false;
        Engine.Uninstalling = false;
        UsbIpServer.SetShutdownTask(false);
        if (!start) return 0;

        try
        {
            using var sc = new ServiceController(Name);
            if (sc.Status != ServiceControllerStatus.Running)
            {
                sc.Start();
                sc.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(30));
            }
            return 0;
        }
        catch (Exception e) when (e is InvalidOperationException or System.ServiceProcess.TimeoutException)
        {
            Console.Error.WriteLine($"start failed: {e.Message}");
            return 1;
        }
    }

    public static int Stop(bool keepAdapter)
    {
        try
        {
            using var sc = new ServiceController(Name);
            if (sc.Status is not (ServiceControllerStatus.Stopped or ServiceControllerStatus.StopPending))
            {
                Engine.KeepAdapterOnStop = keepAdapter;
                sc.Stop();
            }
            sc.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(60));
            return 0;
        }
        catch (InvalidOperationException) { return 0; }
        catch (System.ServiceProcess.TimeoutException e)
        {
            Console.Error.WriteLine(e.Message);
            return 1;
        }
    }

    public static int Uninstall()
    {
        Engine.Uninstalling = true;
        int stopped = Stop(keepAdapter: false);
        bool exists = ServiceController.GetServices().Any(s => s.ServiceName == Name);
        if (exists && Sc("delete", Name) != 0) return 1;
        if (stopped != 0) return 1;
        UsbIpServer.SetShutdownTask(true);
        if (!Engine.RestoreNative()) return 1;
        Registry.LocalMachine.DeleteSubKeyTree(RadioDriver.StateKey, throwOnMissingSubKey: false);
        return 0;
    }

    public static int Status()
    {
        string service;
        try
        {
            using var sc = new ServiceController(Name);
            service = sc.Status.ToString();
        }
        catch (InvalidOperationException) { service = "not installed"; }
        string? id = RadioDriver.StoredInstance;
        Console.WriteLine($"service: {service}");
        Console.WriteLine($"usbip: {(UsbIpServer.ClientInstalled ? "installed" : "missing")}");
        Console.WriteLine($"adapter: {id ?? "none"}{(id is not null && RadioDriver.IsPresent(id) ? RadioDriver.IsOnWinUsb(id) ? " (WinUSB)" : " (native driver)" : "")}");
        Console.WriteLine($"guard tripped: {Engine.GuardTripped}");
        return 0;
    }

    private static int Sc(params string[] args)
    {
        var psi = new ProcessStartInfo("sc.exe") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
        foreach (string a in args) psi.ArgumentList.Add(a);
        using Process p = Process.Start(psi)!;
        string output = p.StandardOutput.ReadToEnd().Trim();
        p.WaitForExit();
        if (p.ExitCode != 0) Console.Error.WriteLine($"sc {args[0]}: {output}");
        return p.ExitCode;
    }
}
