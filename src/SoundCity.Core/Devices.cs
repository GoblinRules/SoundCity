using System.Text.RegularExpressions;
using Microsoft.Win32;
using Windows.Devices.Bluetooth;
using Windows.Devices.Enumeration;

namespace SoundCity.Core;

public sealed record DeviceProfile(string Id, string Name, string Brand, string ModelCode, string? BackendModel, bool NeedsConfirmation = false)
{
    public HeadphoneBackend Backend => BackendModel is not null ? HeadphoneBackend.Soundcore : Id switch
    {
        "max5s" => HeadphoneBackend.Ugreen, "zik3" => HeadphoneBackend.Parrot, _ => HeadphoneBackend.WindowsOnly
    };
    public bool HasControls => Backend != HeadphoneBackend.WindowsOnly;
}

public enum HeadphoneBackend { WindowsOnly, Soundcore, Ugreen, Parrot }

public static class DeviceCatalog
{
    public static readonly DeviceProfile Liberty4Pro = new("liberty4pro", "Liberty 4 Pro", "Soundcore", "A3954", "SoundcoreA3954");
    public static readonly DeviceProfile Liberty5 = new("liberty5", "Liberty 5", "Soundcore", "A3957", "SoundcoreA3957");
    public static readonly DeviceProfile Liberty4Nc = new("liberty4nc", "Liberty 4 NC", "Soundcore", "A3947", "SoundcoreA3947");
    public static readonly DeviceProfile Liberty4 = new("liberty4", "Liberty 4", "Soundcore", "A3953", "SoundcoreA3953");
    public static readonly DeviceProfile Liberty3Pro = new("liberty3pro", "Liberty 3 Pro", "Soundcore", "A3952", "SoundcoreA3952");
    public static readonly DeviceProfile LibertyAir2Pro = new("libertyair2pro", "Liberty Air 2 Pro", "Soundcore", "A3951", "SoundcoreA3951");
    public static readonly DeviceProfile Liberty2ProPlus = new("liberty2proplus", "Liberty 2 Pro+", "Soundcore", "A3930", "SoundcoreA3930");
    public static readonly DeviceProfile Liberty2Pro = new("liberty2pro", "Liberty 2 Pro", "Soundcore", "A3909", "SoundcoreA3909");
    public static readonly DeviceProfile SpaceOnePro = new("spaceonepro", "Space One Pro", "Soundcore", "A3062", "SoundcoreA3062");
    public static readonly DeviceProfile SpaceOne = new("spaceone", "Space One", "Soundcore", "A3035", "SoundcoreA3035");
    public static readonly DeviceProfile SpaceQ45 = new("spaceq45", "Space Q45", "Soundcore", "A3040", "SoundcoreA3040");
    public static readonly DeviceProfile SpaceA40 = new("spacea40", "Space A40", "Soundcore", "A3936", "SoundcoreA3936");
    public static readonly DeviceProfile LifeQ35 = new("lifeq35", "Life Q35", "Soundcore", "A3027", "SoundcoreA3027");
    public static readonly DeviceProfile LifeQ30 = new("lifeq30", "Life Q30", "Soundcore", "A3028", "SoundcoreA3028");
    public static readonly DeviceProfile Q20i = new("q20i", "Q20i", "Soundcore", "A3004", "SoundcoreA3004");
    public static readonly DeviceProfile Q11i = new("q11i", "Q11i", "Soundcore", "A3005", "SoundcoreA3005");
    public static readonly DeviceProfile LifeTunePro = new("lifetunepro", "Life Tune Pro", "Soundcore", "A3030", "SoundcoreA3030");
    public static readonly DeviceProfile LifeTune = new("lifetune", "Life Tune", "Soundcore", "A3029", "SoundcoreA3029");
    public static readonly DeviceProfile Life2Neo = new("life2neo", "Life 2 Neo", "Soundcore", "A3033", "SoundcoreA3033");
    public static readonly DeviceProfile Vortex = new("vortex", "Vortex", "Soundcore", "A3031", "SoundcoreA3031");
    public static readonly DeviceProfile LifeP3 = new("lifep3", "Life P3", "Soundcore", "A3939", "SoundcoreA3939", true);
    public static readonly DeviceProfile LifeP2Mini = new("lifep2mini", "Life P2 Mini", "Soundcore", "A3944", "SoundcoreA3944");
    public static readonly DeviceProfile LifeA2Nc = new("lifea2nc", "Life A2 NC", "Soundcore", "A3935", "SoundcoreA3935");
    public static readonly DeviceProfile LifeNote3 = new("lifenote3", "Life Note 3", "Soundcore", "A3933", "SoundcoreA3933");
    public static readonly DeviceProfile LifeNote3S = new("lifenote3s", "Life Note 3S", "Soundcore", "A3945", "SoundcoreA3945");
    public static readonly DeviceProfile LifeDot2Nc = new("lifedot2nc", "Life Dot 2 NC", "Soundcore", "A3931", "SoundcoreA3931");
    public static readonly DeviceProfile LifeDot2S = new("lifedot2s", "Life Dot 2S", "Soundcore", "A3926", "SoundcoreA3926");
    public static readonly DeviceProfile P40i = new("p40i", "P40i", "Soundcore", "A3955", "SoundcoreA3955");
    public static readonly DeviceProfile P31i = new("p31i", "P31i", "Soundcore", "D1202", "SoundcoreD1202");
    public static readonly DeviceProfile P30i = new("p30i", "P30i / R50i NC", "Soundcore", "A3959", "SoundcoreA3959");
    public static readonly DeviceProfile P20i = new("p20i", "P20i / P25i / R50i", "Soundcore", "A3949", "SoundcoreA3949");
    public static readonly DeviceProfile R60iNc = new("r60inc", "R60i NC", "Soundcore", "D1202C", "SoundcoreD1202C");
    public static readonly DeviceProfile A20i = new("a20i", "A20i", "Soundcore", "A3948", "SoundcoreA3948");
    public static readonly DeviceProfile SportX20 = new("sportx20", "Sport X20", "Soundcore", "A3968", "SoundcoreA3968");
    public static readonly DeviceProfile AeroClip = new("aeroclip", "AeroClip", "Soundcore", "A3388", "SoundcoreA3388");
    public static readonly DeviceProfile C50i = new("c50i", "C50i", "Soundcore", "D1101", "SoundcoreD1101");
    public static readonly DeviceProfile C30i = new("c30i", "C30i", "Soundcore", "A3330", "SoundcoreA3330");
    public static readonly DeviceProfile V20i = new("v20i", "V20i", "Soundcore", "A3876", "SoundcoreA3876");
    public static readonly DeviceProfile SleepA30 = new("sleepa30", "Sleep A30", "Soundcore", "D1301", "SoundcoreD1301");
    public static readonly DeviceProfile MotionPlus = new("motionplus", "Motion+", "Soundcore", "A3116", "SoundcoreA3116");
    public static readonly DeviceProfile FitBuds = new("fitbuds", "FitBuds", "UGREEN", "WS213", null);
    public static readonly DeviceProfile Max5s = new("max5s", "Studio Max5s", "UGREEN", "HP208", null);
    public static readonly DeviceProfile Zik3 = new("zik3", "Zik 3", "Parrot", "Zik 3", null);
    public static readonly DeviceProfile SoloBuds = new("solobuds", "Solo Buds", "Beats", "A3150 / A3151 / A3152", null);
    public static readonly DeviceProfile AirPodsPro1 = new("airpodspro1", "AirPods Pro (1st generation)", "Apple", "A2083 / A2084", null);
    public static readonly DeviceProfile AirPodsPro2 = new("airpodspro2", "AirPods Pro 2", "Apple", "Lightning / USB-C", null);
    public static readonly DeviceProfile AirPodsPro3 = new("airpodspro3", "AirPods Pro 3", "Apple", "A3063 / A3064 / A3065", null);

