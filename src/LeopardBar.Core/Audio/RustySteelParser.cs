using System.Text.Json;

namespace LeopardBar.Core.Audio;

/// <summary>Parser for the <c>status</c> answer of RustySteel (one JSON object per line on its named pipe).</summary>
public static class RustySteelParser
{
    private const int Game = 1;
    private const int Media = 4;

    /// <summary>
    /// The endpoint id the user hears media on: the device of the media channel, else of the game channel, else the main
    /// output. Null when RustySteel plays nothing itself (its sound is off, or there is no device).
    /// </summary>
    /// <exception cref="JsonException">The line is not a status answer.</exception>
    public static string? ActiveOutput(ReadOnlyMemory<byte> line)
    {
        using JsonDocument doc = JsonDocument.Parse(line);
        if (doc.RootElement.ValueKind != JsonValueKind.Object
            || !doc.RootElement.TryGetProperty("status", out JsonElement status) || status.ValueKind != JsonValueKind.Object)
        {
            throw new JsonException("not a status answer");
        }

        if (!status.TryGetProperty("sound", out JsonElement sound) || sound.ValueKind != JsonValueKind.Object)
        {
            return null;
        }

        string? game = null;
        if (sound.TryGetProperty("outputs", out JsonElement outputs) && outputs.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement pair in outputs.EnumerateArray())
            {
                if (pair.ValueKind != JsonValueKind.Array || pair.GetArrayLength() < 2
                    || pair[0].ValueKind != JsonValueKind.Number || !pair[0].TryGetInt32(out int channel) || Id(pair[1]) is not { } id)
                {
                    continue;
                }

                if (channel == Media)
                {
                    return id;
                }

                if (channel == Game)
                {
                    game = id;
                }
            }
        }

        return game ?? (sound.TryGetProperty("output", out JsonElement main) ? Id(main) : null);
    }

    private static string? Id(JsonElement e) => e.ValueKind == JsonValueKind.String && e.GetString() is { Length: > 0 } id ? id : null;
}
