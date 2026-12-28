using System.Diagnostics;
using System.Globalization;
using LeopardBar.Core.Frames;
using LeopardBar.Core.Ipc;
using LeopardBar.Core.Panel;
using LeopardBar.Core.Protocol;
using LeopardBar.Core.Settings;
using LeopardBar.Core.State;
using LeopardBar.Core.Themes;
using LeopardBar.Render;
using LeopardBar.Render.Themes;
using LeopardBar.Sources;
using LeopardBar.Sources.Panel;
using LeopardBar.Sources.Platform;
using LeopardBar.Sources.Video;
using SkiaSharp;

namespace LeopardBar.Agent;

/// <summary>
/// Wires the panel link and the frame loop.
/// <list type="bullet">
/// <item>Link thread: finds the panel, connects (handshake + brightness), and reconnects after a fault, an unplug or a wake.</item>
/// <item>Frame thread: paced by a high-resolution timer and the <see cref="FrameScheduler"/>; draws into the rotated
/// surface, encodes with TurboJPEG under the <see cref="FrameBudget"/>, and hands the newest frame to the session.</item>
/// <item>Every 10 s it logs a stats line so every budget in the plan is measured.</item>
/// <item>Settings change at run time through <see cref="Handle"/> (IPC from the window app) and are saved to config.json.</item>
/// </list>
/// </summary>
public sealed class AgentRuntime : IDisposable
{
    private static readonly TimeSpan StatsInterval = TimeSpan.FromSeconds(10);

    /// <summary>Managed heap size above which the 10 s collection also runs a full one (see the stats block).</summary>
    private const long FullCollectionHeapBytes = 32L * 1024 * 1024;
    private static readonly TimeSpan ConnectWatchdog = TimeSpan.FromSeconds(8);
    private static readonly TimeSpan PortSettle = TimeSpan.FromMilliseconds(1500);

    private readonly AgentLog _log;
    private readonly object _gate = new();
    private readonly ManualResetEventSlim _linkWake = new(false);
    private readonly HighResolutionWaiter _waiter = new();
    private readonly FramePool _pool = new();
    private readonly FrameScheduler _scheduler;
    private readonly FrameBudget _budget;
    private readonly List<double> _renderMs = [];
    private readonly Timer _nightTimer;
    private AgentSettings _settings;
    private PanelSession? _session;
    private PanelSurface? _surface;
    private PanelInfo? _panelInfo;
    private string? _portName;
    private readonly object _settingsGate = new();
    private bool _threadsStopped = true;
    private volatile bool _stopping;
    private volatile bool _suspended;
    private volatile bool _screenOff;
    private volatile bool _paused;
    private volatile bool _displaysOff;
    /// <summary>The panel is off because the displays are. Only the link thread changes it.</summary>
    private volatile bool _resting;
    private Thread? _linkThread;
    private Thread? _frameThread;
    private SourceHub? _hub;
    private bool _themeVideo;
    private bool _testPage;
    private int _themeVersion;
    private string _activeTheme = string.Empty;
    private List<string> _themeWarnings = [];
    private readonly MusicPageSwitch _pages = new();
    private AppState _state = new();
    /// <summary>Picture brightness in effect, 0 to 100 (frames are darkened in software, see <see cref="ApplyBrightness"/>).</summary>
    private int _sentBrightness = -1;

    /// <summary>
    /// Backlight sent once at connect, before live mode. The firmware stores 0x03 (getInfo reports it back) but its
    /// backlight barely changes on this panel: 95 to 10 while live and 90 to 50 showed no visible difference
    ///. The vendor app dims the picture itself instead (brightness x 0.8 in its renderer), so do that.
    /// </summary>
    private const int Backlight = 100;
    private long _reencodes;
    private double _lastGcMs;
    private int _stopCalls;
    private double _lastFps;
    private double _lastCpu;
    private long _lastWsMb;
    private string? _dumpPath;
    private readonly ManualResetEventSlim _dumped = new(false);
    private string? _dumpError;
    private byte[] _lastFrame = new byte[512 * 1024];
    private int _lastFrameLength;
    private long _frameNumber;

    public AgentRuntime(AgentLog log, AgentSettings settings)
    {
        _log = log ?? throw new ArgumentNullException(nameof(log));
        VideoPlayer.Log = _log.Write;
        VideoPlayer.CacheDirectory = Path.Combine(LeopardBar.Sources.Themes.CloudThemeStore.CacheDirectory, "video");
        _settings = (settings ?? throw new ArgumentNullException(nameof(settings))).Clone().Normalize();
        _scheduler = new FrameScheduler(_settings.MaxFps);
        _budget = new FrameBudget(_settings.MaxFrameBytes);
        _testPage = _settings.Page == "test";
        UpdateActivity();
        _hub = CreateHub(_settings);
        _nightTimer = new Timer(_ => ApplyBrightness(), null, Timeout.Infinite, Timeout.Infinite);
    }

    public event Action<string>? StatusChanged;

    /// <summary>Raised when anything the window app shows may have changed (state, link, settings, stats).</summary>
    public event Action? Changed;

    /// <summary>Raised with the new settings after <see cref="IpcCommands.SetSettings"/>.</summary>
    public event Action<AgentSettings>? SettingsChanged;

    public string Status { get; private set; } = "Starting";

    public bool Paused => _paused;

