using System.Diagnostics;
using LeopardBar.Core.Devices;
using LeopardBar.Core.State;
using LeopardBar.Sources.Audio;
using LeopardBar.Sources.Battery;
using LeopardBar.Sources.Dsx;
using LeopardBar.Sources.Media;
using LeopardBar.Sources.Platform;
using LeopardBar.Sources.Sensors;

namespace LeopardBar.Sources;

public sealed record SourceHubOptions
{
    public TimeSpan SensorInterval { get; init; } = TimeSpan.FromSeconds(1);

    public TimeSpan ProcessInterval { get; init; } = TimeSpan.FromSeconds(3);

    /// <summary>RustySteel and Sonar have no change events, so their routing is polled. 0.5 s keeps an output switch under a second.</summary>
    public TimeSpan AudioInterval { get; init; } = TimeSpan.FromMilliseconds(500);

    public TimeSpan BatteryInterval { get; init; } = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Poll interval while a device is connected but has no level yet (after a restart, or a receiver like the Incott
    /// 8K that only reports in packets the mouse pushes). Shorter, so the level shows soon after the device wakes.
    /// </summary>
    public TimeSpan BatteryWaitInterval { get; init; } = TimeSpan.FromSeconds(8);

    /// <summary>File that keeps the last battery levels across agent restarts; null keeps them in memory only.</summary>
    public string? BatteryCachePath { get; init; }

    /// <summary>"auto", "rustysteel", "sonar" or "windows": where the audio output name comes from.</summary>
    public string AudioSource { get; init; } = "auto";

    /// <summary>Media app ids (SMTC source app ids) whose sessions are ignored.</summary>
    public IReadOnlyCollection<string> IgnoredMediaApps { get; init; } = [];

    /// <summary>Titles of media sessions that are ignored (see <see cref="StateRules.IsIgnoredTitle"/>).</summary>
    public IReadOnlyCollection<string> IgnoredMediaTitles { get; init; } = [];

    public TimeSpan DsxInterval { get; init; } = TimeSpan.FromSeconds(10);

    public bool Processes { get; init; } = true;

    public bool Battery { get; init; } = true;

    /// <summary>Display names by device key (BatteryHub key or "dsx:MAC"), from the user's config.</summary>
    public IReadOnlyDictionary<string, string> DeviceNames { get; init; } = new Dictionary<string, string>();
}

/// <summary>
/// Runs every data source on its own cadence and merges them into one <see cref="AppState"/>.
/// <see cref="StateChanged"/> fires only when the merged state differs (record equality), so a source that repeats
/// the same value never costs a frame. Each source is isolated: one failing only marks its status line.
/// Media and the Windows default output are event driven; sensors, RustySteel, Sonar, processes, battery and DSX are polled.
/// </summary>
public sealed class SourceHub : IDisposable
{
    private readonly SourceHubOptions _options;
    private readonly Action<string> _log;
    private readonly object _gate = new();
    private readonly SystemSensors _sensors = new();
    private readonly ProcessMonitor _processes = new();
    private readonly MediaWatcher _media = new();
    private readonly AudioOutputReader _audio = new();
    private readonly BatteryTracker _battery = new();
    private readonly Dictionary<string, SourceStatus> _status = new(StringComparer.Ordinal);
    private readonly List<Timer> _timers = [];
    private readonly CancellationTokenSource _stop = new();
    private int _disposed;
    private IReadOnlyList<DeviceBattery> _hubDevices = [];
    private IReadOnlyList<DeviceBattery> _dsxDevices = [];

    /// <summary>DSX answered its last query (pipe or console): its virtual pad then hides behind BatteryHub's gamepads.</summary>
    private bool _dsxRunning;

    /// <summary>BatteryHub saw a PlayStation pad on its last poll (see <see cref="BatteryLoop"/>).</summary>
    private bool _hubHadPlayStationPad;

    /// <summary>Sony HID arrivals (a pad turned on): DSX is asked right away instead of at its idle interval.</summary>
    private const string SonyVendorId = "054C";
    private DeviceArrivals? _arrivals;
    private int _arrivalPending;
    private int _dsxQuickRetries;
    private AppState _state = new();
    private Thread? _batteryThread;
    private int _audioBusy;
    private int _dsxBusy;
    private readonly object _deliverGate = new();
    private AppState? _delivered;
    private long _nextDsxConsole;
    private readonly HashSet<string> _ignoredMedia;
    private readonly SortedSet<string> _mediaApps = new(StringComparer.Ordinal);
    private string _savedCache = string.Empty;

