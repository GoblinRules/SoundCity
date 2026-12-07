using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using SoundCity.Core;

namespace SoundCity.App;

public partial class MainWindow
{
    private readonly AirPodsPreferences airPodsPreferences = new(Path.Combine(AppPaths.DataDirectory, "airpods-preferences.json"));
    private readonly LowLatencyAudioKeepAlive lowLatencyKeepAlive = new();
    private AirPodsPopupWindow? airPodsPopup;
    private AirPodsNativeControlsPanel? airPodsNativePanel;
    private AirPodsAapSnapshot? latestAapSnapshot;

    private AirPodsStatusPanel CreateAirPodsPanel(Headphone device)
    {
        var initial = airPodsPreferences.Read();
        var panel = new AirPodsStatusPanel(device.Profile, preferredAddress: device.BluetoothAddress, initialSettings: initial);
        panel.SetConnectionState(device.Connected);

        panel.ReadingUpdated += reading => UpdateAirPodsLiveSummary(device, reading);
        panel.CaseOpened += reading => ShowAirPodsCasePopup(device, reading);
        panel.SettingsChanged += updated =>
        {
            try { airPodsPreferences.Save(updated); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { panel.SetFeatureStatus("Could not save preferences: " + ex.Message, isError: true); }
            SyncLowLatencyKeepAlive(device, updated);
        };

        panel.ConnectRequested += async () =>
        {
            await RunAsync($"Connecting {device.Profile.Name}…", async token =>
            {
                var result = await BluetoothAudioControl.ConnectAsync(device, token);
                panel.SetFeatureStatus(result.Message, isError: !result.Success);
                Status.Text = result.Message;
                if (result.Success)
                {
                    await Task.Delay(1200, token);
                    await DiscoverAsync(token);
                }
            });
        };

        panel.DisconnectRequested += async () =>
        {
            await RunAsync($"Disconnecting {device.Profile.Name}…", async token =>
            {
                lowLatencyKeepAlive.Stop();
                var result = await BluetoothAudioControl.DisconnectAsync(device, token);
                panel.SetFeatureStatus(result.Message, isError: !result.Success);
                Status.Text = result.Message;
                if (result.Success)
                {
                    await Task.Delay(900, token);
                    await DiscoverAsync(token);
                }
            });
        };

        panel.HandsFreeChangeRequested += async enabled =>
        {
            await RunAsync(enabled ? "Enabling Hands-Free telephony…" : "Disabling Hands-Free telephony…", async token =>
            {
                var result = await BluetoothAudioControl.SetHandsFreeAsync(device, enabled, token);
                var updatedState = await Task.Run(() => BluetoothAudioControl.ReadHandsFreeState(device.BluetoothAddress), token);
                panel.SetHandsFreeState(updatedState);
                panel.SetFeatureStatus(result.Message, isError: !result.Success);
                Status.Text = result.Message;
                if (result.Success)
                {
                    await Task.Delay(800, token);
                    await DiscoverAsync(token);
                }
            });
        };

        var exePath = Environment.ProcessPath;
        var canToggleStartup = !demo && !string.IsNullOrWhiteSpace(exePath) && File.Exists(exePath);
        panel.SetStartWithWindows(canToggleStartup && WindowsStartup.IsEnabled(exePath), enabled: canToggleStartup);
        panel.StartWithWindowsChanged += enabled =>
        {
            if (!canToggleStartup || string.IsNullOrWhiteSpace(exePath)) return;
            try
            {
                WindowsStartup.SetEnabled(enabled, exePath);
                panel.SetFeatureStatus(enabled
                    ? "SoundCity will start minimized in your system tray when you sign in."
                    : "Removed SoundCity from Windows sign-in startup.");
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                panel.SetStartWithWindows(WindowsStartup.IsEnabled(exePath), enabled: true);
                panel.SetFeatureStatus("Could not update Windows startup: " + ex.Message, isError: true);
            }
        };

        _ = RefreshHandsFreeStateAsync(device, panel);
        SyncLowLatencyKeepAlive(device, initial);
        return panel;
    }

    private AirPodsNativeControlsPanel CreateAirPodsNativePanel(Headphone device)
    {
        var nativePanel = new AirPodsNativeControlsPanel(device.Profile, device.BluetoothAddress);
        nativePanel.SetHeadphoneConnected(device.Connected);
        nativePanel.SnapshotUpdated += snapshot =>
        {
            latestAapSnapshot = snapshot is { Connected: true } ? snapshot : null;
            airPodsPanel?.ApplyAapTelemetry(latestAapSnapshot);
            if (latestAapSnapshot is { } aap)
                UpdateAirPodsAapHeroSummary(device, aap);
        };
        nativePanel.StatusChanged += message => { Status.Text = message; _ = RefreshSidebarBridgeStatusAsync(); };
        return nativePanel;
    }

    private HeadphoneSmartControlsPanel CreateHeadphoneSmartPanel(Headphone device)
    {
        var initial = airPodsPreferences.Read();
        var panel = new HeadphoneSmartControlsPanel(device.Profile, initialLowLatency: initial.LowLatencyKeepAlive);
        panel.SetConnectionState(device.Connected);

        panel.ConnectRequested += async () =>
        {
            await RunAsync($"Connecting {device.Profile.Name}…", async token =>
            {
                var result = await BluetoothAudioControl.ConnectAsync(device, token);
                panel.SetFeatureStatus(result.Message, isError: !result.Success);
                Status.Text = result.Message;
                if (result.Success)
                {
                    await Task.Delay(1200, token);
                    await DiscoverAsync(token);
                }
            });
        };

        panel.DisconnectRequested += async () =>
        {
            await RunAsync($"Disconnecting {device.Profile.Name}…", async token =>
            {
                lowLatencyKeepAlive.Stop();
                var result = await BluetoothAudioControl.DisconnectAsync(device, token);
                panel.SetFeatureStatus(result.Message, isError: !result.Success);
                Status.Text = result.Message;
                if (result.Success)
                {
                    await Task.Delay(900, token);
                    await DiscoverAsync(token);
                }
            });
        };

        panel.HandsFreeChangeRequested += async enabled =>
        {
            await RunAsync(enabled ? "Enabling Hands-Free telephony…" : "Disabling Hands-Free telephony…", async token =>
            {
                var result = await BluetoothAudioControl.SetHandsFreeAsync(device, enabled, token);
                var updatedState = await Task.Run(() => BluetoothAudioControl.ReadHandsFreeState(device.BluetoothAddress), token);
                panel.SetHandsFreeState(updatedState);
                panel.SetFeatureStatus(result.Message, isError: !result.Success);
                Status.Text = result.Message;
                if (result.Success)
                {
                    await Task.Delay(800, token);
                    await DiscoverAsync(token);
                }
            });
        };

        panel.LowLatencyChanged += enabled =>
        {
            var updated = airPodsPreferences.Read() with { LowLatencyKeepAlive = enabled };
            try { airPodsPreferences.Save(updated); }
            catch (Exception ex) when (ex is not OutOfMemoryException) { panel.SetFeatureStatus("Could not save preference: " + ex.Message, isError: true); }
            SyncLowLatencyKeepAlive(device, updated);
        };

        var exePath = Environment.ProcessPath;
        var canToggleStartup = !demo && !string.IsNullOrWhiteSpace(exePath) && File.Exists(exePath);
        panel.SetStartWithWindows(canToggleStartup && WindowsStartup.IsEnabled(exePath), canToggle: canToggleStartup);
        panel.StartWithWindowsChanged += enabled =>
        {
            if (!canToggleStartup || string.IsNullOrWhiteSpace(exePath)) return;
            try
            {
                WindowsStartup.SetEnabled(enabled, exePath);
                panel.SetFeatureStatus(enabled
                    ? "SoundCity will start minimized in your system tray when you sign in."
                    : "Removed SoundCity from Windows sign-in startup.");
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                panel.SetStartWithWindows(WindowsStartup.IsEnabled(exePath), canToggle: true);
                panel.SetFeatureStatus("Could not update Windows startup: " + ex.Message, isError: true);
            }
        };

        _ = RefreshSmartHandsFreeStateAsync(device, panel);
        SyncLowLatencyKeepAlive(device, initial);
        return panel;
    }

    private async Task RefreshSmartHandsFreeStateAsync(Headphone device, HeadphoneSmartControlsPanel panel)
    {
        try
        {
            var state = await Task.Run(() => BluetoothAudioControl.ReadHandsFreeState(device.BluetoothAddress));
            await Dispatcher.InvokeAsync(() =>
            {
                if (ReferenceEquals(smartPanel, panel))
                    panel.SetHandsFreeState(state);
            });
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Keep Hands-Free toggle safely disabled if radio enumeration fails.
        }
    }

    private async Task RefreshSidebarBridgeStatusAsync()
    {
        try
        {
            var info = await Task.Run(AirPodsServiceBridge.QueryStatus);
            await Dispatcher.InvokeAsync(() =>
            {
                if (info.Status == AirPodsBridgeStatus.NotInstalled)
                {
                    BridgeSidebarCard.Visibility = System.Windows.Visibility.Collapsed;
                    return;
                }
                BridgeSidebarCard.Visibility = System.Windows.Visibility.Visible;
                switch (info.Status)
                {
                    case AirPodsBridgeStatus.Running:
                        BridgeSidebarTitle.Text = "AIRPODS BRIDGE ACTIVE";
                        BridgeSidebarTitle.Foreground = Theme("Accent");
                        BridgeSidebarDot.Fill = Theme("Accent");
                        BridgeSidebarDetail.Text = "1 ms call timing · non-Apple calls pass through untouched.";
                        SidebarRestoreBluetoothButton.Visibility = System.Windows.Visibility.Visible;
                        break;
                    case AirPodsBridgeStatus.Starting:
                        BridgeSidebarTitle.Text = "AIRPODS BRIDGE STARTING";
                        BridgeSidebarTitle.Foreground = Theme("Accent");
                        BridgeSidebarDot.Fill = Theme("Accent");
                        BridgeSidebarDetail.Text = "Initializing USB Bluetooth bridge…";
                        SidebarRestoreBluetoothButton.Visibility = System.Windows.Visibility.Visible;
                        break;
                    case AirPodsBridgeStatus.NativeGuard:
                        BridgeSidebarTitle.Text = "NATIVE BT RESTORED";
                        BridgeSidebarTitle.Foreground = Theme("Error");
                        BridgeSidebarDot.Fill = Theme("Error");
                        BridgeSidebarDetail.Text = "Bridge guard restored native Windows Bluetooth.";
                        SidebarRestoreBluetoothButton.Visibility = System.Windows.Visibility.Visible;
                        break;
                    default:
                        BridgeSidebarTitle.Text = "AIRPODS BRIDGE STOPPED";
                        BridgeSidebarTitle.Foreground = Theme("Muted");
                        BridgeSidebarDot.Fill = Theme("Subtle");
                        BridgeSidebarDetail.Text = "Native Windows Bluetooth driver is active.";
                        SidebarRestoreBluetoothButton.Visibility = System.Windows.Visibility.Collapsed;
                        break;
                }
            });
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Leave sidebar clean if service status cannot be queried.
        }
    }

    private async void SidebarRestoreBluetoothClick(object sender, System.Windows.RoutedEventArgs e)
    {
        if (busy || demo) return;
        await RunAsync("Restoring native Windows Bluetooth driver…", async token =>
        {
            var result = await AirPodsServiceBridge.RunElevatedCommandAsync("--uninstall", "Restore native Windows Bluetooth", token);
            Status.Text = result.Message;
            if (!result.Success) Status.Foreground = Theme("Error");
            await RefreshSidebarBridgeStatusAsync();
            if (result.Success)
            {
                await Task.Delay(1200, token);
                await DiscoverAsync(token);
            }
        });
    }

    private void UpdateAirPodsAapHeroSummary(Headphone device, AirPodsAapSnapshot aap)
    {
        if (Selected?.Address != device.Address) return;
        var parts = new List<string>(5);
        if (aap.LeftBattery.Percent is { } l) parts.Add($"Left {l}%");
        if (aap.RightBattery.Percent is { } r) parts.Add($"Right {r}%");
        if (aap.CaseBattery.Percent is { } c) parts.Add($"Case {c}%");
        if (aap.ListeningMode is { } mode) parts.Add(mode == AapListeningMode.NoiseCancellation ? "Noise Cancelling" : mode.ToString());
        if (aap.HeartRateStatus == AapHeartRateStatus.Streaming && aap.HeartRateBpm is { } bpm) parts.Add($"{bpm} BPM");
        if (parts.Count == 0) return;

        BatterySummary.Text = string.Join("     ·     ", parts);
        BatterySummary.Visibility = System.Windows.Visibility.Visible;

        var traySummary = $"SoundCity · L {(aap.LeftBattery.Percent is { } lb ? $"{lb}%" : "--")} R {(aap.RightBattery.Percent is { } rb ? $"{rb}%" : "--")} C {(aap.CaseBattery.Percent is { } cb ? $"{cb}%" : "--")}";
        tray.Text = traySummary.Length <= 63 ? traySummary : traySummary[..63];
    }

    private void DisposeAirPodsNativePanel()
    {
        latestAapSnapshot = null;
        var old = airPodsNativePanel;
        airPodsNativePanel = null;
        if (old is not null) _ = old.DisposeAsync();
    }

    private async Task RefreshHandsFreeStateAsync(Headphone device, AirPodsStatusPanel panel)
    {
        try
        {
            var state = await Task.Run(() => BluetoothAudioControl.ReadHandsFreeState(device.BluetoothAddress));
            await Dispatcher.InvokeAsync(() =>
            {
                if (ReferenceEquals(airPodsPanel, panel))
                    panel.SetHandsFreeState(state);
            });
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Keep Hands-Free toggle safely disabled if radio enumeration fails.
        }
    }

    private void SyncLowLatencyKeepAlive(Headphone device, AirPodsFeatureSettings settings)
    {
        if (demo || !settings.LowLatencyKeepAlive || !device.Connected)
        {
            lowLatencyKeepAlive.Stop();
            return;
        }

        try
        {
            var stereo = WindowsAudio.ForHeadphone(WindowsAudio.ReadOutputs(), device)
                .FirstOrDefault(o => !o.Name.Contains("Hands-Free", StringComparison.OrdinalIgnoreCase));
            if (stereo is null)
            {
                lowLatencyKeepAlive.Stop();
                var waitMessage = $"Low-latency keep-alive will start once the stereo {device.Profile.Name} output is active.";
                airPodsPanel?.SetFeatureStatus(waitMessage);
                smartPanel?.SetFeatureStatus(waitMessage);
                return;
            }

            if (lowLatencyKeepAlive.Start(stereo.Id))
            {
                var okMessage = $"Low-latency keep-alive is active on your {device.Profile.Name} stereo output.";
                airPodsPanel?.SetFeatureStatus(okMessage);
                smartPanel?.SetFeatureStatus(okMessage);
            }
            else
            {
                const string failMessage = "Could not start low-latency keep-alive on this audio output.";
                airPodsPanel?.SetFeatureStatus(failMessage, isError: true);
                smartPanel?.SetFeatureStatus(failMessage, isError: true);
            }
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            lowLatencyKeepAlive.Stop();
            var errMessage = "Low-latency keep-alive unavailable: " + ex.Message;
            airPodsPanel?.SetFeatureStatus(errMessage, isError: true);
            smartPanel?.SetFeatureStatus(errMessage, isError: true);
        }
    }

    private void UpdateAirPodsLiveSummary(Headphone device, AirPodsReading? reading)
    {
        if (Selected?.Address != device.Address) return;
        if (latestAapSnapshot is { Connected: true } aap && (aap.LeftBattery.Percent is not null || aap.RightBattery.Percent is not null))
            return;
        if (reading is null)
        {
            BatterySummary.Text = "";
            BatterySummary.Visibility = System.Windows.Visibility.Collapsed;
            tray.Text = "SoundCity";
            return;
        }

        var parts = new List<string>(4);
        if (reading.Left.Percent is not null) parts.Add($"Left {reading.Left.LevelText}");
        if (reading.Right.Percent is not null) parts.Add($"Right {reading.Right.LevelText}");
        if (reading.Case.Percent is not null) parts.Add($"Case {reading.Case.LevelText}");
        parts.Add(reading.WearSummary);

        BatterySummary.Text = string.Join("     ·     ", parts);
        BatterySummary.Visibility = System.Windows.Visibility.Visible;

        // Windows NotifyIcon.Text has a strict 63-character maximum.
        var traySummary = $"SoundCity · L {ShortLevel(reading.Left)} R {ShortLevel(reading.Right)} C {ShortLevel(reading.Case)}";
        tray.Text = traySummary.Length <= 63 ? traySummary : traySummary[..63];

        if (airPodsPopup is { IsVisible: true })
            airPodsPopup.ShowReading(device.Profile.Name, reading, device.Connected);
    }

    private void ShowAirPodsCasePopup(Headphone device, AirPodsReading reading)
    {
        if (demo) return;
        airPodsPopup ??= new AirPodsPopupWindow(
            onOpenApp: RestoreWindow,
            onConnect: () => _ = ConnectFromPopupAsync(device));
        airPodsPopup.ShowReading(device.Profile.Name, reading, device.Connected);
    }

    private async Task ConnectFromPopupAsync(Headphone device)
    {
        var result = await BluetoothAudioControl.ConnectAsync(device);
        Status.Text = result.Message;
        if (result.Success)
        {
            await Task.Delay(1200);
            if (!busy) await RunAsync("Refreshing connected devices…", DiscoverAsync);
        }
    }

    private static string ShortLevel(AirPodsBattery battery) =>
        battery.Percent is { } pct ? $"~{pct}%" : "--";
}