    public void Start()
    {
        _linkThread = new Thread(LinkLoop) { IsBackground = true, Name = "panel-link" };
        _frameThread = new Thread(FrameLoop) { IsBackground = true, Name = "frame-loop", Priority = ThreadPriority.BelowNormal };
        _linkThread.Start();
        _frameThread.Start();
        _hub?.Start();

        // The night window starts and ends on the minute; checking every 20 s is close enough and costs nothing.
        _nightTimer.Change(TimeSpan.FromSeconds(20), TimeSpan.FromSeconds(20));
    }

    private SourceHub CreateHub(AgentSettings settings)
    {
        // Names and hidden devices are applied per frame from the settings (StatusMapper.ForPanel), so a rename in the
        // app shows at once and the hub always reports the names the devices give.
        var hub = new SourceHub(
            new SourceHubOptions
            {
                Battery = settings.Battery,
                Processes = settings.Processes,
                AudioSource = settings.AudioSource,
                IgnoredMediaApps = settings.IgnoredMediaApps,
                IgnoredMediaTitles = settings.IgnoredMediaTitles,
                BatteryCachePath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LeopardBar", "cache", "state.json"),
            },
            _log.Write);
        hub.StateChanged += OnStateChanged;
        return hub;
    }

    private void OnStateChanged(AppState state)
    {
        AppState previous;
        lock (_gate)
        {
            previous = _state;
            _state = state;
            UpdateActivity();
            _scheduler.MarkDirty();
        }

        _waiter.Wake();
        Changed?.Invoke();
        if (previous.Media?.Title != state.Media?.Title || previous.Media?.IsPlaying != state.Media?.IsPlaying)
        {
            _log.Write(state.Media is { } m ? $"state: media [{m.AppId}] {(m.IsPlaying ? "playing" : "paused")} '{m.Title}'" : "state: media none");
        }

        if (previous.Output?.Name != state.Output?.Name)
        {
            _log.Write($"state: output [{state.Output?.Source}] {state.Output?.Name} {state.Output?.SampleRate} Hz {state.Output?.BitsPerSample} bit");
        }

        string Devices(AppState a) => string.Join(", ", a.Devices.Select(d => $"{d.Name} {d.Percent}{(d.Asleep ? " asleep" : string.Empty)}"));
        if (Devices(previous) != Devices(state))
        {
            _log.Write("state: devices " + Devices(state));
        }
    }

    /// <summary>Call with <see cref="_gate"/> held.</summary>
    private void UpdateActivity()
    {
        if (_testPage)
        {
            _scheduler.Activity = _settings.TestActivity.ToLowerInvariant() switch
            {
                "static" => ScreenActivity.Static,
                "ambient" => ScreenActivity.Ambient,
                "playing" => ScreenActivity.Playing,
                _ => ScreenActivity.Full,
            };
            return;
        }

        _scheduler.Activity = _themeVideo || _state.Media is { IsPlaying: true } ? ScreenActivity.Playing : ScreenActivity.Static;
    }

    public void TogglePause() => SetPaused(!_paused);

    public void SetPaused(bool paused)
    {
        if (_paused == paused)
        {
            return;
        }

        _paused = paused;
        _log.Write(_paused ? "streaming paused" : "streaming resumed");
        lock (_gate)
        {
            _scheduler.MarkDirty();
        }

        _waiter.Wake();
        SetStatus(_screenOff ? "Off" : _resting ? "Displays off" : _paused ? "Paused" : (_session is null ? "Panel not found" : "Connected"));
        Changed?.Invoke();
    }

    /// <summary>
    /// Off: CLEAR and close the session, so the panel is dark and nothing is sent until on. On: connect again.
    /// Uses the same path as sleep.
    /// </summary>
    public void SetScreen(bool on)
    {
        if (_screenOff == !on)
        {
            return;
        }

        _screenOff = !on;
        _log.Write(on ? "screen: on, reconnecting" : "screen: off, clearing the panel");
        if (!on)
        {
            CloseSession(sendClear: true);
            SetStatus("Off");
        }
        else
        {
            SetStatus("Reconnecting");
            _linkWake.Set();
        }

        Changed?.Invoke();
    }

    public void OnSuspend()
    {
        _log.Write("power: suspending, closing the panel session");
        _suspended = true;
        CloseSession(sendClear: true);
        SetStatus("Sleeping");
    }

    public void OnResume()
    {
        _log.Write("power: resumed, reconnecting");
        _suspended = false;
        _linkWake.Set();
    }

    /// <summary>Windows turned the displays off or on. Only signals: the link thread closes or opens the session.</summary>
    public void OnDisplays(bool off)
    {
        _displaysOff = off;
        _linkWake.Set();
    }

    private bool ShouldRest()
    {
        lock (_gate)
        {
            return _displaysOff && _settings.SleepWithDisplays;
        }
    }

