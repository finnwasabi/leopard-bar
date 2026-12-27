using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using LeopardBar.Core.Settings;
using LeopardBar.Core.Side;

namespace LeopardBar.Sources.Side;

/// <summary>
/// Feeds the side column on its own background thread: the forecast of Open-Meteo for the location in the settings,
/// and the output of the user's command, once per poll interval. The command runs without a shell and without a window.
/// Pictures are kept by id, so a command can send each one once. Logs only when a fetch starts or stops failing.
/// </summary>
public sealed class SideFeed : IDisposable
{
    private const int MaxOutput = 8 << 20;
    private static readonly TimeSpan WeatherEvery = TimeSpan.FromMinutes(15);
    private static readonly TimeSpan RunTimeout = TimeSpan.FromSeconds(45);

    private readonly SideColumnSettings _settings;
    private readonly string _directory;
    private readonly Action<string> _log;
    private readonly AutoResetEvent _wake = new(false);
    private readonly Dictionary<string, byte[]> _images = new(StringComparer.Ordinal);
    private Thread? _thread;
    private HttpClient? _http;
    private volatile bool _stopping;
    private volatile SideState _state;
    private DateTimeOffset _weatherAt = DateTimeOffset.MinValue;
    private bool _failing;
    private bool _weatherFailing;

