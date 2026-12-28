using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace LeopardBar.Core.Settings;

/// <summary>
/// User settings in <c>%APPDATA%\LeopardBar\config.json</c>. The agent owns the file: the window app changes settings
/// through IPC and the agent saves them. Missing keys keep their defaults. Properties use <c>set</c>, not <c>init</c>:
/// the System.Text.Json source generator assigns default(T) to absent <c>init</c> properties.
/// </summary>
public sealed class AgentSettings
{
    /// <summary>Version 1: RustySteel took the place of SteelSeries GG, see <see cref="Load"/>.</summary>
    private const int CurrentVersion = 1;

    /// <summary>Which one-time changes the file has seen. Files from before the key count as 0; <see cref="Save"/> sets it.</summary>
    public int SettingsVersion { get; set; }

    /// <summary>Panel backlight 0 to 100, sent after every connect (the panel forgets it on power loss).</summary>
    public int Brightness { get; set; } = 95;

    /// <summary>Upper bound for the frame rate, 1 to 60.</summary>
    public int MaxFps { get; set; } = 60;

    /// <summary>Activity of the test page: static, ambient, playing or full.</summary>
    public string TestActivity { get; set; } = "full";

    /// <summary>"theme" draws <see cref="Theme"/>, "data" shows live sources as text, "test" the test page.</summary>
    public string Page { get; set; } = "theme";

    /// <summary>Library id of the theme to show when <see cref="Page"/> is "theme" (a folder under <c>%APPDATA%\LeopardBar\themes</c>).</summary>
    public string Theme { get; set; } = "eyeshine";

    /// <summary>Library id of the theme to show while music plays (page "theme" only). Empty: always show <see cref="Theme"/>.</summary>
    public string MusicTheme { get; set; } = string.Empty;

    /// <summary>Seconds the music theme stays after playback stops, 0 to 600.</summary>
    public int MusicHoldSeconds { get; set; } = 15;

    /// <summary>Read wireless battery levels through battery-core.dll.</summary>
    public bool Battery { get; set; } = true;

    /// <summary>Scan processes for the top CPU users. Off by default: no vendor theme shows them, only the data page.</summary>
    public bool Processes { get; set; }

    /// <summary>Where the audio output name comes from: "auto" (RustySteel, else Sonar, else Windows), "rustysteel", "sonar" or "windows".</summary>
    public string AudioSource { get; set; } = "auto";

    /// <summary>
    /// Media whose title is one of these (also "(3) Facebook", "Watch | Facebook") is not shown. A browser reports every
    /// tab as the same app, so sites are hidden by title. Default: Facebook (its videos report the page title).
    /// </summary>
    public List<string> IgnoredMediaTitles { get; set; } = ["Facebook"];

    /// <summary>Media apps (Windows media session app ids) whose playback is not shown. Apps not listed are followed.</summary>
    public List<string> IgnoredMediaApps { get; set; } = [];

    /// <summary>Display names by device key (BatteryHub key such as "incott:522C", or "dsx:MAC"). Stays on this PC.</summary>
    public Dictionary<string, string> DeviceNames { get; set; } = [];

    /// <summary>Device keys that are left off the panel.</summary>
    public List<string> HiddenDevices { get; set; } = [];

    /// <summary>Battery level at or below which a device counts as low (drawn red).</summary>
    public int LowBatteryPercent { get; set; } = 15;

    /// <summary>Use <see cref="NightBrightness"/> between <see cref="NightStart"/> and <see cref="NightEnd"/> (local time, "HH:mm").</summary>
    public bool NightDimming { get; set; }

    public string NightStart { get; set; } = "23:00";

    public string NightEnd { get; set; } = "07:00";

    public int NightBrightness { get; set; } = 30;

    /// <summary>Turn the panel off while Windows has turned the displays off, and on again with them.</summary>
    public bool SleepWithDisplays { get; set; } = true;

    /// <summary>JPEG byte budget per frame.</summary>
    public int MaxFrameBytes { get; set; } = 300 * 1024;

    /// <summary>Look for a new version once a day and download it. Installing is always a click.</summary>
    public bool CheckForUpdates { get; set; } = true;

    /// <summary>A column on a second screen, see <see cref="SideColumnSettings"/>.</summary>
    public SideColumnSettings SideColumn { get; set; } = new();

