using System.Text.Json;
using System.Text.Json.Serialization;
using LeopardBar.Core.Settings;
using LeopardBar.Core.State;

namespace LeopardBar.Core.Ipc;

/// <summary>
/// Agent and window app talk over the named pipe <c>\\.\pipe\LeopardBar</c> (current user only), one JSON object per
/// line in UTF-8. The app sends <see cref="IpcRequest"/>; the agent answers each with an <see cref="IpcMessage"/> carrying
/// the same id, and after <see cref="IpcCommands.Subscribe"/> also pushes status events (id 0, <c>event</c> set) at most
/// every 500 ms while something changes.
/// </summary>
public static class IpcProtocol
{
    public const string PipeName = "LeopardBar";

    /// <summary>Upper bound for one line. A preview frame (300 KB JPEG) is about 400 KB in base64.</summary>
    public const int MaxLineChars = 2 * 1024 * 1024;

    public static string Serialize(IpcRequest request) => JsonSerializer.Serialize(request, IpcJsonContext.Default.IpcRequest);

    public static string Serialize(IpcMessage message) => JsonSerializer.Serialize(message, IpcJsonContext.Default.IpcMessage);

    /// <summary>Writes <paramref name="message"/> as UTF-8 JSON into <paramref name="writer"/>, without a string in between.</summary>
    public static void Serialize(Utf8JsonWriter writer, IpcMessage message) =>
        JsonSerializer.Serialize(writer, message, IpcJsonContext.Default.IpcMessage);

    public static IpcRequest? ParseRequest(string line) => JsonSerializer.Deserialize(line, IpcJsonContext.Default.IpcRequest);

    public static IpcMessage? ParseMessage(string line) => JsonSerializer.Deserialize(line, IpcJsonContext.Default.IpcMessage);
}

public static class IpcCommands
{
    /// <summary>Returns the current <see cref="AgentStatus"/>.</summary>
    public const string Status = "status";

    /// <summary>Starts status events on this connection; also returns the current status.</summary>
    public const string Subscribe = "subscribe";

    /// <summary>Returns the newest frame sent to the panel (portrait JPEG, base64) for the live preview.</summary>
    public const string Frame = "frame";

    /// <summary>Replaces the settings with <see cref="IpcRequest.Settings"/>, applies what changed and saves the file.</summary>
    public const string SetSettings = "setSettings";

    /// <summary>
    /// Turns the panel off (<see cref="IpcRequest.ScreenOn"/> false: CLEAR, the session closes and the panel goes dark) or
    /// back on (connects again and draws). Not saved: the agent starts with the panel on.
    /// </summary>
    public const string SetScreen = "setScreen";

    /// <summary>Pauses or resumes streaming (<see cref="IpcRequest.Paused"/>): the panel keeps the last frame. Not saved.</summary>
    public const string SetPaused = "setPaused";

    /// <summary>Re-reads the theme library entry in use, after the app edited or re-imported it.</summary>
    public const string ReloadTheme = "reloadTheme";

    /// <summary>Returns the data the panel draws now (<see cref="IpcMessage.State"/>), for the editor's live preview.</summary>
    public const string State = "state";

    /// <summary>
    /// Writes the next frame's pixels before compression (<c>frame.png</c>, panel orientation) and the data and time it was
    /// drawn with (<c>frame.json</c>, a <see cref="FrameDump"/>) into the folder <see cref="IpcRequest.Path"/>. For checking
    /// that the editor preview matches the panel.
    /// </summary>
    public const string DumpFrame = "dumpFrame";

    /// <summary>Looks for a new version now, and downloads it when there is one. Progress comes as <see cref="AgentStatus.Update"/>.</summary>
    public const string CheckUpdate = "checkUpdate";

    /// <summary>Starts the downloaded installer. It closes the app and the agent and starts the new ones.</summary>
    public const string InstallUpdate = "installUpdate";

    /// <summary>Quits the agent (CLEAR first). Used by the installer.</summary>
    public const string Quit = "quit";
}

