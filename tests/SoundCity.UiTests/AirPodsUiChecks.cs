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
        var now = DateTimeOffset.UtcNow;
        var first = new AirPodsSignal(1, 1, new(0x2027, new(70, true), new(80, false), new(60, false)), -50, now);
        var second = new AirPodsSignal(2, 2, new(0x2027, new(20, false), new(30, true), new(null, null)), -20, now);
        scanner.State = new(true, null, [first, second]); Refresh();
        check(picker.Items.Count == 2 && picker.SelectedItem is null && !Text().Contains("~70%"), "AirPods UI requires selection even when matching broadcasts are available");
        picker.SelectedIndex = 0; Refresh();
        check(Text().Contains("~70%") && Text().Contains("~80%") && Text().Contains("~60%"), "Explicit signal selection shows all three reported battery estimates");
        var selectedItem = picker.SelectedItem;
        scanner.State = new(true, null, [first with { Reading = first.Reading with { Case = new(null, null) }, SeenAt = now.AddSeconds(1) }, second]); Refresh();
        check(ReferenceEquals(selectedItem, picker.SelectedItem) && !Text().Contains("~60%") && Text().Contains("~70%"), "Polling preserves picker selection and clears a newly unknown case battery");
        picker.SelectedIndex = 1; Refresh();
        check(Text().Contains("~20%") && Text().Contains("~30%") && !Text().Contains("~70%"), "Choosing a neighbour replaces the whole reading without mixing components");
        scanner.State = new(true, null, [first]); Refresh();
        check(picker.SelectedItem is null && !Text().Contains("~20%") && !Text().Contains("~70%"), "Expired selected signal cannot fall back to the remaining nearby pair");
        picker.SelectedIndex = 0; Refresh();
        scanner.State = new(true, null, [first with { Number = 3 }]); Refresh();
        check(picker.SelectedItem is null && !Text().Contains("~70%"), "Reused source address requires new selection after expiry");
        picker.SelectedIndex = 0; Refresh();
        scanner.State = new(false, "Bluetooth is unavailable.", []); Refresh();
        check(picker.SelectedItem is null && !Text().Contains("~70%") && Text().Contains("Bluetooth is unavailable."), "Adapter failure removes live readings and explains recovery");
        panel.StartListening();
        scanner.State = new(true, null, [first]); Refresh(); picker.SelectedIndex = 0; Refresh();
        panel.StopListening(); Refresh();
        check(scanner.Stops > 0 && !scanner.State.Running && picker.SelectedItem is null && !Text().Contains("~70%"), "Pausing listening clears data and selection");
        panel.StartListening(); scanner.State = new(true, null, [first]); Refresh();
        panel.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
        check(!scanner.State.Running, "Unloading the AirPods panel stops Bluetooth listening");
        panel.Dispose();
        check(scanner.Disposed, "Disposing the AirPods panel releases its scanner");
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