    public SourceHub(SourceHubOptions options, Action<string> log)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _log = log ?? throw new ArgumentNullException(nameof(log));
        _ignoredMedia = new HashSet<string>(options.IgnoredMediaApps, StringComparer.Ordinal);
        _audio.Mode = options.AudioSource;
        LoadCache();
    }

    /// <summary>Every media app id seen playing (now or in earlier runs), so the user can choose which ones to follow.</summary>
    public IReadOnlyList<string> MediaApps
    {
        get
        {
            lock (_gate)
            {
                return [.. _mediaApps];
            }
        }
    }

    public event Action<AppState>? StateChanged;

    public AppState State
    {
        get
        {
            lock (_gate)
            {
                return _state;
            }
        }
    }

    public MediaWatcher Media => _media;

    public void Start()
    {
        _media.Changed += OnMediaChanged;
        _media.Failed += ex => SetStatus("media", false, ex.Message);
        _ = Task.Run(async () =>
        {
            try
            {
                await _media.StartAsync().ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                SetStatus("media", false, ex.Message);
            }
        });

        _audio.DefaultChanged += () => _ = ReadAudioAsync();
        Every("sensors", _options.SensorInterval, ReadSensors);
        Every("audio", _options.AudioInterval, () => _ = ReadAudioAsync());
        Every("dsx", _options.DsxInterval, () => _ = ReadDsxAsync());
        try
        {
            _arrivals = new DeviceArrivals(SonyVendorId);
            _arrivals.Arrived += _ => OnSonyDeviceArrived();
        }
        catch (InvalidOperationException ex)
        {
            // Without it a pad still shows up, only later (the DSX idle interval).
            _log("dsx: no device arrival notifications: " + ex.Message);
        }
        if (_options.Processes)
        {
            Every("processes", _options.ProcessInterval, ReadProcesses);
        }

        if (_options.Battery)
        {
            _batteryThread = new Thread(BatteryLoop) { IsBackground = true, Name = "battery-poll", Priority = ThreadPriority.BelowNormal };
            _batteryThread.Start();
        }
    }

    private void OnMediaChanged(IReadOnlyList<NowPlaying> sessions, string? current)
    {
        bool newApp;
        lock (_gate)
        {
            int before = _mediaApps.Count;
            foreach (NowPlaying s in sessions)
            {
                _mediaApps.Add(s.AppId);
            }

            newApp = _mediaApps.Count != before;
        }

        // Ignored apps (Settings) never reach the panel, even when Windows names them the current session.
        // Hidden titles too: a browser reports every tab as one app, so Facebook in Chrome is told apart by its title.
        List<NowPlaying> followed = [.. sessions.Where(s => !_ignoredMedia.Contains(s.AppId)
            && !StateRules.IsIgnoredTitle(s.Title, _options.IgnoredMediaTitles))];
        string? followedCurrent = current is not null && (_ignoredMedia.Contains(current) || followed.All(s => s.AppId != current)) ? null : current;
        string detail = followed.Count == sessions.Count
            ? $"Apps with media: {sessions.Count}"
            : $"Apps with media: {sessions.Count}, ticked in Settings: {followed.Count}";
        Update(s => s with { Media = StateRules.PickMedia(followed, followedCurrent) }, "media", true, detail);
        if (newApp)
        {
            SaveCache();
        }
    }

    public void Dispose()
    {
        // The agent stops the hub on quit and again from its own Dispose; only the first call does the work.
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _stop.Cancel();
        foreach (Timer t in _timers)
        {
            t.Dispose();
        }

        _arrivals?.Dispose();
        _media.Dispose();
        _audio.Dispose();
        _sensors.Dispose();
        // A battery poll can take seconds. If the thread is still inside one, it touches _stop.Token afterwards, and a
        // disposed source would throw there and end the agent; leave the source to the GC in that case.
        if (_batteryThread is null || _batteryThread.Join(TimeSpan.FromSeconds(1)))
        {
            _stop.Dispose();
        }
    }

