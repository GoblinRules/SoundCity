using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using SoundCity.Core;

namespace SoundCity.App;

/// <summary>
/// Passive, read-only AirPods proximity battery &amp; wear status panel plus driver-free Windows smart controls.
/// Automatically locks onto the strongest nearby broadcast with manual override, never exposes private BLE addresses,
/// and never sends unverified commands to headphones.
/// </summary>
public partial class AirPodsStatusPanel : UserControl, IDisposable
{
    private static readonly Brush FallbackSurface = FrozenBrush(0x14, 0x19, 0x22);
    private static readonly Brush FallbackRaised = FrozenBrush(0x1C, 0x23, 0x30);
    private static readonly Brush FallbackInput = FrozenBrush(0x0E, 0x12, 0x1A);
    private static readonly Brush FallbackStroke = FrozenBrush(0x2B, 0x34, 0x43);
    private static readonly Brush FallbackInk = FrozenBrush(0xF3, 0xF1, 0xEC);
    private static readonly Brush FallbackMuted = FrozenBrush(0xA5, 0xAF, 0xBF);
    private static readonly Brush FallbackSubtle = FrozenBrush(0x8B, 0x96, 0xA8);
    private static readonly Brush FallbackAccent = FrozenBrush(0xFF, 0x91, 0x47);
    private static readonly Brush FallbackAccentSoft = FrozenBrush(0x30, 0x22, 0x1B);
    private static readonly Brush FallbackError = FrozenBrush(0xFF, 0xB0, 0xA0);

    private static readonly Brush AccentBorderBrush = FrozenBrush(0x66, 0x43, 0x2D);
    private static readonly Brush CardActiveBorderBrush = FrozenBrush(0x4F, 0x36, 0x26);
    private static readonly Brush ErrorSurfaceBrush = FrozenBrush(0x22, 0x14, 0x16);
    private static readonly Brush ErrorBorderBrush = FrozenBrush(0x6E, 0x3A, 0x34);
    private static readonly Brush IdleDotBrush = FrozenBrush(0x65, 0x70, 0x83);

    private readonly DeviceProfile profile;
    private readonly IAirPodsScanner scanner;
    private readonly ulong? preferredAddress;
    private readonly AirPodsWearController wearController;
    private readonly AirPodsCasePopupGate casePopupGate = new();
    private readonly DispatcherTimer timer;
    private readonly ObservableCollection<SignalOption> signalOptions = [];

    private AirPodsFeatureSettings featureSettings;
    private AirPodsAapSnapshot? liveAapSnapshot;
    private bool isConnected;
    private SignalKey? selectedKey;
    private bool manualSelection;
    private bool lastScannerRunning;
    private bool listeningRequested;
    private bool scanStoppedUnexpectedly;
    private bool hasStartedOnce;
    private bool autoStartedOnLoad;
    private bool userPaused;
    private bool syncingPicker;
    private bool syncingControls;
    private bool disposed;
    private string? selectionNotice;
    private string? startFailureMessage;

    public event Action<AirPodsReading?>? ReadingUpdated;
    public event Action<AirPodsReading>? CaseOpened;
    public event Action<AirPodsFeatureSettings>? SettingsChanged;
    public event Func<Task>? ConnectRequested;
    public event Func<Task>? DisconnectRequested;
    public event Func<bool, Task>? HandsFreeChangeRequested;
    public event Action<bool>? StartWithWindowsChanged;

    public AirPodsFeatureSettings FeatureSettings => featureSettings;
    public bool KeepListeningInBackground => featureSettings.AutoPauseOnRemoval || featureSettings.CaseOpenPopup;

    internal readonly record struct SignalKey(int Number, ulong Address);

    internal sealed class SignalOption : INotifyPropertyChanged
    {
        private string displayLabel;

        internal SignalOption(AirPodsSignal signal, DateTimeOffset now)
        {
            Key = new SignalKey(signal.Number, signal.Address);
            Signal = signal;
            displayLabel = FormatOptionLabel(signal, now);
        }

        internal SignalKey Key { get; }
        internal AirPodsSignal Signal { get; private set; }
        public string DisplayLabel => displayLabel;

        public event PropertyChangedEventHandler? PropertyChanged;

