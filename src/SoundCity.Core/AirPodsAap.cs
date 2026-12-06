// Adapted from FPNDev/wpods (GPL-3.0, commit 30dc36d) for SoundCity (GPL-3.0), December 2026.
// Modified: SoundCity.Core namespace, immutable UI snapshot projection, and SoundCity profile capability baselines.

using System.Buffers.Binary;
using System.Numerics;
using System.Text;

namespace SoundCity.Core;

[Flags]
public enum AapCapabilities
{
    None = 0,
    ListeningMode = 1 << 0,
    Adaptive = 1 << 1,
    EarDetection = 1 << 2,
    ConversationAwareness = 1 << 3,
    OneBudAnc = 1 << 4,
    PersonalizedVolume = 1 << 5,
    AllowOff = 1 << 6,
    MicSide = 1 << 7,
    PressSpeed = 1 << 8,
    HoldDuration = 1 << 9,
    ToneVolume = 1 << 10,
    HearingAid = 1 << 11,
    HeartRate = 1 << 12,
    MediaAssist = 1 << 13,
}

public enum AapListeningMode : byte
{
    Off = 1,
    NoiseCancellation = 2,
    Transparency = 3,
    Adaptive = 4,
}

public enum AapMicSide : byte
{
    Automatic = 0,
    Right = 1,
    Left = 2,
}

public enum AapPressSpeed : byte
{
    Default = 0,
    Slower = 1,
    Slowest = 2,
}

public enum AapHoldDuration : byte
{
    Default = 0,
    Shorter = 1,
    Shortest = 2,
}

[Flags]
public enum AapStemModes : byte
{
    None = 0,
    Off = 0x01,
    NoiseCancellation = 0x02,
    Transparency = 0x04,
    Adaptive = 0x08,
}

public enum AapEarStatus : byte
{
    InEar,
    OutOfEar,
    InCase,
    Disconnected,
    Unknown,
}

public enum AapBatteryStatus : byte
{
    Unknown,
    Charging,
    Discharging,
    Disconnected,
}

public enum AapHeartRateStatus
{
    Off,
    Starting,
    Streaming,
    NoReading,
    Failed,
}

public readonly record struct AapBattery(byte? Percent, AapBatteryStatus Status)
{
    public string LevelText => Percent is { } pct ? $"{pct}%" : "Unavailable";
    public string ChargingText => Status switch
    {
        AapBatteryStatus.Charging => "Charging",
        AapBatteryStatus.Discharging => "Not charging",
        AapBatteryStatus.Disconnected => "Disconnected",
        _ => "Not reported"
    };
}

public sealed record AirPodsAapSnapshot(
    bool Connected,
    string? Name,
    string? ModelNumber,
    AapCapabilities Capabilities,
    AapBattery LeftBattery,
    AapBattery RightBattery,
    AapBattery CaseBattery,
    AapEarStatus? LeftEar,
    AapEarStatus? RightEar,
    AapListeningMode? ListeningMode,
    bool? ConversationAwareness,
    byte ConversationLevel,
    bool? PersonalizedVolume,
    bool? AllowOff,
    bool? OneBudAnc,
    AapStemModes? StemModes,
    AapMicSide? MicSide,
    AapPressSpeed? PressSpeed,
    AapHoldDuration? HoldDuration,
    byte? ToneVolume,
    bool? HearingAidEnrolled,
    bool HearingAidEnabled,
    bool HasMediaAssistRecord,
    bool? MediaAssistCalls,
    bool? MediaAssistMedia,
    AapHeartRateStatus HeartRateStatus,
    byte? HeartRateBpm)
{
    public bool IsSpeaking => ConversationLevel == 0x01;

    public string WearSummary => (LeftEar, RightEar) switch
    {
        (AapEarStatus.InEar, AapEarStatus.InEar) => "Both in ear",
        (AapEarStatus.InEar, _) => "Left in ear",
        (_, AapEarStatus.InEar) => "Right in ear",
        (AapEarStatus.InCase, AapEarStatus.InCase) => "In case",
        (null, null) => "Connected",
        _ => "Out of ear"
    };
}

