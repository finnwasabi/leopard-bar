using LeopardBar.Core.Devices;

namespace LeopardBar.Core.State;

/// <summary>Pure rules that combine raw source data into <see cref="AppState"/> parts.</summary>
public static class StateRules
{
    /// <summary>
    /// True when a media session's title belongs to a site the user hides. Browsers report every tab as the same app
    /// (Chrome), and sites without media metadata report the page title, so "Facebook", "(3) Facebook" (unread count)
    /// and "Watch | Facebook" all match "Facebook". Matching ignores case.
    /// </summary>
    public static bool IsIgnoredTitle(string? title, IReadOnlyCollection<string> words)
    {
        ArgumentNullException.ThrowIfNull(words);
        if (string.IsNullOrWhiteSpace(title) || words.Count == 0)
        {
            return false;
        }

        string t = title.Trim();
        if (t.StartsWith('(') && t.IndexOf(')', StringComparison.Ordinal) is var close and > 1
            && t[1..close].All(char.IsAsciiDigit))
        {
            t = t[(close + 1)..].TrimStart();
        }

        foreach (string raw in words)
        {
            string w = raw.Trim();
            if (w.Length == 0)
            {
                continue;
            }

            if (t.Equals(w, StringComparison.OrdinalIgnoreCase)
                || t.EndsWith("| " + w, StringComparison.OrdinalIgnoreCase)
                || t.EndsWith("- " + w, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Picks the session to show: the system's current session if it plays, else any playing session (latest timeline
    /// update first), else the current session even if paused, else the latest paused one.
    /// </summary>
    public static NowPlaying? PickMedia(IReadOnlyList<NowPlaying> sessions, string? currentAppId)
    {
        ArgumentNullException.ThrowIfNull(sessions);
        if (sessions.Count == 0)
        {
            return null;
        }

        NowPlaying? current = currentAppId is null ? null : sessions.FirstOrDefault(s => s.AppId == currentAppId);
        if (current is { IsPlaying: true })
        {
            return current;
        }

        NowPlaying? playing = sessions.Where(s => s.IsPlaying).OrderByDescending(s => s.PositionAt).FirstOrDefault();
        return playing ?? current ?? sessions.OrderByDescending(s => s.PositionAt).First();
    }

    /// <summary>Converts DSX's controller list into battery entries.</summary>
    public static IEnumerable<DeviceBattery> FromDsx(IEnumerable<DsxDevice> devices, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(devices);
        foreach (DsxDevice d in devices)
        {
            string power = d.PowerState.ToUpperInvariant();
            yield return new DeviceBattery
            {
                Key = "dsx:" + d.Mac.ToUpperInvariant(),
                Name = d.Name.Length > 0 ? d.Name : d.DeviceType,
                Kind = PeripheralKind.Gamepad,
                Percent = d.BatteryPercent,
                Charging = power.Contains("CHARGING", StringComparison.Ordinal) && !power.Contains("DISCHARGING", StringComparison.Ordinal),
                Via = Link(d.ConnectionType),
                UpdatedAt = now,
                Source = "dsx",
            };
        }
    }

    /// <summary>A PlayStation pad as BatteryHub reads it: while DSX runs, that is DSX's virtual pad.</summary>
    public static bool IsPlayStationPad(DeviceBattery d) =>
        d.Kind == PeripheralKind.Gamepad && d.Key.StartsWith("ps:", StringComparison.OrdinalIgnoreCase);

    /// <summary>DSX's connection ("bluetooth", "usb", or the pipe's "BLUETOOTH") in the words BatteryHub uses.</summary>
    private static string Link(string connection) => connection.ToUpperInvariant() switch
    {
        "" => string.Empty,
        "USB" => "USB cable",
        "BT" or "BLUETOOTH" => "Bluetooth",
        _ => char.ToUpperInvariant(connection[0]) + connection[1..].ToLowerInvariant(),
    };

    /// <summary>
    /// Merges BatteryHub and DSX devices. While DSX runs it hides the physical PlayStation pads (HidHide) and shows games a
    /// virtual one that BatteryHub reads as a pad on a USB cable at 100 % and charging (DSX emulates a wired pad for
    /// haptics). So while DSX runs, BatteryHub's PlayStation pads are dropped and DSX's own entries (the physical pads,
    /// with their real battery and link) stand in. Other gamepads BatteryHub reads stay.
    /// </summary>
    public static ValueList<DeviceBattery> MergeDevices(IReadOnlyList<DeviceBattery> batteryHub, IReadOnlyList<DeviceBattery> dsx, bool dsxRunning = false)
    {
        ArgumentNullException.ThrowIfNull(batteryHub);
        ArgumentNullException.ThrowIfNull(dsx);
        IEnumerable<DeviceBattery> hub = dsxRunning || dsx.Count > 0
            ? batteryHub.Where(d => !IsPlayStationPad(d))
            : batteryHub;
        return new ValueList<DeviceBattery>(hub.Concat(dsx).OrderBy(d => d.Kind).ThenBy(d => d.Name, StringComparer.Ordinal));
    }
}