public sealed class IpcRequest
{
    public int Id { get; set; }

    public string Command { get; set; } = string.Empty;

    public AgentSettings? Settings { get; set; }

    public bool? Paused { get; set; }

    /// <summary>For <see cref="IpcCommands.SetScreen"/>.</summary>
    public bool? ScreenOn { get; set; }

    /// <summary>For <see cref="IpcCommands.Frame"/>: the frame number the app already shows; the agent then omits the bytes.</summary>
    public long? SinceFrame { get; set; }

    /// <summary>For <see cref="IpcCommands.DumpFrame"/>: the folder to write into.</summary>
    public string? Path { get; set; }
}

public sealed class IpcMessage
{
    /// <summary>The request id this answers, or 0 for an event.</summary>
    public int Id { get; set; }

    /// <summary>"status" for a pushed status event; null for a reply.</summary>
    public string? Event { get; set; }

    public bool Ok { get; set; } = true;

    public string? Error { get; set; }

    public AgentStatus? Status { get; set; }

    /// <summary>
    /// JPEG for <see cref="IpcCommands.Frame"/>, Base64 on the wire. Bytes rather than a Base64 string so the agent can
    /// write a frame straight from a pooled buffer: each string was a large object of several hundred KB.
    /// </summary>
    public ReadOnlyMemory<byte>? Frame { get; set; }

    /// <summary>Runs once the reply has been written (the agent returns <see cref="Frame"/>'s pooled buffer). Not sent.</summary>
    [JsonIgnore]
    public Action? AfterSend { get; set; }

    /// <summary>Increments with every frame the agent renders, so the app can skip decoding a frame it already shows.</summary>
    public long FrameNumber { get; set; }

    /// <summary>For <see cref="IpcCommands.State"/>.</summary>
    public StateSnapshot? State { get; set; }
}

/// <summary>
/// The data the panel draws (devices already renamed and filtered as on the panel), in a form that crosses the pipe.
/// </summary>
public sealed class StateSnapshot
{
    public SystemSnapshot? System { get; set; }

    public NowPlaying? Media { get; set; }

    public AudioOutput? Output { get; set; }

    public List<DeviceBattery> Devices { get; set; } = [];

    public static StateSnapshot From(AppState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        return new StateSnapshot { System = state.System, Media = state.Media, Output = state.Output, Devices = [.. state.Devices] };
    }

    public AppState ToState() => new()
    {
        System = System,
        Media = Media,
        Output = Output,
        Devices = new ValueList<DeviceBattery>(Devices),
    };
}

/// <summary>What <see cref="IpcCommands.DumpFrame"/> writes next to <c>frame.png</c>.</summary>
public sealed class FrameDump
{
    public string ThemeId { get; set; } = string.Empty;

    public DateTimeOffset Now { get; set; }

    public int Width { get; set; }

    public int Height { get; set; }

    public int Angle { get; set; }

    public StateSnapshot State { get; set; } = new();

    public static string Serialize(FrameDump dump) => JsonSerializer.Serialize(dump, IpcJsonContext.Default.FrameDump);

    public static FrameDump? Parse(string json) => JsonSerializer.Deserialize(json, IpcJsonContext.Default.FrameDump);
}

/// <summary>Everything the window app shows about the running agent.</summary>
public sealed class AgentStatus
{
    public string Version { get; set; } = string.Empty;

    public int ProcessId { get; set; }

    /// <summary>Short link state: Connected, Panel not found, Port busy, Reconnecting, Paused, Sleeping...</summary>
    public string Link { get; set; } = string.Empty;

    public string? Port { get; set; }

    public PanelDetails? Panel { get; set; }

    public bool Paused { get; set; }

    /// <summary>False after <see cref="IpcCommands.SetScreen"/> turned the panel off.</summary>
    public bool ScreenOn { get; set; } = true;

    /// <summary>Brightness in effect now (the night value inside the night window).</summary>
    public int EffectiveBrightness { get; set; }