        internal void Update(AirPodsSignal signal, DateTimeOffset now)
        {
            Signal = signal;
            var updated = FormatOptionLabel(signal, now);
            if (updated == displayLabel) return;
            displayLabel = updated;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DisplayLabel)));
        }

        // Never expose the private Bluetooth address in display text or diagnostics.
        public override string ToString() => DisplayLabel;
    }

    public AirPodsStatusPanel(
        DeviceProfile profile,
        IAirPodsScanner? scanner = null,
        ulong? preferredAddress = null,
        AirPodsFeatureSettings? initialSettings = null,
        IMediaPlaybackTransport? mediaTransport = null)
    {
        ArgumentNullException.ThrowIfNull(profile);
        this.profile = profile;
        this.scanner = scanner ?? new AirPodsScanner(profile);
        this.preferredAddress = preferredAddress is > 0 and <= 0xFFFFFFFFFFFF ? preferredAddress : null;
        this.featureSettings = initialSettings ?? new AirPodsFeatureSettings();
        wearController = new AirPodsWearController(mediaTransport);

        InitializeComponent();

        PanelTitleText.Text = $"{profile.Name} battery";
        SignalPicker.ItemsSource = signalOptions;
        SyncFeatureControls();
        SetConnectionState(false);
        SetStartWithWindows(false, enabled: false);
        SetHandsFreeState(new(false, true, "Connect or refresh to inspect Hands-Free telephony state."));

        timer = new DispatcherTimer(DispatcherPriority.Normal, Dispatcher)
        {
            Interval = TimeSpan.FromSeconds(1)
        };
        timer.Tick += TimerTick;

        Loaded += PanelLoaded;
        Unloaded += PanelUnloaded;

        ApplyStoppedState();
    }

    public void SetConnectionState(bool connected)
    {
        isConnected = connected;
        ConnectAudioButton.Visibility = connected ? Visibility.Collapsed : Visibility.Visible;
        DisconnectAudioButton.Visibility = connected ? Visibility.Visible : Visibility.Collapsed;
        if (!connected) wearController.Reset();
    }

    public void SetStartWithWindows(bool isChecked, bool enabled = true)
    {
        syncingControls = true;
        try
        {
            StartWithWindowsCheck.IsChecked = isChecked;
            StartWithWindowsCheck.IsEnabled = enabled;
        }
        finally
        {
            syncingControls = false;
        }
    }

    public void SetHandsFreeState(HandsFreeState state)
    {
        syncingControls = true;
        try
        {
            KeepStereoCheck.IsEnabled = state.Available && HandsFreeChangeRequested is not null;
            KeepStereoCheck.IsChecked = state.Available && !state.Enabled;
            KeepStereoHintText.Text = state.Available
                ? state.Enabled
                    ? "Hands-Free telephony is currently enabled. Turn this on to lock stereo audio and prevent mono voice-call drops."
                    : "Hands-Free telephony is disabled — Windows stays in stereo audio even when apps check for a microphone."
                : state.Message;
        }
        finally
        {
            syncingControls = false;
        }
    }

    public void SetFeatureStatus(string message, bool isError = false)
    {
        FeatureStatusText.Text = message;
        FeatureStatusText.Foreground = isError ? ThemeBrush("Error", FallbackError) : ThemeBrush("Muted", FallbackMuted);
    }

    /// <summary>Upgrades battery and wear cards to exact 1% hardware telemetry whenever AAP is active.</summary>
    public void ApplyAapTelemetry(AirPodsAapSnapshot? snapshot)
    {
        liveAapSnapshot = snapshot is { Connected: true } ? snapshot : null;
        if (liveAapSnapshot is { } aap && (aap.LeftBattery.Percent is not null || aap.RightBattery.Percent is not null || aap.CaseBattery.Percent is not null))
        {
            ApplyAapCards(aap);
        }
        else if (lastScannerRunning)
        {
            RefreshReadings();
        }
    }

    public void StartListening()
    {
        if (disposed) return;

        startFailureMessage = null;
        selectionNotice = null;
        scanStoppedUnexpectedly = false;
        userPaused = false;
        manualSelection = false;
        hasStartedOnce = true;
        listeningRequested = true;
        wearController.Reset();
        casePopupGate.Reset();

        ClearSelectionInternal(clearOptions: true);

        try
        {
            scanner.Start();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            listeningRequested = false;
            startFailureMessage = "Could not start Bluetooth LE listening. " + ex.Message;
        }

        RefreshReadings();
    }

    public void StopListening() => StopInternal(userInitiated: true);

    public void PauseIfIdleInBackground()
    {
        if (!KeepListeningInBackground)
            StopInternal(userInitiated: false);
    }

    public void RefreshReadings()
    {
        if (disposed) return;

        AirPodsScanState state;
        try
        {
            state = scanner.Read();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            try { scanner.Stop(); } catch (Exception stopError) when (stopError is not OutOfMemoryException) { }
            timer.Stop();
            listeningRequested = false;
            lastScannerRunning = false;
            scanStoppedUnexpectedly = false;
            selectionNotice = null;
            manualSelection = false;
            wearController.Reset();
            casePopupGate.Reset();
            ClearSelectionInternal(clearOptions: true);
            ApplyErrorState("Could not read nearby Bluetooth LE broadcasts. " + ex.Message);
            ReadingUpdated?.Invoke(null);
            return;
        }

        var now = DateTimeOffset.UtcNow;
        var effectiveError = startFailureMessage ?? state.Error;

        if (!string.IsNullOrWhiteSpace(effectiveError))
        {
            try { scanner.Stop(); } catch (Exception stopError) when (stopError is not OutOfMemoryException) { }
            timer.Stop();
            listeningRequested = false;
            lastScannerRunning = false;
            scanStoppedUnexpectedly = false;
            selectionNotice = null;
            manualSelection = false;
            wearController.Reset();
            casePopupGate.Reset();
            ClearSelectionInternal(clearOptions: true);
            ApplyErrorState(effectiveError);
            ReadingUpdated?.Invoke(null);
            return;
        }

        if (!state.Running)
        {
            timer.Stop();
            if (listeningRequested || lastScannerRunning)
            {
                scanStoppedUnexpectedly = true;
                listeningRequested = false;
            }
            lastScannerRunning = false;
            selectionNotice = null;
            manualSelection = false;
            wearController.Reset();
            casePopupGate.Reset();
            ClearSelectionInternal(clearOptions: true);
            ApplyStoppedState();
            ReadingUpdated?.Invoke(null);
            return;
        }

        var startedNewScan = !lastScannerRunning;
        lastScannerRunning = true;
        hasStartedOnce = true;
        scanStoppedUnexpectedly = false;

        if (!timer.IsEnabled)
            timer.Start();

        var incoming = DeduplicateSignals(state.Signals);

        if (startedNewScan && selectedKey is not null)
        {
            ClearSelectionInternal(clearOptions: false);
            manualSelection = false;
            selectionNotice = null;
        }

        AirPodsSignal? selectedSignal = null;
        if (selectedKey is { } activeKey)
        {
            foreach (var candidate in incoming)
            {
                if (candidate.Number == activeKey.Number && candidate.Address == activeKey.Address)
                {
                    selectedSignal = candidate;
                    break;
                }
            }
        }

        if (manualSelection)
        {
            if (selectedSignal is null)
            {
                manualSelection = false;
                selectedSignal = AirPodsSignalTracker.SelectPreferred(incoming, preferredAddress);
                selectedKey = selectedSignal is { } recovered ? new SignalKey(recovered.Number, recovered.Address) : null;
                selectionNotice = selectedSignal is not null
                    ? $"Your previous broadcast expired or rotated. Auto-selected {selectedSignal}."
                    : "The selected broadcast expired after 30 seconds without an update. Open your case near this PC to refresh.";
            }
            else
            {
                selectionNotice = null;
            }
        }
        else
        {
            var previousKey = selectedKey;
            selectedSignal = AirPodsSignalTracker.SelectPreferred(incoming, preferredAddress, selectedSignal);
            selectedKey = selectedSignal is { } chosen ? new SignalKey(chosen.Number, chosen.Address) : null;
            if (selectedSignal is not null)
                selectionNotice = null;
            else if (previousKey is not null)
                selectionNotice = "No recent AirPods broadcast in the last 30 seconds. Open your case near this PC to refresh.";
        }

        SyncSignalOptions(incoming, now);
        ApplyRunningState(incoming, selectedSignal, now);
        ReadingUpdated?.Invoke(selectedSignal?.Reading);

        if (selectedSignal is not null)
        {
            var reading = selectedSignal.Reading;
            if (casePopupGate.ShouldShow(reading, now, featureSettings.CaseOpenPopup))
                CaseOpened?.Invoke(reading);

            if (isConnected && featureSettings.AutoPauseOnRemoval)
                _ = HandleWearPlaybackAsync(reading);
        }
        else
        {
            wearController.Reset();
        }
    }

    private async Task HandleWearPlaybackAsync(AirPodsReading reading)
    {
        try
        {
            var action = await wearController.ObserveAsync(reading, isConnected, featureSettings);
            if (disposed || action == WearPlaybackAction.None) return;
            await Dispatcher.InvokeAsync(() =>
            {
                SetFeatureStatus(action == WearPlaybackAction.Paused
                    ? "Paused Windows media when your AirPods were removed."
                    : "Resumed Windows media when your AirPods were placed back in ear.");
            });
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Media session errors should never disrupt battery updates.
        }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;

        timer.Stop();
        timer.Tick -= TimerTick;
        Loaded -= PanelLoaded;
        Unloaded -= PanelUnloaded;

        listeningRequested = false;
        lastScannerRunning = false;
        wearController.Reset();
        casePopupGate.Reset();

        ClearSelectionInternal(clearOptions: true);
        ClearReadingDisplay();

        try { scanner.Stop(); } catch (Exception ex) when (ex is not OutOfMemoryException) { }
        try { scanner.Dispose(); } catch (Exception ex) when (ex is not OutOfMemoryException) { }
    }

    private void PanelLoaded(object sender, RoutedEventArgs e)
    {
        if (disposed || autoStartedOnLoad || userPaused || !IsVisible) return;
        autoStartedOnLoad = true;
        StartListening();
    }

    private void PanelUnloaded(object sender, RoutedEventArgs e) => StopInternal(userInitiated: false);

    private void TimerTick(object? sender, EventArgs e)
    {
        if (!disposed)
            RefreshReadings();
    }

    private void ScanToggleClick(object sender, RoutedEventArgs e)
    {
        if (disposed) return;
        if (lastScannerRunning)
            StopListening();
        else
            StartListening();
    }

    private void RestartScanClick(object sender, RoutedEventArgs e)
    {
        if (disposed) return;
        StartListening();
    }

    private void AutoSelectClick(object sender, RoutedEventArgs e)
    {
        if (disposed || !lastScannerRunning) return;
        manualSelection = false;
        selectionNotice = null;
        RefreshReadings();
    }

    private void SignalPickerSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (syncingPicker || disposed) return;

        if (!lastScannerRunning)
        {
            ClearSelectionInternal(clearOptions: true);
            ClearReadingDisplay();
            return;
        }

        if (SignalPicker.SelectedItem is SignalOption chosen)
        {
            selectedKey = chosen.Key;
            manualSelection = true;
            selectionNotice = null;
            var now = DateTimeOffset.UtcNow;
            ApplyRunningState(CurrentSignals(), chosen.Signal, now);
            ReadingUpdated?.Invoke(chosen.Signal.Reading);
        }
        else
        {
            selectedKey = null;
            manualSelection = false;
            ApplyRunningState(CurrentSignals(), null, DateTimeOffset.UtcNow);
            ReadingUpdated?.Invoke(null);
        }
    }

    private void FeatureToggleChanged(object sender, RoutedEventArgs e)
    {
        if (syncingControls || disposed) return;
        featureSettings = new AirPodsFeatureSettings(
            AutoPauseOnRemoval: AutoPauseCheck.IsChecked == true,
            OneAirPodPlayback: OneAirPodCheck.IsChecked == true,
            LowLatencyKeepAlive: LowLatencyCheck.IsChecked == true,
            CaseOpenPopup: CasePopupCheck.IsChecked == true);
        OneAirPodCheck.IsEnabled = featureSettings.AutoPauseOnRemoval;
        if (!featureSettings.AutoPauseOnRemoval) wearController.Reset();
        if (!featureSettings.CaseOpenPopup) casePopupGate.Reset();
        SettingsChanged?.Invoke(featureSettings);
        SetFeatureStatus("AirPods Windows preferences saved.");
    }

    private async void KeepStereoToggleChanged(object sender, RoutedEventArgs e)
    {
        if (syncingControls || disposed || HandsFreeChangeRequested is null) return;
        var disableHandsFree = KeepStereoCheck.IsChecked == true;
        KeepStereoCheck.IsEnabled = false;
        try
        {
            await HandsFreeChangeRequested.Invoke(!disableHandsFree);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            SetFeatureStatus(ex.Message, isError: true);
        }
    }

    private void StartWithWindowsToggleChanged(object sender, RoutedEventArgs e)
    {
        if (syncingControls || disposed) return;
        StartWithWindowsChanged?.Invoke(StartWithWindowsCheck.IsChecked == true);
    }

    private async void ConnectAudioClick(object sender, RoutedEventArgs e)
    {
        if (disposed || ConnectRequested is null) return;
        ConnectAudioButton.IsEnabled = false;
        try { await ConnectRequested.Invoke(); }
        finally { ConnectAudioButton.IsEnabled = true; }
    }

    private async void DisconnectAudioClick(object sender, RoutedEventArgs e)
    {
        if (disposed || DisconnectRequested is null) return;
        DisconnectAudioButton.IsEnabled = false;
        try { await DisconnectRequested.Invoke(); }
        finally { DisconnectAudioButton.IsEnabled = true; }
    }

    private void SyncFeatureControls()
    {
        syncingControls = true;
        try
        {
            AutoPauseCheck.IsChecked = featureSettings.AutoPauseOnRemoval;
            OneAirPodCheck.IsChecked = featureSettings.OneAirPodPlayback;
            OneAirPodCheck.IsEnabled = featureSettings.AutoPauseOnRemoval;
            LowLatencyCheck.IsChecked = featureSettings.LowLatencyKeepAlive;
            CasePopupCheck.IsChecked = featureSettings.CaseOpenPopup;
        }
        finally
        {
            syncingControls = false;
        }
    }

    private void StopInternal(bool userInitiated)
    {
        timer.Stop();
        listeningRequested = false;
        scanStoppedUnexpectedly = false;
        selectionNotice = null;
        startFailureMessage = null;
        manualSelection = false;
        wearController.Reset();
        casePopupGate.Reset();
        if (userInitiated)
            userPaused = true;

        ClearSelectionInternal(clearOptions: true);

        if (disposed)
        {
            ClearReadingDisplay();
            return;
        }

        try { scanner.Stop(); } catch (Exception ex) when (ex is not OutOfMemoryException) { }
        lastScannerRunning = false;
        ApplyStoppedState();
        ReadingUpdated?.Invoke(null);
    }

    private void ClearSelectionInternal(bool clearOptions)
    {
        selectedKey = null;
        syncingPicker = true;
        try
        {
            if (SignalPicker.SelectedItem is not null)
                SignalPicker.SelectedItem = null;
            if (clearOptions && signalOptions.Count > 0)
                signalOptions.Clear();
        }
        finally
        {
            syncingPicker = false;
        }
    }

    private void SyncSignalOptions(IReadOnlyList<AirPodsSignal> incoming, DateTimeOffset now)
    {
        var activeKeys = new HashSet<SignalKey>(incoming.Count);
        foreach (var signal in incoming)
            activeKeys.Add(new SignalKey(signal.Number, signal.Address));

        syncingPicker = true;
        try
        {
            for (var i = signalOptions.Count - 1; i >= 0; i--)
            {
                if (!activeKeys.Contains(signalOptions[i].Key))
                    signalOptions.RemoveAt(i);
            }

            for (var targetIndex = 0; targetIndex < incoming.Count; targetIndex++)
            {
                var signal = incoming[targetIndex];
                var key = new SignalKey(signal.Number, signal.Address);
                var existingIndex = FindOptionIndex(key);
                if (existingIndex >= 0)
                {
                    signalOptions[existingIndex].Update(signal, now);
                    if (existingIndex != targetIndex)
                        signalOptions.Move(existingIndex, targetIndex);
                }
                else
                {
                    signalOptions.Insert(targetIndex, new SignalOption(signal, now));
                }
            }

            if (selectedKey is { } currentKey)
            {
                var selectedIndex = FindOptionIndex(currentKey);
                if (selectedIndex >= 0)
                {
                    var expected = signalOptions[selectedIndex];
                    if (!ReferenceEquals(SignalPicker.SelectedItem, expected))
                        SignalPicker.SelectedItem = expected;
                }
                else if (SignalPicker.SelectedItem is not null)
                {
                    SignalPicker.SelectedItem = null;
                    selectedKey = null;
                }
            }
            else if (SignalPicker.SelectedItem is not null)
            {
                SignalPicker.SelectedItem = null;
            }
        }
        finally
        {
            syncingPicker = false;
        }
    }

    private int FindOptionIndex(SignalKey key)
    {
        for (var i = 0; i < signalOptions.Count; i++)
        {
            if (signalOptions[i].Key == key)
                return i;
        }
        return -1;
    }

    private IReadOnlyList<AirPodsSignal> CurrentSignals()
    {
        var list = new AirPodsSignal[signalOptions.Count];
        for (var i = 0; i < signalOptions.Count; i++)
            list[i] = signalOptions[i].Signal;
        return list;
    }

    private void ApplyRunningState(IReadOnlyList<AirPodsSignal> signals, AirPodsSignal? selected, DateTimeOffset now)
    {
        var count = signals.Count;
        SignalPicker.IsEnabled = count > 0;
        PickerPlaceholderText.Visibility = selected is null ? Visibility.Visible : Visibility.Collapsed;
        PickerPlaceholderText.Text = count switch
        {
            0 => $"Waiting for nearby {profile.Name} broadcasts…",
            1 => "Choose a nearby broadcast (1 found)…",
            _ => $"Choose a nearby broadcast ({count} found)…"
        };

        SignalCountText.Text = count switch
        {
            0 => "Listening · none nearby yet",
            1 => "1 matching broadcast nearby",
            _ => $"{count} matching broadcasts nearby"
        };

        ConfigureToggleButton("Pause", "Pause AirPods broadcast listening", isPrimary: false);
        RestartScanButton.Visibility = Visibility.Visible;
        AutoSelectButton.Visibility = manualSelection && count > 1 ? Visibility.Visible : Visibility.Collapsed;

        if (selected is not null)
        {
            var exactMatch = preferredAddress is { } addr && selected.Address == addr;
            var badgeText = manualSelection ? "MANUAL SIGNAL" : exactMatch ? "PAIRED SIGNAL" : "AUTO-SELECTED";
            SetStatusBadge(badgeText, ThemeBrush("AccentSoft", FallbackAccentSoft), AccentBorderBrush, ThemeBrush("Accent", FallbackAccent), ThemeBrush("Accent", FallbackAccent));
            WearBadgeBorder.Visibility = Visibility.Visible;
            WearBadgeText.Text = selected.Reading.WearSummary.ToUpperInvariant();
            WearBadgeText.Foreground = selected.Reading.InEarCount > 0 ? ThemeBrush("Accent", FallbackAccent) : ThemeBrush("Muted", FallbackMuted);

            StatusBanner.Background = ThemeBrush("Input", FallbackInput);
            StatusBanner.BorderBrush = AccentBorderBrush;
            SelectedMetaRow.Visibility = Visibility.Visible;
            var modeLabel = manualSelection ? "MANUAL SELECTION" : exactMatch ? "MATCHED PAIRED ADDRESS" : "AUTO-SELECTED CLOSEST BROADCAST";
            SourceMetaText.Text = $"{modeLabel}  ·  {selected.ToString().ToUpperInvariant()}";
            SignalStrengthText.Text = FormatRssi(selected.Rssi);
            FreshnessText.Text = FormatFreshness(selected.SeenAt, now);
            StatusText.Foreground = ThemeBrush("Muted", FallbackMuted);
            StatusText.Text = selectionNotice ?? (manualSelection
                ? $"Showing estimates from {selected}. Press Auto to return to automatic selection."
                : count > 1
                    ? $"Automatically showing the strongest nearby broadcast ({selected} of {count}). Switch signals above if another pair is nearby."
                    : $"Automatically showing nearby estimates from {selected}.");

            ApplyBatteryCards(selected.Reading);
            if (liveAapSnapshot is { Connected: true } aap && (aap.LeftBattery.Percent is not null || aap.RightBattery.Percent is not null || aap.CaseBattery.Percent is not null))
                ApplyAapCards(aap);
            return;
        }

        ClearReadingDisplay();
        SelectedMetaRow.Visibility = Visibility.Collapsed;
        AutoSelectButton.Visibility = Visibility.Collapsed;
        WearBadgeBorder.Visibility = Visibility.Collapsed;

        if (selectionNotice is not null)
        {
            SetStatusBadge("WAITING", ThemeBrush("AccentSoft", FallbackAccentSoft), AccentBorderBrush, ThemeBrush("Accent", FallbackAccent), ThemeBrush("Accent", FallbackAccent));
            StatusBanner.Background = ThemeBrush("AccentSoft", FallbackAccentSoft);
            StatusBanner.BorderBrush = AccentBorderBrush;
            StatusText.Foreground = ThemeBrush("Ink", FallbackInk);
            StatusText.Text = selectionNotice;
        }
        else
        {
            SetStatusBadge("LISTENING", ThemeBrush("AccentSoft", FallbackAccentSoft), AccentBorderBrush, ThemeBrush("Accent", FallbackAccent), ThemeBrush("Accent", FallbackAccent));
            StatusBanner.Background = ThemeBrush("Input", FallbackInput);
            StatusBanner.BorderBrush = ThemeBrush("Stroke", FallbackStroke);
            StatusText.Foreground = ThemeBrush("Muted", FallbackMuted);
            StatusText.Text = $"Listening passively for nearby {profile.Name} broadcasts. Open your charging case lid near this PC and SoundCity will select them automatically.";
        }
    }

    private void ApplyStoppedState()
    {
        ClearReadingDisplay();
        SignalPicker.IsEnabled = false;
        PickerPlaceholderText.Visibility = Visibility.Visible;
        SelectedMetaRow.Visibility = Visibility.Collapsed;
        RestartScanButton.Visibility = Visibility.Collapsed;
        AutoSelectButton.Visibility = Visibility.Collapsed;
        WearBadgeBorder.Visibility = Visibility.Collapsed;
        StatusBanner.Background = ThemeBrush("Input", FallbackInput);
        StatusBanner.BorderBrush = ThemeBrush("Stroke", FallbackStroke);
        StatusText.Foreground = ThemeBrush("Muted", FallbackMuted);

        if (scanStoppedUnexpectedly)
        {
            SetStatusBadge("STOPPED", ThemeBrush("Raised", FallbackRaised), ThemeBrush("Stroke", FallbackStroke), IdleDotBrush, ThemeBrush("Muted", FallbackMuted));
            SignalCountText.Text = "Listening stopped";
            PickerPlaceholderText.Text = "Listening stopped";
            StatusText.Text = "Bluetooth LE listening stopped and temporary readings were cleared. Press Listen again to resume.";
            ConfigureToggleButton("Listen again", "Start AirPods broadcast listening again", isPrimary: true);
        }
        else if (hasStartedOnce)
        {
            SetStatusBadge("PAUSED", ThemeBrush("Raised", FallbackRaised), ThemeBrush("Stroke", FallbackStroke), IdleDotBrush, ThemeBrush("Muted", FallbackMuted));
            SignalCountText.Text = "Listening paused";
            PickerPlaceholderText.Text = "Listening paused";
            StatusText.Text = "Listening is paused and live readings are cleared. Press Listen again to resume automatic detection.";
            ConfigureToggleButton("Listen again", "Resume AirPods broadcast listening", isPrimary: true);
        }
        else
        {
            SetStatusBadge("NOT LISTENING", ThemeBrush("Raised", FallbackRaised), ThemeBrush("Stroke", FallbackStroke), IdleDotBrush, ThemeBrush("Muted", FallbackMuted));
            SignalCountText.Text = "Not listening";
            PickerPlaceholderText.Text = "Start listening to find nearby broadcasts…";
            StatusText.Text = $"Ready to listen passively for nearby {profile.Name} broadcasts. Press Start listening and open your case near this PC.";
            ConfigureToggleButton("Start listening", "Start AirPods broadcast listening", isPrimary: true);
        }
    }

    private void ApplyErrorState(string message)
    {
        ClearReadingDisplay();
        SignalPicker.IsEnabled = false;
        PickerPlaceholderText.Visibility = Visibility.Visible;
        PickerPlaceholderText.Text = "Bluetooth LE listening unavailable";
        SignalCountText.Text = "Adapter unavailable";
        SelectedMetaRow.Visibility = Visibility.Collapsed;
        RestartScanButton.Visibility = Visibility.Collapsed;
        AutoSelectButton.Visibility = Visibility.Collapsed;
        WearBadgeBorder.Visibility = Visibility.Collapsed;

        var errorBrush = ThemeBrush("Error", FallbackError);
        SetStatusBadge("BLUETOOTH ERROR", ErrorSurfaceBrush, ErrorBorderBrush, errorBrush, errorBrush);
        StatusBanner.Background = ErrorSurfaceBrush;
        StatusBanner.BorderBrush = ErrorBorderBrush;
        StatusText.Foreground = errorBrush;
        StatusText.Text = message;

        ConfigureToggleButton("Retry", "Retry AirPods broadcast listening", isPrimary: true);
    }

    private void ApplyBatteryCards(AirPodsReading reading)
    {
        var leftState = reading.LeftInEar ? "In ear" : reading.BothInCase || reading.Left.Charging == true ? "In case" : reading.Left.Percent is not null ? "Out of ear" : "Not detected";
        var rightState = reading.RightInEar ? "In ear" : reading.BothInCase || reading.Right.Charging == true ? "In case" : reading.Right.Percent is not null ? "Out of ear" : "Not detected";
        var caseState = reading.Case.Percent is not null ? reading.CaseLidText : "Not reported";

        UpdateCard(
            "Left earbud", LeftCard, LeftIconPath, null,
            LeftBatteryText, LeftStateText, LeftChargingPill, LeftChargingText,
            LeftBarFillColumn, LeftBarRestColumn, LeftBarFill,
            reading.Left, leftState, highlightState: reading.LeftInEar);

        UpdateCard(
            "Right earbud", RightCard, RightIconPath, null,
            RightBatteryText, RightStateText, RightChargingPill, RightChargingText,
            RightBarFillColumn, RightBarRestColumn, RightBarFill,
            reading.Right, rightState, highlightState: reading.RightInEar);

        UpdateCard(
            "Charging case", CaseCard, CaseIconPath, CaseIconDot,
            CaseBatteryText, CaseStateText, CaseChargingPill, CaseChargingText,
            CaseBarFillColumn, CaseBarRestColumn, CaseBarFill,
            reading.Case, caseState, highlightState: reading.Case.Percent is not null && reading.LidOpen);
    }

    private void ApplyAapCards(AirPodsAapSnapshot aap)
    {
        WearBadgeBorder.Visibility = Visibility.Visible;
        WearBadgeText.Text = aap.WearSummary.ToUpperInvariant();
        WearBadgeText.Foreground = aap.LeftEar == AapEarStatus.InEar || aap.RightEar == AapEarStatus.InEar
            ? ThemeBrush("Accent", FallbackAccent)
            : ThemeBrush("Muted", FallbackMuted);

        SetStatusBadge("AAP EXACT 1%", ThemeBrush("AccentSoft", FallbackAccentSoft), AccentBorderBrush, ThemeBrush("Accent", FallbackAccent), ThemeBrush("Accent", FallbackAccent));
        StatusBanner.Background = ThemeBrush("Input", FallbackInput);
        StatusBanner.BorderBrush = AccentBorderBrush;
        StatusText.Foreground = ThemeBrush("Muted", FallbackMuted);
        StatusText.Text = "Showing exact 1% battery and hardware ear status directly over Apple's AAP channel.";

        static AirPodsBattery ToBattery(AapBattery b) =>
            new(b.Percent is { } pct ? pct : null, b.Status switch { AapBatteryStatus.Charging => true, AapBatteryStatus.Discharging => false, _ => null });
        static string EarLabel(AapEarStatus? ear) => ear switch
        {
            AapEarStatus.InEar => "In ear",
            AapEarStatus.OutOfEar => "Out of ear",
            AapEarStatus.InCase => "In case",
            AapEarStatus.Disconnected => "Disconnected",
            _ => "Connected"
        };

        UpdateCard(
            "Left earbud", LeftCard, LeftIconPath, null,
            LeftBatteryText, LeftStateText, LeftChargingPill, LeftChargingText,
            LeftBarFillColumn, LeftBarRestColumn, LeftBarFill,
            ToBattery(aap.LeftBattery), EarLabel(aap.LeftEar), highlightState: aap.LeftEar == AapEarStatus.InEar, exactPercent: true);

        UpdateCard(
            "Right earbud", RightCard, RightIconPath, null,
            RightBatteryText, RightStateText, RightChargingPill, RightChargingText,
            RightBarFillColumn, RightBarRestColumn, RightBarFill,
            ToBattery(aap.RightBattery), EarLabel(aap.RightEar), highlightState: aap.RightEar == AapEarStatus.InEar, exactPercent: true);

        UpdateCard(
            "Charging case", CaseCard, CaseIconPath, CaseIconDot,
            CaseBatteryText, CaseStateText, CaseChargingPill, CaseChargingText,
            CaseBarFillColumn, CaseBarRestColumn, CaseBarFill,
            ToBattery(aap.CaseBattery), aap.CaseBattery.Percent is not null ? "Reported via AAP" : "Not reported", highlightState: false, exactPercent: true);
    }

    private void ClearReadingDisplay()
    {
        var unknown = new AirPodsBattery(null, null);
        UpdateCard(
            "Left earbud", LeftCard, LeftIconPath, null,
            LeftBatteryText, LeftStateText, LeftChargingPill, LeftChargingText,
            LeftBarFillColumn, LeftBarRestColumn, LeftBarFill,
            unknown, "Not detected", highlightState: false);

        UpdateCard(
            "Right earbud", RightCard, RightIconPath, null,
            RightBatteryText, RightStateText, RightChargingPill, RightChargingText,
            RightBarFillColumn, RightBarRestColumn, RightBarFill,
            unknown, "Not detected", highlightState: false);

        UpdateCard(
            "Charging case", CaseCard, CaseIconPath, CaseIconDot,
            CaseBatteryText, CaseStateText, CaseChargingPill, CaseChargingText,
            CaseBarFillColumn, CaseBarRestColumn, CaseBarFill,
            unknown, "Not detected", highlightState: false);
    }

    private void UpdateCard(
        string componentName,
        Border card,
        Path iconPath,
        Ellipse? iconDot,
        TextBlock levelText,
        TextBlock stateText,
        Border chargingPill,
        TextBlock chargingText,
        ColumnDefinition fillColumn,
        ColumnDefinition restColumn,
        Border barFill,
        AirPodsBattery battery,
        string physicalState,
        bool highlightState,
        bool exactPercent = false)
    {
        var accent = ThemeBrush("Accent", FallbackAccent);
        var accentSoft = ThemeBrush("AccentSoft", FallbackAccentSoft);
        var ink = ThemeBrush("Ink", FallbackInk);
        var muted = ThemeBrush("Muted", FallbackMuted);
        var subtle = ThemeBrush("Subtle", FallbackSubtle);
        var stroke = ThemeBrush("Stroke", FallbackStroke);
        var error = ThemeBrush("Error", FallbackError);

        var formattedLevel = exactPercent && battery.Percent is { } exact ? $"{exact}%" : battery.LevelText;
        levelText.Text = formattedLevel;
        chargingText.Text = battery.ChargingText;
        stateText.Text = physicalState;
        stateText.Foreground = highlightState ? accent : battery.Percent is not null ? muted : subtle;

        if (battery.Percent is { } rawPercent)
        {
            var percent = Math.Clamp(rawPercent, 0, 100);
            var isLow = percent <= 20;

            levelText.FontSize = 28;
            levelText.Foreground = isLow ? error : ink;
            card.BorderBrush = isLow ? ErrorBorderBrush : CardActiveBorderBrush;
            iconPath.Stroke = isLow ? error : accent;
            if (iconDot is not null) iconDot.Fill = isLow ? error : accent;

            fillColumn.Width = new GridLength(percent, GridUnitType.Star);
            restColumn.Width = new GridLength(100 - percent, GridUnitType.Star);
            barFill.Visibility = percent > 0 ? Visibility.Visible : Visibility.Collapsed;
            barFill.Background = isLow ? error : accent;
        }
        else
        {
            levelText.FontSize = 18;
            levelText.Foreground = subtle;
            card.BorderBrush = stroke;
            iconPath.Stroke = subtle;
            if (iconDot is not null) iconDot.Fill = subtle;

            fillColumn.Width = new GridLength(0, GridUnitType.Star);
            restColumn.Width = new GridLength(100, GridUnitType.Star);
            barFill.Visibility = Visibility.Collapsed;
        }

        if (battery.Charging == true)
        {
            chargingPill.Background = accentSoft;
            chargingText.Foreground = accent;
        }
        else if (battery.Charging == false)
        {
            chargingPill.Background = Brushes.Transparent;
            chargingText.Foreground = muted;
        }
        else
        {
            chargingPill.Background = Brushes.Transparent;
            chargingText.Foreground = subtle;
        }

        AutomationProperties.SetName(card, $"{componentName} battery: {battery.LevelText}, {physicalState}, {battery.ChargingText}");
    }

    private void SetStatusBadge(string text, Brush background, Brush border, Brush dot, Brush foreground)
    {
        StatusBadgeText.Text = text;
        StatusBadgeText.Foreground = foreground;
        StatusBadgeBorder.Background = background;
        StatusBadgeBorder.BorderBrush = border;
        StatusBadgeDot.Fill = dot;
    }

    private void ConfigureToggleButton(string label, string accessibleName, bool isPrimary)
    {
        ScanToggleButton.Content = label;
        AutomationProperties.SetName(ScanToggleButton, accessibleName);
        if (isPrimary)
            ScanToggleButton.Style = TryFindResource("Primary") as Style;
        else
            ScanToggleButton.ClearValue(StyleProperty);
    }

    private Brush ThemeBrush(string key, Brush fallback) => TryFindResource(key) as Brush ?? fallback;

    private static IReadOnlyList<AirPodsSignal> DeduplicateSignals(IReadOnlyList<AirPodsSignal>? signals)
    {
        if (signals is null || signals.Count == 0) return [];
        if (signals.Count == 1) return signals;

        var seen = new HashSet<SignalKey>(signals.Count);
        var unique = new List<AirPodsSignal>(signals.Count);
        foreach (var signal in signals)
        {
            if (seen.Add(new SignalKey(signal.Number, signal.Address)))
                unique.Add(signal);
        }
        return unique;
    }

    private static string FormatOptionLabel(AirPodsSignal signal, DateTimeOffset now) =>
        $"{signal}  ·  {FormatRssi(signal.Rssi)}  ·  {FormatAgeCompact(signal.SeenAt, now)}";

    private static string FormatRssi(short rssi) => rssi switch
    {
        >= 0 or < -127 => $"{rssi} dBm",
        >= -55 => $"Strong ({rssi} dBm)",
        >= -70 => $"Good ({rssi} dBm)",
        >= -82 => $"Fair ({rssi} dBm)",
        _ => $"Weak ({rssi} dBm)"
    };

    private static string FormatAgeCompact(DateTimeOffset seenAt, DateTimeOffset now)
    {
        var age = now - seenAt;
        if (age < TimeSpan.FromSeconds(2)) return "Just now";
        if (age < TimeSpan.FromMinutes(1)) return $"{(int)age.TotalSeconds}s ago";
        return seenAt.ToLocalTime().ToString("t");
    }

    private static string FormatFreshness(DateTimeOffset seenAt, DateTimeOffset now)
    {
        var age = now - seenAt;
        if (age < TimeSpan.FromSeconds(2)) return "Updated just now";
        if (age < TimeSpan.FromMinutes(1)) return $"Updated {(int)age.TotalSeconds}s ago";
        return $"Seen at {seenAt.ToLocalTime():t}";
    }

    private static SolidColorBrush FrozenBrush(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }
}
