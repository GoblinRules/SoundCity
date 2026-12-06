using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using SoundCity.Core;

namespace SoundCity.App;

/// <summary>Dark floating corner battery notification triggered when the AirPods case opens nearby.</summary>
public partial class AirPodsPopupWindow : Window
{
    private readonly DispatcherTimer autoCloseTimer;
    private readonly Action? onOpenApp;
    private readonly Action? onConnect;

    public AirPodsPopupWindow(Action? onOpenApp = null, Action? onConnect = null)
    {
        this.onOpenApp = onOpenApp;
        this.onConnect = onConnect;
        InitializeComponent();

        autoCloseTimer = new DispatcherTimer(DispatcherPriority.Normal, Dispatcher)
        {
            Interval = TimeSpan.FromSeconds(9)
        };
        autoCloseTimer.Tick += (_, _) => { autoCloseTimer.Stop(); Hide(); };

        Loaded += (_, _) => PositionBottomRight();
        SizeChanged += (_, _) => PositionBottomRight();
        Closed += (_, _) => autoCloseTimer.Stop();
    }

    public void ShowReading(string deviceName, AirPodsReading reading, bool isConnected)
    {
        DeviceNameText.Text = deviceName;
        StatePillText.Text = isConnected ? "CONNECTED" : reading.LidOpen ? "CASE OPEN" : "NEARBY";
        WearStatusText.Text = $"{reading.WearSummary} · {reading.CaseLidText}";
        ConnectButton.Visibility = isConnected ? Visibility.Collapsed : Visibility.Visible;

        UpdateMiniCard(LeftLevelText, LeftMetaText, LeftFillCol, LeftRestCol, LeftFill, reading.Left, reading.LeftInEar ? "In ear" : null);
        UpdateMiniCard(RightLevelText, RightMetaText, RightFillCol, RightRestCol, RightFill, reading.Right, reading.RightInEar ? "In ear" : null);
        UpdateMiniCard(CaseLevelText, CaseMetaText, CaseFillCol, CaseRestCol, CaseFill, reading.Case, reading.LidOpen ? "Lid open" : null);

        if (!IsVisible) Show();
        PositionBottomRight();
        autoCloseTimer.Stop();
        autoCloseTimer.Start();
    }

    private void UpdateMiniCard(
        TextBlock levelText,
        TextBlock metaText,
        ColumnDefinition fillCol,
        ColumnDefinition restCol,
        Border fillBar,
        AirPodsBattery battery,
        string? primaryNote)
    {
        var accent = TryFindResource("Accent") as Brush ?? Brushes.Orange;
        var error = TryFindResource("Error") as Brush ?? Brushes.Salmon;
        var ink = TryFindResource("Ink") as Brush ?? Brushes.White;
        var muted = TryFindResource("Muted") as Brush ?? Brushes.Gray;
        var subtle = TryFindResource("Subtle") as Brush ?? Brushes.DarkGray;

        levelText.Text = battery.LevelText;
        metaText.Text = battery.Charging == true
            ? "Charging"
            : primaryNote ?? battery.ChargingText;
        metaText.Foreground = battery.Charging == true || primaryNote is not null ? accent : muted;

        if (battery.Percent is { } raw)
        {
            var pct = Math.Clamp(raw, 0, 100);
            var low = pct <= 20;
            levelText.FontSize = 20;
            levelText.Foreground = low ? error : ink;
            fillCol.Width = new GridLength(pct, GridUnitType.Star);
            restCol.Width = new GridLength(100 - pct, GridUnitType.Star);
            fillBar.Background = low ? error : accent;
            fillBar.Visibility = pct > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        else
        {
            levelText.FontSize = 13;
            levelText.Foreground = subtle;
            fillCol.Width = new GridLength(0, GridUnitType.Star);
            restCol.Width = new GridLength(100, GridUnitType.Star);
            fillBar.Visibility = Visibility.Collapsed;
        }
    }

    private void PositionBottomRight()
    {
        var work = SystemParameters.WorkArea;
        Left = Math.Max(work.Left + 8, work.Right - ActualWidth - 10);
        Top = Math.Max(work.Top + 8, work.Bottom - ActualHeight - 10);
    }

    private void CloseClick(object sender, RoutedEventArgs e)
    {
        autoCloseTimer.Stop();
        Hide();
    }

    private void OpenAppClick(object sender, RoutedEventArgs e)
    {
        autoCloseTimer.Stop();
        Hide();
        onOpenApp?.Invoke();
    }

    private void ConnectClick(object sender, RoutedEventArgs e)
    {
        autoCloseTimer.Stop();
        Hide();
        onConnect?.Invoke();
    }
}
