using System.Globalization;

namespace LeopardBar.Core.Side;

/// <summary>One picture of the side column; <see cref="Image"/> is null when the command sent none.</summary>
public sealed record SideTile(string Id, string Label, DateTimeOffset? Time, byte[]? Image);

/// <summary>
/// What the side column draws: the newest good feed, the newest forecast, and how the last fetch went. Immutable; the
/// feed publishes a new instance with a higher <see cref="Version"/> on every change.
/// </summary>
public sealed record SideState
{
    public int Version { get; init; }

    /// <summary>What the feed is called in messages, for example the name of a server.</summary>
    public string Name { get; init; } = "feed";

    /// <summary>False when the column has no command: clock and weather only.</summary>
    public bool HasCommand { get; init; }

    /// <summary>When the command last succeeded (local clock), null before the first time.</summary>
    public DateTimeOffset? LastSuccess { get; init; }

    /// <summary>Why the last run failed, null when it succeeded.</summary>
    public string? LastError { get; init; }

    public string? Status { get; init; }

    public bool Alert { get; init; }

    public IReadOnlyList<SideTile> Tiles { get; init; } = [];

    public WeatherJson? Weather { get; init; }

    public DateTimeOffset? WeatherAt { get; init; }
}

/// <summary>The bottom line of the side column: quiet when all is well, red with the reason when not.</summary>
public sealed record SideLine(string Text, bool Alert);

public static class SideRules
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    /// <summary>No good answer for this long: the numbers on the line can no longer be trusted.</summary>
    public static readonly TimeSpan StaleAfter = TimeSpan.FromMinutes(5);

    /// <summary>A forecast older than this is not shown.</summary>
    public static readonly TimeSpan WeatherMaxAge = TimeSpan.FromHours(3);

    /// <summary>Null: nothing to say (no command, or a command that sends no status).</summary>
    public static SideLine? Line(SideState state, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (!state.HasCommand)
        {
            return null;
        }

        if (state.LastSuccess is not { } ok)
        {
            return state.LastError is null ? new SideLine(state.Name + ": connecting", false) : new SideLine($"{state.Name} unreachable: {state.LastError}", true);
        }

        string status = state.Status?.Trim() ?? string.Empty;
        if (now - ok > StaleAfter)
        {
            string stale = $"{state.Name} unreachable since {ok.ToLocalTime().ToString("HH:mm", Inv)}";
            return new SideLine(status.Length == 0 ? stale : stale + " · " + status, true);
        }

        return status.Length == 0 ? null : new SideLine(status, state.Alert);
    }

    /// <summary>"14:05" for today, "Sat 21:40" for earlier days.</summary>
    public static string TileTime(DateTimeOffset time, DateTimeOffset now)
    {
        DateTimeOffset local = time.ToLocalTime();
        return local.Date == now.ToLocalTime().Date
            ? local.ToString("HH:mm", Inv)
            : local.ToString("ddd HH:mm", Inv);
    }

    public static string LabelText(string label) => string.IsNullOrEmpty(label) ? string.Empty : char.ToUpperInvariant(label[0]) + label[1..];
}

public enum WeatherKind
{
    Clear,
    PartlyCloudy,
    Cloudy,
    Fog,
    Drizzle,
    Rain,
    Snow,
    Thunder,
}

public static class WeatherCodes
{
    /// <summary>WMO weather interpretation codes as Open-Meteo reports them.</summary>
    public static WeatherKind Kind(int code) => code switch
    {
        0 => WeatherKind.Clear,
        1 or 2 => WeatherKind.PartlyCloudy,
        3 => WeatherKind.Cloudy,
        45 or 48 => WeatherKind.Fog,
        >= 51 and <= 57 => WeatherKind.Drizzle,
        (>= 61 and <= 67) or (>= 80 and <= 82) => WeatherKind.Rain,
        (>= 71 and <= 77) or 85 or 86 => WeatherKind.Snow,
        >= 95 and <= 99 => WeatherKind.Thunder,
        _ => WeatherKind.Cloudy,
    };
}