    public static readonly DeviceProfile[] All =
    [
        AirPodsPro1, AirPodsPro2, AirPodsPro3,
        SoloBuds,
        Zik3,
        Liberty4Pro, Liberty5, Liberty4Nc, Liberty4, Liberty3Pro, LibertyAir2Pro, Liberty2ProPlus, Liberty2Pro,
        SpaceOnePro, SpaceOne, SpaceQ45, SpaceA40,
        LifeQ35, LifeQ30, Q20i, Q11i, LifeTunePro, LifeTune, Life2Neo, Vortex,
        LifeP3, LifeP2Mini, LifeA2Nc, LifeNote3, LifeNote3S, LifeDot2Nc, LifeDot2S,
        P40i, P31i, P30i, P20i, R60iNc, A20i, SportX20, AeroClip, C50i, C30i, V20i, SleepA30, MotionPlus,
        FitBuds, Max5s
    ];

    public static DeviceProfile? Match(string name)
    {
        var normalized = Regex.Replace(name.ToLowerInvariant(), @"\s+", " ").Trim();
        // Exact names only: never conflate neighboring models (e.g. P3 vs P3i, Max5s vs Max5c, Liberty 4 vs Liberty 4 NC).
        return normalized switch
        {
            "soundcore liberty 4 pro" => Liberty4Pro,
            "soundcore liberty 5" => Liberty5,
            "soundcore liberty 4 nc" => Liberty4Nc,
            "soundcore liberty 4" => Liberty4,
            "soundcore liberty 3 pro" => Liberty3Pro,
            "soundcore liberty air 2 pro" => LibertyAir2Pro,
            "soundcore liberty 2 pro+" => Liberty2ProPlus,
            "soundcore liberty 2 pro" => Liberty2Pro,
            "soundcore space one pro" => SpaceOnePro,
            "soundcore space one" => SpaceOne,
            "soundcore space q45" => SpaceQ45,
            "soundcore space a40" => SpaceA40,
            "soundcore life q35" or "soundcore q35" => LifeQ35,
            "soundcore life q30" or "soundcore q30" => LifeQ30,
            "soundcore q20i" => Q20i,
            "soundcore q11i" => Q11i,
            "soundcore life tune pro" => LifeTunePro,
            "soundcore life tune" => LifeTune,
            "soundcore life 2 neo" => Life2Neo,
            "soundcore vortex" => Vortex,
            "soundcore life p3" or "soundcore p3" => LifeP3,
            "soundcore life p2 mini" => LifeP2Mini,
            "soundcore life a2 nc" => LifeA2Nc,
            "soundcore life note 3" => LifeNote3,
            "soundcore life note 3s" => LifeNote3S,
            "soundcore life dot 2 nc" => LifeDot2Nc,
            "soundcore life dot 2s" => LifeDot2S,
            "soundcore p40i" => P40i,
            "soundcore p31i" => P31i,
            "soundcore p30i" or "soundcore r50i nc" => P30i,
            "soundcore p20i" or "soundcore p25i" or "soundcore r50i" => P20i,
            "soundcore r60i nc" => R60iNc,
            "soundcore a20i" => A20i,
            "soundcore sport x20" => SportX20,
            "soundcore aeroclip" => AeroClip,
            "soundcore c50i" => C50i,
            "soundcore c30i" => C30i,
            "soundcore v20i" => V20i,
            "soundcore sleep a30" => SleepA30,
            "soundcore motion+" => MotionPlus,
            "ugreen fitbuds" => FitBuds,
            "ugreen studio max5s" or "ugreen hitune max5s" => Max5s,
            "parrot zik 3" or "parrot zik 3.0" or "zik 3" or "zik 3.0" => Zik3,
            "beats solo buds" => SoloBuds,
            "airpods pro 1" or "airpods pro (1st generation)" => AirPodsPro1,
            "airpods pro 2" => AirPodsPro2,
            "airpods pro 3" => AirPodsPro3,
            _ => null
        };
    }