    private void Every(string source, TimeSpan interval, Action action)
    {
        int busy = 0;
        _timers.Add(new Timer(_ =>
        {
            if (Interlocked.Exchange(ref busy, 1) == 1)
            {
                return;
            }

            try
            {
                action();
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // An exception on a timer thread would end the agent. A source that throws something unexpected only
                // marks its own status line and is tried again on the next tick.
                SetStatus(source, false, ex.GetType().Name + ": " + ex.Message);
            }
            finally
            {
                Interlocked.Exchange(ref busy, 0);
            }
        }, null, TimeSpan.Zero, interval));
    }

    private void ReadSensors()
    {
        try
        {
            SystemSnapshot snapshot = _sensors.Read();
            Update(s => s with { System = snapshot }, "sensors", true,
                SensorDetail(snapshot));
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            SetStatus("sensors", false, ex.GetType().Name + ": " + ex.Message);
        }
    }

    private static string SensorDetail(SystemSnapshot s) => s.Source switch
    {
        "aida" => "AIDA64",
        "hwinfo" => "HWiNFO",
        "librehardwaremonitor" => "LibreHardwareMonitor",
        _ => "Windows",
    };

    private void ReadProcesses()
    {
        var sw = Stopwatch.StartNew();
        List<ProcessUsage> top;
        try
        {
            top = _processes.Read();
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            SetStatus("processes", false, ex.GetType().Name + ": " + ex.Message);
            return;
        }

        Update(s => s with { TopProcesses = new ValueList<ProcessUsage>(top) }, "processes", true, $"{sw.ElapsedMilliseconds} ms per scan");
    }

    private async Task ReadAudioAsync()
    {
        if (Interlocked.Exchange(ref _audioBusy, 1) == 1)
        {
            return;
        }

        try
        {
            AudioOutput? output = await _audio.ReadAsync(_stop.Token).ConfigureAwait(false);
            Update(s => s with { Output = output }, "audio", output is not null, _audio.Detail);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException and not OperationCanceledException)
        {
            SetStatus("audio", false, ex.Message);
        }
        finally
        {
            Interlocked.Exchange(ref _audioBusy, 0);
        }
    }