    public bool NightActive { get; set; }

    /// <summary>Frames per second over the last stats interval (10 s).</summary>
    public double Fps { get; set; }

    /// <summary>Agent CPU over the last stats interval, percent of the whole machine.</summary>
    public double CpuPercent { get; set; }

    public long WorkingSetMb { get; set; }

    public AgentSettings Settings { get; set; } = new();

    /// <summary>Theme actually drawn (empty when the agent fell back to the data page).</summary>
    public string ActiveTheme { get; set; } = string.Empty;

    public List<string> ThemeWarnings { get; set; } = [];

    public List<SourceInfo> Sources { get; set; } = [];

    public List<DeviceInfo> Devices { get; set; } = [];

    public MediaInfo? Media { get; set; }

    /// <summary>Every media app seen so far (session app ids), for choosing which ones to follow.</summary>
    public List<string> MediaApps { get; set; } = [];

    public OutputInfo? Output { get; set; }

    public SystemInfo? System { get; set; }

    public UpdateInfo Update { get; set; } = new();
}

/// <summary>Values of <see cref="UpdateInfo.State"/>.</summary>
public static class UpdateState
{
    /// <summary>This copy did not come from the installer and is not updated.</summary>
    public const string Unsupported = "unsupported";

    public const string Idle = "idle";

    public const string Checking = "checking";

    /// <summary>The newest version runs.</summary>
    public const string Current = "current";

    public const string Downloading = "downloading";

    /// <summary>Downloaded and checked; waits for <see cref="IpcCommands.InstallUpdate"/>.</summary>
    public const string Ready = "ready";

    public const string Failed = "failed";
}

public sealed class UpdateInfo
{
    public string State { get; set; } = UpdateState.Idle;

    /// <summary>The new version while it downloads and once it is ready.</summary>
    public string? Version { get; set; }

    public int Percent { get; set; }

    public DateTimeOffset? LastCheck { get; set; }

    public string? Error { get; set; }
}

public sealed class PanelDetails
{
    public int Width { get; set; }

    public int Height { get; set; }

    public int Angle { get; set; }

    public string Firmware { get; set; } = string.Empty;

    public string Model { get; set; } = string.Empty;
}

public sealed class SourceInfo
{
    public string Name { get; set; } = string.Empty;

    public bool Ok { get; set; }

    public string Detail { get; set; } = string.Empty;
}

public sealed class DeviceInfo
{
    public string Key { get; set; } = string.Empty;

    /// <summary>Name shown on the panel (the user's rename when there is one).</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Name the device reports.</summary>
    public string OriginalName { get; set; } = string.Empty;

    public string Kind { get; set; } = string.Empty;

    public int? Percent { get; set; }

    public bool Charging { get; set; }

    public bool Asleep { get; set; }

    public bool Hidden { get; set; }

    public string Via { get; set; } = string.Empty;

    public string Source { get; set; } = string.Empty;

    public DateTimeOffset UpdatedAt { get; set; }
}

public sealed class MediaInfo
{
    public string App { get; set; } = string.Empty;

    public string Title { get; set; } = string.Empty;

    public string Artist { get; set; } = string.Empty;

    public bool Playing { get; set; }
}

public sealed class OutputInfo
{
    public string Name { get; set; } = string.Empty;

    public string Source { get; set; } = string.Empty;

    public int? SampleRate { get; set; }

    public int? BitsPerSample { get; set; }
}

public sealed class SystemInfo
{
    public double? CpuPowerW { get; set; }

    public double? GpuPowerW { get; set; }

    public double? DiskPercent { get; set; }

    public double? DiskTempC { get; set; }

    public string Source { get; set; } = string.Empty;

    public double? CpuPercent { get; set; }

    public double? CpuTempC { get; set; }

    public double? GpuPercent { get; set; }

    public double? GpuTempC { get; set; }

    public double? RamPercent { get; set; }
}

