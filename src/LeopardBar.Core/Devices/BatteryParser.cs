using System.Text.Json;
using LeopardBar.Core.State;

namespace LeopardBar.Core.Devices;

/// <summary>One device from BatteryHub's <c>--json</c> array (also what battery-core returns).</summary>
public sealed record BatteryHubDevice(
    string Key,
    string Name,
    string Via,
    string Kind,
    int Percent,
    string Level,
    bool Charging,
    bool Asleep,
    bool Connected,
    int GraceSec);

public static class BatteryParser
{
    public static List<BatteryHubDevice> Parse(string json)
    {
        using JsonDocument doc = JsonDocument.Parse(json);
        var list = new List<BatteryHubDevice>();
        foreach (JsonElement d in doc.RootElement.EnumerateArray())
        {
            list.Add(new BatteryHubDevice(
                Str(d, "key"),
                Str(d, "name"),
                Str(d, "via"),
                Str(d, "kind"),
                d.TryGetProperty("percent", out JsonElement p) && p.TryGetInt32(out int pct) ? pct : -1,
                Str(d, "level"),
                Bool(d, "charging"),
                Bool(d, "asleep"),
                !d.TryGetProperty("connected", out JsonElement c) || c.ValueKind != JsonValueKind.False,
                d.TryGetProperty("graceSec", out JsonElement g) && g.TryGetInt32(out int grace) ? grace : 0));
        }

        return list;
    }

    public static PeripheralKind KindOf(string kind) => kind switch
    {
        "mouse" => PeripheralKind.Mouse,
        "keyboard" => PeripheralKind.Keyboard,
        "headset" => PeripheralKind.Headset,
        "gamepad" => PeripheralKind.Gamepad,
        "phone" => PeripheralKind.Phone,
        _ => PeripheralKind.Other,
    };

    private static string Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? string.Empty : string.Empty;

    private static bool Bool(JsonElement e, string name) =>
        e.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.True;
}

/// <summary>
/// Turns successive battery polls into stable device entries. A sleeping device (or one whose receiver answered
/// without a level, like the Incott 8K receiver between pushed reports) keeps its last known percent and timestamp
/// for its grace period; devices reported as disconnected, or missing past their grace, disappear.
/// </summary>
public sealed class BatteryTracker
{
    private readonly Dictionary<string, DeviceBattery> _known = new(StringComparer.Ordinal);
    private readonly Dictionary<string, TimeSpan> _grace = new(StringComparer.Ordinal);

    /// <summary>
    /// Starts from levels saved by an earlier run, so a device that is asleep when the agent starts keeps showing its
    /// last level instead of nothing. A seeded device that the next poll does not list goes away after its grace.
    /// </summary>
    public void Seed(IEnumerable<DeviceBattery> devices)
    {
        ArgumentNullException.ThrowIfNull(devices);
        foreach (DeviceBattery d in devices)
        {
            _known[d.Key] = d with { Asleep = true };
        }
    }

    public IReadOnlyList<DeviceBattery> Update(IReadOnlyList<BatteryHubDevice> poll, DateTimeOffset now, IReadOnlyDictionary<string, string>? renames = null)
    {
        ArgumentNullException.ThrowIfNull(poll);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (BatteryHubDevice d in poll)
        {
            if (!d.Connected)
            {
                _known.Remove(d.Key);
                continue;
            }

            seen.Add(d.Key);
            _grace[d.Key] = TimeSpan.FromSeconds(Math.Max(d.GraceSec, 120));
            _known.TryGetValue(d.Key, out DeviceBattery? previous);
            bool hasLevel = d.Percent is >= 0 and <= 100;
            string name = renames is not null && renames.TryGetValue(d.Key, out string? alias) ? alias : d.Name;
            _known[d.Key] = new DeviceBattery
            {
                Key = d.Key,
                Name = name,
                Kind = BatteryParser.KindOf(d.Kind),
                Percent = hasLevel ? d.Percent : previous?.Percent,
                Charging = hasLevel ? d.Charging : previous?.Charging ?? false,
                Asleep = d.Asleep || !hasLevel,
                Via = d.Via,
                UpdatedAt = hasLevel ? now : previous?.UpdatedAt ?? default,
                Source = "batteryhub",
            };
        }

        foreach (string key in _known.Keys.Where(k => !seen.Contains(k)).ToList())
        {
            DeviceBattery last = _known[key];
            if (now - last.UpdatedAt > _grace.GetValueOrDefault(key, TimeSpan.FromMinutes(2)))
            {
                _known.Remove(key);
            }
            else if (!last.Asleep)
            {
                _known[key] = last with { Asleep = true };
            }
        }

        return [.. _known.Values.OrderBy(d => d.Kind).ThenBy(d => d.Name, StringComparer.Ordinal)];
    }
}
