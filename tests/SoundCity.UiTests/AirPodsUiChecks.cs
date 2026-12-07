using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using SoundCity.App;
using SoundCity.Core;

internal static class AirPodsUiChecks
{
    internal static void Run(Action<bool, string> check)
    {
        var scanner = new FakeScanner();
        using var panel = new AirPodsStatusPanel(DeviceCatalog.AirPodsPro3, scanner);
        void Layout()
        {
            panel.Measure(new Size(590, double.PositiveInfinity));
            panel.Arrange(new Rect(0, 0, 590, panel.DesiredSize.Height)); panel.UpdateLayout();
        }
        void Refresh() { panel.RefreshReadings(); Layout(); }
        string Text() => string.Join(" | ", Descendants(panel).OfType<TextBlock>().Select(t => t.Text));
        panel.StartListening(); Layout();
        var picker = Descendants(panel).OfType<ComboBox>().Single();
        var autoButton = Descendants(panel).OfType<Button>().Single(b => b.Name == "AutoSelectButton");
        var now = DateTimeOffset.UtcNow;
        var first = new AirPodsSignal(1, 1, new(0x2027, new(70, true), new(80, false), new(60, false)), -50, now);
        var second = new AirPodsSignal(2, 2, new(0x2027, new(20, false), new(30, true), new(null, null)), -20, now);
        scanner.State = new(true, null, [first, second]); Refresh();
        check(picker.Items.Count == 2 && picker.SelectedIndex == 1 && Text().Contains("~20%") && Text().Contains("~30%") && !Text().Contains("~70%"), "AirPods UI automatically selects the strongest nearby broadcast");
        check(autoButton.Visibility == Visibility.Collapsed, "Auto button stays hidden while automatic selection is active");
        picker.SelectedIndex = 0; Refresh();
        check(Text().Contains("~70%") && Text().Contains("~80%") && Text().Contains("~60%") && autoButton.Visibility == Visibility.Visible, "Manual signal selection overrides auto-select and reveals the Auto button");
        var selectedItem = picker.SelectedItem;
        scanner.State = new(true, null, [first with { Reading = first.Reading with { Case = new(null, null) }, SeenAt = now.AddSeconds(1) }, second]); Refresh();
        check(ReferenceEquals(selectedItem, picker.SelectedItem) && !Text().Contains("~60%") && Text().Contains("~70%"), "Polling preserves manual picker selection and clears a newly unknown case battery");
        autoButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Layout();
        check(picker.SelectedIndex == 1 && Text().Contains("~20%") && autoButton.Visibility == Visibility.Collapsed, "Pressing Auto returns to the strongest nearby signal");
        picker.SelectedIndex = 0; Refresh();
        scanner.State = new(true, null, [second]); Refresh();
        check(picker.SelectedIndex == 0 && Text().Contains("~20%") && !Text().Contains("~70%"), "When a manually selected broadcast expires or rotates, UI automatically recovers to the remaining nearby signal");
        scanner.State = new(true, null, [second with { Number = 3, Reading = new(0x2027, new(90, false), new(90, false), new(80, false)) }]); Refresh();
        check(picker.SelectedIndex == 0 && Text().Contains("~90%"), "Reused or rotated broadcast address automatically re-locks in auto mode");
        scanner.State = new(false, "Bluetooth is unavailable.", []); Refresh();
        check(picker.SelectedItem is null && !Text().Contains("~90%") && Text().Contains("Bluetooth is unavailable."), "Adapter failure removes live readings and explains recovery");
        panel.StartListening();
        scanner.State = new(true, null, [first]); Refresh();
        check(Text().Contains("~70%"), "Restarting listening automatically selects a single nearby broadcast");
        panel.StopListening(); Refresh();
        check(scanner.Stops > 0 && !scanner.State.Running && picker.SelectedItem is null && !Text().Contains("~70%"), "Pausing listening clears data and selection");
        panel.StartListening(); scanner.State = new(true, null, [first]); Refresh();
        panel.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
        check(!scanner.State.Running, "Unloading the AirPods panel stops Bluetooth listening");
        panel.Dispose();
        check(scanner.Disposed, "Disposing the AirPods panel releases its scanner");

        var addressScanner = new FakeScanner();
        using var preferredPanel = new AirPodsStatusPanel(DeviceCatalog.AirPodsPro3, addressScanner, preferredAddress: 1);
        preferredPanel.StartListening();
        addressScanner.State = new(true, null, [first, second]);
        preferredPanel.RefreshReadings();
        preferredPanel.Measure(new Size(590, double.PositiveInfinity));
        preferredPanel.Arrange(new Rect(0, 0, 590, preferredPanel.DesiredSize.Height));
        preferredPanel.UpdateLayout();
        var preferredText = string.Join(" | ", Descendants(preferredPanel).OfType<TextBlock>().Select(t => t.Text));
        check(preferredText.Contains("~70%") && !preferredText.Contains("~20%"), "Exact paired Bluetooth address match overrides a stronger unrelated signal");

        var smartScanner = new FakeScanner();
        using var smartPanel = new AirPodsStatusPanel(DeviceCatalog.AirPodsPro3, smartScanner,
            initialSettings: new AirPodsFeatureSettings(AutoPauseOnRemoval: true, OneAirPodPlayback: false, LowLatencyKeepAlive: false, CaseOpenPopup: true));
        AirPodsFeatureSettings? latestSettings = null;
        AirPodsReading? popupReading = null;
        smartPanel.SettingsChanged += s => latestSettings = s;
        smartPanel.CaseOpened += r => popupReading = r;
        smartPanel.StartListening();
        var closedSignal = new AirPodsSignal(1, 10, new(0x2027, new(80, false), new(90, false), new(60, false), LeftInEar: true, RightInEar: true, BothInCase: false, LidOpen: false, LidSwitchCount: 1), -42, now);
        smartScanner.State = new(true, null, [closedSignal]);
        smartPanel.RefreshReadings();
        smartPanel.Measure(new Size(590, double.PositiveInfinity));
        smartPanel.Arrange(new Rect(0, 0, 590, smartPanel.DesiredSize.Height));
        smartPanel.UpdateLayout();
        var smartText = string.Join(" | ", Descendants(smartPanel).OfType<TextBlock>().Select(t => t.Text));
        check(smartText.Contains("BOTH IN EAR") && smartText.Contains("In ear"), "AirPods panel displays live wear status and in-ear indicators");
        smartScanner.State = new(true, null, [closedSignal with { Reading = closedSignal.Reading with { LidOpen = true, LidSwitchCount = 2 }, SeenAt = now.AddSeconds(2) }]);
        smartPanel.RefreshReadings();
        check(popupReading is { LidOpen: true, Case.Percent: 60 }, "Opening the AirPods case raises the floating popup event");

        var autoPauseToggle = Descendants(smartPanel).OfType<CheckBox>().Single(c => c.Name == "AutoPauseCheck");
        var oneBudToggle = Descendants(smartPanel).OfType<CheckBox>().Single(c => c.Name == "OneAirPodCheck");
        var lowLatencyToggle = Descendants(smartPanel).OfType<CheckBox>().Single(c => c.Name == "LowLatencyCheck");
        lowLatencyToggle.IsChecked = true;
        check(latestSettings is { LowLatencyKeepAlive: true }, "Toggling low-latency keep-alive persists updated AirPods settings");
        autoPauseToggle.IsChecked = false;
        check(latestSettings is { AutoPauseOnRemoval: false } && !oneBudToggle.IsEnabled, "Disabling auto-pause saves preference and disables One-AirPod sub-option");

        var popup = new AirPodsPopupWindow();
        try
        {
            popup.ShowReading("AirPods Pro 3", closedSignal.Reading with { LidOpen = true }, isConnected: false);
            var popupText = string.Join(" | ", Descendants(popup).OfType<TextBlock>().Select(t => t.Text));
            check(popupText.Contains("~80%") && popupText.Contains("~90%") && popupText.Contains("~60%") && popupText.Contains("Lid open"),
                "Floating AirPods case-open popup renders live battery and lid state");
        }
        finally { popup.Close(); }

        var nativePanel = new AirPodsNativeControlsPanel(DeviceCatalog.AirPodsPro3, 0x123456789ABC, liveBridgeEnabled: false);
        try
        {
            nativePanel.ApplyState(new(AirPodsBridgeStatus.NotInstalled, "Not installed"), null);
            nativePanel.Measure(new Size(640, double.PositiveInfinity));
            nativePanel.Arrange(new Rect(0, 0, 640, nativePanel.DesiredSize.Height));
            nativePanel.UpdateLayout();
            var setupText = string.Join(" | ", Descendants(nativePanel).OfType<TextBlock>().Select(t => t.Text));
            check(setupText.Contains("NOT ENABLED") && setupText.Contains("Secure Boot on"),
                "Native AAP panel shows clear Secure Boot setup guidance before enabling");

            var liveState = new AirPodsAapState(DeviceCatalog.AirPodsPro3) { Connected = true };
            AirPodsAapProtocol.Apply([0x04, 0x00, 0x04, 0x00, 0x04, 0x00, 0x03, 0x04, 0x01, 86, 0x02, 0x00, 0x02, 0x01, 81, 0x02, 0x00, 0x08, 0x01, 64, 0x01, 0x00], liveState);
            AirPodsAapProtocol.Apply(AirPodsAapProtocol.Setting(AirPodsAapProtocol.ListeningModeId, (byte)AapListeningMode.NoiseCancellation), liveState);
            AirPodsAapProtocol.Apply([0x04, 0x00, 0x04, 0x00, 0x4B, 0x00, 0x00, 0x00, 0x00, 0x01], liveState);
            byte[] hrPayload = [0x01, 72, 0xC0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0x20, 0x00, 0x00];
            AirPodsAapProtocol.Apply([0x04, 0x00, 0x04, 0x00, 0x17, 0x00, 0, 0, 0, 0, 0, 0, 0x08, 84, 0x1A, 18, .. hrPayload], liveState);
            var liveSnap = liveState.Snapshot();

            nativePanel.ApplyState(new(AirPodsBridgeStatus.Running, "Active"), liveSnap);
            nativePanel.Measure(new Size(640, double.PositiveInfinity));
            nativePanel.Arrange(new Rect(0, 0, 640, nativePanel.DesiredSize.Height));
            nativePanel.UpdateLayout();
            var activeText = string.Join(" | ", Descendants(nativePanel).OfType<TextBlock>().Select(t => t.Text));
            check(activeText.Contains("AAP LIVE") && activeText.Contains("Noise Cancelling") && activeText.Contains("SPEAKING DETECTED") && activeText.Contains("72"),
                "Native AAP panel renders live noise control, speaking detection, and AirPods Pro 3 heart rate");

            smartPanel.ApplyAapTelemetry(liveSnap);
            smartPanel.Measure(new Size(590, double.PositiveInfinity));
            smartPanel.Arrange(new Rect(0, 0, 590, smartPanel.DesiredSize.Height));
            smartPanel.UpdateLayout();
            var exactBatteryText = string.Join(" | ", Descendants(smartPanel).OfType<TextBlock>().Select(t => t.Text));
            check(exactBatteryText.Contains("AAP EXACT 1%") && exactBatteryText.Contains("86%") && exactBatteryText.Contains("81%") && exactBatteryText.Contains("64%"),
                "Live AAP session upgrades battery cards to exact 1% hardware telemetry");
        }
        finally { nativePanel.DisposeAsync().AsTask().GetAwaiter().GetResult(); }

        var universalPanel = new HeadphoneSmartControlsPanel(DeviceCatalog.FitBuds, initialLowLatency: false);
        universalPanel.SetConnectionState(connected: true);
        universalPanel.SetHandsFreeState(new(Available: true, Enabled: true, Message: "Hands-Free enabled"));
        universalPanel.SetStartWithWindows(isEnabled: false, canToggle: true);
        universalPanel.Measure(new Size(640, double.PositiveInfinity));
        universalPanel.Arrange(new Rect(0, 0, 640, universalPanel.DesiredSize.Height));
        universalPanel.UpdateLayout();
        var universalText = string.Join(" | ", Descendants(universalPanel).OfType<TextBlock>().Select(t => t.Text));
        var connectBtn = Descendants(universalPanel).OfType<Button>().Single(b => b.Name == "ConnectAudioButton");
        var disconnectBtn = Descendants(universalPanel).OfType<Button>().Single(b => b.Name == "DisconnectAudioButton");
        check(universalText.Contains("FitBuds · Windows controls") && !connectBtn.IsEnabled && disconnectBtn.IsEnabled,
            "Universal smart controls panel renders brand header and connection button state");
        bool? requestedHandsFree = null;
        bool? requestedLowLatency = null;
        universalPanel.HandsFreeChangeRequested += v => requestedHandsFree = v;
        universalPanel.LowLatencyChanged += v => requestedLowLatency = v;
        Descendants(universalPanel).OfType<CheckBox>().Single(c => c.Name == "KeepStereoCheck").IsChecked = true;
        Descendants(universalPanel).OfType<CheckBox>().Single(c => c.Name == "LowLatencyCheck").IsChecked = true;
        check(requestedHandsFree == false && requestedLowLatency == true,
            "Universal smart controls panel toggles Hands-Free stereo lock and low-latency keep-alive");
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject parent)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i); yield return child;
            foreach (var next in Descendants(child)) yield return next;
        }
    }

    private sealed class FakeScanner : IAirPodsScanner
    {
        public AirPodsScanState State { get; set; } = new(false, null, []);
        public int Stops { get; private set; }
        public bool Disposed { get; private set; }
        public void Start() => State = new(true, null, []);
        public void Stop() { Stops++; State = new(false, null, []); }
        public AirPodsScanState Read() => State;
        public void Dispose() { Stop(); Disposed = true; }
    }
}
