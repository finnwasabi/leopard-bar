using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using LeopardBar.Core.Ipc;
using LeopardBar.Core.Updates;

namespace LeopardBar.Sources.Updates;

public sealed class UpdateOptions
{
    public const string Releases = "https://github.com/finnwasabi/leopard-bar/releases";

    /// <summary>The version that runs now.</summary>
    public required Version Current { get; init; }

    /// <summary>Where the installer is downloaded to and the time of the last check is kept.</summary>
    public required string Directory { get; init; }

    /// <summary>Folder of <c>update.json</c>.</summary>
    public Uri LatestUrl { get; init; } = new(Releases + "/latest/download/");

    /// <summary>Folder of one release's files; {0} is the version.</summary>
    public string ReleaseUrl { get; init; } = Releases + "/download/v{0}/";

    public string PublicKey { get; init; } = UpdateManifest.PublicKey;

    /// <summary>False for a copy the installer did not put there (built from source): it is not updated.</summary>
    public bool Supported { get; init; } = true;

    /// <summary>Checks and downloads wait while this is true.</summary>
    public Func<bool> Busy { get; init; } = UpdateService.FullScreenAppRunning;
}

/// <summary>
/// Looks for a new release once a day, downloads its installer in the background and checks signature, size and hash.
/// It never installs by itself: that is a click of the user (<see cref="Install"/>). Waits while a game or another full
/// screen app runs.
/// </summary>
public sealed partial class UpdateService : IDisposable
{
    private static readonly TimeSpan CheckEvery = TimeSpan.FromHours(24);
    private static readonly TimeSpan FirstLook = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan LookEvery = TimeSpan.FromMinutes(30);

    private readonly UpdateOptions _options;
    private readonly Action<string> _log;
    private readonly SemaphoreSlim _running = new(1, 1);
    private readonly CancellationTokenSource _stop = new();
    private readonly Timer _timer;
    private volatile UpdateInfo _info;
    private string? _installer;
    private UpdateManifest? _manifest;

    public UpdateService(UpdateOptions options, bool enabled, Action<string> log)
    {
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _log = log ?? throw new ArgumentNullException(nameof(log));
        Enabled = enabled;
        _info = new UpdateInfo { State = options.Supported ? UpdateState.Idle : UpdateState.Unsupported, LastCheck = ReadLastCheck() };
        _timer = new Timer(_ => Look(), null, Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    /// <summary>Raised after <see cref="Info"/> changed, on a pool thread.</summary>
    public event Action? Changed;

    public UpdateInfo Info => _info;

    /// <summary>The daily check. <see cref="CheckAsync"/> works either way.</summary>
    public bool Enabled { get; set; }

    public void Start()
    {
        if (_options.Supported)
        {
            _timer.Change(FirstLook, LookEvery);
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        _timer.Dispose();
    }

    private void Look()
    {
        bool due = _info.LastCheck is not { } last || DateTimeOffset.Now - last >= CheckEvery || last > DateTimeOffset.Now;

        // An installer that is still here was downloaded before a restart: offer it again now, not a day later.
        due |= _info.State == UpdateState.Idle && HasInstaller();
        if (Enabled && due && _info.State != UpdateState.Ready && !_options.Busy())
        {
            _ = CheckAsync();
        }
    }

    /// <summary>Checks now and downloads a newer version. A second call while one runs does nothing.</summary>
    public async Task CheckAsync()
    {
        if (!_options.Supported || !await _running.WaitAsync(0).ConfigureAwait(false))
        {
            return;
        }

        try
        {
            Set(new UpdateInfo { State = UpdateState.Checking, LastCheck = _info.LastCheck });
            using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("LeopardBar/" + _options.Current.ToString(3));
            byte[] manifest = await SmallFileAsync(http, UpdateManifest.FileName).ConfigureAwait(false);
            string signature = System.Text.Encoding.ASCII.GetString(await SmallFileAsync(http, UpdateManifest.SignatureName).ConfigureAwait(false));
            UpdateManifest latest = UpdateManifest.TryRead(manifest, signature, _options.PublicKey, out string error) ?? throw new InvalidDataException(error);
            DateTimeOffset now = DateTimeOffset.Now;
            WriteLastCheck(now);
            if (!latest.IsNewerThan(_options.Current))
            {
                CleanUp(keep: null);
                Set(new UpdateInfo { State = UpdateState.Current, LastCheck = now });
                return;
            }

            string file = Path.Combine(_options.Directory, latest.InstallerName);
            if (!Matches(file, latest))
            {
                _log($"update: downloading {latest.Version}, {latest.Size} bytes");
                await DownloadAsync(http, latest, file, now).ConfigureAwait(false);
            }

            CleanUp(keep: file);
            _manifest = latest;
            _installer = file;
            _log($"update: {latest.Version} is ready to install");
            Set(new UpdateInfo { State = UpdateState.Ready, Version = latest.Version, LastCheck = now });
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or UnauthorizedAccessException or InvalidDataException or OperationCanceledException)
        {
            if (!_stop.IsCancellationRequested)
            {
                _log("update: " + ex.Message);
                Set(new UpdateInfo { State = UpdateState.Failed, Error = ex.Message, LastCheck = _info.LastCheck });
            }
        }
        finally
        {
            _running.Release();
        }
    }

    /// <summary>Starts the downloaded installer, which closes the app and the agent, replaces them and starts them again.</summary>
    /// <returns>Null, or why it did not start.</returns>
    public string? Install()
    {
        if (_installer is not { } file || _manifest is not { } manifest)
        {
            return "No update has been downloaded.";
        }

        try
        {
            // Held open without write sharing until the installer runs, so what was checked is what starts.
            using var hold = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (!Matches(hold, manifest))
            {
                _installer = null;
                Set(new UpdateInfo { State = UpdateState.Failed, Error = "The downloaded file changed. Check again.", LastCheck = _info.LastCheck });
                return "The downloaded file changed. Check again.";
            }

            var start = new ProcessStartInfo(file) { UseShellExecute = false, WorkingDirectory = _options.Directory };
            foreach (string arg in new[] { "/VERYSILENT", "/SUPPRESSMSGBOXES", "/NORESTART", "/UPDATE=1" })
            {
                start.ArgumentList.Add(arg);
            }

            using Process? p = Process.Start(start);
            _log($"update: installing {manifest.Version}");
            return p is null ? "The installer did not start." : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception)
        {
            _log("update: cannot start the installer: " + ex.Message);
            return "Could not start the installer: " + ex.Message;
        }
    }

    private async Task<byte[]> SmallFileAsync(HttpClient http, string name)
    {
        using HttpResponseMessage reply = await http.GetAsync(new Uri(_options.LatestUrl, name), HttpCompletionOption.ResponseHeadersRead, _stop.Token).ConfigureAwait(false);
        reply.EnsureSuccessStatusCode();
        using Stream body = await reply.Content.ReadAsStreamAsync(_stop.Token).ConfigureAwait(false);
        var buffer = new byte[16 * 1024];
        int length = await body.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, _stop.Token).ConfigureAwait(false);
        return length < buffer.Length ? buffer[..length] : throw new InvalidDataException(name + " is too large");
    }

    private async Task DownloadAsync(HttpClient http, UpdateManifest latest, string file, DateTimeOffset checkedAt)
    {
        Directory.CreateDirectory(_options.Directory);
        string part = file + ".part";
        var url = new Uri(string.Format(CultureInfo.InvariantCulture, _options.ReleaseUrl, latest.Version) + latest.InstallerName);
        using (HttpResponseMessage reply = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, _stop.Token).ConfigureAwait(false))
        {
            reply.EnsureSuccessStatusCode();
            using Stream body = await reply.Content.ReadAsStreamAsync(_stop.Token).ConfigureAwait(false);
            using var target = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None);
            var buffer = new byte[128 * 1024];
            long done = 0;
            int shown = -1;
            int read;
            while ((read = await body.ReadAsync(buffer, _stop.Token).ConfigureAwait(false)) > 0)
            {
                done += read;
                if (done > latest.Size)
                {
                    throw new InvalidDataException("the download is larger than the release says");
                }

                await target.WriteAsync(buffer.AsMemory(0, read), _stop.Token).ConfigureAwait(false);
                int percent = (int)(done * 100 / latest.Size);
                if (percent != shown)
                {
                    shown = percent;
                    Set(new UpdateInfo { State = UpdateState.Downloading, Version = latest.Version, Percent = percent, LastCheck = checkedAt });
                }
            }
        }

        if (!Matches(part, latest))
        {
            File.Delete(part);
            throw new InvalidDataException("the download does not match the release");
        }

        File.Move(part, file, overwrite: true);
    }