public sealed class AirPodsAapState
{
    private const byte NotReported = 0xFF;
    private readonly byte[] settings = CreateSettings();
    private readonly AapBattery[] batteries = new AapBattery[4];
    private byte hearingAidEnabled = NotReported;
    private byte[]? mediaAssistRecord;
    private byte primaryPod;
    private bool budRoleSeen;

    public AirPodsAapState(DeviceProfile? profile = null)
    {
        Capabilities = BaselineFor(profile);
    }

    public bool Connected { get; set; }
    public string? Name { get; set; }
    public string? ModelNumber { get; set; }
    public AapCapabilities Capabilities { get; private set; }
    public AapEarStatus? PrimaryEar { get; set; }
    public AapEarStatus? SecondaryEar { get; set; }
    public byte ConversationLevel { get; set; }
    public AapHeartRateStatus HeartRateStatus { get; set; }
    public byte? HeartRateBpm { get; set; }

    public AapBattery LeftBattery => batteries[0];
    public AapBattery RightBattery => batteries[1];
    public AapBattery CaseBattery => batteries[2];

    public AapEarStatus? LeftEar => primaryPod switch
    {
        AirPodsAapProtocol.LeftComponent => PrimaryEar,
        AirPodsAapProtocol.RightComponent => SecondaryEar,
        _ => null,
    };

    public AapEarStatus? RightEar => primaryPod switch
    {
        AirPodsAapProtocol.LeftComponent => SecondaryEar,
        AirPodsAapProtocol.RightComponent => PrimaryEar,
        _ => null,
    };

    public AapListeningMode? ListeningMode => settings[AirPodsAapProtocol.ListeningModeId] is >= 1 and <= 4 and var v ? (AapListeningMode)v : null;
    public bool? ConversationAwareness => Flag(AirPodsAapProtocol.ConversationAwarenessId);
    public bool? PersonalizedVolume => Flag(AirPodsAapProtocol.PersonalizedVolumeId);
    public bool? AllowOff => Flag(AirPodsAapProtocol.AllowOffId);
    public bool? OneBudAnc => Flag(AirPodsAapProtocol.OneBudAncId);
    public AapStemModes? StemModes => settings[AirPodsAapProtocol.StemModesId] is var v && v != NotReported ? (AapStemModes)v : null;
    public AapMicSide? MicSide => settings[AirPodsAapProtocol.MicSideId] is <= 2 and var v ? (AapMicSide)v : null;
    public AapPressSpeed? PressSpeed => settings[AirPodsAapProtocol.PressSpeedId] is <= 2 and var v ? (AapPressSpeed)v : null;
    public AapHoldDuration? HoldDuration => settings[AirPodsAapProtocol.HoldDurationId] is <= 2 and var v ? (AapHoldDuration)v : null;
    public byte? ToneVolume => settings[AirPodsAapProtocol.ToneVolumeId] is var v && v != NotReported ? Math.Min(v, (byte)100) : null;
    public bool? HearingAidEnrolled => Flag(AirPodsAapProtocol.HearingAidId);
    public bool HearingAidEnabled => hearingAidEnabled == 1 && settings[AirPodsAapProtocol.HearingAssistId] == 1;
    public byte[]? MediaAssistRecord => mediaAssistRecord;
    public bool? MediaAssistCalls => mediaAssistRecord is { } r ? r[AirPodsAapProtocol.MediaAssistCallsOffset] switch { 1 => true, 2 => false, _ => null } : null;
    public bool? MediaAssistMedia => mediaAssistRecord is { } r ? r[AirPodsAapProtocol.MediaAssistMediaOffset] switch { 1 => true, 2 => false, _ => null } : null;

    public bool Observe(AapCapabilities cap)
    {
        var updated = Capabilities | cap;
        if (updated == Capabilities) return false;
        Capabilities = updated;
        return true;
    }