    /// <summary>Answers one IPC request from the window app. Runs on an IPC thread.</summary>
    public IpcMessage Handle(IpcRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        switch (request.Command)
        {
            case IpcCommands.Status:
            case IpcCommands.Subscribe:
                return new IpcMessage { Id = request.Id, Status = Snapshot() };
            case IpcCommands.Frame:
                lock (_gate)
                {
                    if (_lastFrameLength == 0 || request.SinceFrame == _frameNumber)
                    {
                        return new IpcMessage { Id = request.Id, FrameNumber = _frameNumber };
                    }

                    // The preview asks up to 30 times a second. A pooled copy, written straight as Base64 by the IPC server
                    // and returned after the send, keeps this off the large object heap (see FullCollectionHeapBytes).
                    byte[] copy = System.Buffers.ArrayPool<byte>.Shared.Rent(_lastFrameLength);
                    _lastFrame.AsSpan(0, _lastFrameLength).CopyTo(copy);
                    return new IpcMessage
                    {
                        Id = request.Id,
                        FrameNumber = _frameNumber,
                        Frame = new ReadOnlyMemory<byte>(copy, 0, _lastFrameLength),
                        AfterSend = () => System.Buffers.ArrayPool<byte>.Shared.Return(copy),
                    };
                }

            case IpcCommands.SetScreen when request.ScreenOn is bool on:
                SetScreen(on);
                return new IpcMessage { Id = request.Id, Status = Snapshot() };
            case IpcCommands.SetPaused when request.Paused is bool paused:
                SetPaused(paused);
                return new IpcMessage { Id = request.Id, Status = Snapshot() };
            case IpcCommands.SetSettings when request.Settings is not null:
                ApplySettings(request.Settings.Clone().Normalize());
                return new IpcMessage { Id = request.Id, Status = Snapshot() };
            case IpcCommands.State:
                lock (_gate)
                {
                    return new IpcMessage { Id = request.Id, State = StateSnapshot.From(StatusMapper.ForPanel(_state, _settings)) };
                }

            case IpcCommands.DumpFrame when !string.IsNullOrWhiteSpace(request.Path):
                return DumpFrame(request);
            case IpcCommands.ReloadTheme:
                Interlocked.Increment(ref _themeVersion);
                _waiter.Wake();
                return new IpcMessage { Id = request.Id, Status = Snapshot() };
            default:
                return new IpcMessage { Id = request.Id, Ok = false, Error = $"Unknown command '{request.Command}'." };
        }
    }

    /// <summary>Asks the frame thread to save its next frame before compression, and waits for it (3 s at most).</summary>
    private IpcMessage DumpFrame(IpcRequest request)
    {
        lock (_gate)
        {
            if (_session is null || _paused)
            {
                return new IpcMessage { Id = request.Id, Ok = false, Error = "The panel is not streaming, so there is no frame to save." };
            }

            _dumped.Reset();
            _dumpError = null;
            _dumpPath = request.Path;
            _scheduler.MarkDirty();
        }

        _waiter.Wake();
        bool done = _dumped.Wait(TimeSpan.FromSeconds(3));
        lock (_gate)
        {
            _dumpPath = null;
            string? error = done ? _dumpError : "No frame was drawn within 3 s.";
            return new IpcMessage { Id = request.Id, Ok = error is null, Error = error, Status = Snapshot() };
        }
    }