    /// <param name="settings">The side column settings.</param>
    /// <param name="directory">The settings folder: where <see cref="SideColumnSettings.Stdin"/> is looked up and the command starts.</param>
    /// <param name="log">Receives one line per change.</param>
    public SideFeed(SideColumnSettings settings, string directory, Action<string> log)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _directory = directory;
        _log = log ?? throw new ArgumentNullException(nameof(log));
        _state = new SideState { Name = settings.Name, HasCommand = settings.Command.Count > 0 };
    }

    /// <summary>Raised on the feed thread after <see cref="State"/> changed.</summary>
    public event Action? Changed;

    public SideState State => _state;

    public void Start()
    {
        _thread = new Thread(Loop) { IsBackground = true, Name = "side-feed", Priority = ThreadPriority.BelowNormal };
        _thread.Start();
    }

    /// <summary>Fetches now instead of waiting for the next interval (after a wake from sleep, say).</summary>
    public void PollNow() => _wake.Set();

    public void Dispose()
    {
        _stopping = true;
        _wake.Set();
        _thread?.Join(TimeSpan.FromSeconds(2));
        _http?.Dispose();
        _wake.Dispose();
    }

    private void Loop()
    {
        bool ownForecast = _settings is { Latitude: not null, Longitude: not null };
        while (!_stopping)
        {
            if (ownForecast && WeatherDue)
            {
                FetchWeather();
            }

            if (_state.HasCommand)
            {
                try
                {
                    RunCommand(askWeather: !ownForecast);
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    Fail(ex.GetType().Name + ": " + ex.Message);
                }
            }
            else if (!ownForecast)
            {
                return; // a clock needs no feed
            }

            if (_stopping)
            {
                return;
            }

            _wake.WaitOne(TimeSpan.FromSeconds(_settings.PollSeconds));
        }
    }

    private bool WeatherDue => DateTimeOffset.Now - _weatherAt >= WeatherEvery;

    private void SetWeather(WeatherJson? weather)
    {
        DateTimeOffset now = DateTimeOffset.Now;

        // After a failure try again at the next poll, not in 15 minutes.
        _weatherAt = weather is null ? now - WeatherEvery : now;
        if (weather is not null)
        {
            Publish(_state with { Weather = weather, WeatherAt = now });
        }
    }

    private void FetchWeather()
    {
        string? error = null;
        try
        {
            _http ??= new HttpClient { Timeout = TimeSpan.FromSeconds(15), MaxResponseContentBufferSize = 1 << 20 };
            string url = string.Create(CultureInfo.InvariantCulture,
                $"https://api.open-meteo.com/v1/forecast?latitude={_settings.Latitude}&longitude={_settings.Longitude}&current=temperature_2m,weather_code,is_day&hourly=temperature_2m,precipitation_probability,weather_code,is_day&forecast_hours=6&timezone=auto");
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            using HttpResponseMessage reply = _http.Send(request);
            reply.EnsureSuccessStatusCode();
            using var reader = new StreamReader(reply.Content.ReadAsStream(), Encoding.UTF8);
            WeatherJson? weather = OpenMeteoJson.Parse(reader.ReadToEnd());
            error = weather is null ? "no current weather in the answer" : null;
            SetWeather(weather);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or System.Text.Json.JsonException)
        {
            error = ex.Message;
            SetWeather(null);
        }

        if (error is not null != _weatherFailing)
        {
            _weatherFailing = error is not null;
            _log(_weatherFailing ? "side column: forecast failed: " + error : "side column: forecast works again");
        }
    }

    private void RunCommand(bool askWeather)
    {
        bool weather = askWeather && WeatherDue;
        (string? output, string? error) = Run(weather);
        if (_stopping)
        {
            return;
        }

        if (output is null)
        {
            Fail(error ?? "no output");
            return;
        }

        SideFeedJson? feed;
        try
        {
            feed = SideFeedJson.Parse(output);
        }
        catch (System.Text.Json.JsonException ex)
        {
            Fail("bad JSON: " + ex.Message);
            return;
        }

        if (feed is null)
        {
            Fail("empty JSON");
            return;
        }

        if (_failing)
        {
            _log($"side column: {_settings.Name} works again");
            _failing = false;
        }

        if (weather)
        {
            SetWeather(feed.Weather);
        }

        Publish(_state with
        {
            LastSuccess = DateTimeOffset.Now,
            LastError = null,
            Status = feed.Status,
            Alert = feed.Alert,

            // No "tiles" at all: the command could not read them this time, so the last ones stay.
            Tiles = feed.Tiles is null ? _state.Tiles : Tiles(feed.Tiles),
        });
    }

    private List<SideTile> Tiles(List<SideTileJson> sent)
    {
        var tiles = new List<SideTile>();
        foreach (SideTileJson t in sent.Where(t => t is not null).Take(4))
        {
            if (t.Image is { Length: > 0 } b64)
            {
                try
                {
                    _images[t.Id] = Convert.FromBase64String(b64);
                }
                catch (FormatException)
                {
                    // Drawn without a picture.
                }
            }

            DateTimeOffset? time = t.Time is > 0 and < 1e11 ? DateTimeOffset.FromUnixTimeMilliseconds((long)(t.Time.Value * 1000)) : null;
            tiles.Add(new SideTile(t.Id, t.Label ?? string.Empty, time, _images.GetValueOrDefault(t.Id)));
        }

        foreach (string id in _images.Keys.Where(id => tiles.All(t => t.Id != id)).ToList())
        {
            _images.Remove(id);
        }

        return tiles;
    }

    private void Fail(string error)
    {
        if (!_failing)
        {
            _log($"side column: {_settings.Name} failed: {error}");
            _failing = true;
        }

        Publish(_state with { LastError = error });
    }

    private void Publish(SideState next)
    {
        _state = next with { Version = _state.Version + 1 };
        Changed?.Invoke();
    }

    /// <summary>Fills in the placeholders of the command's arguments. Ids that are not plain names are left out: they come from the feed.</summary>
    internal static List<string> Arguments(IEnumerable<string> arguments, IEnumerable<string> known, bool weather)
    {
        string ids = string.Join(",", known.Where(id => id.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_')));
        return [.. arguments.Select(a => a.Replace("{known}", ids, StringComparison.Ordinal).Replace("{weather}", weather ? "1" : "0", StringComparison.Ordinal))];
    }

    /// <summary>Runs the command once. Returns its output, or null and a short reason.</summary>
    private (string? Output, string? Error) Run(bool weather)
    {
        string program = Environment.ExpandEnvironmentVariables(_settings.Command[0]);
        var psi = new ProcessStartInfo(program)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = _directory,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (string arg in Arguments(_settings.Command.Skip(1), _images.Keys, weather))
        {
            psi.ArgumentList.Add(arg);
        }

        byte[] input = _settings.Stdin is { } file ? File.ReadAllBytes(Path.Combine(_directory, file)) : [];
        using Process p = Process.Start(psi) ?? throw new InvalidOperationException("the command did not start");
        try
        {
            p.PriorityClass = ProcessPriorityClass.BelowNormal;
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
        {
            // Already gone.
        }

        Task<string> stdout = p.StandardOutput.ReadToEndAsync();
        Task<string> stderr = p.StandardError.ReadToEndAsync();
        try
        {
            p.StandardInput.BaseStream.Write(input);
            p.StandardInput.Close();
        }
        catch (IOException)
        {
            // It quit early; its exit code and error output say why.
        }

        if (!p.WaitForExit(RunTimeout))
        {
            try
            {
                p.Kill(entireProcessTree: true);
            }
            catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or AggregateException)
            {
                // Exited meanwhile.
            }

            return (null, "timed out");
        }

        if (!Task.WaitAll([stdout, stderr], TimeSpan.FromSeconds(5)))
        {
            return (null, "left a process behind that holds its output open");
        }

        if (p.ExitCode != 0)
        {
            string last = stderr.Result.Split('\n', StringSplitOptions.RemoveEmptyEntries).LastOrDefault()?.Trim() ?? string.Empty;
            return (null, $"exit code {p.ExitCode}" + (last.Length > 0 ? ": " + (last.Length > 120 ? last[..120] : last) : string.Empty));
        }

        return stdout.Result.Length > MaxOutput ? (null, "more than 8 MB of output") : (stdout.Result, null);
    }
}
