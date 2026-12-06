using System.Buffers.Binary;

namespace SoundCity.Core;

public sealed record AirPodsBattery(int? Percent, bool? Charging)
{
    public string LevelText => Percent is { } value ? $"~{value}%" : "Unavailable";
    public string ChargingText => Charging switch { true => "Charging", false => "Not charging", _ => "Not reported" };
}

public sealed record AirPodsReading(
    ushort ProductId,
    AirPodsBattery Left,
    AirPodsBattery Right,
    AirPodsBattery Case,
    bool LeftInEar = false,
    bool RightInEar = false,
    bool BothInCase = false,
    bool LidOpen = false,
    byte LidSwitchCount = 0)
{
    public int InEarCount => (LeftInEar ? 1 : 0) + (RightInEar ? 1 : 0);

    public string WearSummary => (LeftInEar, RightInEar, BothInCase) switch
    {
        (true, true, _) => "Both in ear",
        (true, false, _) => "Left in ear",
        (false, true, _) => "Right in ear",
        (false, false, true) => "In case",
        _ => "Out of ear"
    };

    public string CaseLidText => LidOpen ? "Lid open" : "Lid closed";
}

/// <summary>Read-only Apple Continuity proximity status. No AAP commands or encrypted data are used.</summary>
public static class AirPodsProtocol
{
    public const ushort AppleCompanyId = 0x004C;

    public static bool Supports(DeviceProfile profile) => profile.Id is "airpodspro1" or "airpodspro2" or "airpodspro3";

    public static bool IsAppleVendorId(ushort vendorId) => vendorId is AppleCompanyId or 0x05AC;

    public static DeviceProfile? ProfileForProductId(ushort productId) => productId switch
    {
        0x200E => DeviceCatalog.AirPodsPro1,
        0x2014 or 0x2024 => DeviceCatalog.AirPodsPro2,
        0x2027 => DeviceCatalog.AirPodsPro3,
        _ => null
    };

    public static bool Matches(DeviceProfile profile, ushort productId) => ProfileForProductId(productId) == profile;

    public static AirPodsReading? TryParse(ushort companyId, ReadOnlySpan<byte> data)
    {
        if (companyId != AppleCompanyId || data.Length > 255) return null;
        AirPodsReading? result = null;
        // Manufacturer data may contain several Continuity TLVs. Validate the entire
        // envelope, including the declared payload size, before accepting a reading.
        while (!data.IsEmpty)
        {
            if (data.Length < 2 || data[1] > data.Length - 2) return null;
            var field = data.Slice(2, data[1]);
            if (data[0] == 0x07)
            {
                if (result is not null || field.Length != 25 || field[0] != 0x01) return null;
                var product = BinaryPrimitives.ReadUInt16LittleEndian(field[1..]);
                if (product is not (0x200E or 0x2014 or 0x2024 or 0x2027)) return null;
                var status = field[3];
                var leftBroadcasts = (status & 0x20) != 0;
                var local = Battery(field[4] & 15, (field[5] & 0x10) != 0);
                var other = Battery(field[4] >> 4, (field[5] & 0x20) != 0);
                var left = leftBroadcasts ? local : other;
                var right = leftBroadcasts ? other : local;
                var caseBattery = Battery(field[5] & 15, (field[5] & 0x40) != 0);
                // Filter out charging earbuds so docked buds never report as in-ear.
                var localInEar = (status & 0x02) != 0;
                var otherInEar = (status & 0x08) != 0;
                var leftInEar = left.Charging != true && (leftBroadcasts ? localInEar : otherInEar);
                var rightInEar = right.Charging != true && (leftBroadcasts ? otherInEar : localInEar);
                var bothInCase = (status & 0x04) != 0;
                var lidByte = field[6];
                var lidOpen = (lidByte & 0x08) == 0;
                var lidSwitchCount = (byte)(lidByte & 0x07);
                result = new(product, left, right, caseBattery, leftInEar, rightInEar, bothInCase, lidOpen, lidSwitchCount);
            }
            data = data[(field.Length + 2)..];
        }
        return result;
    }

    private static AirPodsBattery Battery(int nibble, bool charging) =>
        nibble <= 10 ? new(nibble * 10, charging) : new(null, null);
}

public sealed record AirPodsSignal(int Number, ulong Address, AirPodsReading Reading, short Rssi, DateTimeOffset SeenAt)
{
    // Never expose the private Bluetooth address in display text or diagnostics.
    public override string ToString() => $"Nearby signal {Number}";
}

/// <summary>
/// Session-only observations, keyed by the actual BLE source.
/// Supports automatic nearest-signal selection with optional manual override.
/// </summary>
public sealed class AirPodsSignalTracker(DeviceProfile profile)
{
    public static readonly TimeSpan MaximumAge = TimeSpan.FromSeconds(30);
    public const int AutoSwitchMarginDb = 10;
    private readonly Dictionary<ulong, AirPodsSignal> signals = [];
    private int nextNumber;

    public static AirPodsSignal? SelectPreferred(
        IReadOnlyList<AirPodsSignal> signals,
        ulong? preferredAddress = null,
        AirPodsSignal? current = null)
    {
        if (signals.Count == 0) return null;

        if (preferredAddress is { } address && address != 0)
        {
            foreach (var candidate in signals)
            {
                if (candidate.Address == address)
                    return candidate;
            }
        }

        AirPodsSignal best = signals[0];
        var bestRssi = EffectiveRssi(best.Rssi);
        for (var i = 1; i < signals.Count; i++)
        {
            var candidate = signals[i];
            var candidateRssi = EffectiveRssi(candidate.Rssi);
            if (candidateRssi > bestRssi
                || (candidateRssi == bestRssi && candidate.SeenAt > best.SeenAt)
                || (candidateRssi == bestRssi && candidate.SeenAt == best.SeenAt && candidate.Number < best.Number))
            {
                best = candidate;
                bestRssi = candidateRssi;
            }
        }

        if (current is not null)
        {
            foreach (var candidate in signals)
            {
                if (candidate.Number == current.Number && candidate.Address == current.Address)
                {
                    if (bestRssi < EffectiveRssi(candidate.Rssi) + AutoSwitchMarginDb)
                        return candidate;
                    break;
                }
            }
        }

        return best;
    }

    private static int EffectiveRssi(short rssi) => rssi is < 0 and >= -127 ? rssi : -128;

    public void Observe(ulong address, AirPodsReading reading, short rssi, DateTimeOffset now)
    {
        Prune(now);
        if (address == 0 || address > 0xFFFFFFFFFFFF || !AirPodsProtocol.Matches(profile, reading.ProductId)) return;
        signals.TryGetValue(address, out var previous);
        if (previous is not null && previous.Reading.ProductId != reading.ProductId) return;
        if (previous is null && signals.Count >= 32) return;
        signals[address] = new(previous?.Number ?? ++nextNumber, address, reading, rssi, now);
    }

    public IReadOnlyList<AirPodsSignal> Recent(DateTimeOffset now)
    {
        Prune(now);
        return signals.Values.OrderBy(s => s.Number).ToArray();
    }

    public void Clear() { signals.Clear(); nextNumber = 0; }

    private void Prune(DateTimeOffset now)
    {
        foreach (var stale in signals.Where(p => now < p.Value.SeenAt || now - p.Value.SeenAt >= MaximumAge).Select(p => p.Key).ToArray())
            signals.Remove(stale);
    }
}