/// <summary>Builds the device list the app shows from the merged state and the user's names and hidden keys.</summary>
public static class StatusMapper
{
    /// <summary>A readable name for a Windows media session app id ("Spotify.exe", "AppleInc.AppleMusicWin_...!App").</summary>
    public static string MediaAppName(string appId)
    {
        ArgumentNullException.ThrowIfNull(appId);
        string id = appId.ToLowerInvariant();
        return id switch
        {
            _ when id.Contains("spotify", StringComparison.Ordinal) => "Spotify",
            _ when id.Contains("applemusic", StringComparison.Ordinal) => "Apple Music",
            _ when id.Contains("chrome", StringComparison.Ordinal) => "Google Chrome (YouTube, YouTube Music)",
            _ when id.Contains("msedge", StringComparison.Ordinal) || id.Contains("microsoftedge", StringComparison.Ordinal) => "Microsoft Edge",
            _ when id.Contains("firefox", StringComparison.Ordinal) => "Firefox",
            _ when id.Contains("zunemusic", StringComparison.Ordinal) || id.Contains("media.player", StringComparison.Ordinal) => "Windows Media Player",
            _ when id.Contains("tidal", StringComparison.Ordinal) => "TIDAL",
            _ when id.Contains("vlc", StringComparison.Ordinal) => "VLC",
            _ when id.Contains("foobar", StringComparison.Ordinal) => "foobar2000",
            _ when id.Contains("discord", StringComparison.Ordinal) => "Discord",
            _ => TrimAppId(appId),
        };
    }

    private static string TrimAppId(string appId)
    {
        // Packaged apps look like "Publisher.Name_hash!App"; desktop apps like "name.exe".
        string s = appId;
        int bang = s.IndexOf('!', StringComparison.Ordinal);
        if (bang > 0)
        {
            s = s[..bang];
        }

        int underscore = s.IndexOf('_', StringComparison.Ordinal);
        if (underscore > 0)
        {
            s = s[..underscore];
        }

        if (s.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
        {
            s = s[..^4];
        }

        int dot = s.LastIndexOf('.');
        return dot > 0 && dot < s.Length - 1 ? s[(dot + 1)..] : s;
    }

    public static List<DeviceInfo> Devices(IEnumerable<DeviceBattery> devices, AgentSettings settings)
    {
        ArgumentNullException.ThrowIfNull(devices);
        ArgumentNullException.ThrowIfNull(settings);
        var hidden = new HashSet<string>(settings.HiddenDevices, StringComparer.Ordinal);
        return
        [
            .. devices.Select(d => new DeviceInfo
            {
                Key = d.Key,
                OriginalName = d.Name,
                Name = settings.DeviceNames.TryGetValue(d.Key, out string? n) ? n : d.Name,
                Kind = d.Kind.ToString(),
                Percent = d.Percent,
                Charging = d.Charging,
                Asleep = d.Asleep,
                Hidden = hidden.Contains(d.Key),
                Via = d.Via,
                Source = d.Source,
                UpdatedAt = d.UpdatedAt,
            }),
        ];
    }

    /// <summary>The state the panel draws: renamed devices, hidden ones removed.</summary>
    public static AppState ForPanel(AppState state, AgentSettings settings)
    {
        ArgumentNullException.ThrowIfNull(state);
        ArgumentNullException.ThrowIfNull(settings);
        if (state.Devices.Count == 0 || (settings.DeviceNames.Count == 0 && settings.HiddenDevices.Count == 0))
        {
            return state;
        }

        var hidden = new HashSet<string>(settings.HiddenDevices, StringComparer.Ordinal);
        return state with
        {
            Devices = new ValueList<DeviceBattery>(state.Devices
                .Where(d => !hidden.Contains(d.Key))
                .Select(d => settings.DeviceNames.TryGetValue(d.Key, out string? n) ? d with { Name = n } : d)),
        };
    }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(IpcRequest))]
[JsonSerializable(typeof(IpcMessage))]
[JsonSerializable(typeof(FrameDump))]
internal sealed partial class IpcJsonContext : JsonSerializerContext;
