using SoundCity.Core;

internal static class AirPodsChecks
{
    internal static void Run(Action<bool, string> check)
    {
        // Synthetic protocol fixtures. These are not a physical AirPods validation.
        byte[] Frame(ushort model = 0x2027, byte status = 0x20, byte levels = 0x87, byte chargeCase = 0x56, byte lid = 0x00)
        {
            var bytes = new byte[27];
            bytes[0] = 0x07; bytes[1] = 25; bytes[2] = 1;
            bytes[3] = (byte)(model & 255); bytes[4] = (byte)(model >> 8);
            bytes[5] = status; bytes[6] = levels; bytes[7] = chargeCase; bytes[8] = lid;
            return bytes;
        }
        AirPodsReading? Parse(byte[] data) => AirPodsProtocol.TryParse(AirPodsProtocol.AppleCompanyId, data);
        var packet = Frame();
        var reading = Parse(packet)!;
        check(reading.ProductId == 0x2027 && reading.Left == new AirPodsBattery(70, true) && reading.Right == new AirPodsBattery(80, false) && reading.Case == new AirPodsBattery(60, true), "AirPods Pro 3 decodes separate battery and charging values from the left broadcaster");
        var reverse = Parse(Frame(status: 0, levels: 0x78, chargeCase: 0x66))!;
        check(reading == reverse, "Right-bud broadcasts reverse both battery and charging assignments");
        check(Parse(Frame(levels: 0xA0, chargeCase: 0x0A))!.Left.Percent == 0 && Parse(Frame(levels: 0xA0))!.Right.Percent == 100, "Zero and full battery are genuine values, not unknown sentinels");
        foreach (var reserved in Enumerable.Range(11, 5))
        {
            var unknown = Parse(Frame(levels: (byte)(reserved * 17), chargeCase: (byte)(0x70 | reserved)))!;
            check(unknown.Left == new AirPodsBattery(null, null) && unknown.Right.Percent is null && unknown.Case.Charging is null, "Reserved battery nibble " + reserved + " never invents a percentage or charging state");
        }
        check(new AirPodsBattery(null, null).LevelText == "Unavailable" && reading.Left.LevelText == "~70%", "UI battery text distinguishes estimates and unavailable readings");
        check(AirPodsProtocol.TryParse(0x1234, packet) is null, "Non-Apple manufacturer data is ignored");
        check(Enumerable.Range(0, packet.Length).All(n => Parse(packet[..n]) is null), "Every truncated AirPods packet is rejected, including missing encrypted bytes");
        var wrongLength = packet.ToArray(); wrongLength[1] = 24;
        var pairing = packet.ToArray(); pairing[2] = 0;
        check(Parse(wrongLength) is null && Parse(pairing) is null, "Wrong payload size and pairing-mode packets are rejected");
        check(Parse([0x10, 2, 0x12, 0x34, .. packet]) == reading, "Continuity TLVs preceding battery data are safely skipped");
        check(Parse([.. packet, 0x10]) is null && Parse([.. packet, 0x10, 3, 0]) is null && Parse([.. packet, .. packet]) is null, "Malformed tails and ambiguous duplicate proximity fields are rejected");
        check(Parse(Frame(0x2019)) is null && Parse(Frame(0x200A)) is null && Parse(Frame(0x2000)) is null, "Unknown or unsupported AirPods models are never decoded as Pro 3");
        foreach (var (product, profile) in new[] { ((ushort)0x200E, DeviceCatalog.AirPodsPro1), ((ushort)0x2014, DeviceCatalog.AirPodsPro2), ((ushort)0x2024, DeviceCatalog.AirPodsPro2), ((ushort)0x2027, DeviceCatalog.AirPodsPro3) })
            check(Parse(Frame(product))?.ProductId == product && AirPodsProtocol.Matches(profile, product), "Verified AirPods model " + product.ToString("X4") + " maps to its own profile");
        check(!AirPodsProtocol.Supports(DeviceCatalog.SoloBuds) && !AirPodsProtocol.Matches(DeviceCatalog.AirPodsPro3, 0x2014), "Battery decoder cannot be substituted for Beats or another AirPods generation");
        check(AirPodsProtocol.IsAppleVendorId(0x004C) && AirPodsProtocol.IsAppleVendorId(0x05AC) && !AirPodsProtocol.IsAppleVendorId(0x045E), "Apple vendor IDs are recognized without matching other vendors");
        check(AirPodsProtocol.ProfileForProductId(0x2027) == DeviceCatalog.AirPodsPro3 && AirPodsProtocol.ProfileForProductId(0x2024) == DeviceCatalog.AirPodsPro2 && AirPodsProtocol.ProfileForProductId(0x2019) is null, "Hardware product IDs resolve only verified AirPods Pro models");

        var now = DateTimeOffset.Parse("2026-01-01T00:00:00Z");
        var tracker = new AirPodsSignalTracker(DeviceCatalog.AirPodsPro3);
        tracker.Observe(1, reading, -50, now);
        tracker.Observe(2, reading with { Left = new(20, false) }, -20, now);
        var active = tracker.Recent(now);
        check(active.Count == 2 && active[0].Reading.Left.Percent == 70 && active[1].Reading.Left.Percent == 20, "Same-model neighbours remain separate even when one signal is stronger");
        check(AirPodsSignalTracker.SelectPreferred(active)?.Address == 2, "Auto-selection picks the strongest matching signal by RSSI");
        check(AirPodsSignalTracker.SelectPreferred(active, preferredAddress: 1)?.Address == 1, "Exact paired Bluetooth address takes precedence over a stronger nearby broadcast");
        var closeA = new AirPodsSignal(1, 1, reading, -52, now);
        var closeB = new AirPodsSignal(2, 2, reading, -46, now);
        var muchCloser = new AirPodsSignal(2, 2, reading, -40, now);
        check(AirPodsSignalTracker.SelectPreferred([closeA, closeB], current: closeA)?.Address == 1, "Auto-selection keeps the active signal when another is within the hysteresis margin");
        check(AirPodsSignalTracker.SelectPreferred([closeA, muchCloser], current: closeA)?.Address == 2, "Auto-selection switches when another signal is clearly stronger");
        var bogusRssi = new AirPodsSignal(3, 3, reading, 0, now);
        check(AirPodsSignalTracker.SelectPreferred([bogusRssi, closeA])?.Address == 1, "Invalid out-of-range RSSI cannot beat a valid nearby broadcast");
        tracker.Observe(3, reading with { ProductId = 0x2014 }, -10, now);
        tracker.Observe(0, reading, -50, now); tracker.Observe(0x1000000000000, reading, -50, now);
        check(tracker.Recent(now).Count == 2, "Tracker accepts only valid source addresses and the selected generation");
        tracker.Observe(1, reading with { Case = new(null, null) }, -45, now.AddSeconds(5));
        check(tracker.Recent(now.AddSeconds(5))[0].Reading.Case.Percent is null, "An unavailable component replaces its old value instead of borrowing a neighbour's battery");
        check(tracker.Recent(now.AddSeconds(30)).Select(s => s.Address).SequenceEqual(new ulong[] { 1 }), "Each source expires independently at thirty seconds");
        var firstNumber = tracker.Recent(now.AddSeconds(30))[0].Number;
        check(tracker.Recent(now.AddSeconds(35)).Count == 0, "No stale reading remains live after its deadline");
        tracker.Observe(1, reading, -50, now.AddSeconds(36));
        check(tracker.Recent(now.AddSeconds(36))[0].Number != firstNumber, "A reused address after expiry gets a new identity for UI selection");
        check(tracker.Recent(now).Count == 0, "Clock rollback does not extend a reading's lifetime");
        for (ulong i = 1; i <= 100; i++) tracker.Observe(i, reading, -50, now);
        check(tracker.Recent(now).Count == 32, "Nearby advertisement state has a fixed memory limit");
        tracker.Clear();
        check(tracker.Recent(now).Count == 0, "Stopping or switching a device clears the session");

        var random = new Random(1234);
        for (var i = 0; i < 5000; i++)
        {
            var malformed = new byte[random.Next(300)]; random.NextBytes(malformed);
            var result = Parse(malformed);
            if (result is not null && new[] { result.Left, result.Right, result.Case }.Any(b => b.Percent is < 0 or > 100))
                throw new Exception("Malformed advertisement yielded invalid battery data.");
        }
        check(true, "Malformed advertisement fuzz cases cannot overrun the decoder or fabricate out-of-range batteries");

        // Wear, case-lid, and driver-free smart feature checks.
        var bothInEar = Parse(Frame(status: 0x2A, levels: 0x88, chargeCase: 0x06, lid: 0x0B))!;
        check(bothInEar.LeftInEar && bothInEar.RightInEar && bothInEar.InEarCount == 2 && bothInEar.WearSummary == "Both in ear" && !bothInEar.LidOpen && bothInEar.LidSwitchCount == 3,
            "In-ear flags and closed lid state decode accurately when neither bud is charging");
        var rightOnlyFromRight = Parse(Frame(status: 0x02, levels: 0x88, chargeCase: 0x06, lid: 0x04))!;
        check(!rightOnlyFromRight.LeftInEar && rightOnlyFromRight.RightInEar && rightOnlyFromRight.WearSummary == "Right in ear" && rightOnlyFromRight.LidOpen && rightOnlyFromRight.LidSwitchCount == 4,
            "Right-bud broadcaster maps single in-ear state and open lid state cleanly");
        var chargingDockNoise = Parse(Frame(status: 0x2A, levels: 0x88, chargeCase: 0x36, lid: 0x08))!;
        check(!chargingDockNoise.LeftInEar && !chargingDockNoise.RightInEar && chargingDockNoise.InEarCount == 0,
            "Charging earbuds never falsely report as in-ear");

        var prefDir = Path.Combine(Path.GetTempPath(), "SoundCity-airpods-prefs-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(prefDir);
        try
        {
            var prefs = new AirPodsPreferences(Path.Combine(prefDir, "prefs.json"));
            check(prefs.Read() == new AirPodsFeatureSettings(), "Missing AirPods preferences return safe defaults");
            var custom = new AirPodsFeatureSettings(AutoPauseOnRemoval: true, OneAirPodPlayback: true, LowLatencyKeepAlive: true, CaseOpenPopup: false);
            prefs.Save(custom);
            check(prefs.Read() == custom, "AirPods feature preferences round-trip cleanly");
            File.WriteAllText(Path.Combine(prefDir, "prefs.json"), "{invalid");
            check(prefs.Read() == new AirPodsFeatureSettings(), "Corrupt AirPods preferences fall back safely without crashing");
        }
        finally { Directory.Delete(prefDir, true); }

        var media = new FakeMediaTransport();
        var wear = new AirPodsWearController(media);
        var defaultSettings = new AirPodsFeatureSettings(AutoPauseOnRemoval: true, OneAirPodPlayback: false);
        var wornTwo = new AirPodsReading(0x2027, new(80, false), new(80, false), new(60, false), LeftInEar: true, RightInEar: true);
        var wornOne = wornTwo with { RightInEar = false };
        var wornNone = wornTwo with { LeftInEar = false, RightInEar = false };
        check(wear.ObserveAsync(wornNone, true, defaultSettings).GetAwaiter().GetResult() == WearPlaybackAction.None && media.Pauses == 0,
            "Initial out-of-ear reading never triggers an unexpected pause");
        check(wear.ObserveAsync(wornTwo, true, defaultSettings).GetAwaiter().GetResult() == WearPlaybackAction.None && media.Resumes == 0,
            "Placing buds in ear without prior auto-pause does not unpause unrelated media");
        check(wear.ObserveAsync(wornOne, true, defaultSettings).GetAwaiter().GetResult() == WearPlaybackAction.None && media.Pauses == 0,
            "Single noisy removal packet is debounced before pausing");
        check(wear.ObserveAsync(wornOne, true, defaultSettings).GetAwaiter().GetResult() == WearPlaybackAction.Paused && media.Pauses == 1,
            "Two consecutive removal readings pause Windows media");
        check(wear.ObserveAsync(wornTwo, true, defaultSettings).GetAwaiter().GetResult() == WearPlaybackAction.Resumed && media.Resumes == 1,
            "Reinserting earbuds resumes playback paused by SoundCity");

        var oneBudSettings = defaultSettings with { OneAirPodPlayback = true };
        check(wear.ObserveAsync(wornOne, true, oneBudSettings).GetAwaiter().GetResult() == WearPlaybackAction.None,
            "One-AirPod mode establishes baseline with one bud in ear");
        check(wear.ObserveAsync(wornOne, true, oneBudSettings).GetAwaiter().GetResult() == WearPlaybackAction.None && media.Pauses == 1,
            "One-AirPod mode keeps playing while one bud remains in ear");
        wear.ObserveAsync(wornNone, true, oneBudSettings).GetAwaiter().GetResult();
        check(wear.ObserveAsync(wornNone, true, oneBudSettings).GetAwaiter().GetResult() == WearPlaybackAction.Paused && media.Pauses == 2,
            "One-AirPod mode pauses once both earbuds are removed");
        check(wear.ObserveAsync(wornOne, true, oneBudSettings).GetAwaiter().GetResult() == WearPlaybackAction.Resumed && media.Resumes == 2,
            "One-AirPod mode resumes when one earbud returns to ear");
        check(wear.ObserveAsync(wornNone, false, oneBudSettings).GetAwaiter().GetResult() == WearPlaybackAction.None && media.Pauses == 2,
            "Disconnected AirPods never send media pause commands");

        var popupGate = new AirPodsCasePopupGate();
        var closedCase = wornNone with { LidOpen = false, LidSwitchCount = 1 };
        var openCase = wornNone with { LidOpen = true, LidSwitchCount = 2 };
        check(!popupGate.ShouldShow(closedCase, now, true), "Initial baseline reading does not trigger a popup");
        check(popupGate.ShouldShow(openCase, now.AddSeconds(1), true), "Opening the case lid triggers the floating battery popup");
        check(!popupGate.ShouldShow(openCase, now.AddSeconds(2), true), "Keeping the lid open does not repeat the popup");
        check(!popupGate.ShouldShow(openCase with { LidSwitchCount = 3 }, now.AddSeconds(5), true), "Case popup respects its cooldown window");
        check(popupGate.ShouldShow(openCase with { LidSwitchCount = 4 }, now.AddSeconds(20), true), "Opening the case again after cooldown triggers a fresh popup");
        check(!popupGate.ShouldShow(openCase with { Case = new(null, null), LidSwitchCount = 5 }, now.AddSeconds(40), true), "Popup requires a real case battery reading");
        check(!popupGate.ShouldShow(openCase with { LidSwitchCount = 6 }, now.AddSeconds(60), false), "Disabling case popup suppresses triggers");
        check(WindowsStartup.FormatCommand(@"C:\Apps\SoundCity\SoundCity.exe") == "\"C:\\Apps\\SoundCity\\SoundCity.exe\" --tray", "Startup registration launches SoundCity quoted in tray mode");

        // Native AAP protocol & bridge status checks.
        var aapState = new AirPodsAapState(DeviceCatalog.AirPodsPro3) { Connected = true };
        check(aapState.Capabilities.HasFlag(AapCapabilities.ListeningMode | AapCapabilities.Adaptive | AapCapabilities.HeartRate | AapCapabilities.ConversationAwareness),
            "AirPods Pro 3 AAP baseline exposes verified hardware capabilities");
        byte[] aapBatteryPacket =
        [
            0x04, 0x00, 0x04, 0x00, 0x04, 0x00, 0x03,
            0x04, 0x01, 84, 0x02, 0x00, // Left 84% discharging
            0x02, 0x01, 79, 0x01, 0x00, // Right 79% charging
            0x08, 0x01, 63, 0x02, 0x00  // Case 63% discharging
        ];
        check(AirPodsAapProtocol.Apply(aapBatteryPacket, aapState), "AAP battery packet applies cleanly");
        var snap = aapState.Snapshot();
        check(snap.LeftBattery == new AapBattery(84, AapBatteryStatus.Discharging)
            && snap.RightBattery == new AapBattery(79, AapBatteryStatus.Charging)
            && snap.CaseBattery == new AapBattery(63, AapBatteryStatus.Discharging),
            "AAP decodes exact 1% hardware battery and charging status for Left, Right, and Case");
        check(AirPodsAapProtocol.Apply([0x04, 0x00, 0x04, 0x00, 0x08, 0x00, 0x02], aapState)
            && AirPodsAapProtocol.Apply([0x04, 0x00, 0x04, 0x00, 0x06, 0x00, 0x00, 0x02], aapState),
            "AAP bud role and ear detection packets decode cleanly");
        snap = aapState.Snapshot();
        check(snap.RightEar == AapEarStatus.InEar && snap.LeftEar == AapEarStatus.InCase && snap.WearSummary == "Right in ear",
            "AAP maps primary/secondary ear status according to bud role");
        check(AirPodsAapProtocol.Apply([0x04, 0x00, 0x04, 0x00, 0x08, 0x00, 0x01], aapState)
            && aapState.Snapshot().LeftEar == AapEarStatus.InEar && aapState.Snapshot().RightEar == AapEarStatus.InCase,
            "AAP bud role change updates Left/Right ear assignment immediately");
        check(AirPodsAapProtocol.Apply(AirPodsAapProtocol.Setting(AirPodsAapProtocol.ListeningModeId, (byte)AapListeningMode.Adaptive), aapState)
            && AirPodsAapProtocol.Apply(AirPodsAapProtocol.Setting(AirPodsAapProtocol.ConversationAwarenessId, 0x01), aapState)
            && AirPodsAapProtocol.Apply([0x04, 0x00, 0x04, 0x00, 0x4B, 0x00, 0x00, 0x00, 0x00, 0x01], aapState)
            && AirPodsAapProtocol.Apply(AirPodsAapProtocol.ToneVolume(75), aapState)
            && AirPodsAapProtocol.Apply(AirPodsAapProtocol.HearingAid(true), aapState)
            && AirPodsAapProtocol.Apply(AirPodsAapProtocol.Setting(AirPodsAapProtocol.HearingAssistId, 0x01), aapState),
            "AAP control settings, speaking state, tone volume, and hearing aid parse accurately");
        snap = aapState.Snapshot();
        check(snap.ListeningMode == AapListeningMode.Adaptive && snap.ConversationAwareness == true && snap.IsSpeaking
            && snap.ToneVolume == 75 && snap.HearingAidEnrolled == true && snap.HearingAidEnabled,
            "AAP snapshot reflects live listening mode, speaking detection, tone volume, and hearing aid");
        check(!AirPodsAapProtocol.IsValidStemModes(AapStemModes.NoiseCancellation)
            && AirPodsAapProtocol.IsValidStemModes(AapStemModes.NoiseCancellation | AapStemModes.Transparency),
            "Stem mode cycle requires at least two valid listening modes");

        var mediaAssistRecord = new byte[AirPodsAapProtocol.MediaAssistLength];
        mediaAssistRecord[0] = 0x04; mediaAssistRecord[2] = 0x04; mediaAssistRecord[4] = 0x53;
        mediaAssistRecord[6] = 0x84; mediaAssistRecord[8] = 0x02; mediaAssistRecord[9] = 0x01;
        mediaAssistRecord[10] = 0x02; mediaAssistRecord[11] = 0x01; mediaAssistRecord[50] = 0xAB;
        check(AirPodsAapProtocol.Apply(mediaAssistRecord, aapState), "AAP 140-byte Media Assist PME record parses");
        var updatedAssist = AirPodsAapProtocol.MediaAssist(aapState.MediaAssistRecord!, calls: true, media: false);
        check(updatedAssist[10] == 0x01 && updatedAssist[11] == 0x02 && updatedAssist[50] == 0xAB,
            "Media Assist update modifies only the calls/media flags while preserving audiogram bytes");

        // AirPods Pro 3 Heart Rate protobuf (0x17) payload: service 84, field 3 -> 18-byte reading (74 BPM, confidence 0xC0, trailer 20 00 00).
        byte[] hrReading = [0x01, 74, 0xC0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0x20, 0x00, 0x00];
        byte[] hrProto = [0x08, 84, 0x1A, 18, .. hrReading];
        byte[] hrPacket = [0x04, 0x00, 0x04, 0x00, 0x17, 0x00, 0, 0, 0, 0, 0, 0, .. hrProto];
        check(AirPodsAapProtocol.Apply(hrPacket, aapState) && aapState.Snapshot().HeartRateBpm == 74 && aapState.Snapshot().HeartRateStatus == AapHeartRateStatus.Streaming,
            "AirPods Pro 3 AAP heart-rate protobuf decodes valid BPM readings");
        byte[] lowConfReading = [0x01, 74, 0x40, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0x20, 0x00, 0x00];
        byte[] badHrPacket = [0x04, 0x00, 0x04, 0x00, 0x17, 0x00, 0, 0, 0, 0, 0, 0, 0x08, 84, 0x1A, 18, .. lowConfReading];
        check(!AirPodsAapProtocol.TryParseHeartRate(badHrPacket, out _), "Low-confidence heart-rate packets are rejected");

        check(AirPodsServiceBridge.ParseStatusMessage([0x20, 1]).Status == AirPodsBridgeStatus.Running
            && AirPodsServiceBridge.ParseStatusMessage([0x20, 2]).Status == AirPodsBridgeStatus.NativeGuard
            && AirPodsServiceBridge.ParseStatusMessage([0x20, 3, .. System.Text.Encoding.UTF8.GetBytes("usbip-missing")]).Detail.Contains("usbip-win2"),
            "AirPods service bridge status messages map cleanly to UI states");
    }

    private sealed class FakeMediaTransport : IMediaPlaybackTransport
    {
        public int Pauses { get; private set; }
        public int Resumes { get; private set; }
        public Task<bool> PauseAsync() { Pauses++; return Task.FromResult(true); }
        public Task<bool> ResumeAsync() { Resumes++; return Task.FromResult(true); }
    }
}
