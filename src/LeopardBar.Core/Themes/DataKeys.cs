using System.Globalization;
using System.Text;
using LeopardBar.Core.State;

namespace LeopardBar.Core.Themes;

/// <summary>A data key's current reading: a number for bars and rings, and the text to draw.</summary>
public readonly record struct DataValue(double? Number, string? Text)
{
    public static DataValue None => default;

    public bool HasValue => Number is not null || Text is not null;
}

/// <summary>
/// Data keys of Leopard Bar themes, their default units, the vendor key map (docs/HT-FORMAT.md) and value lookup in
/// <see cref="AppState"/>. Keys are lower case, dot separated: <c>cpu.temp</c>, <c>device.incott:522C.battery</c>.
/// </summary>
public static class DataKeys
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    /// <summary>Vendor key to (our key, vendor unit). Units keep the vendor's spelling so imports match their previews.</summary>
    public static readonly IReadOnlyDictionary<string, (string Key, string Unit)> Vendor = new Dictionary<string, (string, string)>(StringComparer.Ordinal)
    {
        ["cpuLayout_name"] = ("cpu.name", ""),
        ["cpuLayout_utilization"] = ("cpu.usage", "%"),
        ["cpuLayout_temperature"] = ("cpu.temp", "°C"),
        ["cpuLayout_vid"] = ("cpu.voltage", " V"),
        ["cpuLayout_powerDraw"] = ("cpu.power", " Watts"),
        ["cpuLayout_fanSpeed"] = ("cpu.fan", " RPM"),
        ["cpuLayout_currentRefreshRate"] = ("cpu.clock", " MHz"),
        ["graphics_name"] = ("gpu.name", ""),
        ["graphics_utilization"] = ("gpu.usage", "%"),
        ["graphics_temperature"] = ("gpu.temp", "°C"),
        ["graphics_vid"] = ("gpu.voltage", " V"),
        ["graphics_powerDraw"] = ("gpu.power", " Watts"),
        ["graphics_fanSpeed"] = ("gpu.fan", " RPM"),
        ["graphics_currentRefreshRate"] = ("gpu.clock", " MHz"),
        ["memLayout_name"] = ("mem.name", ""),
        ["memLayout_utilization"] = ("mem.usage", "%"),
        ["mem_utilization"] = ("mem.usage", "%"),
        ["memLayout_temperature"] = ("mem.temp", "°C"),
        ["memLayout_vid"] = ("mem.voltage", " V"),
        ["memLayout_powerDraw"] = ("mem.power", " Watts"),
        ["memLayout_fanSpeed"] = ("mem.fan", " RPM"),
        ["memLayout_currentRefreshRate"] = ("mem.clock", " MHz"),
        ["memLayout_used"] = ("mem.used", "G"),
        ["memLayout_free"] = ("mem.free", "G"),
        ["mem_free"] = ("mem.free", "G"),
        ["memLayout_total"] = ("mem.total", "G"),
        ["diskLayout_name"] = ("disk.name", ""),
        ["diskLayout_utilization"] = ("disk.usage", "%"),
        ["diskLayout_temperature"] = ("disk.temp", "°C"),
        ["diskLayout_powerDraw"] = ("disk.power", " Watts"),
        ["diskLayout_fanSpeed"] = ("disk.fan", " RPM"),
        ["diskLayout_currentRefreshRate"] = ("disk.clock", " MHz"),
        ["diskLayout_vid"] = ("disk.voltage", " V"),
        ["diskLayout_used"] = ("disk.used", " GB"),
        ["diskLayout_free"] = ("disk.free", " GB"),
        ["diskLayout_total"] = ("disk.total", " GB"),
        ["diskLayout_up"] = ("disk.write", " MB/s"),
        ["disk_up"] = ("disk.write", " MB/s"),
        ["diskLayout_down"] = ("disk.read", " MB/s"),
        ["disk_down"] = ("disk.read", " MB/s"),
        ["netInfo_up"] = ("net.up", " MB/s"),
        ["netInfo_down"] = ("net.down", " MB/s"),
        ["time_current"] = ("time.now", ""),
        ["time_current_12h"] = ("time.now12", ""),
        ["mainBordLayout_fanSpeed"] = ("board.fan", " RPM"),
        ["mainBordLayout_name"] = ("board.name", ""),
        ["fanLayout_fanSpeed"] = ("fan.speed", " RPM"),
        ["coolLayout_fanSpeed"] = ("pump.speed", " RPM"),
        ["lyric_current"] = ("media.lyric", ""),
    };

    /// <summary>A key the editor offers, with a readable label and a group heading.</summary>
    public sealed record KeyInfo(string Key, string Label, string Group);

    private static readonly KeyInfo[] Fixed =
    [
        new("cpu.usage", "CPU usage", "CPU"),
        new("cpu.temp", "CPU temperature", "CPU"),
        new("cpu.power", "CPU power", "CPU"),
        new("cpu.clock", "CPU clock", "CPU"),
        new("cpu.voltage", "CPU voltage", "CPU"),
        new("cpu.name", "CPU name", "CPU"),
        new("gpu.usage", "GPU usage", "GPU"),
        new("gpu.temp", "GPU temperature", "GPU"),
        new("gpu.hotspot", "GPU hotspot", "GPU"),
        new("gpu.power", "GPU power", "GPU"),
        new("gpu.clock", "GPU clock", "GPU"),
        new("gpu.voltage", "GPU voltage", "GPU"),
        new("gpu.fan", "GPU fan", "GPU"),
        new("gpu.memory", "GPU memory used", "GPU"),
        new("gpu.name", "GPU name", "GPU"),
        new("mem.usage", "Memory usage", "Memory and disk"),
        new("mem.used", "Memory used", "Memory and disk"),
        new("mem.free", "Memory free", "Memory and disk"),
        new("mem.total", "Memory total", "Memory and disk"),
        new("mem.clock", "Memory speed", "Memory and disk"),
        new("disk.usage", "Disk activity", "Memory and disk"),
        new("disk.read", "Disk read", "Memory and disk"),
        new("disk.write", "Disk write", "Memory and disk"),
        new("disk.temp", "Disk temperature", "Memory and disk"),
        new("disk.used", "System drive used", "Memory and disk"),
        new("disk.free", "System drive free", "Memory and disk"),
        new("disk.total", "System drive size", "Memory and disk"),
        new("net.down", "Download speed", "Network and board"),
        new("net.up", "Upload speed", "Network and board"),
        new("board.temp", "Motherboard temperature", "Network and board"),
        new("pump.speed", "Pump speed", "Network and board"),
        new("fan.speed", "Case fan speed", "Network and board"),
        new("time.now", "Date and time (24 hour)", "Time"),
        new("time.now12", "Date and time (12 hour)", "Time"),
        new("media.title", "Song title", "Music"),
        new("media.artist", "Artist", "Music"),
        new("media.album", "Album", "Music"),
        new("media.position", "Playback position", "Music"),
        new("media.duration", "Song length", "Music"),
        new("media.progress", "Playback progress", "Music"),
        new("audio.output.name", "Sound output", "Sound"),
        new("audio.output.device", "Sound output device (name only)", "Sound"),
        new("audio.output.format", "Output format (kHz, bit)", "Sound"),
    ];

    /// <summary>
    /// Every key the editor can offer: the fixed ones, then a battery and a name key for each device kind and each
    /// device in <paramref name="state"/> (named as the panel shows it).
    /// </summary>
    public static List<KeyInfo> Catalog(AppState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        var list = new List<KeyInfo>(Fixed);
        foreach (PeripheralKind kind in Enum.GetValues<PeripheralKind>().Where(k => k != PeripheralKind.Other))
        {
            string id = kind.ToString().ToLowerInvariant();
            list.Add(new KeyInfo($"device.{id}.battery", $"First {id}: battery", "Devices"));
            list.Add(new KeyInfo($"device.{id}.name", $"First {id}: name", "Devices"));
            list.Add(new KeyInfo($"device.{id}s.battery", $"Up to two {id}s: battery", "Devices"));
        }

        foreach (DeviceBattery d in state.Devices)
        {
            list.Add(new KeyInfo($"device.{d.Key}.battery", $"{d.Name}: battery", "Devices"));
            list.Add(new KeyInfo($"device.{d.Key}.name", $"{d.Name}: name", "Devices"));
        }

        return list;
    }

    private static readonly Dictionary<string, string> GroupNames = new(StringComparer.Ordinal)
    {
        ["cpu"] = "CPU",
        ["gpu"] = "GPU",
        ["mem"] = "Memory",
        ["disk"] = "Disk",
        ["net"] = "Network",
        ["board"] = "Motherboard",
        ["fan"] = "Case fan",
        ["pump"] = "Pump",
        ["time"] = "Time",
        ["media"] = "Music",
        ["audio"] = "Sound",
    };

    private static readonly Dictionary<string, string> FieldNames = new(StringComparer.Ordinal)
    {
        ["temp"] = "temperature",
        ["up"] = "upload",
        ["down"] = "download",
        ["lyric"] = "song text",
        ["now"] = "now",
        ["now12"] = "now, 12 hour",
    };

    /// <summary>
    /// A readable name for any key: the catalog label when there is one, otherwise built from its parts
    /// (<c>mem.temp</c> is "Memory temperature", <c>device.incott:522C.battery</c> is "incott:522C battery").
    /// </summary>
    public static string Label(string key)
    {
        ArgumentNullException.ThrowIfNull(key);
        foreach (KeyInfo k in Fixed)
        {
            if (k.Key == key)
            {
                return k.Label;
            }
        }

        string[] parts = key.Split('.');
        if (parts.Length >= 3 && parts[0] == "device")
        {
            string id = string.Join('.', parts[1..^1]);
            bool kind = Enum.TryParse(id, ignoreCase: true, out PeripheralKind _);
            return kind ? $"First {id}: {parts[^1]}" : $"{id}: {parts[^1]}";
        }

        if (parts.Length == 2)
        {
            string group = GroupNames.TryGetValue(parts[0], out string? g) ? g : parts[0];
            string field = FieldNames.TryGetValue(parts[1], out string? f) ? f : parts[1];
            return $"{group} {field}";
        }

        return key;
    }

    /// <summary>What a key shows right now, as a layer with default settings would draw it ("--" when there is no reading).</summary>
    public static string Preview(string key, AppState state, DateTimeOffset now)
    {
        DataValue v = Resolve(key, state, now);
        string unit = DefaultUnit(key);
        return v switch
        {
            { Number: { } n } => FormatNumber(n, n is > -10 and < 10 && n != Math.Floor(n) ? 1 : 0) + unit,
            { Text: { } t } => t,
            _ => "--" + unit,
        };
    }

    /// <summary>Default units of our keys, used when a layer has no explicit unit.</summary>
    public static string DefaultUnit(string key) => key switch
    {
        _ when key.EndsWith(".usage", StringComparison.Ordinal) || key.EndsWith(".battery", StringComparison.Ordinal)
            || key == "media.progress" => "%",
        _ when key.EndsWith(".temp", StringComparison.Ordinal) => "°C",
        _ when key.EndsWith(".power", StringComparison.Ordinal) => " W",
        _ when key.EndsWith(".clock", StringComparison.Ordinal) => " MHz",
        _ when key.EndsWith(".voltage", StringComparison.Ordinal) => " V",
        _ when key.EndsWith(".fan", StringComparison.Ordinal) || key.EndsWith(".speed", StringComparison.Ordinal) => " RPM",
        "mem.used" or "mem.free" or "mem.total" or "gpu.memory" or "disk.used" or "disk.free" or "disk.total" => " GB",
        "disk.read" or "disk.write" or "net.up" or "net.down" => " MB/s",
        _ => string.Empty,
    };

    /// <summary>True for keys whose value changes with the clock (draw every second).</summary>
    public static bool IsClock(string key) => key is "time.now" or "time.now12" or "media.position" or "media.progress";

    /// <summary>Converts a moment.js format (vendor) to a .NET custom format.</summary>
    public static string MomentToDotNet(string moment)
    {
        ArgumentNullException.ThrowIfNull(moment);
        var sb = new StringBuilder();
        int i = 0;
        while (i < moment.Length)
        {
            string rest = moment[i..];
            (string token, string net) = rest switch
            {
                _ when rest.StartsWith("YYYY", StringComparison.Ordinal) => ("YYYY", "yyyy"),
                _ when rest.StartsWith("YY", StringComparison.Ordinal) => ("YY", "yy"),
                _ when rest.StartsWith("DD", StringComparison.Ordinal) => ("DD", "dd"),
                _ when rest.StartsWith('D') => ("D", "d"),
                _ when rest.StartsWith('A') => ("A", "tt"),
                _ when rest.StartsWith('a') => ("a", "tt"),
                _ when rest.StartsWith("MM", StringComparison.Ordinal) => ("MM", "MM"),
                _ when rest.StartsWith("HH", StringComparison.Ordinal) => ("HH", "HH"),
                _ when rest.StartsWith("hh", StringComparison.Ordinal) => ("hh", "hh"),
                _ when rest.StartsWith("mm", StringComparison.Ordinal) => ("mm", "mm"),
                _ when rest.StartsWith("ss", StringComparison.Ordinal) => ("ss", "ss"),
                _ when rest.StartsWith('H') => ("H", "H"),
                _ when rest.StartsWith('h') => ("h", "h"),
                _ when rest.StartsWith('m') => ("m", "m"),
                _ when rest.StartsWith('s') => ("s", "s"),
                _ when rest.StartsWith('M') => ("M", "M"),
                _ => (rest[..1], char.IsLetter(rest[0]) ? "\\" + rest[0] : (rest[0] is '\'' or '"' or '\\' or '%' ? "\\" + rest[0] : rest[..1])),
            };

            sb.Append(net);
            i += token.Length;
        }

        // A single-letter custom format must be prefixed with % or .NET reads it as a standard format.
        return sb.Length == 1 ? "%" + sb : sb.ToString();
    }

    /// <summary>Looks up <paramref name="key"/>. Returns <see cref="DataValue.None"/> when the source has no reading.</summary>
    public static DataValue Resolve(string key, AppState state, DateTimeOffset now, string? format = null)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(state);
        SystemSnapshot? s = state.System;
        double? n = key switch
        {
            "cpu.usage" => s?.CpuPercent is { } c ? Math.Clamp(c, 0, 100) : null,
            "cpu.temp" => s?.CpuTempC,
            "cpu.power" => s?.CpuPowerW,
            "cpu.clock" => s?.CpuClockMhz,
            "cpu.voltage" => s?.CpuVoltage,
            "gpu.usage" => s?.GpuPercent is { } g ? Math.Clamp(g, 0, 100) : null,
            "gpu.temp" => s?.GpuTempC,
            "gpu.hotspot" => s?.GpuHotspotC,
            "gpu.power" => s?.GpuPowerW,
            "gpu.clock" => s?.GpuClockMhz,
            "gpu.voltage" => s?.GpuVoltage,
            "gpu.fan" => s?.GpuFanRpm,
            "gpu.memory" => s?.GpuMemoryUsedMb is { } vram ? vram / 1024 : null,
            "mem.usage" => s?.RamPercent,
            "mem.used" => s?.RamUsedMb / 1024,
            "mem.total" => s?.RamTotalMb / 1024,
            "mem.free" => s?.RamTotalMb is { } total && s.RamUsedMb is { } used ? (total - used) / 1024 : null,
            "mem.clock" => s?.MemClockMhz,
            "disk.usage" => s?.DiskPercent,
            "disk.read" => s?.DiskReadMBps,
            "disk.write" => s?.DiskWriteMBps,
            "disk.temp" => s?.DiskTempC,
            "disk.used" => s?.DiskUsedGb,
            "disk.total" => s?.DiskTotalGb,
            "disk.free" => s?.DiskTotalGb is { } dt && s.DiskUsedGb is { } du ? dt - du : null,
            "net.down" => s?.NetDownKBps / 1024,
            "net.up" => s?.NetUpKBps / 1024,
            "board.temp" => s?.BoardTempC,
            "pump.speed" => s?.PumpRpm,
            "fan.speed" => s?.ChassisFanRpm,
            "media.progress" => state.Media is { Duration.TotalSeconds: > 0 } m ? m.PositionNow(now) / m.Duration * 100 : null,
            _ when key.StartsWith("device.", StringComparison.Ordinal) && key.EndsWith(".battery", StringComparison.Ordinal) =>
                Device(state, key["device.".Length..^".battery".Length])?.Percent,
            _ => null,
        };

        if (n is { } number)
        {
            return new DataValue(number, null);
        }

        string? text = key switch
        {
            "cpu.name" => s?.CpuName,
            "gpu.name" => s?.GpuName,
            "time.now" => FormatTime(now, format, "yyyy/MM/dd HH:mm:ss"),
            "time.now12" => FormatTime(now, format is null || (format.Contains('H') && !format.Contains("tt", StringComparison.Ordinal))
                ? null : format, "yyyy/MM/dd h:mm:ss tt"),
            "media.title" => state.Media?.Title,
            "media.artist" => state.Media?.Artist,
            "media.album" => state.Media?.Album,
            "media.lyric" => state.Media?.Title,
            "media.position" => state.Media is { } m ? Clock(m.PositionNow(now)) : null,
            "media.duration" => state.Media is { Duration.TotalSeconds: > 0 } m ? Clock(m.Duration) : null,
            "audio.output.name" => state.Output?.Name,
            "audio.output.device" => state.Output?.Name is { } outputName ? DeviceName(outputName) : null,
            "audio.output.format" => state.Output is { SampleRate: { } rate } o
                ? string.Create(Inv, $"{rate / 1000.0:0.#} kHz {o.BitsPerSample} bit") : null,
            _ when key.StartsWith("device.", StringComparison.Ordinal) && key.EndsWith(".name", StringComparison.Ordinal) =>
                PluralKind(key["device.".Length..^".name".Length]) is not null
                    ? string.Join("  ", DevicesFor(key, state).Select(d => d.Name)) is { Length: > 0 } names ? names : null
                    : Device(state, key["device.".Length..^".name".Length])?.Name,
            _ when key.StartsWith("device.", StringComparison.Ordinal) && key.EndsWith(".battery", StringComparison.Ordinal) =>
                ListLevels(state, key["device.".Length..^".battery".Length]),
            _ => null,
        };

        return text is null ? DataValue.None : new DataValue(null, text);
    }

    /// <summary>
    /// The device part of a Windows endpoint name: "Speakers (Headset 3)" gives "Headset 3", "Headphones (2- Arctis
    /// Nova)" gives "Arctis Nova" (Windows numbers duplicate devices "2- "), "Speakers (Realtek(R) Audio)" gives
    /// "Realtek(R) Audio". A name without brackets is returned as it is.
    /// </summary>
    public static string DeviceName(string endpointName)
    {
        ArgumentNullException.ThrowIfNull(endpointName);
        string name = endpointName.Trim();
        int open = name.IndexOf('(', StringComparison.Ordinal);
        if (open <= 0 || !name.EndsWith(')'))
        {
            return name;
        }

        string inner = name[(open + 1)..^1].Trim();
        int dash = inner.IndexOf("- ", StringComparison.Ordinal);
        if (dash > 0 && inner[..dash].All(char.IsAsciiDigit))
        {
            inner = inner[(dash + 2)..].Trim();
        }

        return inner.Length > 0 ? inner : name;
    }

    /// <summary>Formats a number with <paramref name="decimals"/> digits after the point.</summary>
    public static string FormatNumber(double value, int decimals) =>
        value.ToString("F" + Math.Clamp(decimals, 0, 6).ToString(Inv), Inv);

    /// <summary>
    /// Formats a clock with a theme's own format. The editor saves the field on every keystroke, so half typed formats
    /// reach here: a single letter is read as a custom pattern ("H" means hour, not a standard format) and anything .NET
    /// still rejects falls back to the default instead of throwing in the frame loop.
    /// </summary>
    public static string FormatTime(DateTimeOffset now, string? format, string fallback)
    {
        if (string.IsNullOrEmpty(format))
        {
            return now.ToString(fallback, Inv);
        }

        try
        {
            return now.ToString(format.Length == 1 ? "%" + format : format, Inv);
        }
        catch (FormatException)
        {
            return now.ToString(fallback, Inv);
        }
    }

    /// <summary>Most devices a plural key such as <c>device.gamepads.battery</c> lists.</summary>
    public const int MaxListed = 2;

    /// <summary>
    /// Charging mark drawn after a level: U+21AF, a zigzag arrow that symbol fonts draw in the text color
    /// (U+26A1 is an emoji and draws as an orange picture).
    /// </summary>
    public const string ChargingMark = "↯";

    /// <summary>
    /// The devices a battery or name key reads: one for <c>device.mouse.battery</c> or <c>device.incott:522C.battery</c>,
    /// up to <see cref="MaxListed"/> for a plural kind such as <c>device.gamepads.battery</c>. Empty when none is there.
    /// </summary>
    public static IReadOnlyList<DeviceBattery> DevicesFor(string key, AppState state)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(state);
        if (!key.StartsWith("device.", StringComparison.Ordinal) || key.LastIndexOf('.') <= "device.".Length)
        {
            return [];
        }

        string id = key["device.".Length..key.LastIndexOf('.')];
        if (PluralKind(id) is { } kind)
        {
            return [.. state.Devices.Where(d => d.Kind == kind).Take(MaxListed)];
        }

        return Device(state, id) is { } one ? [one] : [];
    }

    /// <summary>"gamepads" is the plural of a device kind; "gamepad" and device keys are not.</summary>
    private static PeripheralKind? PluralKind(string id) =>
        id.Length > 1 && id.EndsWith('s') && Enum.TryParse(id[..^1], ignoreCase: true, out PeripheralKind kind) && kind != PeripheralKind.Other
            && !Enum.TryParse(id, ignoreCase: true, out PeripheralKind _) ? kind : null;

    /// <summary>Space between the levels of a plural key.</summary>
    public const string ListSeparator = " ";

    /// <summary>True for plural battery keys such as <c>device.gamepads.battery</c>.</summary>
    public static bool IsListKey(string key) =>
        key.StartsWith("device.", StringComparison.Ordinal) && key.EndsWith(".battery", StringComparison.Ordinal)
        && PluralKind(key["device.".Length..^".battery".Length]) is not null;

    /// <summary>Each level of a plural battery key as drawn ("60%", "40%" plus the charging mark), with its device.</summary>
    public static IReadOnlyList<(string Text, DeviceBattery Device)> LevelPieces(string key, AppState state)
    {
        ArgumentNullException.ThrowIfNull(key);
        ArgumentNullException.ThrowIfNull(state);
        return IsListKey(key)
            ? [.. DevicesFor(key, state).Select(d => ((d.Percent is { } p ? p.ToString(Inv) + "%" : "--%") + (d.Charging ? ChargingMark : string.Empty), d))]
            : [];
    }

    /// <summary>"60%  40%" with charging marks: the levels of a plural key.</summary>
    private static string? ListLevels(AppState state, string id)
    {
        IReadOnlyList<(string Text, DeviceBattery Device)> pieces = LevelPieces($"device.{id}.battery", state);
        return pieces.Count == 0 ? null : string.Join(ListSeparator, pieces.Select(p => p.Text));
    }

    private static DeviceBattery? Device(AppState state, string id)
    {
        foreach (DeviceBattery d in state.Devices)
        {
            if (string.Equals(d.Key, id, StringComparison.OrdinalIgnoreCase))
            {
                return d;
            }
        }

        // Kind aliases: device.mouse.battery picks the first mouse.
        return Enum.TryParse(id, ignoreCase: true, out PeripheralKind kind) ? state.Devices.FirstOrDefault(d => d.Kind == kind) : null;
    }

    private static string Clock(TimeSpan t) => t.TotalHours >= 1
        ? t.ToString(@"h\:mm\:ss", Inv)
        : t.ToString(@"m\:ss", Inv);
}
