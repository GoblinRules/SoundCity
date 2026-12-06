using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using SoundCity.Core;

namespace SoundCity.App;

/// <summary>
/// Native Apple Accessory Protocol (AAP) hardware controls powered by SoundCityAirPodsService
/// (WinUSB + Microsoft-signed usbip-win2, Secure Boot on, no Test Mode).
/// </summary>
public partial class AirPodsNativeControlsPanel : UserControl, IAsyncDisposable
{
    private static readonly Brush FallbackAccent = FrozenBrush(0xFF, 0x91, 0x47);
    private static readonly Brush FallbackAccentSoft = FrozenBrush(0x30, 0x22, 0x1B);
    private static readonly Brush FallbackRaised = FrozenBrush(0x1C, 0x23, 0x30);
    private static readonly Brush FallbackStroke = FrozenBrush(0x2B, 0x34, 0x43);
    private static readonly Brush FallbackMuted = FrozenBrush(0xA5, 0xAF, 0xBF);
    private static readonly Brush FallbackError = FrozenBrush(0xFF, 0xB0, 0xA0);
    private static readonly Brush AccentBorder = FrozenBrush(0x66, 0x43, 0x2D);
    private static readonly Brush IdleDot = FrozenBrush(0x65, 0x70, 0x83);

    private readonly DeviceProfile profile;
    private readonly ulong bluetoothAddress;
    private readonly DispatcherTimer pollTimer;
    private readonly bool liveBridgeEnabled;

    private AirPodsAapSession? session;
    private AirPodsAapSnapshot? latestSnapshot;
    private bool isHeadphoneConnected;
    private bool connecting;
    private bool syncingUi;
    private bool disposed;

    public event Action<AirPodsAapSnapshot?>? SnapshotUpdated;
    public event Action<string>? StatusChanged;

    public AirPodsNativeControlsPanel(DeviceProfile profile, ulong bluetoothAddress, bool liveBridgeEnabled = true)
    {
        this.profile = profile;
        this.bluetoothAddress = bluetoothAddress;
        this.liveBridgeEnabled = liveBridgeEnabled;

        InitializeComponent();

        pollTimer = new DispatcherTimer(DispatcherPriority.Normal, Dispatcher)
        {
            Interval = TimeSpan.FromSeconds(4)
        };
        pollTimer.Tick += async (_, _) => await PollBridgeAndSessionAsync();

        Loaded += async (_, _) =>
        {
            if (disposed || !this.liveBridgeEnabled) return;
            await PollBridgeAndSessionAsync();
            if (!disposed) pollTimer.Start();
        };
        Unloaded += (_, _) => pollTimer.Stop();
    }

    public void SetHeadphoneConnected(bool connected)
    {
        isHeadphoneConnected = connected;
        if (!connected && session is not null)
            _ = CloseSessionAsync();
        else if (connected && liveBridgeEnabled && !disposed)
            _ = PollBridgeAndSessionAsync();
    }

    /// <summary>Applies an explicit bridge status and AAP snapshot (used by both live runtime and UI tests).</summary>
    public void ApplyState(AirPodsBridgeInfo bridge, AirPodsAapSnapshot? snapshot)
    {
        latestSnapshot = snapshot;
        ApplyBridgeStatus(bridge, snapshot?.Connected == true);
        if (snapshot is { Connected: true })
        {
            LiveControlsSection.Visibility = Visibility.Visible;
            ApplySnapshotToControls(snapshot);
        }
        else
        {
            LiveControlsSection.Visibility = Visibility.Collapsed;
        }
    }

