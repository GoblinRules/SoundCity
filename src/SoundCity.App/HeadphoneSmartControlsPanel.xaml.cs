using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using SoundCity.Core;

namespace SoundCity.App;

/// <summary>
/// Universal driver-free Windows smart controls for every supported headphone brand
/// (Soundcore, UGREEN, Parrot Zik 3, Beats): one-click Connect/Disconnect, Hands-Free stereo lock,
/// low-latency WASAPI keep-alive, and Start with Windows in tray.
/// </summary>
public partial class HeadphoneSmartControlsPanel : UserControl
{
    private static readonly Brush FallbackMuted = FrozenBrush(0xA5, 0xAF, 0xBF);
    private static readonly Brush FallbackError = FrozenBrush(0xFF, 0xB0, 0xA0);

    private bool syncingControls;

    public event Action? ConnectRequested;
    public event Action? DisconnectRequested;
    public event Action<bool>? HandsFreeChangeRequested;
    public event Action<bool>? LowLatencyChanged;
    public event Action<bool>? StartWithWindowsChanged;

    public HeadphoneSmartControlsPanel(DeviceProfile profile, bool initialLowLatency = false)
    {
        InitializeComponent();
        PanelTitleText.Text = $"{profile.Name} · Windows controls";
        syncingControls = true;
        LowLatencyCheck.IsChecked = initialLowLatency;
        KeepStereoCheck.IsEnabled = false;
        syncingControls = false;
    }

    public void SetConnectionState(bool connected)
    {
        ConnectAudioButton.IsEnabled = !connected;
        DisconnectAudioButton.IsEnabled = connected;
    }

    public void SetHandsFreeState(HandsFreeState state)
    {
        syncingControls = true;
        try
        {
            if (state.Available)
            {
                KeepStereoCheck.IsEnabled = true;
                KeepStereoCheck.IsChecked = !state.Enabled;
                KeepStereoHintText.Text = state.Enabled
                    ? "Hands-Free telephony is currently enabled (mic works for calls; stereo may drop during voice apps)."
                    : "Hands-Free telephony is disabled — your headphones stay locked in high-quality stereo playback.";
            }
            else
            {
                KeepStereoCheck.IsEnabled = false;
                KeepStereoCheck.IsChecked = false;
                KeepStereoHintText.Text = state.Message;
            }
        }
        finally
        {
            syncingControls = false;
        }
    }

    public void SetStartWithWindows(bool isEnabled, bool canToggle)
    {
        syncingControls = true;
        try
        {
            StartWithWindowsCheck.IsChecked = isEnabled;
            StartWithWindowsCheck.IsEnabled = canToggle;
        }
        finally
        {
            syncingControls = false;
        }
    }

    public void SetFeatureStatus(string message, bool isError = false)
    {
        FeatureStatusText.Text = message;
        FeatureStatusText.Foreground = isError
            ? TryFindResource("Error") as Brush ?? FallbackError
            : TryFindResource("Muted") as Brush ?? FallbackMuted;
    }

    private void ConnectAudioClick(object sender, RoutedEventArgs e) => ConnectRequested?.Invoke();

    private void DisconnectAudioClick(object sender, RoutedEventArgs e) => DisconnectRequested?.Invoke();

    private void KeepStereoToggleChanged(object sender, RoutedEventArgs e)
    {
        if (syncingControls) return;
        bool handsFreeEnabled = KeepStereoCheck.IsChecked != true;
        HandsFreeChangeRequested?.Invoke(handsFreeEnabled);
    }

    private void LowLatencyToggleChanged(object sender, RoutedEventArgs e)
    {
        if (syncingControls) return;
        LowLatencyChanged?.Invoke(LowLatencyCheck.IsChecked == true);
    }

    private void StartWithWindowsToggleChanged(object sender, RoutedEventArgs e)
    {
        if (syncingControls) return;
        StartWithWindowsChanged?.Invoke(StartWithWindowsCheck.IsChecked == true);
    }

    private static SolidColorBrush FrozenBrush(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }
}