    public static string FormatAddress(ulong address) => string.Join(":", Enumerable.Range(0, 6).Select(i => ((address >> ((5 - i) * 8)) & 255).ToString("X2")));
}

public sealed record Headphone(string Name, ulong BluetoothAddress, string WindowsId, bool Connected, DeviceProfile Profile, int? WindowsBatteryPercent = null)
{
    public string Address => DeviceCatalog.FormatAddress(BluetoothAddress);
    public string ConnectionLabel => Connected
        ? WindowsBatteryPercent is { } pct ? $"Connected · {pct}% battery" : "Connected to Windows"
        : "Paired · not connected";
}

public sealed record ServiceInfo(string Uuid, string Name);
public sealed record ServiceReport(string DeviceName, string Model, string Connection, string Result, IReadOnlyList<ServiceInfo> Services);

public sealed record PairedDevice(string Name, ulong BluetoothAddress, string WindowsId, bool Connected, Guid? ContainerId = null);

public sealed class BluetoothDiscovery(DeviceProfileMappings? mappings = null)
{
    private const string BluetoothBatteryKey = "{104EA319-6EE2-4701-BD47-8DDBF425BBE5} 2";

    public async Task<IReadOnlyList<PairedDevice>> FindPairedAsync(CancellationToken cancellationToken = default)
    {
        var results = new List<PairedDevice>();
        var devices = await DeviceInformation.FindAllAsync(BluetoothDevice.GetDeviceSelectorFromPairingState(true),
            new[] { "System.Devices.Aep.DeviceAddress", "System.Devices.Aep.IsConnected", "System.Devices.ContainerId" }, DeviceInformationKind.AssociationEndpoint).AsTask(cancellationToken);
        foreach (var info in devices)
        {
            if (!info.Properties.TryGetValue("System.Devices.Aep.DeviceAddress", out var addressValue)) continue;
            var addressText = addressValue?.ToString()?.Replace(":", "").Replace("-", "");
            if (!ulong.TryParse(addressText, System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out var address)) continue;
            var connected = info.Properties.TryGetValue("System.Devices.Aep.IsConnected", out var value) && value is true;
            Guid? containerId = info.Properties.TryGetValue("System.Devices.ContainerId", out var cid) && cid is Guid guid && guid != Guid.Empty ? guid : null;
            results.Add(new(info.Name, address, info.Id, connected, containerId));
        }
        return results.DistinctBy(d => d.BluetoothAddress).OrderByDescending(d => d.Connected).ThenBy(d => d.Name).ToArray();
    }