    private async Task PollBridgeAndSessionAsync()
    {
        if (disposed || !liveBridgeEnabled) return;
        AirPodsBridgeInfo info;
        try
        {
            info = await Task.Run(AirPodsServiceBridge.QueryStatus);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            info = new(AirPodsBridgeStatus.NotInstalled, ex.Message);
        }
        if (disposed) return;

        if (info.Status != AirPodsBridgeStatus.Running)
        {
            if (session is not null) await CloseSessionAsync();
            ApplyState(info, null);
            return;
        }

        if (session is null && isHeadphoneConnected && !connecting && bluetoothAddress != 0)
        {
            connecting = true;
            try
            {
                var opened = await Task.Run(() =>
                {
                    var pipe = AirPodsServiceBridge.OpenAapChannel(bluetoothAddress, out int err);
                    return (pipe, err);
                });
                if (disposed)
                {
                    opened.pipe?.Dispose();
                    return;
                }
                if (opened.pipe is not null)
                {
                    var newSession = new AirPodsAapSession(profile, opened.pipe);
                    newSession.SnapshotChanged += snap =>
                    {
                        if (disposed) return;
                        _ = Dispatcher.InvokeAsync(() =>
                        {
                            if (disposed || !ReferenceEquals(session, newSession)) return;
                            ApplyState(info, snap);
                            SnapshotUpdated?.Invoke(snap);
                        });
                    };
                    newSession.Ended += err =>
                    {
                        if (disposed) return;
                        _ = Dispatcher.InvokeAsync(async () =>
                        {
                            if (ReferenceEquals(session, newSession))
                                await CloseSessionAsync();
                        });
                    };
                    session = newSession;
                    await newSession.StartAsync();
                    var initial = newSession.CurrentSnapshot;
                    ApplyState(info, initial);
                    SnapshotUpdated?.Invoke(initial);
                    return;
                }
                else
                {
                    var waitDetail = opened.err == 1167
                        ? "Bridge active — connect your AirPods audio to open native controls."
                        : $"Bridge active — waiting for AirPods AAP channel (code {opened.err}).";
                    ApplyState(new(AirPodsBridgeStatus.Running, waitDetail), null);
                    return;
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                await CloseSessionAsync();
                ApplyState(new(AirPodsBridgeStatus.Running, "Waiting for AirPods AAP channel: " + ex.Message), null);
                return;
            }
            finally
            {
                connecting = false;
            }
        }

        ApplyState(info, session?.CurrentSnapshot);
    }

    private async Task CloseSessionAsync()
    {
        var old = session;
        session = null;
        latestSnapshot = null;
        if (old is not null)
            await old.DisposeAsync();
        if (!disposed)
            SnapshotUpdated?.Invoke(null);
    }

    private void ApplyBridgeStatus(AirPodsBridgeInfo bridge, bool aapLive)
    {
        var accent = ThemeBrush("Accent", FallbackAccent);
        var accentSoft = ThemeBrush("AccentSoft", FallbackAccentSoft);
        var raised = ThemeBrush("Raised", FallbackRaised);
        var stroke = ThemeBrush("Stroke", FallbackStroke);
        var muted = ThemeBrush("Muted", FallbackMuted);
        var error = ThemeBrush("Error", FallbackError);

        switch (bridge.Status)
        {
            case AirPodsBridgeStatus.NotInstalled:
                SetBadge("NOT ENABLED", raised, stroke, IdleDot, muted);
                BridgeStatusText.Text = "Unlock ANC, Transparency, Adaptive Audio, Conversation Awareness, exact 1% battery, stem settings, and Pro 3 heart rate — with Secure Boot on and no Test Mode.";
                EnableBridgeButton.Visibility = Visibility.Visible;
                EnableBridgeButton.Content = "Enable Native AirPods Controls";
                RetryBridgeButton.Visibility = Visibility.Collapsed;
                DisableBridgeButton.Visibility = Visibility.Collapsed;
                SetupNoticeBox.Visibility = Visibility.Visible;
                break;

            case AirPodsBridgeStatus.Stopped:
                SetBadge("STOPPED", raised, stroke, IdleDot, muted);
                BridgeStatusText.Text = "SoundCity AirPods Bluetooth Bridge is installed but stopped.";
                EnableBridgeButton.Visibility = Visibility.Visible;
                EnableBridgeButton.Content = "Start Native AirPods Bridge";
                RetryBridgeButton.Visibility = Visibility.Collapsed;
                DisableBridgeButton.Visibility = Visibility.Visible;
                SetupNoticeBox.Visibility = Visibility.Collapsed;
                break;

            case AirPodsBridgeStatus.Starting:
                SetBadge("STARTING…", accentSoft, AccentBorder, accent, accent);
                BridgeStatusText.Text = string.IsNullOrWhiteSpace(bridge.Detail) ? "Initializing USB Bluetooth bridge…" : bridge.Detail;
                EnableBridgeButton.Visibility = Visibility.Collapsed;
                RetryBridgeButton.Visibility = Visibility.Collapsed;
                DisableBridgeButton.Visibility = Visibility.Visible;
                SetupNoticeBox.Visibility = Visibility.Collapsed;
                break;

            case AirPodsBridgeStatus.Running:
                SetBadge(aapLive ? "AAP LIVE · SECURE BOOT ON" : "BRIDGE ACTIVE", accentSoft, AccentBorder, accent, accent);
                BridgeStatusText.Text = aapLive
                    ? "Connected directly to your AirPods over Apple's L2CAP AAP channel. Changes apply immediately."
                    : string.IsNullOrWhiteSpace(bridge.Detail)
                        ? "Bridge active — connect your AirPods to open native controls."
                        : bridge.Detail;
                EnableBridgeButton.Visibility = Visibility.Collapsed;
                RetryBridgeButton.Visibility = Visibility.Collapsed;
                DisableBridgeButton.Visibility = Visibility.Visible;
                SetupNoticeBox.Visibility = Visibility.Collapsed;
                break;

            case AirPodsBridgeStatus.NativeGuard:
                SetBadge("NATIVE BLUETOOTH RESTORED", raised, stroke, error, error);
                BridgeStatusText.Text = bridge.Detail;
                EnableBridgeButton.Visibility = Visibility.Collapsed;
                RetryBridgeButton.Visibility = Visibility.Visible;
                DisableBridgeButton.Visibility = Visibility.Visible;
                SetupNoticeBox.Visibility = Visibility.Collapsed;
                break;

            case AirPodsBridgeStatus.Unsupported:
                SetBadge("UNAVAILABLE", raised, stroke, error, error);
                BridgeStatusText.Text = bridge.Detail;
                EnableBridgeButton.Visibility = bridge.Detail.Contains("usbip", StringComparison.OrdinalIgnoreCase) ? Visibility.Visible : Visibility.Collapsed;
                EnableBridgeButton.Content = "Install usbip-win2 & Enable";
                RetryBridgeButton.Visibility = Visibility.Visible;
                DisableBridgeButton.Visibility = Visibility.Visible;
                SetupNoticeBox.Visibility = Visibility.Collapsed;
                break;
        }
    }

    private void ApplySnapshotToControls(AirPodsAapSnapshot s)
    {
        syncingUi = true;
        try
        {
            var caps = s.Capabilities;

            NoiseControlGroup.Visibility = caps.HasFlag(AapCapabilities.ListeningMode) ? Visibility.Visible : Visibility.Collapsed;
            var hasAdaptive = caps.HasFlag(AapCapabilities.Adaptive);
            ModeAdaptiveButton.Visibility = hasAdaptive ? Visibility.Visible : Visibility.Collapsed;
            CycleAdaptiveCheck.Visibility = hasAdaptive ? Visibility.Visible : Visibility.Collapsed;

            ActiveModeLabel.Text = s.ListeningMode switch
            {
                AapListeningMode.Off => "Off",
                AapListeningMode.Transparency => "Transparency",
                AapListeningMode.Adaptive => "Adaptive",
                AapListeningMode.NoiseCancellation => "Noise Cancelling",
                _ => "Waiting for report…"
            };
            HighlightModeButton(ModeOffButton, s.ListeningMode == AapListeningMode.Off);
            HighlightModeButton(ModeTransparencyButton, s.ListeningMode == AapListeningMode.Transparency);
            HighlightModeButton(ModeAdaptiveButton, s.ListeningMode == AapListeningMode.Adaptive);
            HighlightModeButton(ModeAncButton, s.ListeningMode == AapListeningMode.NoiseCancellation);

            OneBudAncCheck.Visibility = caps.HasFlag(AapCapabilities.OneBudAnc) ? Visibility.Visible : Visibility.Collapsed;
            OneBudAncCheck.IsChecked = s.OneBudAnc == true;
            AllowOffCheck.Visibility = caps.HasFlag(AapCapabilities.AllowOff) ? Visibility.Visible : Visibility.Collapsed;
            AllowOffCheck.IsChecked = s.AllowOff == true;

            var showSmart = caps.HasFlag(AapCapabilities.ConversationAwareness) || caps.HasFlag(AapCapabilities.PersonalizedVolume);
            SmartAudioGroup.Visibility = showSmart ? Visibility.Visible : Visibility.Collapsed;
            ConversationAwarenessCheck.Visibility = caps.HasFlag(AapCapabilities.ConversationAwareness) ? Visibility.Visible : Visibility.Collapsed;
            ConversationAwarenessCheck.IsChecked = s.ConversationAwareness == true;
            SpeakingPill.Visibility = s.IsSpeaking ? Visibility.Visible : Visibility.Collapsed;
            PersonalizedVolumeCheck.Visibility = caps.HasFlag(AapCapabilities.PersonalizedVolume) ? Visibility.Visible : Visibility.Collapsed;
            PersonalizedVolumeCheck.IsChecked = s.PersonalizedVolume == true;

            HeartRateGroup.Visibility = caps.HasFlag(AapCapabilities.HeartRate) ? Visibility.Visible : Visibility.Collapsed;
            UpdateHeartRateUi(s);

            var showHearing = caps.HasFlag(AapCapabilities.HearingAid) || s.HasMediaAssistRecord;
            HearingGroup.Visibility = showHearing ? Visibility.Visible : Visibility.Collapsed;
            HearingAidCheck.IsChecked = s.HearingAidEnabled;
            HearingAidCheck.IsEnabled = s.HearingAidEnrolled == true;
            HearingHintText.Text = s.HearingAidEnrolled == true
                ? "Using your iPhone/iPad Hearing Assistance profile."
                : "Set up Hearing Assistance on an iPhone or iPad first; SoundCity toggles your saved profile on or off.";
            MediaAssistMediaCheck.Visibility = s.HasMediaAssistRecord ? Visibility.Visible : Visibility.Collapsed;
            MediaAssistCallsCheck.Visibility = s.HasMediaAssistRecord ? Visibility.Visible : Visibility.Collapsed;
            MediaAssistMediaCheck.IsChecked = s.MediaAssistMedia == true;
            MediaAssistCallsCheck.IsChecked = s.MediaAssistCalls == true;

            SelectComboByTag(PressSpeedPicker, (int)(s.PressSpeed ?? AapPressSpeed.Default));
            SelectComboByTag(HoldDurationPicker, (int)(s.HoldDuration ?? AapHoldDuration.Default));
            SelectComboByTag(MicSidePicker, (int)(s.MicSide ?? AapMicSide.Automatic));

            var stem = s.StemModes ?? (hasAdaptive
                ? AapStemModes.NoiseCancellation | AapStemModes.Transparency | AapStemModes.Adaptive
                : AapStemModes.NoiseCancellation | AapStemModes.Transparency);
            CycleOffCheck.IsChecked = stem.HasFlag(AapStemModes.Off);
            CycleTransparencyCheck.IsChecked = stem.HasFlag(AapStemModes.Transparency);
            CycleAdaptiveCheck.IsChecked = stem.HasFlag(AapStemModes.Adaptive);
            CycleAncCheck.IsChecked = stem.HasFlag(AapStemModes.NoiseCancellation);

            if (s.ToneVolume is { } tone)
            {
                ToneVolumeSlider.Value = tone;
                ToneVolumeValueText.Text = $"{tone}%";
            }
        }
        finally
        {
            syncingUi = false;
        }
    }

    private void UpdateHeartRateUi(AirPodsAapSnapshot s)
    {
        switch (s.HeartRateStatus)
        {
            case AapHeartRateStatus.Streaming when s.HeartRateBpm is { } bpm:
                HeartRateValueText.Text = bpm.ToString();
                HeartRateUnitText.Visibility = Visibility.Visible;
                HeartRateToggleButton.Content = "Stop reading";
                HeartRateHintText.Text = "Live optical pulse from AirPods Pro 3. Not a medical device.";
                break;
            case AapHeartRateStatus.Starting:
                HeartRateValueText.Text = "Reading…";
                HeartRateUnitText.Visibility = Visibility.Collapsed;
                HeartRateToggleButton.Content = "Stop reading";
                HeartRateHintText.Text = "Keep both AirPods Pro 3 seated snugly in your ears while measuring.";
                break;
            case AapHeartRateStatus.NoReading:
                HeartRateValueText.Text = "No pulse";
                HeartRateUnitText.Visibility = Visibility.Collapsed;
                HeartRateToggleButton.Content = "Try again";
                HeartRateHintText.Text = "No heart-rate reading arrived. Seat both earbuds in your ears and try again.";
                break;
            case AapHeartRateStatus.Failed:
                HeartRateValueText.Text = "Unavailable";
                HeartRateUnitText.Visibility = Visibility.Collapsed;
                HeartRateToggleButton.Content = "Retry";
                HeartRateHintText.Text = "Could not start the heart-rate stream on this connection.";
                break;
            default:
                HeartRateValueText.Text = "Off";
                HeartRateUnitText.Visibility = Visibility.Collapsed;
                HeartRateToggleButton.Content = "Start reading";
                HeartRateHintText.Text = "Reads live optical pulse from AirPods Pro 3 while worn. Not a medical device.";
                break;
        }
    }

    private void HighlightModeButton(Button button, bool active)
    {
        if (active)
            button.Style = TryFindResource("Primary") as Style;
        else
            button.ClearValue(StyleProperty);
    }

    private void SetBadge(string text, Brush background, Brush border, Brush dot, Brush foreground)
    {
        BridgeBadgeText.Text = text;
        BridgeBadgeText.Foreground = foreground;
        BridgeBadgeBorder.Background = background;
        BridgeBadgeBorder.BorderBrush = border;
        BridgeBadgeDot.Fill = dot;
    }

    private void ShowFeedback(string message, bool isError = false)
    {
        AapActionFeedbackText.Text = message;
        AapActionFeedbackText.Foreground = isError ? ThemeBrush("Error", FallbackError) : ThemeBrush("Muted", FallbackMuted);
        AapActionFeedbackText.Visibility = Visibility.Visible;
        StatusChanged?.Invoke(message);
    }

    private async Task SendAsync(Func<AirPodsAapSession, Task> action, string successMessage)
    {
        if (syncingUi || session is not { } active) return;
        try
        {
            await action(active);
            ShowFeedback(successMessage);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            ShowFeedback(ex.Message, isError: true);
        }
    }

    private async void EnableBridgeClick(object sender, RoutedEventArgs e)
    {
        EnableBridgeButton.IsEnabled = false;
        ShowFeedback("Launching administrator setup for SoundCity AirPods Bridge (installs Microsoft-signed usbip-win2 if missing)…");
        try
        {
            var result = await AirPodsServiceBridge.RunElevatedCommandAsync("--setup", "Native AirPods Bridge setup");
            ShowFeedback(result.Message, isError: !result.Success);
            await Task.Delay(1500);
            await PollBridgeAndSessionAsync();
        }
        finally
        {
            EnableBridgeButton.IsEnabled = true;
        }
    }

    private async void RetryBridgeClick(object sender, RoutedEventArgs e)
    {
        RetryBridgeButton.IsEnabled = false;
        try
        {
            var sent = await Task.Run(AirPodsServiceBridge.SendRetry);
            ShowFeedback(sent ? "Requested Bluetooth bridge takeover retry…" : "Could not reach bridge service.", isError: !sent);
            await Task.Delay(1500);
            await PollBridgeAndSessionAsync();
        }
        finally
        {
            RetryBridgeButton.IsEnabled = true;
        }
    }

    private async void DisableBridgeClick(object sender, RoutedEventArgs e)
    {
        DisableBridgeButton.IsEnabled = false;
        ShowFeedback("Stopping SoundCity AirPods Bridge and restoring Windows' native Bluetooth driver…");
        try
        {
            await CloseSessionAsync();
            var result = await AirPodsServiceBridge.RunElevatedCommandAsync("--uninstall", "Restore Windows Bluetooth driver");
            ShowFeedback(result.Message, isError: !result.Success);
            await Task.Delay(1200);
            await PollBridgeAndSessionAsync();
        }
        finally
        {
            DisableBridgeButton.IsEnabled = true;
        }
    }

    private async void ModeButtonClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string raw } || !byte.TryParse(raw, out var value)) return;
        var mode = (AapListeningMode)value;
        await SendAsync(s => s.SetListeningModeAsync(mode), $"Switched noise control to {mode}.");
    }

    private async void OneBudAncChanged(object sender, RoutedEventArgs e)
        => await SendAsync(s => s.SetOneBudAncAsync(OneBudAncCheck.IsChecked == true), "Updated single-AirPod noise cancellation.");

    private async void AllowOffChanged(object sender, RoutedEventArgs e)
        => await SendAsync(s => s.SetAllowOffAsync(AllowOffCheck.IsChecked == true), "Updated 'Allow Off' listening mode setting.");

    private async void ConversationAwarenessChanged(object sender, RoutedEventArgs e)
        => await SendAsync(s => s.SetConversationAwarenessAsync(ConversationAwarenessCheck.IsChecked == true), "Updated Conversation Awareness.");

    private async void PersonalizedVolumeChanged(object sender, RoutedEventArgs e)
        => await SendAsync(s => s.SetPersonalizedVolumeAsync(PersonalizedVolumeCheck.IsChecked == true), "Updated Personalized Volume.");

    private async void HearingAidChanged(object sender, RoutedEventArgs e)
        => await SendAsync(s => s.SetHearingAidAsync(HearingAidCheck.IsChecked == true), "Updated Hearing Aid.");

    private async void MediaAssistChanged(object sender, RoutedEventArgs e)
        => await SendAsync(s => s.SetMediaAssistAsync(MediaAssistCallsCheck.IsChecked == true, MediaAssistMediaCheck.IsChecked == true), "Updated Media Assist.");

    private async void HeartRateToggleClick(object sender, RoutedEventArgs e)
    {
        var active = latestSnapshot?.HeartRateStatus is AapHeartRateStatus.Starting or AapHeartRateStatus.Streaming;
        await SendAsync(s => s.SetHeartRateAsync(!active), active ? "Stopped heart-rate sensor." : "Starting AirPods Pro 3 heart-rate sensor…");
    }

    private async void PressSpeedChanged(object sender, SelectionChangedEventArgs e)
    {
        if (PressSpeedPicker.SelectedItem is ComboBoxItem { Tag: string raw } && byte.TryParse(raw, out var value))
            await SendAsync(s => s.SetPressSpeedAsync((AapPressSpeed)value), "Updated double-press speed.");
    }

    private async void HoldDurationChanged(object sender, SelectionChangedEventArgs e)
    {
        if (HoldDurationPicker.SelectedItem is ComboBoxItem { Tag: string raw } && byte.TryParse(raw, out var value))
            await SendAsync(s => s.SetHoldDurationAsync((AapHoldDuration)value), "Updated press-and-hold duration.");
    }

    private async void MicSideChanged(object sender, SelectionChangedEventArgs e)
    {
        if (MicSidePicker.SelectedItem is ComboBoxItem { Tag: string raw } && byte.TryParse(raw, out var value))
            await SendAsync(s => s.SetMicSideAsync((AapMicSide)value), "Updated AirPods microphone side.");
    }

    private async void StemCycleChanged(object sender, RoutedEventArgs e)
    {
        if (syncingUi) return;
        AapStemModes modes = AapStemModes.None;
        if (CycleOffCheck.IsChecked == true) modes |= AapStemModes.Off;
        if (CycleTransparencyCheck.IsChecked == true) modes |= AapStemModes.Transparency;
        if (CycleAdaptiveCheck.Visibility == Visibility.Visible && CycleAdaptiveCheck.IsChecked == true) modes |= AapStemModes.Adaptive;
        if (CycleAncCheck.IsChecked == true) modes |= AapStemModes.NoiseCancellation;

        if (!AirPodsAapProtocol.IsValidStemModes(modes))
        {
            ShowFeedback("Select at least two listening modes for press-and-hold cycling.", isError: true);
            if (latestSnapshot is not null) ApplySnapshotToControls(latestSnapshot);
            return;
        }
        await SendAsync(s => s.SetStemModesAsync(modes), "Updated press-and-hold listening mode cycle.");
    }

    private void ToneVolumeSliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (ToneVolumeValueText is not null)
            ToneVolumeValueText.Text = $"{(int)Math.Round(ToneVolumeSlider.Value)}%";
    }

    private async void ToneVolumeApplyClick(object sender, RoutedEventArgs e)
        => await SendAsync(s => s.SetToneVolumeAsync((byte)Math.Clamp((int)Math.Round(ToneVolumeSlider.Value), 0, 100)), "Updated chime & tone volume.");

    private static void SelectComboByTag(ComboBox combo, int tagValue)
    {
        var expected = tagValue.ToString();
        foreach (var item in combo.Items)
        {
            if (item is ComboBoxItem cbi && Equals(cbi.Tag, expected))
            {
                combo.SelectedItem = cbi;
                return;
            }
        }
    }

    private Brush ThemeBrush(string key, Brush fallback) => TryFindResource(key) as Brush ?? fallback;

    private static SolidColorBrush FrozenBrush(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }

    public async ValueTask DisposeAsync()
    {
        if (disposed) return;
        disposed = true;
        pollTimer.Stop();
        await CloseSessionAsync();
    }
}
