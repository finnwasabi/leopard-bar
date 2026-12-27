using System.Globalization;
using System.Text.Json;

namespace LeopardBar.Core.Devices;

/// <summary>One controller as DSX reports it through <c>/listDevices</c>.</summary>
public sealed record DsxDevice(
    string Mac,
    string ActiveProfile,
    string PowerState,
    string BatteryLevel,
    string ConnectionType,
    string DeviceType,
    string Name)
{
    /// <summary>Battery percent when DSX reports a number (for example "80" or "80%"), otherwise null.</summary>
    public int? BatteryPercent =>
        int.TryParse(BatteryLevel.Trim().TrimEnd('%').Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int p)
        && p is >= 0 and <= 100 ? p : null;
}

/// <summary>
/// Parses the text DSX returns for <c>/listDevices</c> over its <c>DSX_Pipe</c> named pipe: one line per controller with
/// fields separated by " - " (MAC, profile, power state, battery, connection, device type, alias). The alias is the last
/// field and may itself contain " - ". The pipe sends no header line (DSX_Console adds one for display); any line without
/// seven fields, such as "No devices connected.", is ignored.
/// Measured on DSX 3.2 (23/11/2026): "AA:BB:.. - Player One - Discharging - 40 - BLUETOOTH - DUALSENSE - Pad One".
/// </summary>
public static class DsxParser
{
    private static readonly string[] Separator = [" - "];

    public static List<DsxDevice> ParseListDevices(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var list = new List<DsxDevice>();
        string[] lines = text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        foreach (string raw in lines)
        {
            string[] f = raw.Trim().Split(Separator, 7, StringSplitOptions.None);
            if (f.Length == 7)
            {
                list.Add(new DsxDevice(f[0], f[1], f[2], f[3], f[4], f[5], f[6]));
            }
        }

        return list;
    }

    /// <summary>
    /// Parses <c>DSX_Console list devices --json</c> from DSX 3.2.0.11 and later, which dropped <c>DSX_Pipe</c>:
    /// <c>{ "success": true, "controllers": [ { "id", "name", "alias", "model", "family", "connection", "activeProfile",
    /// "virtualDevice", "batteryPercent": 40, "power": "discharging" } ] }</c> (camelCase names and enum values, measured on
    /// 3.2.0.11 on 28/11/2026; "batteryPercent" is missing until the pad first reports it). Older field names ("battery",
    /// "profile") are read too. <c>id</c> is the controller MAC, the same value the old pipe gave, so device keys and the
    /// user's renames carry over. These are the physical pads: "connection" is the real link even when DSX shows games a
    /// virtual pad that looks wired.
    /// Returns null when DSX reports <c>success: false</c>.
    /// </summary>
    public static List<DsxDevice>? ParseConsoleJson(string json)
    {
        ArgumentNullException.ThrowIfNull(json);
        using var doc = JsonDocument.Parse(json);
        JsonElement root = doc.RootElement;
        if (!root.TryGetProperty("success", out JsonElement ok) || ok.ValueKind != JsonValueKind.True)
        {
            return null;
        }

        var list = new List<DsxDevice>();
        if (!root.TryGetProperty("controllers", out JsonElement controllers) || controllers.ValueKind != JsonValueKind.Array)
        {
            return list;
        }

        foreach (JsonElement c in controllers.EnumerateArray())
        {
            string id = Text(c, "id");
            if (id.Length == 0)
            {
                continue;
            }

            string alias = Text(c, "alias");
            string family = Text(c, "family");
            list.Add(new DsxDevice(id, First(c, "activeProfile", "profile"), Text(c, "power"), First(c, "batteryPercent", "battery"), Text(c, "connection"),
                family.Length > 0 ? family : Text(c, "model"), alias.Length > 0 ? alias : Text(c, "name")));
        }

        return list;
    }

    private static string First(JsonElement e, string name, string legacy) =>
        Text(e, name) is { Length: > 0 } value ? value : Text(e, legacy);

    private static string Text(JsonElement e, string name) =>
        e.TryGetProperty(name, out JsonElement v)
            ? v.ValueKind switch
            {
                JsonValueKind.String => v.GetString() ?? string.Empty,
                JsonValueKind.Number => v.GetRawText(),
                _ => string.Empty,
            }
            : string.Empty;
}
