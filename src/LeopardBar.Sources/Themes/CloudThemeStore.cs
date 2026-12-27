using System.Globalization;
using System.Text.Json;

namespace LeopardBar.Sources.Themes;

/// <summary>A theme in the vendor's cloud store that fits this panel.</summary>
public sealed record CloudTheme(string ThemeId, int Width, int Height, string PackageUrl, string? CoverUrl, DateTimeOffset UpdatedAt, string Name = "");

/// <summary>
/// Read-only client for the vendor's public theme list (docs/HT-FORMAT.md). Only anonymous GETs: the list, a package and
/// a cover picture. Nothing is sent to the vendor beyond those requests. The list is cached for 6 hours under
/// <c>%LOCALAPPDATA%\LeopardBar\cache</c>. Vendor names are Chinese and are not shown; the user names a theme on import.
/// </summary>
public sealed class CloudThemeStore : IDisposable
{
    private const string ListUrl = "https://www.htssl.com/api/ht/theme/getAllThemes?visibleBrandIds[]=2&pageNum=1&pageSize=1000";
    private static readonly TimeSpan CacheAge = TimeSpan.FromHours(6);
    private static readonly HashSet<string> Hosts = new(StringComparer.OrdinalIgnoreCase) { "www.htssl.com", "theme.htssl.com" };

    // The vendor serves gzip: the 580 KB list arrives as about 53 KB. Its server is slow to start answering (1.5 to 9 s
    // measured), so the cached list is shown first and refreshed behind it.
    private readonly HttpClient _http = new(new SocketsHttpHandler { AutomaticDecompression = System.Net.DecompressionMethods.All })
    {
        Timeout = TimeSpan.FromSeconds(60),
    };

    public CloudThemeStore()
    {
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("LeopardBar/0.1");
    }

    public static string CacheDirectory => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LeopardBar", "cache");

    public static string CacheFile => Path.Combine(CacheDirectory, "cloud-themes.json");

    public static string DownloadDirectory => Path.Combine(CacheDirectory, "cloud");

    /// <summary>The list saved by the last download, however old, or null when there is none.</summary>
    public static async Task<IReadOnlyList<CloudTheme>?> CachedAsync(CancellationToken cancel = default)
    {
        if (!File.Exists(CacheFile))
        {
            return null;
        }

        try
        {
            return Parse(await File.ReadAllBytesAsync(CacheFile, cancel).ConfigureAwait(false));
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or JsonException)
        {
            return null;
        }
    }

    /// <summary>True when the saved list is younger than 6 hours.</summary>
    public static bool CacheIsFresh => File.Exists(CacheFile) && DateTime.UtcNow - File.GetLastWriteTimeUtc(CacheFile) < CacheAge;

    /// <summary>Landscape 1920×462 and portrait 462×1920 LCD themes, newest first.</summary>
    public async Task<IReadOnlyList<CloudTheme>> ListAsync(bool refresh, CancellationToken cancel = default)
    {
        byte[] json;
        if (!refresh && File.Exists(CacheFile) && DateTime.UtcNow - File.GetLastWriteTimeUtc(CacheFile) < CacheAge)
        {
            json = await File.ReadAllBytesAsync(CacheFile, cancel).ConfigureAwait(false);
        }
        else
        {
            json = await _http.GetByteArrayAsync(new Uri(ListUrl), cancel).ConfigureAwait(false);
            Directory.CreateDirectory(CacheDirectory);
            await File.WriteAllBytesAsync(CacheFile, json, cancel).ConfigureAwait(false);
        }

        return Parse(json);
    }

    public static List<CloudTheme> Parse(ReadOnlySpan<byte> json)
    {
        var result = new List<CloudTheme>();
        var reader = new Utf8JsonReader(json);
        using JsonDocument doc = JsonDocument.ParseValue(ref reader);
        if (!doc.RootElement.TryGetProperty("data", out JsonElement data) || !data.TryGetProperty("list", out JsonElement list))
        {
            throw new InvalidDataException("The theme list has an unexpected shape.");
        }

        foreach (JsonElement t in list.EnumerateArray())
        {
            if (t.TryGetProperty("isDeleted", out JsonElement del) && del.ValueKind == JsonValueKind.True)
            {
                continue;
            }

            string type = Text(t, "themeType") ?? string.Empty;
            int w = t.TryGetProperty("deviceWidth", out JsonElement dw) && dw.TryGetInt32(out int wi) ? wi : 0;
            int h = t.TryGetProperty("deviceHeight", out JsonElement dh) && dh.TryGetInt32(out int hi) ? hi : 0;
            string? package = t.TryGetProperty("packageFile", out JsonElement p) ? Text(p, "url") : null;
            string? cover = t.TryGetProperty("coverPictureFile", out JsonElement c) ? Text(c, "url") : null;
            string? id = Text(t, "themeId");
            if (type != "@lcd" || id is null || package is null || !((w == 1920 && h == 462) || (w == 462 && h == 1920)))
            {
                continue;
            }

            DateTimeOffset updated = DateTimeOffset.TryParse(Text(t, "updatedAt"), CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out DateTimeOffset u)
                ? u : default;
            result.Add(new CloudTheme(id, w, h, package, cover, updated, Text(t, "name") ?? string.Empty));
        }

        result.Sort((a, b) => b.UpdatedAt.CompareTo(a.UpdatedAt));
        return result;
    }

    /// <summary>Downloads the package to <paramref name="directory"/> (default cache) unless already there.</summary>
    public async Task<string> DownloadAsync(CloudTheme theme, string? directory = null, CancellationToken cancel = default)
    {
        ArgumentNullException.ThrowIfNull(theme);
        string dir = directory ?? DownloadDirectory;
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, Safe(theme.ThemeId) + ".ht");
        if (File.Exists(path) && new FileInfo(path).Length > 0)
        {
            return path;
        }

        byte[] data = await _http.GetByteArrayAsync(Checked(theme.PackageUrl), cancel).ConfigureAwait(false);
        await File.WriteAllBytesAsync(path + ".part", data, cancel).ConfigureAwait(false);
        File.Move(path + ".part", path, overwrite: true);
        return path;
    }

    /// <summary>Cover picture bytes (480×116 or 116×480 JPEG), cached.</summary>
    public async Task<byte[]?> CoverAsync(CloudTheme theme, CancellationToken cancel = default)
    {
        ArgumentNullException.ThrowIfNull(theme);
        if (theme.CoverUrl is null)
        {
            return null;
        }

        string path = Path.Combine(CacheDirectory, "covers", Safe(theme.ThemeId) + ".jpg");
        if (File.Exists(path))
        {
            return await File.ReadAllBytesAsync(path, cancel).ConfigureAwait(false);
        }

        byte[] data = await _http.GetByteArrayAsync(Checked(theme.CoverUrl), cancel).ConfigureAwait(false);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllBytesAsync(path, data, cancel).ConfigureAwait(false);
        return data;
    }

    /// <summary>Only HTTPS URLs on the vendor's two hosts are fetched.</summary>
    private static Uri Checked(string url)
    {
        var uri = new Uri(url);
        if (uri.Scheme != Uri.UriSchemeHttps || !Hosts.Contains(uri.Host))
        {
            throw new InvalidDataException($"Unexpected download host {uri.Host}.");
        }

        return uri;
    }

    private static string? Text(JsonElement e, string name) =>
        e.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static string Safe(string id) => new([.. id.Select(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' ? c : '_')]);

    public void Dispose() => _http.Dispose();
}
