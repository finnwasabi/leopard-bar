using LeopardBar.Core.Audio;
using LeopardBar.Core.State;
using LeopardBar.Sources.RustySteel;
using LeopardBar.Sources.Sonar;
using Windows.Media.Devices;

namespace LeopardBar.Sources.Audio;

/// <summary>
/// The output the user actually hears. RustySteel and SteelSeries Sonar make a virtual device the Windows default, so
/// the real output is the physical device they play the <c>media</c> channel on. Without them it is the Windows default
/// render device. Display only: this never changes the routing.
/// Also reads the device's shared-mode format (sample rate, bit depth, channels) from the endpoint property store.
/// </summary>
public sealed class AudioOutputReader : IDisposable
{
    private static readonly TimeSpan DeviceListTtl = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan EndpointTtl = TimeSpan.FromSeconds(30);

    /// <summary>A refused connection to a closed GG can take 2 s, so Sonar is not asked again on every poll.</summary>
    private static readonly TimeSpan SonarRetryDelay = TimeSpan.FromSeconds(3);

    private readonly SonarClient _sonar = new();
    private readonly RustySteelClient _rustySteel;
    private readonly Func<CancellationToken, Task<AudioOutput?>> _readSonar;
    private readonly Func<string, CoreAudio.Endpoint?> _getEndpoint;
    private readonly Func<CoreAudio.Endpoint?> _defaultRender;
    private readonly Dictionary<string, (DateTime At, CoreAudio.Endpoint Endpoint)> _endpoints = new(StringComparer.OrdinalIgnoreCase);
    private Uri? _sonarBase;
    private DateTime _sonarRetryAt;
    private List<SonarDevice> _sonarDevices = [];
    private DateTime _sonarDevicesAt;
    private string _sonarMode = "classic";
    private DateTime _sonarModeAt;
    private string _sonarDetail = string.Empty;

    /// <summary>Raised when Windows changes its default output (the reader should run again right away).</summary>
    public event Action? DefaultChanged;

    public AudioOutputReader()
        : this(new RustySteelClient(), null, CoreAudio.Get, CoreAudio.DefaultRender)
    {
    }

    /// <summary>For tests: every source can be replaced. A null <paramref name="readSonar"/> asks the real Sonar.</summary>
    internal AudioOutputReader(
        RustySteelClient rustySteel,
        Func<CancellationToken, Task<AudioOutput?>>? readSonar,
        Func<string, CoreAudio.Endpoint?> getEndpoint,
        Func<CoreAudio.Endpoint?> defaultRender)
    {
        _rustySteel = rustySteel;
        _readSonar = readSonar ?? ReadSonarAsync;
        _getEndpoint = getEndpoint;
        _defaultRender = defaultRender;
        MediaDevice.DefaultAudioRenderDeviceChanged += OnDefaultChanged;
    }

    /// <summary>Where the last output came from and why better sources were skipped, for the source status line.</summary>
    public string Detail { get; private set; } = string.Empty;

    /// <summary>
    /// Where to read the output from: "auto" (RustySteel, else Sonar, else Windows), "rustysteel" (else Windows),
    /// "sonar" (only Sonar; nothing when it is off) or "windows" (the Windows default device, asking nobody else).
    /// </summary>
    public string Mode { get; set; } = "auto";

    public async Task<AudioOutput?> ReadAsync(CancellationToken ct = default)
    {
        string skipped = string.Empty;
        if (Mode is "auto" or "rustysteel")
        {
            if (await _rustySteel.ReadOutputAsync(ct).ConfigureAwait(false) is { } id)
            {
                if (EndpointOf(id) is { } device)
                {
                    Detail = "RustySteel";
                    return Describe(device, "rustysteel");
                }

                skipped = "Windows does not know the device of RustySteel";
            }
            else
            {
                skipped = _rustySteel.Detail;
            }
        }

        if (Mode is "auto" or "sonar")
        {
            if (await _readSonar(ct).ConfigureAwait(false) is { } viaSonar)
            {
                Detail = "Sonar";
                return viaSonar;
            }

            if (Mode == "sonar")
            {
                Detail = "Sonar only (Settings): " + _sonarDetail;
                return null;
            }

            skipped += "; " + _sonarDetail;
        }

        if (_defaultRender() is not { } endpoint)
        {
            Detail = "no output device";
            return null;
        }

        Detail = "Windows default (" + (skipped.Length > 0 ? skipped : "chosen in Settings") + ")";
        return Describe(endpoint, "windows");
    }

