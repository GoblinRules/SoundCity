using SoundCity.Core;

internal static class AirPodsChecks
{
    internal static void Run(Action<bool, string> check)
    {
        // Synthetic protocol fixtures. These are not a physical AirPods validation.
        byte[] Frame(ushort model = 0x2027, byte status = 0x20, byte levels = 0x87, byte chargeCase = 0x56)
        {
            var bytes = new byte[27];
            bytes[0] = 0x07; bytes[1] = 25; bytes[2] = 1;
            bytes[3] = (byte)(model & 255); bytes[4] = (byte)(model >> 8);
            bytes[5] = status; bytes[6] = levels; bytes[7] = chargeCase;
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

        var now = DateTimeOffset.Parse("2026-01-01T00:00:00Z");
        var tracker = new AirPodsSignalTracker(DeviceCatalog.AirPodsPro3);
        tracker.Observe(1, reading, -50, now);
        tracker.Observe(2, reading with { Left = new(20, false) }, -20, now);
        check(tracker.Recent(now).Count == 2 && tracker.Recent(now)[0].Reading.Left.Percent == 70 && tracker.Recent(now)[1].Reading.Left.Percent == 20, "Same-model neighbours remain separate even when one signal is stronger");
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
    }
}
