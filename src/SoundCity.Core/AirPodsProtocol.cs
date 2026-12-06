using System.Buffers.Binary;

namespace SoundCity.Core;

public sealed record AirPodsBattery(int? Percent, bool? Charging)
{
    public string LevelText => Percent is { } value ? $"~{value}%" : "Unavailable";
    public string ChargingText => Charging switch { true => "Charging", false => "Not charging", _ => "Not reported" };
}

public sealed record AirPodsReading(ushort ProductId, AirPodsBattery Left, AirPodsBattery Right, AirPodsBattery Case);

/// <summary>Read-only Apple Continuity proximity status. No AAP commands or encrypted data are used.</summary>
public static class AirPodsProtocol
{
    public const ushort AppleCompanyId = 0x004C;

    public static bool Supports(DeviceProfile profile) => profile.Id is "airpodspro1" or "airpodspro2" or "airpodspro3";

    public static bool Matches(DeviceProfile profile, ushort productId) => profile.Id switch
    {
        "airpodspro1" => productId == 0x200E,
        "airpodspro2" => productId is 0x2014 or 0x2024,
        "airpodspro3" => productId == 0x2027,
        _ => false
    };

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
                var leftBroadcasts = (field[3] & 0x20) != 0;
                var local = Battery(field[4] & 15, (field[5] & 0x10) != 0);
                var other = Battery(field[4] >> 4, (field[5] & 0x20) != 0);
                result = new(product, leftBroadcasts ? local : other, leftBroadcasts ? other : local,
                    Battery(field[5] & 15, (field[5] & 0x40) != 0));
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
/// Session-only observations, keyed by the actual BLE source. A model match or
/// strong signal does not prove ownership; callers must not automatically select one.
/// </summary>
public sealed class AirPodsSignalTracker(DeviceProfile profile)
{
    public static readonly TimeSpan MaximumAge = TimeSpan.FromSeconds(30);
    private readonly Dictionary<ulong, AirPodsSignal> signals = [];
    private int nextNumber;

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
