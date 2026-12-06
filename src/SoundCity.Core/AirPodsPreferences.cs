using System.Text.Json;

namespace SoundCity.Core;

public sealed record AirPodsFeatureSettings(
    bool AutoPauseOnRemoval = true,
    bool OneAirPodPlayback = false,
    bool LowLatencyKeepAlive = false,
    bool CaseOpenPopup = true);

/// <summary>Persisted local preferences for driver-free AirPods Windows features.</summary>
public sealed class AirPodsPreferences(string file)
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public AirPodsFeatureSettings Read()
    {
        if (!File.Exists(file)) return new();
        try
        {
            return JsonSerializer.Deserialize<AirPodsFeatureSettings>(File.ReadAllText(file)) ?? new();
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return new();
        }
    }

    public void Save(AirPodsFeatureSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file))!);
        var tmp = file + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(settings, JsonOptions));
        File.Move(tmp, file, true);
    }
}