    /// <summary>Writes the frame just drawn and what it was drawn with. Runs on the frame thread.</summary>
    private void WriteDump(string folder, PanelSurface surface, AppState state, DateTimeOffset now)
    {
        try
        {
            Directory.CreateDirectory(folder);
            using (SkiaSharp.SKData png = surface.Bitmap.Encode(SkiaSharp.SKEncodedImageFormat.Png, 100))
            using (FileStream file = File.Create(Path.Combine(folder, "frame.png")))
            {
                png.SaveTo(file);
            }

            var dump = new FrameDump
            {
                ThemeId = _activeTheme,
                Now = now,
                Width = surface.Width,
                Height = surface.Height,
                Angle = surface.Angle,
                State = StateSnapshot.From(state),
            };
            File.WriteAllText(Path.Combine(folder, "frame.json"), FrameDump.Serialize(dump));
            _log.Write($"frame: saved to {folder}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            _dumpError = "Could not save the frame: " + ex.Message;
        }
    }

    private void ApplySettings(AgentSettings next)
    {
        // IPC serves up to four connections in parallel; two settings changes that both rebuild the hub could otherwise
        // start a hub the other call already disposed and write config.json.tmp at the same time.
        lock (_settingsGate)
        {
            ApplySettingsCore(next);
        }
    }

    private void ApplySettingsCore(AgentSettings next)
    {
        AgentSettings previous;
        lock (_gate)
        {
            previous = _settings;
            _settings = next;
            _testPage = next.Page == "test";
            _scheduler.MaxFps = next.MaxFps;
            UpdateActivity();
            _scheduler.MarkDirty();
        }

        try
        {
            next.Save();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _log.Write($"config: cannot save {AgentSettings.FilePath}: {ex.Message}");
        }

        var changes = new List<string>();
        if (previous.Page != next.Page || previous.Theme != next.Theme || previous.MusicTheme != next.MusicTheme
            || previous.MusicHoldSeconds != next.MusicHoldSeconds)
        {
            changes.Add($"page {next.Page}, theme {next.Theme}, music theme {(next.MusicTheme.Length == 0 ? "off" : next.MusicTheme)}, hold {next.MusicHoldSeconds} s");
            Interlocked.Increment(ref _themeVersion);
        }

        if (previous.Brightness != next.Brightness || previous.NightDimming != next.NightDimming || previous.NightStart != next.NightStart
            || previous.NightEnd != next.NightEnd || previous.NightBrightness != next.NightBrightness)
        {
            changes.Add($"brightness {next.Brightness}, night {(next.NightDimming ? $"{next.NightStart} to {next.NightEnd} at {next.NightBrightness}" : "off")}");
            ApplyBrightness();
        }

        if (previous.SleepWithDisplays != next.SleepWithDisplays)
        {
            changes.Add($"sleep with displays {next.SleepWithDisplays}");
            _linkWake.Set();
        }

        if (previous.MaxFps != next.MaxFps)
        {
            changes.Add($"maxFps {next.MaxFps}");
        }

        if (previous.Battery != next.Battery || previous.Processes != next.Processes || previous.AudioSource != next.AudioSource
            || !previous.IgnoredMediaApps.SequenceEqual(next.IgnoredMediaApps)
            || !previous.IgnoredMediaTitles.SequenceEqual(next.IgnoredMediaTitles, StringComparer.OrdinalIgnoreCase))
        {
            // The hub keeps battery levels and seen media apps in its cache file, so a rebuild loses nothing.
            changes.Add($"battery {next.Battery}, processes {next.Processes}, audio {next.AudioSource}, ignored media {next.IgnoredMediaApps.Count}");
            SourceHub? old;
            SourceHub fresh = CreateHub(next);
            lock (_gate)
            {
                old = _hub;
                _hub = fresh;
            }

            if (old is not null)
            {
                old.StateChanged -= OnStateChanged;
                old.Dispose();
            }

            fresh.Start();
        }

        if (!previous.DeviceNames.OrderBy(p => p.Key, StringComparer.Ordinal).SequenceEqual(next.DeviceNames.OrderBy(p => p.Key, StringComparer.Ordinal))
            || !previous.HiddenDevices.SequenceEqual(next.HiddenDevices) || previous.LowBatteryPercent != next.LowBatteryPercent)
        {
            changes.Add($"devices: {next.DeviceNames.Count} renamed, {next.HiddenDevices.Count} hidden, low at {next.LowBatteryPercent}%");
        }

        _log.Write(changes.Count == 0 ? "settings: saved, nothing changed" : "settings: " + string.Join("; ", changes));
        _waiter.Wake();
        SettingsChanged?.Invoke(next);
        Changed?.Invoke();
    }

    /// <summary>
    /// Takes the brightness in effect now (day or night) for the next frames: the picture is darkened before it is
    /// compressed, which shows at once and needs no leave-live sequence (no black flash).
    /// </summary>
    private void ApplyBrightness()
    {
        int level;
        lock (_gate)
        {
            level = _settings.BrightnessAt(DateTime.Now.TimeOfDay);
            if (level == _sentBrightness)
            {
                return;
            }

            _sentBrightness = level;
            _scheduler.MarkDirty();
        }

        _waiter.Wake();
        _log.Write($"brightness: {level} (picture)");
        Changed?.Invoke();
    }

    public AgentStatus Snapshot()
    {
        lock (_gate)
        {
            AppState state = _state;
            AgentSettings settings = _settings;
            return new AgentStatus
            {
                Version = typeof(AgentRuntime).Assembly.GetName().Version?.ToString(3) ?? string.Empty,
                ProcessId = Environment.ProcessId,
                Link = Status,
                Port = _session is null ? null : _portName,
                Panel = _panelInfo is { } p
                    ? new PanelDetails { Width = p.Width, Height = p.Height, Angle = p.Angle, Firmware = p.Version, Model = p.Model }
                    : null,
                Paused = _paused,
                ScreenOn = !_screenOff,
                EffectiveBrightness = settings.BrightnessAt(DateTime.Now.TimeOfDay),
                NightActive = settings.IsNight(DateTime.Now.TimeOfDay),
                Fps = Math.Round(_lastFps, 1),
                CpuPercent = Math.Round(_lastCpu, 2),
                WorkingSetMb = _lastWsMb,
                Settings = settings.Clone(),
                ActiveTheme = _activeTheme,
                ThemeWarnings = [.. _themeWarnings],
                Sources = [.. state.Sources.Select(s => new SourceInfo { Name = s.Name, Ok = s.Ok, Detail = s.Detail })],
                Devices = StatusMapper.Devices(state.Devices, settings),
                Media = state.Media is { } m ? new MediaInfo { App = m.AppId, Title = m.Title, Artist = m.Artist, Playing = m.IsPlaying } : null,
                MediaApps = [.. _hub?.MediaApps ?? []],
                Output = state.Output is { } o
                    ? new OutputInfo { Name = o.Name, Source = o.Source, SampleRate = o.SampleRate, BitsPerSample = o.BitsPerSample }
                    : null,
                System = state.System is { } s
                    ? new SystemInfo { Source = s.Source, CpuPercent = s.CpuPercent, CpuTempC = s.CpuTempC, CpuPowerW = s.CpuPowerW, GpuPowerW = s.GpuPowerW, DiskPercent = s.DiskPercent, DiskTempC = s.DiskTempC, GpuPercent = s.GpuPercent, GpuTempC = s.GpuTempC, RamPercent = s.RamPercent }
                    : null,
            };
        }
    }

    /// <summary>Stops both threads and sends CLEAR to the panel.</summary>
    public void Stop()
    {
        // Quit calls Stop and Dispose calls it again: the second call must not touch disposed objects.
        if (Interlocked.Exchange(ref _stopCalls, 1) != 0)
        {
            return;
        }

        _stopping = true;
        _nightTimer.Change(Timeout.Infinite, Timeout.Infinite);
        _linkWake.Set();
        _waiter.Wake();
        _threadsStopped = (_frameThread?.Join(TimeSpan.FromSeconds(2)) ?? true) & (_linkThread?.Join(TimeSpan.FromSeconds(2)) ?? true);
        _hub?.Dispose();
        CloseSession(sendClear: true);
        _log.Write("stopped, CLEAR sent");
    }

    public void Dispose()
    {
        Stop();
        _nightTimer.Dispose();
        if (!_threadsStopped)
        {
            // A frame or link thread is still busy (a video decoder can take seconds to stop): it may still wait on these
            // handles or draw into the surface. The process is exiting anyway, so leave them to it.
            return;
        }

        _waiter.Dispose();
        _dumped.Dispose();
        _linkWake.Dispose();
        _surface?.Dispose();
    }

    private void SetStatus(string status)
    {
        if (status != Status)
        {
            Status = status;
            StatusChanged?.Invoke(status);
            Changed?.Invoke();
        }
    }

    private void LinkLoop()
    {
        // After an unplug, the port can reappear before the panel firmware has booted; talking to it too early has left
        // the panel unresponsive until the next replug. So once the panel has gone away, wait until its port
        // has been present for PortSettle before opening it. At agent start the panel is usually already up: no wait.
        var clock = Stopwatch.StartNew();
        bool sawAbsent = false;
        TimeSpan? presentSince = null;
        string? lastError = null;
        while (!_stopping)
        {
            bool rest = ShouldRest();
            if (rest != _resting)
            {
                _resting = rest;
                _log.Write(rest ? "displays: off, clearing the panel" : "displays: on, reconnecting");
                if (rest)
                {
                    CloseSession(sendClear: true);
                }
            }

            if (_suspended || _screenOff || rest || _session is not null)
            {
                if (rest && !_suspended && !_screenOff)
                {
                    SetStatus("Displays off");
                }

                sawAbsent = true;
                presentSince = null;
                _linkWake.Wait(TimeSpan.FromSeconds(1));
                _linkWake.Reset();
                continue;
            }

            string? port = PanelLocator.FindPortName();
            if (port is null)
            {
                MarkAbsent(ref sawAbsent, ref presentSince);
                SetStatus("Panel not found");
                _linkWake.Wait(TimeSpan.FromMilliseconds(500));
                _linkWake.Reset();
                continue;
            }

            presentSince ??= clock.Elapsed;
            TimeSpan settle = presentSince.Value + PortSettle - clock.Elapsed;
            if (sawAbsent && settle > TimeSpan.Zero)
            {
                _linkWake.Wait(settle);
                _linkWake.Reset();
                continue;
            }

            try
            {
                Connect(port);
                lastError = null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or TimeoutException or InvalidOperationException or ArgumentException)
            {
                if (ex is FileNotFoundException)
                {
                    // Still listed in SERIALCOMM but gone: the panel is unplugged or re-enumerating.
                    MarkAbsent(ref sawAbsent, ref presentSince);
                }

                string message = $"{ex.GetType().Name}: {ex.Message}";
                if (message != lastError)
                {
                    string hint = ex is UnauthorizedAccessException ? " (port busy: is the vendor app running?)" : string.Empty;
                    _log.Write($"link: connect on {port} failed: {message}{hint}");
                    lastError = message;
                }

                SetStatus(ex is UnauthorizedAccessException ? "Port busy" : ex is FileNotFoundException ? "Panel not found" : "Connect failed");
                _linkWake.Wait(ex is FileNotFoundException ? TimeSpan.FromMilliseconds(500) : TimeSpan.FromSeconds(2));
                _linkWake.Reset();
            }
        }
    }

    private static void MarkAbsent(ref bool sawAbsent, ref TimeSpan? presentSince)
    {
        sawAbsent = true;
        presentSince = null;
    }

    private void Connect(string port)
    {
        var sw = Stopwatch.StartNew();
        Win32SerialPort? io = null;
        bool done = false;
        bool hung = false;

        // Watchdog: right after a replug, opening or talking to a port whose device is still enumerating has blocked
        // for about 20 s. Closing the port from another thread cancels the pending I/O.
        using var watchdog = new Timer(_ =>
        {
            lock (_gate)
            {
                if (done)
                {
                    return;
                }

                hung = true;
            }

            _log.Write($"link: connect on {port} still blocked after {sw.ElapsedMilliseconds} ms, closing the port");
            io?.Dispose();
        }, null, ConnectWatchdog, Timeout.InfiniteTimeSpan);

        int brightness;
        lock (_gate)
        {
            brightness = _settings.BrightnessAt(DateTime.Now.TimeOfDay);
        }

        io = Win32SerialPort.Open(port, TimeSpan.FromSeconds(5));
        long openMs = sw.ElapsedMilliseconds;
        var session = new PanelSession(io, SystemPanelClock.Instance);
        PanelInfo info;
        try
        {
            info = session.Handshake(Backlight);
        }
        catch (Exception ex) when (hung && ex is not OutOfMemoryException)
        {
            session.Dispose();
            throw new TimeoutException($"Connect blocked for more than {ConnectWatchdog.TotalSeconds:F0} s (open took {openMs} ms).", ex);
        }
        catch
        {
            session.Dispose();
            throw;
        }
        finally
        {
            lock (_gate)
            {
                done = true;
            }
        }

        if (hung)
        {
            session.Dispose();
            throw new TimeoutException($"Connect blocked for more than {ConnectWatchdog.TotalSeconds:F0} s.");
        }

        if (!info.UsesLengthHeader)
        {
            session.Dispose();
            throw new InvalidOperationException($"Firmware {info.Version} is not supported (needs a version newer than 2.8).");
        }

        int width = Math.Max(info.Width, info.Height);
        int height = Math.Min(info.Width, info.Height);
        bool abandon;
        lock (_gate)
        {
            // Screen off, displays off, sleep or quit may have come while the handshake ran: their CloseSession found no session then.
            // Those flags are set before CloseSession takes this lock, so checking them here, where the session is
            // installed, leaves no gap.
            abandon = _stopping || _suspended || _screenOff || ShouldRest();
            if (!abandon)
            {
                if (_surface is null || _surface.Width != width || _surface.Height != height || _surface.Angle != info.Angle)
                {
                    _surface?.Dispose();
                    _surface = new PanelSurface(width, height, info.Angle);
                }

                session.Faulted += ex => OnFaulted(session, ex);
                session.Start();
                _session = session;
                _portName = port;
                _panelInfo = info;
                _sentBrightness = brightness;
                _scheduler.MarkDirty();
            }
        }

        if (abandon)
        {
            session.Close(sendClear: true);
            session.Dispose();
            _log.Write($"link: connected on {port} but the screen or the displays are off, sleeping or quitting; panel cleared");
            return;
        }

        _waiter.Wake();
        _log.Write(string.Create(CultureInfo.InvariantCulture,
            $"link: connected on {port} in {sw.ElapsedMilliseconds} ms (open {openMs} ms): {info.Width}x{info.Height} angle {info.Angle} firmware {info.Version} model {info.Model}, panel reported backlight {info.Brightness}, backlight set to {Backlight}, picture at {brightness}"));
        SetStatus(_paused ? "Paused" : "Connected");

        // The settings may have changed while the handshake ran.
        ApplyBrightness();
    }

    private void OnFaulted(PanelSession session, Exception ex)
    {
        _log.Write($"link: session on {_portName} faulted: {ex.GetType().Name}: {ex.Message}");
        lock (_gate)
        {
            if (!ReferenceEquals(_session, session))
            {
                return;
            }

            _session = null;
        }

        // Close on another thread: this callback runs on the session's own writer or reader thread.
        ThreadPool.QueueUserWorkItem(_ => session.Dispose());
        SetStatus("Reconnecting");
        _linkWake.Set();
    }

    private void CloseSession(bool sendClear)
    {
        PanelSession? session;
        lock (_gate)
        {
            session = _session;
            _session = null;
        }

        if (session is not null)
        {
            session.Close(sendClear);
            session.Dispose();
        }
    }

    /// <summary>Loads the theme the settings ask for. Runs on the frame thread, which owns the renderer.</summary>
    private ThemeRenderer? LoadTheme(string id)
    {
        string page;
        int maxFps;
        lock (_gate)
        {
            page = _settings.Page;
            maxFps = _settings.MaxFps;
        }

        ThemeEntry? entry = null;
        ThemeRenderer? renderer = null;
        var warnings = new List<string>();
        if (page == "theme")
        {
            try
            {
                entry = ThemeLibrary.Default.TryLoad(id);
                if (entry is not null)
                {
                    renderer = new ThemeRenderer(entry.Theme, entry.AssetDirectory,
                        path => VideoPlayer.Open(path, preferHardware: true, maxFps: Math.Min(30, maxFps)));
                }
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // Any theme that cannot be read or drawn falls back to the data page: the theme stays named in config.json,
                // so an exception escaping here would end the agent again at every sign in.
                _log.Write($"theme: cannot read {id}: {ex.GetType().Name}: {ex.Message}");
                warnings.Add($"Cannot read theme {id}: {ex.Message}");
            }

            if (renderer is null)
            {
                _log.Write($"theme: {id} not found in {ThemeLibrary.DefaultRoot}; showing the data page");
                if (warnings.Count == 0)
                {
                    warnings.Add($"Theme {id} is not in the library. Showing the data page.");
                }
            }
            else
            {
                _log.Write($"theme: {entry!.Id} {entry.Theme.Width}x{entry.Theme.Height}, {entry.Theme.Layers.Count} layers");
                foreach (string note in entry.Theme.Origin?.Warnings.Concat(renderer.Warnings) ?? renderer.Warnings)
                {
                    _log.Write("theme: " + note);
                    warnings.Add(note);
                }
            }
        }

        lock (_gate)
        {
            // A video plays at 30 fps; otherwise frames follow data changes and the clock.
            _themeVideo = renderer?.HasVideo == true;
            _activeTheme = renderer is null ? string.Empty : entry!.Id;
            _themeWarnings = warnings;
            UpdateActivity();
            _scheduler.MarkDirty();
        }

        Changed?.Invoke();
        return renderer;
    }

    private void FrameLoop()
    {
        using var encoder = new TurboJpegEncoder();
        using var page = new TestPage();
        using var dataPage = new DataPage();
        ThemeRenderer? theme = null;
        int loadedTheme = -1;
        string loadedId = string.Empty;

        var clock = Stopwatch.StartNew();
        TimeSpan nextStats = StatsInterval;
        Process self = Process.GetCurrentProcess();
        TimeSpan cpuAtLast = self.TotalProcessorTime;
        TimeSpan wallAtLast = TimeSpan.Zero;
        int gen0 = GC.CollectionCount(0);
        int gen2 = GC.CollectionCount(2);

        try
        {
            while (!_stopping)
            {
                TimeSpan now = clock.Elapsed;
                int wantedTheme = Volatile.Read(ref _themeVersion);
                string wantedId;
                bool musicPage;
                TimeSpan? switchAt;
                lock (_gate)
                {
                    wantedId = _pages.Choose(_settings.Theme, _settings.MusicTheme, TimeSpan.FromSeconds(_settings.MusicHoldSeconds),
                        _state.Media is { IsPlaying: true }, now);
                    musicPage = wantedId != _settings.Theme;
                    switchAt = _pages.NextChange;
                }

                if (wantedTheme != loadedTheme || wantedId != loadedId)
                {
                    if (wantedId != loadedId && loadedTheme >= 0)
                    {
                        _log.Write($"page: {(musicPage ? "music" : "main")} theme {wantedId}");
                    }

                    theme?.Dispose();
                    theme = null;
                    loadedTheme = wantedTheme;
                    loadedId = wantedId;
                    theme = LoadTheme(wantedId);
                }

                if (now >= nextStats)
                {
                    self.Refresh();
                    TimeSpan cpu = self.TotalProcessorTime;
                    LogStats(now - wallAtLast, cpu - cpuAtLast, self, GC.CollectionCount(0) - gen0, GC.CollectionCount(2) - gen2, _lastGcMs,
                        theme?.HeldImageBytes ?? 0);

                    // SkiaSharp creates small managed wrappers around native objects in draw calls (text, gradients). The managed
                    // heap grows so slowly that the GC almost never runs, so their native memory waited for finalizers: the
                    // 30 minute soak grew from 18 to 72 MB private. A gen 0 collection every 10 s keeps it flat.
                    long gcStart = Stopwatch.GetTimestamp();
                    GC.Collect(0, GCCollectionMode.Forced, blocking: true);
                    GC.WaitForPendingFinalizers();

                    // Gen 0 never reaches the large object heap. The window app's preview asks for frames over the pipe, and each
                    // reply builds a Base64 string and a JSON line of several hundred KB there: opening the app three times
                    // left 200 MB of such garbage that no collection ever came back for. The heap is a few MB
                    // in normal running, so a full collection whenever it passes the threshold costs nothing otherwise.
                    if (GC.GetGCMemoryInfo().HeapSizeBytes > FullCollectionHeapBytes)
                    {
                        // Compacting the large object heap too lets the GC hand the freed space back: without it private bytes
                        // stayed 66 MB high after the managed heap was back to 4 MB.
                        System.Runtime.GCSettings.LargeObjectHeapCompactionMode = System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
                        GC.Collect(2, GCCollectionMode.Forced, blocking: true, compacting: true);
                        GC.WaitForPendingFinalizers();
                    }

                    _lastGcMs = Stopwatch.GetElapsedTime(gcStart).TotalMilliseconds;
                    cpuAtLast = cpu;
                    wallAtLast = now;
                    gen0 = GC.CollectionCount(0);
                    gen2 = GC.CollectionCount(2);
                    nextStats = now + StatsInterval;
                    Changed?.Invoke();
                }

                PanelSession? session;
                PanelSurface? surface;
                TimeSpan? deadline;
                bool testPage;
                lock (_gate)
                {
                    session = _session;
                    surface = _surface;
                    testPage = _testPage;
                    deadline = session is null || _paused ? null : _scheduler.NextDeadline(now);
                }

                if (!testPage && session is not null && !_paused && (theme is null || theme.HasClock || theme.HasSparkline || theme.HasMedia))
                {
                    // Clocks with seconds and media progress: draw at least on every new second; sparklines sample every 500 ms.
                    int ms = DateTime.Now.Millisecond;
                    TimeSpan tick = theme is { HasSparkline: true } ? TimeSpan.FromMilliseconds(500 - (ms % 500)) : TimeSpan.FromMilliseconds(1000 - ms);
                    deadline = deadline is null ? now + tick : Min(deadline.Value, now + tick);
                }

                if (!testPage && session is not null && !_paused && theme is { Animating: true })
                {
                    // Sliding text or a fade: keep drawing at up to 30 fps until it stops moving.
                    TimeSpan next = now + TimeSpan.FromMilliseconds(1000.0 / 30);
                    deadline = deadline is null ? next : Min(deadline.Value, next);
                }

                if (switchAt is { } back)
                {
                    // The music hold runs out: wake then to switch back to the main theme.
                    deadline = deadline is null ? back : Min(deadline.Value, back);
                }

                if (deadline is null || deadline.Value > now)
                {
                    // Sleep until the next frame, the next stats line, or a wake (connect, pause, stop, settings).
                    TimeSpan untilStats = nextStats - now;
                    TimeSpan wait = deadline is null ? untilStats : Min(deadline.Value - now, untilStats);
                    _waiter.Wait(wait);
                    continue;
                }

                if (session is null || surface is null)
                {
                    continue;
                }

                try
                {
                    RenderAndSubmit(session, surface, page, dataPage, testPage ? null : theme, testPage, encoder, now);
                }
                catch (Exception ex)
                {
                    // A frame must never take the agent down. Log, mark dirty and retry on the next tick.
                    _log.Write($"frame: {ex.GetType().Name}: {ex.Message}");
                    lock (_gate)
                    {
                        _scheduler.OnRendered(now);
                        _scheduler.MarkDirty();
                    }

                    _waiter.Wait(TimeSpan.FromMilliseconds(250));
                }
            }
        }
        finally
        {
            theme?.Dispose();
        }
    }

    private void RenderAndSubmit(PanelSession session, PanelSurface surface, TestPage page, DataPage dataPage, ThemeRenderer? theme,
        bool testPage, TurboJpegEncoder encoder, TimeSpan now)
    {
        long start = Stopwatch.GetTimestamp();
        if (!testPage)
        {
            AppState state;
            string? dump;
            lock (_gate)
            {
                state = StatusMapper.ForPanel(_state, _settings);
                dump = _dumpPath;
                if (theme is not null)
                {
                    theme.LowBatteryPercent = _settings.LowBatteryPercent;
                }
            }

            DateTimeOffset wall = DateTimeOffset.Now;
            if (theme is not null)
            {
                surface.DrawTheme(theme, state, wall);
            }
            else
            {
                dataPage.Draw(surface.BeginFrame(), surface.Width, surface.Height, state, wall);
            }

            if (dump is not null)
            {
                // Saved before the brightness step: the editor preview is compared at full brightness.
                WriteDump(dump, surface, state, wall);
                lock (_gate)
                {
                    _dumpPath = null;
                }

                _dumped.Set();
            }
        }
        else
        {
            page.Status = _portName ?? string.Empty;
            page.Draw(surface.BeginFrame(), surface.Width, surface.Height, now.TotalSeconds);
        }

        int dim;
        lock (_gate)
        {
            dim = _sentBrightness;
        }

        if (dim is >= 0 and < 100)
        {
            // One translucent black fill over the finished frame: pixel x level / 100.
            SkiaSharp.SKCanvas canvas = surface.BeginFrame();
            canvas.DrawColor(new SkiaSharp.SKColor(0, 0, 0, (byte)Math.Round((100 - dim) * 255 / 100.0)), SkiaSharp.SKBlendMode.SrcOver);
        }

        ReadOnlySpan<byte> jpeg = encoder.Encode(surface.Bitmap, _budget.Quality);
        while (!_budget.Accept(jpeg.Length))
        {
            _reencodes++;
            jpeg = encoder.Encode(surface.Bitmap, _budget.Quality);
        }

        if (!JpegSanitizer.IsClean(jpeg))
        {
            jpeg = JpegSanitizer.Strip(jpeg);
        }

        FrameBuffer frame = ImageFrame.WrapInto(jpeg, _pool);
        double ms = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        lock (_gate)
        {
            _renderMs.Add(ms);
            _scheduler.OnRendered(now);

            // Keep a copy for the app's live preview: one memcpy into a reused buffer, no allocation per frame.
            if (jpeg.Length > _lastFrame.Length)
            {
                _lastFrame = new byte[jpeg.Length];
            }

            jpeg.CopyTo(_lastFrame);
            _lastFrameLength = jpeg.Length;
            _frameNumber++;
        }

        session.SubmitFrame(frame);
    }

    private void LogStats(TimeSpan wall, TimeSpan cpu, Process self, int gen0, int gen2, double gcMs, long imageBytes)
    {
        PanelWriteStats? writes;
        List<double> render;
        lock (_gate)
        {
            writes = _session?.TakeStats();
            render = [.. _renderMs];
            _renderMs.Clear();
        }

        double seconds = Math.Max(0.001, wall.TotalSeconds);
        double cpuPct = cpu.TotalMilliseconds / wall.TotalMilliseconds / Environment.ProcessorCount * 100;
        render.Sort();
        List<double> write = writes is null ? [] : [.. writes.WriteMs.Order()];
        List<double> gaps = writes is null ? [] : [.. writes.GapMs.Order()];
        int frames = writes?.Frames ?? 0;
        double kb = frames == 0 ? 0 : writes!.Bytes / 1024.0 / frames;
        lock (_gate)
        {
            _lastFps = frames / seconds;
            _lastCpu = cpuPct;
            _lastWsMb = self.WorkingSet64 / 1048576;
        }

        _log.Write(string.Create(CultureInfo.InvariantCulture,
            $"stats: status={Status} fps={frames / seconds:F1} target={_scheduler.TargetFps} replaced={writes?.Replaced ?? 0} q={_budget.Quality} reencodes={_reencodes} frameKB={kb:F0} " +
            $"render+enc p50/p95/p99={P(render, 50):F2}/{P(render, 95):F2}/{P(render, 99):F2} ms " +
            $"write p50/p95/max={P(write, 50):F2}/{P(write, 95):F2}/{(write.Count > 0 ? write[^1] : 0):F2} ms " +
            $"gap p50/p99/max={P(gaps, 50):F1}/{P(gaps, 99):F1}/{(gaps.Count > 0 ? gaps[^1] : 0):F1} ms " +
            $"cpu={cpuPct:F2}% ws={self.WorkingSet64 / 1048576}MB private={self.PrivateMemorySize64 / 1048576}MB gc0={gen0} gc2={gen2} gcMs={gcMs:F2} pool={_pool.Created} rx={writes?.BytesRead ?? 0}B " +
            $"mem: managed={GC.GetGCMemoryInfo().HeapSizeBytes / 1048576.0:F1}MB video={VideoPlayer.BufferBytes / 1048576.0:F1}MB " +
            $"images={imageBytes / 1048576.0:F1}MB skia={SKGraphics.GetResourceCacheTotalBytesUsed() / 1048576.0:F1}MB fonts={SKGraphics.GetFontCacheUsed() / 1048576.0:F1}MB"));
    }

    private static TimeSpan Min(TimeSpan a, TimeSpan b) => a < b ? a : b;

    private static double P(List<double> sorted, int pct) =>
        sorted.Count == 0 ? 0 : sorted[Math.Min(sorted.Count - 1, Math.Max(0, (int)Math.Ceiling(pct / 100.0 * sorted.Count) - 1))];
}
