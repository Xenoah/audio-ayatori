using System.Text.Json;
using System.Text.Json.Serialization;
using AudioAyatori.Core.Models;

namespace AudioAyatori.Core.Serialization;

/// <summary>
/// Stable JSON serialization defaults for profile persistence.
/// </summary>
public static class AudioProfileJson
{
    public static string Serialize(AudioProfile profile, bool writeIndented = true)
    {
        ArgumentNullException.ThrowIfNull(profile);
        return JsonSerializer.Serialize(profile, CreateOptions(writeIndented));
    }

    public static AudioProfile Deserialize(string json)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(json);

        return JsonSerializer.Deserialize<AudioProfile>(json, CreateOptions(false)) ??
            throw new JsonException("The JSON did not contain an audio profile.");
    }

    public static JsonSerializerOptions CreateOptions(bool writeIndented = false)
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            PropertyNameCaseInsensitive = true,
            WriteIndented = writeIndented,
        };
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
        return options;
    }
}