    public bool SetSetting(byte id, byte value)
    {
        if (settings[id] == value) return false;
        settings[id] = value;
        return true;
    }

    public bool SetHearingAidEnabled(byte value)
    {
        if (hearingAidEnabled == value) return false;
        hearingAidEnabled = value;
        return true;
    }

    public bool SetMediaAssist(ReadOnlySpan<byte> record)
    {
        if (mediaAssistRecord is not null && record.SequenceEqual(mediaAssistRecord)) return false;
        mediaAssistRecord = record.ToArray();
        return true;
    }

    public bool SetBattery(byte component, AapBattery battery)
    {
        int idx = component switch
        {
            AirPodsAapProtocol.LeftComponent => 0,
            AirPodsAapProtocol.RightComponent => 1,
            0x08 => 2,
            AirPodsAapProtocol.HeadphoneComponent => 3,
            _ => -1,
        };
        if (idx < 0 || batteries[idx] == battery) return false;
        batteries[idx] = battery;
        return true;
    }

    public bool SetPrimaryPod(byte pod, bool fromBudRole)
    {
        if (fromBudRole) budRoleSeen = true;
        else if (budRoleSeen) return false;
        if (primaryPod == pod) return false;
        primaryPod = pod;
        return true;
    }

    public AirPodsAapSnapshot Snapshot() => new(
        Connected,
        Name,
        ModelNumber,
        Capabilities,
        LeftBattery,
        RightBattery,
        CaseBattery,
        LeftEar,
        RightEar,
        ListeningMode,
        ConversationAwareness,
        ConversationLevel,
        PersonalizedVolume,
        AllowOff,
        OneBudAnc,
        StemModes,
        MicSide,
        PressSpeed,
        HoldDuration,
        ToneVolume,
        HearingAidEnrolled,
        HearingAidEnabled,
        mediaAssistRecord is not null,
        MediaAssistCalls,
        MediaAssistMedia,
        HeartRateStatus,
        HeartRateBpm);

    private bool? Flag(byte id) => settings[id] switch { 1 => true, 2 => false, _ => null };

    private static byte[] CreateSettings()
    {
        var array = new byte[256];
        Array.Fill(array, NotReported);
        return array;
    }

    public static AapCapabilities BaselineFor(DeviceProfile? profile) => profile?.Id switch
    {
        "airpodspro1" => AapCapabilities.ListeningMode | AapCapabilities.EarDetection | AapCapabilities.OneBudAnc
            | AapCapabilities.MicSide | AapCapabilities.PressSpeed | AapCapabilities.HoldDuration | AapCapabilities.ToneVolume,
        "airpodspro2" => AapCapabilities.ListeningMode | AapCapabilities.Adaptive | AapCapabilities.EarDetection
            | AapCapabilities.ConversationAwareness | AapCapabilities.OneBudAnc | AapCapabilities.PersonalizedVolume
            | AapCapabilities.AllowOff | AapCapabilities.MicSide | AapCapabilities.PressSpeed | AapCapabilities.HoldDuration
            | AapCapabilities.ToneVolume | AapCapabilities.HearingAid | AapCapabilities.MediaAssist,
        "airpodspro3" => AapCapabilities.ListeningMode | AapCapabilities.Adaptive | AapCapabilities.EarDetection
            | AapCapabilities.ConversationAwareness | AapCapabilities.OneBudAnc | AapCapabilities.PersonalizedVolume
            | AapCapabilities.AllowOff | AapCapabilities.MicSide | AapCapabilities.PressSpeed | AapCapabilities.HoldDuration
            | AapCapabilities.ToneVolume | AapCapabilities.HearingAid | AapCapabilities.MediaAssist | AapCapabilities.HeartRate,
        _ => AapCapabilities.None,
    };
}