    public void Dispose()
    {
        MediaDevice.DefaultAudioRenderDeviceChanged -= OnDefaultChanged;
        _rustySteel.Dispose();
        _sonar.Dispose();
    }

    /// <summary>Parses WAVEFORMATEX / WAVEFORMATEXTENSIBLE: rate at 4, bits at 14, valid bits at 18 when extensible.</summary>
    public static (int? Rate, int? Bits, int? Channels) ParseFormat(byte[]? wfx)
    {
        if (wfx is null || wfx.Length < 16)
        {
            return (null, null, null);
        }

        int tag = BitConverter.ToUInt16(wfx, 0);
        int channels = BitConverter.ToUInt16(wfx, 2);
        int rate = BitConverter.ToInt32(wfx, 4);
        int bits = BitConverter.ToUInt16(wfx, 14);
        if (tag == 0xFFFE && wfx.Length >= 20)
        {
            int valid = BitConverter.ToUInt16(wfx, 18);
            if (valid > 0)
            {
                bits = valid;
            }
        }

        return (rate, bits, channels);
    }

    private void OnDefaultChanged(object sender, DefaultAudioRenderDeviceChangedEventArgs args) => DefaultChanged?.Invoke();

    private async Task<AudioOutput?> ReadSonarAsync(CancellationToken ct)
    {
        if (_sonarBase is null && DateTime.UtcNow < _sonarRetryAt)
        {
            return null;
        }

        try
        {
            _sonarBase ??= await _sonar.ResolveAsync(ct).ConfigureAwait(false);
            if (_sonarBase is null)
            {
                _sonarDetail = "Sonar is not running";
                _sonarRetryAt = DateTime.UtcNow + SonarRetryDelay;
                return null;
            }

            // The routing is polled often (Sonar has no change events); the mode rarely changes, so ask for it every 5 s.
            if (DateTime.UtcNow - _sonarModeAt > TimeSpan.FromSeconds(5))
            {
                _sonarMode = (await _sonar.GetAsync(_sonarBase, "/mode/", ct).ConfigureAwait(false)).Trim('"');
                _sonarModeAt = DateTime.UtcNow;
            }

            string mode = _sonarMode;
            string path = mode == "stream" ? "/streamRedirections" : "/classicRedirections";
            List<SonarRedirection> redirections = SonarParser.ParseRedirections(await _sonar.GetAsync(_sonarBase, path, ct).ConfigureAwait(false));
            SonarDevice? device = SonarParser.ActiveOutput(redirections, _sonarDevices);
            if (device is null || DateTime.UtcNow - _sonarDevicesAt > DeviceListTtl)
            {
                _sonarDevices = SonarParser.ParseDevices(await _sonar.GetAsync(_sonarBase, "/audioDevices", ct).ConfigureAwait(false));
                _sonarDevicesAt = DateTime.UtcNow;
                device = SonarParser.ActiveOutput(redirections, _sonarDevices);
            }

            if (device is null)
            {
                _sonarDetail = $"Sonar ({mode}) reports no output device";
                return null;
            }

            (int? rate, int? bits, int? channels) = ParseFormat(EndpointOf(device.Id)?.Format);
            _sonarDetail = string.Empty;
            return new AudioOutput(device.FriendlyName, "sonar", rate, bits, channels);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException or System.Text.Json.JsonException or InvalidOperationException)
        {
            // Sonar restarted (new port) or closed: resolve again next time.
            _sonarBase = null;
            _sonarModeAt = default;
            _sonarRetryAt = DateTime.UtcNow + SonarRetryDelay;
            _sonarDetail = "Sonar: " + ex.Message;
            return null;
        }
    }

    private static AudioOutput Describe(CoreAudio.Endpoint endpoint, string source)
    {
        (int? rate, int? bits, int? channels) = ParseFormat(endpoint.Format);
        return new AudioOutput(endpoint.Name, source, rate, bits, channels);
    }

    /// <summary>Name and format by endpoint id, kept for a while because the output is polled twice a second.</summary>
    private CoreAudio.Endpoint? EndpointOf(string id)
    {
        if (_endpoints.TryGetValue(id, out var cached) && DateTime.UtcNow - cached.At < EndpointTtl)
        {
            return cached.Endpoint;
        }

        CoreAudio.Endpoint? endpoint = _getEndpoint(id);
        if (endpoint is not null)
        {
            _endpoints[id] = (DateTime.UtcNow, endpoint);
        }

        return endpoint;
    }
}
