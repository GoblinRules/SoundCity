// Adapted from FPNDev/wpods (GPL-3.0, commit 30dc36d) for SoundCity (GPL-3.0), December 2026.
// Modified: SoundCity namespace, pipe names, and focused AAP + status contract.

namespace SoundCity.AirPodsService;

/// <summary>
/// Local-only, message-mode named pipe contract between SoundCityAirPodsService (LocalSystem) and SoundCity.App.
/// ACL'd to SYSTEM, Administrators, and interactive users; integers are little-endian.
/// </summary>
internal static class Protocol
{
    public const string AapPipe = "SoundCity.AirPods.Aap";
    public const string StatusPipe = "SoundCity.AirPods.Service";

    public const byte AapData = 0x00;
    public const byte AapEnded = 0x01;
    public const byte AapOpenResult = 0x02;
    public const byte AapCallAudio = 0x03;
    public const byte VoiceState = 0x04;
    public const byte VoiceData = 0x05;
    public const byte VoiceControl = 0xF1;
    public const byte VoiceDownlink = 0xF2;
    public const byte VoiceSilence = 0xF3;
    public const byte Status = 0x20;
    public const byte Retry = 0x21;

    public const int MaxAapPacket = 1691;

    public const int ErrorTimeout = 121;
    public const int ErrorBusy = 170;
    public const int ErrorNotConnected = 1167;
    public const int ErrorRefused = 1225;
}

internal enum ServiceState : byte
{
    Starting = 0,
    Running = 1,
    Native = 2,
    Unsupported = 3,
}