/// <summary>Apple Accessory Protocol (AAP over L2CAP PSM 0x1001) packet encoder and inbound parser.</summary>
public static class AirPodsAapProtocol
{
    public const byte MicSideId = 0x01;
    public const byte EarDetectionId = 0x0A;
    public const byte ListeningModeId = 0x0D;
    public const byte PressSpeedId = 0x17;
    public const byte HoldDurationId = 0x18;
    public const byte StemModesId = 0x1A;
    public const byte OneBudAncId = 0x1B;
    public const byte ToneVolumeId = 0x1F;
    public const byte PersonalizedVolumeId = 0x26;
    public const byte ConversationAwarenessId = 0x28;
    public const byte HearingAidId = 0x2C;
    public const byte AdaptiveStrengthId = 0x2E;
    public const byte HeartRateStateId = 0x30;
    public const byte HearingAssistId = 0x33;
    public const byte AllowOffId = 0x34;

    public const byte HeadphoneComponent = 0x01;
    public const byte RightComponent = 0x02;
    public const byte LeftComponent = 0x04;

    public const int MediaAssistLength = 140;
    public const int MediaAssistCallsOffset = 10;
    public const int MediaAssistMediaOffset = 11;

    public const byte HeartRateService = 0x54;
    public const byte HeartRateLegacyService = 0x13;

    private const uint Header = 0x00040004;
    private const int MaxProtoLength = 512;
    private const int MaxProtoFields = 64;
    private const int MaxProtoDepth = 4;
    private const int MaxProtoFieldNumber = 512;

    public static readonly byte[] Handshake = [0x00, 0x00, 0x04, 0x00, 0x01, 0x00, 0x02, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00];
    public static readonly byte[] FeatureFlags = [0x04, 0x00, 0x04, 0x00, 0x4D, 0x00, 0xFF, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00];
    public static byte[] RequestNotifications(bool earDetection = true) =>
        [0x04, 0x00, 0x04, 0x00, 0x0F, 0x00, 0xFF, 0xFF, earDetection ? (byte)0xFF : (byte)0xFD, 0xFF];

    public static readonly byte[] HeartRateConnectService0 = [0x00, 0x00, 0x00, 0x00, 0x01, 0x00, 0x03, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00];
    public static readonly byte[] HeartRateCapabilitiesService0 = [0x04, 0x00, 0x00, 0x00, 0x01, 0x00, 0x00];
    public static readonly byte[] HeartRateConnectService4 = [0x00, 0x00, 0x04, 0x00, 0x01, 0x00, 0x03, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00];
    public static readonly byte[] HeartRateCapabilitiesService4 = [0x04, 0x00, 0x04, 0x00, 0x01, 0x00, 0x00];
    public static readonly byte[] HeartRatePowerOn = [0x04, 0x00, 0x04, 0x00, 0x09, 0x00, 0x30, 0x01, 0x00, 0x00, 0x00];

    public static byte Bool(bool on) => on ? (byte)0x01 : (byte)0x02;

    public static bool IsValidStemModes(AapStemModes modes) =>
        (modes & ~(AapStemModes.Off | AapStemModes.NoiseCancellation | AapStemModes.Transparency | AapStemModes.Adaptive)) == 0
        && BitOperations.PopCount((uint)modes) >= 2;

    public static byte[] Setting(byte id, byte value, byte extra = 0x00) =>
        [0x04, 0x00, 0x04, 0x00, 0x09, 0x00, id, value, extra, 0x00, 0x00];

    public static byte[] ToneVolume(byte volume) => Setting(ToneVolumeId, Math.Min(volume, (byte)100), 0x50);
    public static byte[] HearingAid(bool on) => Setting(HearingAidId, 0x01, Bool(on));

    public static byte[] MediaAssist(ReadOnlySpan<byte> record, bool calls, bool media)
    {
        if (record.Length != MediaAssistLength)
            throw new ArgumentException("Invalid Media Assist record length.", nameof(record));
        byte[] packet = record.ToArray();
        packet[MediaAssistCallsOffset] = Bool(calls);
        packet[MediaAssistMediaOffset] = Bool(media);
        return packet;
    }