    private static bool Matches(string file, UpdateManifest manifest)
    {
        if (!File.Exists(file))
        {
            return false;
        }

        using FileStream stream = File.OpenRead(file);
        return Matches(stream, manifest);
    }

    private static bool Matches(FileStream stream, UpdateManifest manifest) =>
        stream.Length == manifest.Size && Convert.ToHexString(SHA256.HashData(stream)).Equals(manifest.Sha256, StringComparison.OrdinalIgnoreCase);

    /// <summary>Removes installers of other versions and unfinished downloads.</summary>
    private void CleanUp(string? keep)
    {
        if (!Directory.Exists(_options.Directory))
        {
            return;
        }

        foreach (string old in Directory.EnumerateFiles(_options.Directory, "LeopardBar-Setup-*"))
        {
            if (!old.Equals(keep, StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    File.Delete(old);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Still running or open; the next check removes it.
                }
            }
        }
    }

    private bool HasInstaller() =>
        Directory.Exists(_options.Directory) && Directory.EnumerateFiles(_options.Directory, "LeopardBar-Setup-*.exe").Any();

    private string LastCheckFile => Path.Combine(_options.Directory, "last-check.txt");

    private DateTimeOffset? ReadLastCheck()
    {
        try
        {
            return DateTimeOffset.TryParse(File.ReadAllText(LastCheckFile), CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTimeOffset t) ? t : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private void WriteLastCheck(DateTimeOffset time)
    {
        Directory.CreateDirectory(_options.Directory);
        File.WriteAllText(LastCheckFile, time.ToString("O", CultureInfo.InvariantCulture));
    }

    private void Set(UpdateInfo info)
    {
        _info = info;
        Changed?.Invoke();
    }

    /// <summary>True while a full screen game, video or presentation is in front.</summary>
    public static bool FullScreenAppRunning() => SHQueryUserNotificationState(out int state) == 0 && state is 2 or 3 or 4;

    [LibraryImport("shell32.dll")]
    private static partial int SHQueryUserNotificationState(out int state);
}
