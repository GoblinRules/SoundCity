using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using SoundCity.Core;

namespace SoundCity.App;

/// <summary>
/// Passive, read-only AirPods proximity battery status panel.
/// Never auto-selects a broadcast source, never exposes BLE addresses, and never writes to headphones.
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
    private readonly DispatcherTimer timer;
    private readonly ObservableCollection<SignalOption> signalOptions = [];

    private SignalKey? selectedKey;
    private bool lastScannerRunning;
    private bool listeningRequested;
    private bool scanWindowEnded;
    private bool hasStartedOnce;
    private bool autoStartedOnLoad;
    private bool userPaused;
    private bool syncingPicker;
    private bool disposed;
    private string? selectionClearedNotice;
    private string? startFailureMessage;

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

    public AirPodsStatusPanel(DeviceProfile profile, IAirPodsScanner? scanner = null)
    {
        ArgumentNullException.ThrowIfNull(profile);
        this.profile = profile;
        this.scanner = scanner ?? new AirPodsScanner(profile);

        InitializeComponent();

        PanelTitleText.Text = $"{profile.Name} battery";
        SignalPicker.ItemsSource = signalOptions;

        timer = new DispatcherTimer(DispatcherPriority.Normal, Dispatcher)
        {
            Interval = TimeSpan.FromSeconds(1)
        };
        timer.Tick += TimerTick;

        Loaded += PanelLoaded;
        Unloaded += PanelUnloaded;
        IsVisibleChanged += PanelVisibilityChanged;

        ApplyStoppedState();
    }

    public void StartListening()
    {
        if (disposed) return;
        if (Window.GetWindow(this) is { } window && (!window.IsVisible || window.WindowState == WindowState.Minimized)) return;

        startFailureMessage = null;
        selectionClearedNotice = null;
        scanWindowEnded = false;
        userPaused = false;
        hasStartedOnce = true;
        listeningRequested = true;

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
            scanWindowEnded = false;
            selectionClearedNotice = null;
            ClearSelectionInternal(clearOptions: true);
            ApplyErrorState("Could not read nearby Bluetooth LE broadcasts. " + ex.Message);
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
            scanWindowEnded = false;
            selectionClearedNotice = null;
            ClearSelectionInternal(clearOptions: true);
            ApplyErrorState(effectiveError);
            return;
        }

        if (!state.Running)
        {
            timer.Stop();
            if (listeningRequested || lastScannerRunning)
            {
                scanWindowEnded = true;
                listeningRequested = false;
            }
            lastScannerRunning = false;
            selectionClearedNotice = null;
            ClearSelectionInternal(clearOptions: true);
            ApplyStoppedState();
            return;
        }

        var startedNewScan = !lastScannerRunning;
        lastScannerRunning = true;
        hasStartedOnce = true;
        scanWindowEnded = false;

        if (!timer.IsEnabled)
            timer.Start();

        var incoming = DeduplicateSignals(state.Signals);

        if (startedNewScan && selectedKey is not null)
        {
            ClearSelectionInternal(clearOptions: false);
            selectionClearedNotice = null;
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

            if (selectedSignal is null)
            {
                ClearSelectionInternal(clearOptions: false);
                selectionClearedNotice = incoming.Count > 0
                    ? "Your previous broadcast expired or rotated its private Bluetooth address. Choose a nearby signal again."
                    : "The selected broadcast expired after 30 seconds without an update. Open your case near this PC to listen again.";
            }
        }

        SyncSignalOptions(incoming, now);
        ApplyRunningState(incoming, selectedSignal, now);
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;

        timer.Stop();
        timer.Tick -= TimerTick;
        Loaded -= PanelLoaded;
        Unloaded -= PanelUnloaded;
        IsVisibleChanged -= PanelVisibilityChanged;

        listeningRequested = false;
        lastScannerRunning = false;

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

    private void PanelVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (!IsVisible)
            StopInternal(userInitiated: false);
    }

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
            selectionClearedNotice = null;
            var now = DateTimeOffset.UtcNow;
            ApplyRunningState(CurrentSignals(), chosen.Signal, now);
        }
        else
        {
            selectedKey = null;
            ApplyRunningState(CurrentSignals(), null, DateTimeOffset.UtcNow);
        }
    }

    private void StopInternal(bool userInitiated)
    {
        timer.Stop();
        listeningRequested = false;
        scanWindowEnded = false;
        selectionClearedNotice = null;
        startFailureMessage = null;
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

        if (selected is not null)
        {
            SetStatusBadge("USER-SELECTED BROADCAST", ThemeBrush("AccentSoft", FallbackAccentSoft), AccentBorderBrush, ThemeBrush("Accent", FallbackAccent), ThemeBrush("Accent", FallbackAccent));
            StatusBanner.Background = ThemeBrush("Input", FallbackInput);
            StatusBanner.BorderBrush = AccentBorderBrush;
            SelectedMetaRow.Visibility = Visibility.Visible;
            SourceMetaText.Text = $"USER-SELECTED NEARBY BROADCAST  ·  {selected.ToString().ToUpperInvariant()}";
            SignalStrengthText.Text = FormatRssi(selected.Rssi);
            FreshnessText.Text = FormatFreshness(selected.SeenAt, now);
            StatusText.Foreground = ThemeBrush("Muted", FallbackMuted);
            StatusText.Text = count > 1
                ? $"Showing estimates from {selected}. There are {count} nearby signals; check these levels against your iPhone."
                : $"Showing estimates from {selected}. Check these levels against your iPhone.";

            ApplyBatteryCards(selected.Reading);
            return;
        }

        ClearReadingDisplay();
        SelectedMetaRow.Visibility = Visibility.Collapsed;

        if (selectionClearedNotice is not null)
        {
            SetStatusBadge("SIGNAL EXPIRED", ThemeBrush("AccentSoft", FallbackAccentSoft), AccentBorderBrush, ThemeBrush("Accent", FallbackAccent), ThemeBrush("Accent", FallbackAccent));
            StatusBanner.Background = ThemeBrush("AccentSoft", FallbackAccentSoft);
            StatusBanner.BorderBrush = AccentBorderBrush;
            StatusText.Foreground = ThemeBrush("Ink", FallbackInk);
            StatusText.Text = selectionClearedNotice;
        }
        else if (count > 1)
        {
            SetStatusBadge("PICK A SIGNAL", ThemeBrush("AccentSoft", FallbackAccentSoft), AccentBorderBrush, ThemeBrush("Accent", FallbackAccent), ThemeBrush("Accent", FallbackAccent));
            StatusBanner.Background = ThemeBrush("Input", FallbackInput);
            StatusBanner.BorderBrush = AccentBorderBrush;
            StatusText.Foreground = ThemeBrush("Ink", FallbackInk);
            StatusText.Text = $"{count} matching {profile.Name} broadcasts are nearby. SoundCity never guesses which pair is yours — open your case near this PC, pick a signal above, and compare with your iPhone.";
        }
        else if (count == 1)
        {
            SetStatusBadge("PICK A SIGNAL", ThemeBrush("AccentSoft", FallbackAccentSoft), AccentBorderBrush, ThemeBrush("Accent", FallbackAccent), ThemeBrush("Accent", FallbackAccent));
            StatusBanner.Background = ThemeBrush("Input", FallbackInput);
            StatusBanner.BorderBrush = AccentBorderBrush;
            StatusText.Foreground = ThemeBrush("Ink", FallbackInk);
            StatusText.Text = $"1 matching {profile.Name} broadcast detected nearby. Select it above to view approximate battery levels, then verify it matches your iPhone.";
        }
        else
        {
            SetStatusBadge("LISTENING", ThemeBrush("AccentSoft", FallbackAccentSoft), AccentBorderBrush, ThemeBrush("Accent", FallbackAccent), ThemeBrush("Accent", FallbackAccent));
            StatusBanner.Background = ThemeBrush("Input", FallbackInput);
            StatusBanner.BorderBrush = ThemeBrush("Stroke", FallbackStroke);
            StatusText.Foreground = ThemeBrush("Muted", FallbackMuted);
            StatusText.Text = $"Listening passively for nearby {profile.Name} broadcasts (up to 60 seconds). Open your charging case lid near this PC to trigger a broadcast.";
        }
    }

    private void ApplyStoppedState()
    {
        ClearReadingDisplay();
        SignalPicker.IsEnabled = false;
        PickerPlaceholderText.Visibility = Visibility.Visible;
        SelectedMetaRow.Visibility = Visibility.Collapsed;
        RestartScanButton.Visibility = Visibility.Collapsed;
        StatusBanner.Background = ThemeBrush("Input", FallbackInput);
        StatusBanner.BorderBrush = ThemeBrush("Stroke", FallbackStroke);
        StatusText.Foreground = ThemeBrush("Muted", FallbackMuted);

        if (scanWindowEnded)
        {
            SetStatusBadge("SCAN ENDED", ThemeBrush("Raised", FallbackRaised), ThemeBrush("Stroke", FallbackStroke), IdleDotBrush, ThemeBrush("Muted", FallbackMuted));
            SignalCountText.Text = "Scan window ended";
            PickerPlaceholderText.Text = "60-second listening window ended";
            StatusText.Text = "The 60-second listening window ended and temporary readings were cleared. Press Listen again to check nearby broadcasts.";
            ConfigureToggleButton("Listen again", "Start AirPods broadcast listening again", isPrimary: true);
        }
        else if (hasStartedOnce)
        {
            SetStatusBadge("PAUSED", ThemeBrush("Raised", FallbackRaised), ThemeBrush("Stroke", FallbackStroke), IdleDotBrush, ThemeBrush("Muted", FallbackMuted));
            SignalCountText.Text = "Listening paused";
            PickerPlaceholderText.Text = "Listening paused";
            StatusText.Text = "Listening is paused and live readings are cleared. Press Listen again to check nearby broadcasts.";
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
        UpdateCard(
            "Left earbud", LeftCard, LeftIconPath, null,
            LeftBatteryText, LeftChargingPill, LeftChargingText,
            LeftBarFillColumn, LeftBarRestColumn, LeftBarFill,
            reading.Left);

        UpdateCard(
            "Right earbud", RightCard, RightIconPath, null,
            RightBatteryText, RightChargingPill, RightChargingText,
            RightBarFillColumn, RightBarRestColumn, RightBarFill,
            reading.Right);

        UpdateCard(
            "Charging case", CaseCard, CaseIconPath, CaseIconDot,
            CaseBatteryText, CaseChargingPill, CaseChargingText,
            CaseBarFillColumn, CaseBarRestColumn, CaseBarFill,
            reading.Case);
    }

    private void ClearReadingDisplay()
    {
        var unknown = new AirPodsBattery(null, null);
        UpdateCard(
            "Left earbud", LeftCard, LeftIconPath, null,
            LeftBatteryText, LeftChargingPill, LeftChargingText,
            LeftBarFillColumn, LeftBarRestColumn, LeftBarFill,
            unknown);

        UpdateCard(
            "Right earbud", RightCard, RightIconPath, null,
            RightBatteryText, RightChargingPill, RightChargingText,
            RightBarFillColumn, RightBarRestColumn, RightBarFill,
            unknown);

        UpdateCard(
            "Charging case", CaseCard, CaseIconPath, CaseIconDot,
            CaseBatteryText, CaseChargingPill, CaseChargingText,
            CaseBarFillColumn, CaseBarRestColumn, CaseBarFill,
            unknown);
    }

    private void UpdateCard(
        string componentName,
        Border card,
        Path iconPath,
        Ellipse? iconDot,
        TextBlock levelText,
        Border chargingPill,
        TextBlock chargingText,
        ColumnDefinition fillColumn,
        ColumnDefinition restColumn,
        Border barFill,
        AirPodsBattery battery)
    {
        var accent = ThemeBrush("Accent", FallbackAccent);
        var accentSoft = ThemeBrush("AccentSoft", FallbackAccentSoft);
        var ink = ThemeBrush("Ink", FallbackInk);
        var muted = ThemeBrush("Muted", FallbackMuted);
        var subtle = ThemeBrush("Subtle", FallbackSubtle);
        var stroke = ThemeBrush("Stroke", FallbackStroke);
        var error = ThemeBrush("Error", FallbackError);

        levelText.Text = battery.LevelText;
        chargingText.Text = battery.ChargingText;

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

        AutomationProperties.SetName(card, $"{componentName} battery: {battery.LevelText}, {battery.ChargingText}");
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