    public static byte[] HeartRateStream(byte sequence, byte service, uint periodUs) =>
    [
        0x04, 0x00, 0x04, 0x00, 0x17, 0x00, 0x00, 0x00, 0x10, 0x00, 0x11, 0x00,
        0x08, (byte)(sequence & 0x7F), 0x10, 0x02, 0x42, 0x0B, 0x08, service, 0x10, 0x02, 0x1A, 0x05, 0x01,
        (byte)periodUs, (byte)(periodUs >> 8), (byte)(periodUs >> 16), (byte)(periodUs >> 24),
    ];

    public static bool Apply(ReadOnlySpan<byte> p, AirPodsAapState state)
    {
        if (p.Length < 6 || BinaryPrimitives.ReadUInt32LittleEndian(p) != Header) return false;
        return (p[4] | (p[5] << 8)) switch
        {
            0x04 => p.Length >= 7 && ApplyBattery(p, state),
            0x06 => p.Length >= 8 && ApplyEar(p, state),
            0x08 => p.Length >= 7 && p[6] is 0x01 or 0x02 && state.SetPrimaryPod(p[6] == 0x01 ? LeftComponent : RightComponent, fromBudRole: true),
            0x09 => p.Length >= 8 && (ApplySetting(p, state) | state.Observe(CapabilityOf(p[6], p[7]))),
            0x17 => ApplyHeartRate(p, state),
            0x1D => p.Length >= 12 && ApplyDeviceInfo(p, state),
            0x4B => p.Length >= 10 && ApplyConversation(p[9], state),
            0x53 => IsMediaAssistRecord(p) && (state.SetMediaAssist(p) | state.Observe(AapCapabilities.MediaAssist)),
            _ => false,
        };
    }

    public static bool ApplySetting(ReadOnlySpan<byte> p, AirPodsAapState state)
    {
        if (p.Length < 8) return false;
        byte id = p[6];
        byte value = p[7];
        return id switch
        {
            HearingAidId when p.Length >= 9 => state.SetSetting(id, value) | state.SetHearingAidEnabled(p[8]),
            MicSideId or EarDetectionId or ListeningModeId or PressSpeedId or HoldDurationId or OneBudAncId
                or ToneVolumeId or PersonalizedVolumeId or ConversationAwarenessId or HearingAssistId
                or AllowOffId or StemModesId => state.SetSetting(id, value),
            _ => false,
        };
    }

    private static bool ApplyConversation(byte level, AirPodsAapState state)
    {
        if (state.ConversationLevel == level) return false;
        state.ConversationLevel = level;
        return true;
    }

    private static bool ApplyBattery(ReadOnlySpan<byte> p, AirPodsAapState state)
    {
        bool changed = false;
        byte firstPod = 0;
        int count = p[6];
        for (int i = 0; i < count; i++)
        {
            int offset = 7 + (i * 5);
            if (offset + 4 >= p.Length) break;
            byte level = p[offset + 2];
            AapBattery battery = level == 0xFF
                ? default
                : p[offset + 3] switch
                {
                    0x04 => new AapBattery(null, AapBatteryStatus.Disconnected),
                    0x01 or 0x05 => new AapBattery(Math.Min(level, (byte)100), AapBatteryStatus.Charging),
                    0x02 => new AapBattery(Math.Min(level, (byte)100), AapBatteryStatus.Discharging),
                    _ => new AapBattery(Math.Min(level, (byte)100), AapBatteryStatus.Unknown),
                };
            changed |= state.SetBattery(p[offset], battery);
            if (firstPod == 0 && p[offset] is LeftComponent or RightComponent or HeadphoneComponent)
                firstPod = p[offset];
        }
        if (firstPod != 0) changed |= state.SetPrimaryPod(firstPod, fromBudRole: false);
        return changed;
    }

