using System.Text.Json;

namespace LeopardBar.Core.Audio;

public sealed record SonarRedirection(string Channel, string DeviceId, bool IsRunning);

public sealed record SonarDevice(string Id, string FriendlyName, string DataFlow, string Role);

/// <summary>Parsers for the SteelSeries Sonar local web API responses.</summary>
public static class SonarParser
{
    /// <summary>Parses <c>GET /classicRedirections</c> or <c>GET /streamRedirections</c>.</summary>
    public static List<SonarRedirection> ParseRedirections(string json)
    {
        using JsonDocument doc = JsonDocument.Parse(json);
        var list = new List<SonarRedirection>();
        foreach (JsonElement e in doc.RootElement.EnumerateArray())
        {
            list.Add(new SonarRedirection(
                Str(e, "id"),
                Str(e, "deviceId"),
                e.TryGetProperty("isRunning", out JsonElement r) && r.ValueKind == JsonValueKind.True));
        }

        return list;
    }

    /// <summary>Parses <c>GET /audioDevices</c>.</summary>
    public static List<SonarDevice> ParseDevices(string json)
    {
        using JsonDocument doc = JsonDocument.Parse(json);
        var list = new List<SonarDevice>();
        foreach (JsonElement e in doc.RootElement.EnumerateArray())
        {
            list.Add(new SonarDevice(Str(e, "id"), Str(e, "friendlyName"), Str(e, "dataFlow"), Str(e, "role")));
        }

        return list;
    }

    /// <summary>Reads <c>subApps.sonar.metadata.webServerAddress</c> from <c>GET /subApps</c> on the GG engine.</summary>
    public static string? ParseWebServerAddress(string json)
    {
        using JsonDocument doc = JsonDocument.Parse(json);
        return doc.RootElement.TryGetProperty("subApps", out JsonElement apps)
            && apps.TryGetProperty("sonar", out JsonElement sonar)
            && sonar.TryGetProperty("metadata", out JsonElement meta)
            && meta.TryGetProperty("webServerAddress", out JsonElement addr)
            ? addr.GetString()
            : null;
    }

    /// <summary>
    /// The output the user picked in Sonar: the device behind the <c>media</c> channel, else <c>game</c>,
    /// else the first channel that is not the microphone.
    /// </summary>
    public static SonarDevice? ActiveOutput(IReadOnlyList<SonarRedirection> redirections, IReadOnlyList<SonarDevice> devices)
    {
        ArgumentNullException.ThrowIfNull(redirections);
        ArgumentNullException.ThrowIfNull(devices);
        SonarRedirection? pick = redirections.FirstOrDefault(r => r.Channel == "media")
            ?? redirections.FirstOrDefault(r => r.Channel == "game")
            ?? redirections.FirstOrDefault(r => r.Channel != "mic");
        return pick is null ? null : devices.FirstOrDefault(d => string.Equals(d.Id, pick.DeviceId, StringComparison.OrdinalIgnoreCase));
    }

    private static string Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? string.Empty : string.Empty;
}