    /// <summary>
    /// A pad turned on raises several arrivals at once (its HID collections, then the virtual pad DSX makes for it). One
    /// query 2 s after the first gives DSX time to take the pad; a pad that has not reported its battery yet is asked again
    /// at the next DSX tick (see <see cref="ReadDsxAsync"/>).
    /// </summary>
    private void OnSonyDeviceArrived()
    {
        if (Interlocked.Exchange(ref _arrivalPending, 1) == 1)
        {
            return;
        }

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(TimeSpan.FromSeconds(2), _stop.Token).ConfigureAwait(false);
                _log("dsx: a Sony device arrived, asking DSX now");
                Interlocked.Exchange(ref _nextDsxConsole, 0);
                Interlocked.Exchange(ref _dsxQuickRetries, 3);
                await ReadDsxAsync().ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Shutting down.
            }
            finally
            {
                Interlocked.Exchange(ref _arrivalPending, 0);
            }
        });
    }

    private async Task ReadDsxAsync()
    {
        if (Interlocked.Exchange(ref _dsxBusy, 1) == 1)
        {
            return;
        }

        try
        {
            List<DsxDevice>? found = null;
            string via = string.Empty;
            (bool Success, string Text)? reply = await DsxPipeClient.QueryAsync("/listDevices", 300, _stop.Token).ConfigureAwait(false);
            if (reply is { } r)
            {
                found = DsxParser.ParseListDevices(r.Text);
            }
            else if (DsxConsoleClient.FindConsole() is { } console)
            {
                // DSX 3.2.0.11 and later: no DSX_Pipe, ask its console. That costs a .NET start up, so at most once a minute
                // while controllers are connected and every 3 minutes while none are.
                if (Environment.TickCount64 < _nextDsxConsole)
                {
                    return;
                }

                string? json = await DsxConsoleClient.ListDevicesJsonAsync(console, _stop.Token).ConfigureAwait(false);
                found = json is null ? null : DsxParser.ParseConsoleJson(json) ?? throw new IOException("DSX_Console reported a failure.");
                // A pad that just arrived and has no battery level yet is asked again at the next tick, 3 times at most: a
                // console run costs about 1.4 s of CPU, so a pad that never reports one must not cost that every 10 s.
                bool quick = found is { Count: > 0 } && found.Any(d => d.BatteryPercent is null) && Interlocked.Decrement(ref _dsxQuickRetries) >= 0;
                long wait = found is not { Count: > 0 } ? 180_000 : quick ? 0 : 60_000;
                _nextDsxConsole = Environment.TickCount64 + wait;
                via = " (DSX_Console)";
            }

            List<DeviceBattery> pads = found is null ? [] : [.. StateRules.FromDsx(found, DateTimeOffset.Now)];
            pads = [.. pads.Select(p => _options.DeviceNames.TryGetValue(p.Key, out string? n) ? p with { Name = n } : p)];
            lock (_gate)
            {
                _dsxDevices = pads;
                _dsxRunning = found is not null;
            }

            if (found is null)
            {
                _nextDsxConsole = 0;
            }

            Update(s => s with { Devices = StateRules.MergeDevices(_hubDevices, _dsxDevices, _dsxRunning) }, "dsx", found is not null,
                found is null ? "DSX is not running" : $"Controllers: {pads.Count}{via}");
        }
        catch (OperationCanceledException) when (_stop.IsCancellationRequested)
        {
            // Shutting down.
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // Fire and forget task: nothing observes it, so every failure has to land on the status line.
            _nextDsxConsole = Environment.TickCount64 + 60_000;
            SetStatus("dsx", false, ex.GetType().Name + ": " + ex.Message);
        }
        finally
        {
            Interlocked.Exchange(ref _dsxBusy, 0);
        }
    }

    private void BatteryLoop()
    {
        _log("battery: loading battery-core.dll");
        try
        {
            _log($"battery: battery-core ABI {BatteryCore.AbiVersion}");
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            SetStatus("battery", false, "battery-core.dll missing: " + ex.Message);
            return;
        }

        while (!_stop.IsCancellationRequested)
        {
            try
            {
                var sw = Stopwatch.StartNew();
                List<BatteryHubDevice> poll = BatteryParser.Parse(BatteryCore.PollJson());
                IReadOnlyList<DeviceBattery> devices = _battery.Update(poll, DateTimeOffset.Now, _options.DeviceNames);
                lock (_gate)
                {
                    _hubDevices = devices;
                }

                // A pad turned on while DSX runs: DSX's virtual pad shows up here first. Ask DSX now instead of after its
                // 3 minute idle interval, so the real pad appears within one DSX tick. Only on the change, so a pad DSX
                // does not list cannot make the console run every tick.
                bool playStationPad = devices.Any(StateRules.IsPlayStationPad);
                if (playStationPad && !_hubHadPlayStationPad && _dsxRunning)
                {
                    Interlocked.Exchange(ref _nextDsxConsole, 0);
                }

                _hubHadPlayStationPad = playStationPad;
                int waiting = devices.Count(d => d.Percent is null);
                Update(s => s with { Devices = StateRules.MergeDevices(_hubDevices, _dsxDevices, _dsxRunning) }, "battery", true,
                    $"Devices: {devices.Count}, read in {sw.ElapsedMilliseconds} ms{(waiting > 0 ? $", {waiting} waiting for a first level" : string.Empty)}");
                SaveCache();
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // This is a dedicated thread: an exception escaping it would end the agent.
                SetStatus("battery", false, ex.GetType().Name + ": " + ex.Message);
            }

            // Until every connected device has given a level, ask more often: the Incott 8K receiver only knows the level
            // from a packet the mouse pushes, and a poll keeps the receiver handle open to catch it.
            bool missing;
            lock (_gate)
            {
                missing = _hubDevices.Any(d => d.Percent is null);
            }

            _stop.Token.WaitHandle.WaitOne(missing ? _options.BatteryWaitInterval : _options.BatteryInterval);
        }
    }

    /// <summary>Restores the last battery levels and the media apps seen in earlier runs.</summary>
    private void LoadCache()
    {
        if (_options.BatteryCachePath is not { } path || !File.Exists(path))
        {
            return;
        }

        try
        {
            HubCache? cache = System.Text.Json.JsonSerializer.Deserialize(File.ReadAllText(path), HubCacheJson.Default.HubCache);
            if (cache is null)
            {
                return;
            }

            _battery.Seed(cache.Batteries.Where(b => b.Key.Length > 0).Select(b => new DeviceBattery
            {
                Key = b.Key,
                Name = b.Name,
                Kind = Enum.TryParse(b.Kind, out PeripheralKind kind) ? kind : PeripheralKind.Other,
                Percent = b.Percent,
                Charging = b.Charging,
                Asleep = true,
                Via = b.Via,
                UpdatedAt = b.UpdatedAt,
                Source = "batteryhub",
            }));
            foreach (string app in cache.MediaApps)
            {
                _mediaApps.Add(app);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            _log($"cache: cannot read {path}: {ex.Message}");
        }
    }

    private void SaveCache()
    {
        if (_options.BatteryCachePath is not { } path)
        {
            return;
        }

        HubCache cache;
        lock (_gate)
        {
            cache = new HubCache
            {
                Batteries =
                [
                    .. _hubDevices.Where(d => d.Percent is not null).Select(d => new CachedBattery
                    {
                        Key = d.Key,
                        Name = d.Name,
                        Kind = d.Kind.ToString(),
                        Percent = d.Percent,
                        Charging = d.Charging,
                        Via = d.Via,
                        UpdatedAt = d.UpdatedAt,
                    }),
                ],
                MediaApps = [.. _mediaApps],
            };
        }

        string json = System.Text.Json.JsonSerializer.Serialize(cache, HubCacheJson.Default.HubCache);
        if (json == _savedCache)
        {
            return;
        }

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path + ".tmp", json);
            File.Move(path + ".tmp", path, overwrite: true);
            _savedCache = json;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log($"cache: cannot write {path}: {ex.Message}");
        }
    }

    private void SetStatus(string name, bool ok, string detail) => Update(s => s, name, ok, detail);

    private void Update(Func<AppState, AppState> change, string source, bool ok, string detail)
    {
        AppState next;
        lock (_gate)
        {
            if (!_status.TryGetValue(source, out SourceStatus? old) || old.Ok != ok || old.Detail != detail)
            {
                // Log a change of state or of what the detail says ("Windows only" to "AIDA64"), not every new number in it
                // (battery poll times, scan times), so the log stays readable over a long run.
                if (old is null || old.Ok != ok || !StatusDetail.SameShape(old.Detail, detail))
                {
                    _log($"source {source}: {(ok ? "ok" : "failing")}: {detail}");
                }

                _status[source] = new SourceStatus(source, ok, detail);
            }

            next = change(_state) with { Sources = new ValueList<SourceStatus>(_status.Values.OrderBy(s => s.Name, StringComparer.Ordinal)) };
            if (next.Equals(_state))
            {
                return;
            }

            _state = next;
        }

        Deliver();
    }

    /// <summary>
    /// Raises <see cref="StateChanged"/> with the newest state, one delivery at a time. Two sources updating at once used
    /// to race here, and the listener could end up holding the older snapshot until the next change.
    /// </summary>
    private void Deliver()
    {
        lock (_deliverGate)
        {
            AppState latest;
            lock (_gate)
            {
                latest = _state;
            }

            if (ReferenceEquals(latest, _delivered))
            {
                return;
            }

            _delivered = latest;
            StateChanged?.Invoke(latest);
        }
    }
}

/// <summary>What the hub keeps across restarts (<c>%LOCALAPPDATA%\LeopardBar\cache\state.json</c>).</summary>
internal sealed class HubCache
{
    public List<CachedBattery> Batteries { get; set; } = [];

    public List<string> MediaApps { get; set; } = [];
}

internal sealed class CachedBattery
{
    public string Key { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    public string Kind { get; set; } = string.Empty;

    public int? Percent { get; set; }

    public bool Charging { get; set; }

    public string Via { get; set; } = string.Empty;

    public DateTimeOffset UpdatedAt { get; set; }
}

[System.Text.Json.Serialization.JsonSourceGenerationOptions(PropertyNamingPolicy = System.Text.Json.Serialization.JsonKnownNamingPolicy.CamelCase)]
[System.Text.Json.Serialization.JsonSerializable(typeof(HubCache))]
internal sealed partial class HubCacheJson : System.Text.Json.Serialization.JsonSerializerContext;