    private static bool ApplyEar(ReadOnlySpan<byte> p, AirPodsAapState state)
    {
        var primary = DecodeEar(p[6], state.PrimaryEar);
        var secondary = DecodeEar(p[7], state.SecondaryEar);
        if (primary == state.PrimaryEar && secondary == state.SecondaryEar) return false;
        state.PrimaryEar = primary;
        state.SecondaryEar = secondary;
        return true;
    }

    private static AapEarStatus? DecodeEar(byte value, AapEarStatus? previous) => value switch
    {
        0x00 => AapEarStatus.InEar,
        0x01 => AapEarStatus.OutOfEar,
        0x02 => AapEarStatus.InCase,
        0x03 => AapEarStatus.Disconnected,
        0x04 => previous,
        _ => AapEarStatus.Unknown,
    };

    private static bool ApplyDeviceInfo(ReadOnlySpan<byte> p, AirPodsAapState state)
    {
        var rest = p[11..];
        string name = NextNullTerminated(ref rest);
        string model = NextNullTerminated(ref rest);
        if (name == state.Name && model == state.ModelNumber) return false;
        state.Name = name;
        state.ModelNumber = model;
        return true;
    }

    private static string NextNullTerminated(ref ReadOnlySpan<byte> span)
    {
        int end = span.IndexOf((byte)0);
        if (end < 0) { span = default; return ""; }
        string value = Encoding.UTF8.GetString(span[..end]);
        span = span[(end + 1)..];
        return value;
    }

    private static bool IsMediaAssistRecord(ReadOnlySpan<byte> p) =>
        p.Length == MediaAssistLength && p[6] == 0x84 && p[7] == 0x00 && p[8] == 0x02
        && p[9] <= 2 && p[MediaAssistCallsOffset] <= 2 && p[MediaAssistMediaOffset] <= 2;

    private static AapCapabilities CapabilityOf(byte id, byte value) => id switch
    {
        ListeningModeId when value == (byte)AapListeningMode.Adaptive => AapCapabilities.ListeningMode | AapCapabilities.Adaptive,
        ListeningModeId => AapCapabilities.ListeningMode,
        AdaptiveStrengthId => AapCapabilities.Adaptive,
        EarDetectionId => AapCapabilities.EarDetection,
        ConversationAwarenessId => AapCapabilities.ConversationAwareness,
        OneBudAncId => AapCapabilities.OneBudAnc,
        PersonalizedVolumeId => AapCapabilities.PersonalizedVolume,
        AllowOffId => AapCapabilities.AllowOff,
        MicSideId => AapCapabilities.MicSide,
        PressSpeedId => AapCapabilities.PressSpeed,
        HoldDurationId => AapCapabilities.HoldDuration,
        ToneVolumeId => AapCapabilities.ToneVolume,
        HearingAidId => AapCapabilities.HearingAid,
        HeartRateStateId => AapCapabilities.HeartRate,
        _ => AapCapabilities.None,
    };

    private static bool ApplyHeartRate(ReadOnlySpan<byte> p, AirPodsAapState state)
    {
        if (!TryParseHeartRate(p, out byte bpm)) return false;
        bool changed = state.Observe(AapCapabilities.HeartRate);
        if (state.HeartRateBpm != bpm || state.HeartRateStatus != AapHeartRateStatus.Streaming)
        {
            state.HeartRateBpm = bpm;
            state.HeartRateStatus = AapHeartRateStatus.Streaming;
            changed = true;
        }
        return changed;
    }

    public static bool TryParseHeartRate(ReadOnlySpan<byte> p, out byte bpm)
    {
        bpm = 0;
        if (p.Length < 14 || BinaryPrimitives.ReadUInt32LittleEndian(p) != Header || p[4] != 0x17 || p[5] != 0x00)
            return false;
        return FindHeartRateCommand(p[12..], 0, out bpm);
    }

