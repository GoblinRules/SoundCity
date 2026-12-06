using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using SoundCity.App;
using SoundCity.Core;

internal static class AirPodsImages
{
    internal static void Render(string output)
    {
        Directory.CreateDirectory(output);
        var app = new App(); app.InitializeComponent();
        using var scanner = new PreviewScanner();
        using var panel = new AirPodsStatusPanel(DeviceCatalog.AirPodsPro3, scanner);
        var stack = new StackPanel();
        stack.Children.Add(new TextBlock
        {
            Text = "AIRPODS PRO 3 · SIMULATED BATTERY PREVIEW", Foreground = Brush("Accent"),
            FontSize = 11, FontWeight = FontWeights.SemiBold, Margin = new(0, 0, 0, 18)
        });
        stack.Children.Add(panel);
        stack.Children.Add(new TextBlock
        {
            Text = "Example readings · no Bluetooth scan · no audio changes", Foreground = Brush("Muted"),
            FontSize = 11, Margin = new(0, 16, 0, 0)
        });
        var host = new Border { Background = Brush("Canvas"), Padding = new(26), Child = stack };
        host.SetValue(Control.ForegroundProperty, Brush("Ink"));
        host.SetValue(Control.FontFamilyProperty, new FontFamily("Segoe UI"));
        host.SetValue(Control.FontSizeProperty, 13d);
        panel.StartListening();
        Layout(host, 820);
        Descendants(panel).OfType<ComboBox>().Single().SelectedIndex = 0;
        panel.RefreshReadings();
        Layout(host, 820);
        Save(host, Path.Combine(output, "airpods-batteries.png"));
        Layout(host, 642);
        Save(host, Path.Combine(output, "airpods-batteries-narrow.png"));
        if (panel.IsLoaded) throw new InvalidOperationException("Documentation rendering must not open a window.");
        Console.WriteLine("Rendered AirPods battery panel with simulated data; no Bluetooth or audio access.");
    }

    private static Brush Brush(string name) => (Brush)Application.Current.FindResource(name);
    private static void Layout(FrameworkElement element, double width)
    {
        element.Measure(new Size(width, double.PositiveInfinity));
        element.Arrange(new Rect(0, 0, width, element.DesiredSize.Height)); element.UpdateLayout();
    }
    private static void Save(FrameworkElement element, string path)
    {
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(element.ActualWidth), (int)Math.Ceiling(element.ActualHeight), 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(element);
        var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(path); png.Save(file);
    }
    private static IEnumerable<DependencyObject> Descendants(DependencyObject parent)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i); yield return child;
            foreach (var next in Descendants(child)) yield return next;
        }
    }
    private sealed class PreviewScanner : IAirPodsScanner
    {
        private bool running;
        public void Start() => running = true;
        public void Stop() => running = false;
        public AirPodsScanState Read() => new(running, null, running ?
            [new(1, 1, new(0x2027, new(70, false), new(80, false), new(60, true)), -48, DateTimeOffset.UtcNow)] : []);
        public void Dispose() => Stop();
    }
}
