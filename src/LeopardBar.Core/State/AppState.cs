using System.Collections;

namespace LeopardBar.Core.State;

/// <summary>A read-only list with value equality, so records that hold lists compare by content.</summary>
public sealed class ValueList<T> : IReadOnlyList<T>, IEquatable<ValueList<T>>
{
    private readonly T[] _items;

    public ValueList(IEnumerable<T> items)
    {
        _items = [.. items];
    }

    public int Count => _items.Length;

    public T this[int index] => _items[index];

    public bool Equals(ValueList<T>? other) =>
        other is not null && _items.AsSpan().SequenceEqual(other._items, EqualityComparer<T>.Default);

    public override bool Equals(object? obj) => Equals(obj as ValueList<T>);

    public override int GetHashCode()
    {
        var hash = new HashCode();
        foreach (T item in _items)
        {
            hash.Add(item);
        }

        return hash.ToHashCode();
    }

    public IEnumerator<T> GetEnumerator() => ((IEnumerable<T>)_items).GetEnumerator();

    IEnumerator IEnumerable.GetEnumerator() => _items.GetEnumerator();
}

/// <summary>CPU, GPU, memory and network readings. Null means the source does not provide that value.</summary>
public sealed record SystemSnapshot
{
    /// <summary>The program the readings come from: "aida", "hwinfo", "librehardwaremonitor", or "windows" when none runs.</summary>
    public required string Source { get; init; }

    public double? CpuPercent { get; init; }

    public double? CpuTempC { get; init; }

    public double? CpuClockMhz { get; init; }

    public double? CpuPowerW { get; init; }

    public double? GpuPercent { get; init; }

    public double? GpuTempC { get; init; }

    public double? GpuHotspotC { get; init; }

    public double? GpuClockMhz { get; init; }

    public double? GpuPowerW { get; init; }

    public double? GpuMemoryUsedMb { get; init; }

    public double? RamPercent { get; init; }

    public double? RamUsedMb { get; init; }

    public double? NetDownKBps { get; init; }

    public double? NetUpKBps { get; init; }

    public string? CpuName { get; init; }

    public string? GpuName { get; init; }

    public double? CpuVoltage { get; init; }

    public double? GpuVoltage { get; init; }

    public double? GpuFanRpm { get; init; }

    /// <summary>Effective memory speed in MT/s (AIDA64 reports "DDR4-3166").</summary>
    public double? MemClockMhz { get; init; }

    public double? RamTotalMb { get; init; }

    /// <summary>First physical disk activity percent.</summary>
    public double? DiskPercent { get; init; }

    public double? DiskReadMBps { get; init; }

    public double? DiskWriteMBps { get; init; }

    public double? DiskTempC { get; init; }

    /// <summary>System drive used and total space in GB.</summary>
    public double? DiskUsedGb { get; init; }

    public double? DiskTotalGb { get; init; }

    public double? BoardTempC { get; init; }

    public double? PumpRpm { get; init; }

    public double? ChassisFanRpm { get; init; }
}

public sealed record ProcessUsage(string Name, double CpuPercent, long WorkingSetMb);

/// <summary>What a media session is playing. Position is interpolated from the last timeline update while playing.</summary>
public sealed record NowPlaying
{
    public required string AppId { get; init; }

    public required string Title { get; init; }

    public string Artist { get; init; } = string.Empty;

    public string Album { get; init; } = string.Empty;

    public bool IsPlaying { get; init; }

    /// <summary>Position reported by the player at <see cref="PositionAt"/>.</summary>
    public TimeSpan Position { get; init; }

    public TimeSpan Duration { get; init; }

    public DateTimeOffset PositionAt { get; init; }

    /// <summary>Changes whenever the artwork bytes change; the bytes themselves live in <see cref="Artwork"/>.</summary>
    public int ArtworkVersion { get; init; }

    /// <summary>Encoded artwork (PNG or JPEG) as the player provides it. Excluded from equality; see <see cref="ArtworkVersion"/>.</summary>
    public ReadOnlyMemory<byte> Artwork { get; init; }

    public bool CanPause { get; init; }

    public bool CanNext { get; init; }

    public bool CanPrevious { get; init; }

    /// <summary>
    /// Where playback is at <paramref name="now"/>. Chrome updates the timeline only on play, pause, seek and track change
    ///, so while playing the position advances with the clock, clamped to the duration.
    /// </summary>
    public TimeSpan PositionNow(DateTimeOffset now)
    {
        TimeSpan p = IsPlaying && PositionAt != default ? Position + (now - PositionAt) : Position;
        if (p < TimeSpan.Zero)
        {
            p = TimeSpan.Zero;
        }

        return Duration > TimeSpan.Zero && p > Duration ? Duration : p;
    }

    public bool Equals(NowPlaying? other) =>
        other is not null && AppId == other.AppId && Title == other.Title && Artist == other.Artist && Album == other.Album
        && IsPlaying == other.IsPlaying && Position == other.Position && Duration == other.Duration && PositionAt == other.PositionAt
        && ArtworkVersion == other.ArtworkVersion && CanPause == other.CanPause && CanNext == other.CanNext && CanPrevious == other.CanPrevious;

    public override int GetHashCode() => HashCode.Combine(AppId, Title, Artist, IsPlaying, Position, Duration, ArtworkVersion);
}

/// <summary>The audio output the user listens on.</summary>
/// <param name="Source">"rustysteel" (RustySteel routing), "sonar" (SteelSeries Sonar routing) or "windows" (default render device).</param>
public sealed record AudioOutput(string Name, string Source, int? SampleRate = null, int? BitsPerSample = null, int? Channels = null)
{
    /// <summary>The name to show for a <see cref="Source"/> value.</summary>
    public static string SourceLabel(string? source) => source switch
    {
        "rustysteel" => "RustySteel",
        "sonar" => "Sonar",
        _ => "Windows",
    };
}

public enum PeripheralKind
{
    Other,
    Mouse,
    Keyboard,
    Headset,
    Gamepad,
    Phone,
    Speaker,
}

/// <summary>A wireless device with its battery. Percent is null when unknown.</summary>
public sealed record DeviceBattery
{
    public required string Key { get; init; }

    public required string Name { get; init; }

    public PeripheralKind Kind { get; init; }

    public int? Percent { get; init; }

    public bool Charging { get; init; }

    /// <summary>The device sleeps; <see cref="Percent"/> is the last value seen at <see cref="UpdatedAt"/>.</summary>
    public bool Asleep { get; init; }

    public string Via { get; init; } = string.Empty;

    /// <summary>When <see cref="Percent"/> was last read from the device.</summary>
    public DateTimeOffset UpdatedAt { get; init; }

    /// <summary>"batteryhub" or "dsx".</summary>
    public string Source { get; init; } = string.Empty;
}

/// <summary>Whether each source currently delivers data, with a short reason when it does not.</summary>
public sealed record SourceStatus(string Name, bool Ok, string Detail);

/// <summary>Everything the dashboards draw. Record equality drives "draw only when something changed".</summary>
public sealed record AppState
{
    public SystemSnapshot? System { get; init; }

    public ValueList<ProcessUsage> TopProcesses { get; init; } = new([]);

    public NowPlaying? Media { get; init; }

    public AudioOutput? Output { get; init; }

    public ValueList<DeviceBattery> Devices { get; init; } = new([]);

    public ValueList<SourceStatus> Sources { get; init; } = new([]);
}
