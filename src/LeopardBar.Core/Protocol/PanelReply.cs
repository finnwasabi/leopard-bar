using System.Globalization;
using System.Text.Json;

namespace LeopardBar.Core.Protocol;

/// <summary>Panel geometry and firmware as reported by getInfo (0x06).</summary>
public sealed record PanelInfo(int Width, int Height, int Angle, string Version, string Model, int Brightness)
{
    /// <summary>Firmware newer than 2.8 expects the length-prefixed image frame.</summary>
    public bool UsesLengthHeader =>
        double.TryParse(Version, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) && v > 2.8;
}

public static class PanelReply
{
    /// <summary>
    /// Tries to take one reply frame (<c>55 AA | len u16 LE | op | JSON | sum16</c>) from the front of <paramref name="buffer"/>.
    /// Returns false when more bytes are needed; <paramref name="consumed"/> then counts leading garbage that can be dropped.
    /// </summary>
    public static bool TryTake(ReadOnlySpan<byte> buffer, out int consumed, out byte op, out string json)
    {
        consumed = 0;
        op = 0;
        json = string.Empty;
        int start = 0;
        while (start + 1 < buffer.Length && !(buffer[start] == ControlFrame.Magic0 && buffer[start + 1] == ControlFrame.Magic1))
        {
            start++;
        }

        if (start + 4 > buffer.Length)
        {
            consumed = start;
            return false;
        }

        int length = buffer[start + 2] | (buffer[start + 3] << 8);
        if (length < ControlFrame.Overhead)
        {
            consumed = start + 2;
            return false;
        }

        if (start + length > buffer.Length)
        {
            consumed = start;
            return false;
        }

        op = buffer[start + 4];
        json = System.Text.Encoding.UTF8.GetString(buffer.Slice(start + 5, length - ControlFrame.Overhead));
        consumed = start + length;
        return true;
    }

    public static PanelInfo? ParseInfo(string json)
    {
        try
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            JsonElement d = doc.RootElement.TryGetProperty("data", out JsonElement data) && data.ValueKind == JsonValueKind.Object
                ? data
                : doc.RootElement;
            if (!TryInt(d, "width", out int w) || !TryInt(d, "height", out int h))
            {
                return null;
            }

            TryInt(d, "angle", out int angle);
            TryInt(d, "brightness", out int brightness);
            return new PanelInfo(w, h, angle, Str(d, "version"), Str(d, "model"), brightness);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static bool TryInt(JsonElement e, string name, out int value)
    {
        value = 0;
        if (!e.TryGetProperty(name, out JsonElement v))
        {
            return false;
        }

        return v.ValueKind switch
        {
            JsonValueKind.Number => v.TryGetInt32(out value),
            JsonValueKind.String => int.TryParse(v.GetString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out value),
            _ => false,
        };
    }

    private static string Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out JsonElement v)
            ? (v.ValueKind == JsonValueKind.String ? v.GetString() ?? string.Empty : v.ToString())
            : string.Empty;
}