    public static string Directory => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LeopardBar");

    public static string FilePath => Path.Combine(Directory, "config.json");

    public AgentSettings Clone() =>
        JsonSerializer.Deserialize(JsonSerializer.Serialize(this, SettingsJsonContext.Default.AgentSettings), SettingsJsonContext.Default.AgentSettings)!;

    /// <summary>Clamps numbers into range and drops malformed entries, so a hand-edited file cannot break the agent.</summary>
    public AgentSettings Normalize()
    {
        Brightness = Math.Clamp(Brightness, 0, 100);
        NightBrightness = Math.Clamp(NightBrightness, 0, 100);
        MaxFps = Math.Clamp(MaxFps, 1, 60);
        MaxFrameBytes = Math.Clamp(MaxFrameBytes, 32 * 1024, 1024 * 1024);
        LowBatteryPercent = Math.Clamp(LowBatteryPercent, 0, 100);
        NightStart = TryParseTime(NightStart, out TimeSpan start) ? Format(start) : "23:00";
        NightEnd = TryParseTime(NightEnd, out TimeSpan end) ? Format(end) : "07:00";
        DeviceNames ??= [];
        HiddenDevices = [.. (HiddenDevices ?? []).Where(k => !string.IsNullOrWhiteSpace(k)).Distinct(StringComparer.Ordinal)];
        IgnoredMediaApps = [.. (IgnoredMediaApps ?? []).Where(k => !string.IsNullOrWhiteSpace(k)).Distinct(StringComparer.Ordinal)];
        IgnoredMediaTitles = [.. (IgnoredMediaTitles ?? []).Select(k => k?.Trim() ?? string.Empty).Where(k => k.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)];
        AudioSource = AudioSource?.Trim().ToLowerInvariant() is "rustysteel" or "sonar" or "windows" ? AudioSource.Trim().ToLowerInvariant() : "auto";
        foreach (string key in DeviceNames.Where(p => string.IsNullOrWhiteSpace(p.Value)).Select(p => p.Key).ToList())
        {
            DeviceNames.Remove(key);
        }

        Page = string.IsNullOrWhiteSpace(Page) ? "data" : Page.Trim().ToLowerInvariant();
        Theme ??= string.Empty;
        MusicTheme = MusicTheme?.Trim() ?? string.Empty;
        MusicHoldSeconds = Math.Clamp(MusicHoldSeconds, 0, 600);
        TestActivity ??= "full";
        SideColumn = (SideColumn ?? new SideColumnSettings()).Normalize();
        return this;
    }

    /// <summary>The brightness to use at <paramref name="localTime"/>, honouring the night window (which may wrap past midnight).</summary>
    public int BrightnessAt(TimeSpan localTime) => IsNight(localTime) ? NightBrightness : Brightness;

    public bool IsNight(TimeSpan localTime)
    {
        if (!NightDimming || !TryParseTime(NightStart, out TimeSpan start) || !TryParseTime(NightEnd, out TimeSpan end) || start == end)
        {
            return false;
        }

        return start < end ? localTime >= start && localTime < end : localTime >= start || localTime < end;
    }

    public static bool TryParseTime(string? text, out TimeSpan time) =>
        TimeSpan.TryParseExact(text?.Trim(), [@"h\:mm", @"hh\:mm"], CultureInfo.InvariantCulture, out time) && time < TimeSpan.FromDays(1);

    public static string Format(TimeSpan time) => time.ToString(@"hh\:mm", CultureInfo.InvariantCulture);