    /// <summary>Reads live Windows HFP/Bluetooth battery percentage reported by PnP for a connected device container.</summary>
    public static async Task<int?> ReadWindowsBatteryPercentAsync(Guid? containerId, CancellationToken cancellationToken = default)
    {
        if (containerId is not { } cid || cid == Guid.Empty) return null;
        try
        {
            var filter = $"System.Devices.ContainerId:=\"{{{cid:D}}}\"";
            var nodes = await DeviceInformation.FindAllAsync(filter, new[] { BluetoothBatteryKey }, DeviceInformationKind.Device).AsTask(cancellationToken);
            foreach (var node in nodes)
            {
                if (!node.Properties.TryGetValue(BluetoothBatteryKey, out var raw) || raw is null) continue;
                var value = Convert.ToInt32(raw, System.Globalization.CultureInfo.InvariantCulture);
                if (value is >= 0 and <= 100) return value;
            }
            return null;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not OperationCanceledException)
        {
            return null;
        }
    }

    /// <summary>Reads verified Apple Bluetooth Device ID (VID/PID) metadata recorded by Windows during pairing.</summary>
    public static DeviceProfile? ReadHardwareProfile(ulong bluetoothAddress)
    {
        if (bluetoothAddress is 0 or > 0xFFFFFFFFFFFF) return null;
        try
        {
            var keyName = bluetoothAddress.ToString("x12", System.Globalization.CultureInfo.InvariantCulture);
            using var key = Registry.LocalMachine.OpenSubKey($@"SYSTEM\CurrentControlSet\Services\BTHPORT\Parameters\Devices\{keyName}");
            if (key?.GetValue("VID") is not object rawVid || key.GetValue("PID") is not object rawPid) return null;
            var vid = Convert.ToUInt16(rawVid);
            var pid = Convert.ToUInt16(rawPid);
            return AirPodsProtocol.IsAppleVendorId(vid) ? AirPodsProtocol.ProfileForProductId(pid) : null;
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            return null;
        }
    }

    public async Task<IReadOnlyList<Headphone>> FindAsync(CancellationToken cancellationToken = default)
    {
        var results = new List<Headphone>();
        var saved = mappings?.Read() ?? new Dictionary<string, string>();
        foreach (var info in await FindPairedAsync(cancellationToken))
        {
            var hardware = ReadHardwareProfile(info.BluetoothAddress);
            var profile = DeviceProfileMappings.Resolve(info.Name, info.BluetoothAddress, saved, hardware);
            if (profile is null) continue;
            using var device = await BluetoothDevice.FromBluetoothAddressAsync(info.BluetoothAddress).AsTask(cancellationToken);
            if (device is null) continue;
            var connected = device.ConnectionStatus == BluetoothConnectionStatus.Connected;
            var battery = connected ? await ReadWindowsBatteryPercentAsync(info.ContainerId, cancellationToken) : null;
            results.Add(new(info.Name, device.BluetoothAddress, info.WindowsId, connected, profile, battery));
        }
        return results.OrderByDescending(d => d.Connected).ThenBy(d => d.Name).ToArray();
    }

    public async Task<ServiceReport> InspectAsync(Headphone headphone, CancellationToken cancellationToken = default)
    {
        using var device = await BluetoothDevice.FromBluetoothAddressAsync(headphone.BluetoothAddress).AsTask(cancellationToken);
        if (device is null) throw new InvalidOperationException("Windows could not access this Bluetooth device.");
        // Service discovery only: never open an RFCOMM stream or send vendor packets.
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        var result = await device.GetRfcommServicesAsync(BluetoothCacheMode.Uncached).AsTask(timeout.Token);
        // ConnectionServiceName can embed both host and headphone MAC addresses.
        // Store only protocol identifiers and generic names in shareable diagnostics.
        var services = result.Services.Select(s => new ServiceInfo(s.ServiceId.Uuid.ToString(), s.ServiceId.Uuid.ToString() switch
        {
            "00001101-0000-1000-8000-00805f9b34fb" => "Serial Port (SPP)",
            "0000111e-0000-1000-8000-00805f9b34fb" => "Hands-Free",
            "8b6814d3-6ce7-4498-9700-9312c1711f64" => "Parrot Zik 3 control",
            _ => "Bluetooth service"
        })).ToArray();
        foreach (var service in result.Services) service.Dispose();
        return new(headphone.Name, headphone.Profile.ModelCode, device.ConnectionStatus.ToString(), result.Error.ToString(), services);
    }
}