    private static bool FindHeartRateCommand(ReadOnlySpan<byte> data, int depth, out byte bpm)
    {
        bpm = 0;
        if (depth > MaxProtoDepth || !IsProtoMessage(data)) return false;
        int pos = 0;
        while (ReadProtoField(data, ref pos, out int number, out int wire, out ulong service, out _))
        {
            if (number == 1 && wire == 0)
            {
                if (service is 19 or 20 or 84)
                {
                    int inner = 0;
                    while (ReadProtoField(data, ref inner, out int n, out int w, out _, out ReadOnlySpan<byte> payload))
                    {
                        if (n == 3 && w == 2 && FindHeartRatePayload(payload, 0, out bpm))
                            return true;
                    }
                }
                break;
            }
        }
        pos = 0;
        while (ReadProtoField(data, ref pos, out _, out int wire, out _, out ReadOnlySpan<byte> bytes))
        {
            if (wire == 2 && FindHeartRateCommand(bytes, depth + 1, out bpm))
                return true;
        }
        return false;
    }

    private static bool FindHeartRatePayload(ReadOnlySpan<byte> data, int depth, out byte bpm)
    {
        if (data.Length == 18 && IsHeartRateReading(data, out bpm)) return true;
        bpm = 0;
        if (depth >= MaxProtoDepth || !IsProtoMessage(data)) return false;
        int pos = 0;
        while (ReadProtoField(data, ref pos, out _, out int wire, out _, out ReadOnlySpan<byte> bytes))
        {
            if (wire == 2 && FindHeartRatePayload(bytes, depth + 1, out bpm)) return true;
        }
        return false;
    }

    private static bool IsHeartRateReading(ReadOnlySpan<byte> data, out byte bpm)
    {
        bpm = data[1];
        byte confidence = data[2];
        if (bpm is < 30 or > 220 || confidence < 0x80) return false;
        byte a = data[15], b = data[16], c = data[17];
        return (a == 0x10 && b == 0x00 && c is 0x00 or 0x80)
            || (a == 0x20 && b == 0x00 && c == 0x00)
            || (a == 0x20 && b == 0x80 && c == 0x00)
            || (a == 0x20 && b == 0x02 && c == 0x80)
            || (a == 0x20 && b == 0x82 && c == 0x80);
    }

    private static bool IsProtoMessage(ReadOnlySpan<byte> data)
    {
        if (data.Length > MaxProtoLength) return false;
        int pos = 0, fields = 0;
        while (pos < data.Length)
        {
            if (fields++ >= MaxProtoFields || !ReadProtoField(data, ref pos, out _, out _, out _, out _))
                return false;
        }
        return true;
    }

    private static bool ReadProtoField(ReadOnlySpan<byte> data, ref int pos, out int number, out int wire, out ulong scalar, out ReadOnlySpan<byte> bytes)
    {
        number = 0; wire = 0; scalar = 0; bytes = default;
        if (pos >= data.Length || !ReadVarint(data, ref pos, out ulong key)) return false;
        number = (int)Math.Min(key >> 3, int.MaxValue);
        wire = (int)(key & 7);
        if (number is 0 or > MaxProtoFieldNumber) return false;
        switch (wire)
        {
            case 0: return ReadVarint(data, ref pos, out scalar);
            case 2:
                if (!ReadVarint(data, ref pos, out ulong length) || length > (ulong)(data.Length - pos)) return false;
                bytes = data.Slice(pos, (int)length);
                pos += (int)length;
                return true;
            case 1 or 5:
                int size = wire == 1 ? 8 : 4;
                if (data.Length - pos < size) return false;
                bytes = data.Slice(pos, size);
                pos += size;
                return true;
            default: return false;
        }
    }

    private static bool ReadVarint(ReadOnlySpan<byte> data, ref int pos, out ulong value)
    {
        value = 0;
        for (int shift = 0; pos < data.Length && shift < 64; shift += 7)
        {
            byte current = data[pos++];
            if (shift == 63 && current > 1) return false;
            value |= (ulong)(current & 0x7F) << shift;
            if ((current & 0x80) == 0) return true;
        }
        return false;
    }
}