    /// <summary>Loads the file. An unreadable file is kept as <c>config.json.bak</c> and the defaults are used.</summary>
    public static AgentSettings Load(Action<string> log, string? path = null)
    {
        ArgumentNullException.ThrowIfNull(log);
        path ??= FilePath;
        try
        {
            if (!File.Exists(path))
            {
                var fresh = new AgentSettings();
                fresh.Save(path);
                return fresh;
            }

            AgentSettings loaded = (JsonSerializer.Deserialize(File.ReadAllText(path), SettingsJsonContext.Default.AgentSettings) ?? new AgentSettings()).Normalize();
            loaded.Migrate(log, path);
            return loaded;
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
        {
            log($"config: cannot read {path} ({ex.Message}); using defaults, original kept as config.json.bak");
            try
            {
                File.Copy(path, path + ".bak", overwrite: true);
            }
            catch (Exception copyError) when (copyError is IOException or UnauthorizedAccessException)
            {
                // Best effort.
            }

            return new AgentSettings();
        }
    }

    /// <summary>
    /// "sonar" in a file from before RustySteel becomes "auto" once: GG is gone, and Sonar only would show nothing. A
    /// "sonar" chosen later is kept, because every save marks the file.
    /// </summary>
    private void Migrate(Action<string> log, string path)
    {
        if (SettingsVersion >= CurrentVersion || AudioSource != "sonar")
        {
            return;
        }

        AudioSource = "auto";
        log("config: audio source changed from sonar to auto (RustySteel first)");
        try
        {
            Save(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log($"config: cannot save {path}: {ex.Message}");
        }
    }

    /// <summary>Writes the file through a temporary file, so a crash mid-write never leaves half a config.</summary>
    public void Save(string? path = null)
    {
        path ??= FilePath;
        SettingsVersion = CurrentVersion;
        System.IO.Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(this, SettingsJsonContext.Default.AgentSettings));
        File.Move(temp, path, overwrite: true);
    }
}

/// <summary>
/// A borderless, click-through column at the edge of a second, small screen: clock, weather, and what a command of the
/// user prints. Off by default. The screen is found by its exact size, so it may move between ports. See docs/SIDE-COLUMN.md.
/// </summary>
public sealed class SideColumnSettings
{
    public bool Enabled { get; set; }

    /// <summary>Size of the screen to draw on, in physical pixels. Exactly one screen must have this size.</summary>
    public int ScreenWidth { get; set; } = 1280;

    public int ScreenHeight { get; set; } = 480;

    /// <summary>Width of the column.</summary>
    public int Width { get; set; } = 400;

    /// <summary>"right" or "left": the edge of the screen the column sits on.</summary>
    public string Edge { get; set; } = "right";

    /// <summary>Location for the forecast of Open-Meteo. Nothing is asked for while either is missing.</summary>
    public double? Latitude { get; set; }

    public double? Longitude { get; set; }

    /// <summary>
    /// A program and its arguments that print the feed. "{known}" becomes the comma separated ids of the pictures the
    /// agent still has, "{weather}" 1 when a new forecast is due and 0 otherwise. Empty: clock and weather only.
    /// </summary>
    public List<string> Command { get; set; } = [];

    /// <summary>A file sent to the command's standard input, relative to the settings folder. For "ssh host python3 -".</summary>
    public string? Stdin { get; set; }

    /// <summary>What messages call the feed, for example the name of the server.</summary>
    public string Name { get; set; } = "feed";

    /// <summary>Seconds between runs of the command, 10 to 3600.</summary>
    public int PollSeconds { get; set; } = 60;

    /// <summary>Same content, compared as JSON.</summary>
    public bool SameAs(SideColumnSettings other) =>
        JsonSerializer.Serialize(this, SettingsJsonContext.Default.SideColumnSettings) == JsonSerializer.Serialize(other, SettingsJsonContext.Default.SideColumnSettings);

    public SideColumnSettings Normalize()
    {
        ScreenWidth = Math.Clamp(ScreenWidth, 200, 8000);
        ScreenHeight = Math.Clamp(ScreenHeight, 200, 8000);
        Width = Math.Clamp(Width, 100, ScreenWidth);
        PollSeconds = Math.Clamp(PollSeconds, 10, 3600);
        Edge = string.Equals(Edge?.Trim(), "left", StringComparison.OrdinalIgnoreCase) ? "left" : "right";
        Latitude = Latitude is >= -90 and <= 90 ? Latitude : null;
        Longitude = Longitude is >= -180 and <= 180 ? Longitude : null;
        Command = [.. (Command ?? []).Where(a => a is not null)];
        Stdin = string.IsNullOrWhiteSpace(Stdin) ? null : Stdin.Trim();
        Name = string.IsNullOrWhiteSpace(Name) ? "feed" : Name.Trim();
        return this;
    }
}

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true)]
[JsonSerializable(typeof(AgentSettings))]
internal sealed partial class SettingsJsonContext : JsonSerializerContext;
