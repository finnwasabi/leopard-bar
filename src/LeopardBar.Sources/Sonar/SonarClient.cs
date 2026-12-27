using System.Net;
using System.Text.Json;
using LeopardBar.Core.Audio;

namespace LeopardBar.Sources.Sonar;

/// <summary>
/// Reads SteelSeries Sonar's local web API. The GG engine address comes from <c>coreProps.json</c>; the engine's
/// <c>/subApps</c> gives Sonar's own web server address, which changes on every Sonar start.
/// Only GET requests are sent: this app displays the output, it never changes it.
/// </summary>
public sealed class SonarClient : IDisposable
{
    public static readonly string CorePropsPath =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "SteelSeries", "GG", "coreProps.json");

    private readonly HttpClient _http;

    public SonarClient()
    {
        var handler = new HttpClientHandler
        {
            // The GG engine serves a self-signed certificate. Accept it only for loopback hosts.
            ServerCertificateCustomValidationCallback = (request, _, _, errors) =>
                errors == System.Net.Security.SslPolicyErrors.None
                || (request.RequestUri is { } uri && IPAddress.TryParse(uri.Host, out IPAddress? ip) && IPAddress.IsLoopback(ip)),
            UseProxy = false,
        };
        _http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(3) };
    }

    /// <summary>Resolves Sonar's web server address, or null when GG or Sonar is not running.</summary>
    public async Task<Uri?> ResolveAsync(CancellationToken ct = default)
    {
        if (!File.Exists(CorePropsPath))
        {
            return null;
        }

        string engine;
        using (JsonDocument props = JsonDocument.Parse(await File.ReadAllTextAsync(CorePropsPath, ct).ConfigureAwait(false)))
        {
            engine = props.RootElement.TryGetProperty("ggEncryptedAddress", out JsonElement e) ? e.GetString() ?? string.Empty : string.Empty;
        }

        if (engine.Length == 0 || !IsLoopbackHostPort(engine))
        {
            return null;
        }

        string subApps = await _http.GetStringAsync(new Uri($"https://{engine}/subApps"), ct).ConfigureAwait(false);
        string? web = SonarParser.ParseWebServerAddress(subApps);
        return web is null || !Uri.TryCreate(web, UriKind.Absolute, out Uri? uri) || !IPAddress.TryParse(uri.Host, out IPAddress? ip) || !IPAddress.IsLoopback(ip)
            ? null
            : uri;
    }

    public Task<string> GetAsync(Uri baseUri, string path, CancellationToken ct = default) =>
        _http.GetStringAsync(new Uri(baseUri, path), ct);

    public void Dispose() => _http.Dispose();

    private static bool IsLoopbackHostPort(string hostPort)
    {
        int colon = hostPort.LastIndexOf(':');
        string host = colon > 0 ? hostPort[..colon] : hostPort;
        return IPAddress.TryParse(host, out IPAddress? ip) && IPAddress.IsLoopback(ip);
    }
}
