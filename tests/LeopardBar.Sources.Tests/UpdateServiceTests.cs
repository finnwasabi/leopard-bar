using System.Net;
using System.Security.Cryptography;
using System.Text;
using LeopardBar.Core.Ipc;
using LeopardBar.Core.Updates;
using LeopardBar.Sources.Updates;

namespace LeopardBar.Sources.Tests;

/// <summary>A whole check and download against a small web server on this PC, signed with a throwaway key.</summary>
public sealed class UpdateServiceTests : IDisposable
{
    private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly HttpListener _server = new();
    private readonly string _root;
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "lb-update-" + Guid.NewGuid().ToString("N"));
    private readonly Dictionary<string, byte[]> _files = [];
    private readonly byte[] _installer = RandomNumberGenerator.GetBytes(300_000);

    public UpdateServiceTests()
    {
        using (var probe = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0))
        {
            probe.Start();
            _root = $"http://localhost:{((IPEndPoint)probe.LocalEndpoint).Port}/";
        }

        _server.Prefixes.Add(_root);
        _server.Start();
        _ = Task.Run(async () =>
        {
            while (_server.IsListening)
            {
                HttpListenerContext c = await _server.GetContextAsync();
                if (_files.TryGetValue(c.Request.Url!.AbsolutePath, out byte[]? body))
                {
                    await c.Response.OutputStream.WriteAsync(body);
                }
                else
                {
                    c.Response.StatusCode = 404;
                }

                c.Response.Close();
            }
        });
    }

    public void Dispose()
    {
        _server.Close();
        _key.Dispose();
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }
    }

    private void Release(string version, byte[] installer)
    {
        byte[] manifest = Encoding.UTF8.GetBytes($$"""{"version":"{{version}}","size":{{_installer.Length}},"sha256":"{{Convert.ToHexString(SHA256.HashData(_installer))}}"}""");
        _files["/latest/update.json"] = manifest;
        _files["/latest/update.json.sig"] = Encoding.ASCII.GetBytes(Convert.ToBase64String(_key.SignData(manifest, HashAlgorithmName.SHA256)));
        _files[$"/v{version}/LeopardBar-Setup-{version}.exe"] = installer;
    }

    private UpdateService Service(string current = "1.0.0", bool supported = true) => new(
        new UpdateOptions
        {
            Current = Version.Parse(current),
            Directory = _dir,
            LatestUrl = new Uri(_root + "latest/"),
            ReleaseUrl = _root + "v{0}/",
            PublicKey = Convert.ToBase64String(_key.ExportSubjectPublicKeyInfo()),
            Supported = supported,
        },
        enabled: true,
        _ => { });

    [Fact]
    public async Task DownloadsANewerRelease()
    {
        Release("1.1.0", _installer);
        using UpdateService s = Service();
        var states = new List<string>();
        s.Changed += () => states.Add(s.Info.State);
        await s.CheckAsync();
        Assert.Equal(UpdateState.Ready, s.Info.State);
        Assert.Equal("1.1.0", s.Info.Version);
        Assert.Equal(_installer, await File.ReadAllBytesAsync(Path.Combine(_dir, "LeopardBar-Setup-1.1.0.exe")));
        Assert.Contains(UpdateState.Downloading, states);
        Assert.NotNull(s.Info.LastCheck);

        // The next start finds the file already there, and knows when it last looked.
        _files.Remove("/v1.1.0/LeopardBar-Setup-1.1.0.exe");
        using UpdateService again = Service();
        Assert.NotNull(again.Info.LastCheck);
        await again.CheckAsync();
        Assert.Equal(UpdateState.Ready, again.Info.State);
    }

    [Fact]
    public async Task TheNewestVersionStaysAndOldInstallersGo()
    {
        Directory.CreateDirectory(_dir);
        string old = Path.Combine(_dir, "LeopardBar-Setup-0.9.0.exe");
        await File.WriteAllTextAsync(old, "old");
        Release("1.0.0", _installer);
        using UpdateService s = Service();
        await s.CheckAsync();
        Assert.Equal(UpdateState.Current, s.Info.State);
        Assert.False(File.Exists(old));
        Assert.NotNull(s.Install());
    }

    [Fact]
    public async Task RefusesAnInstallerThatIsNotTheSignedOne()
    {
        byte[] changed = [.. _installer];
        changed[1000] ^= 1;
        foreach (byte[] bad in new[] { changed, [.. _installer, 0], _installer[..^1] })
        {
            Release("1.1.0", bad);
            using UpdateService s = Service();
            await s.CheckAsync();
            Assert.Equal(UpdateState.Failed, s.Info.State);
            Assert.False(File.Exists(Path.Combine(_dir, "LeopardBar-Setup-1.1.0.exe")));
        }
    }

    [Fact]
    public async Task AFileChangedAfterTheDownloadIsNotStarted()
    {
        Release("1.1.0", _installer);
        using UpdateService s = Service();
        await s.CheckAsync();
        await File.WriteAllTextAsync(Path.Combine(_dir, "LeopardBar-Setup-1.1.0.exe"), "something else");
        Assert.Contains("changed", s.Install(), StringComparison.Ordinal);
        Assert.Equal(UpdateState.Failed, s.Info.State);
    }

    [Fact]
    public async Task NoServerIsAFailureAndASourceBuildNeverAsks()
    {
        using UpdateService s = Service();
        await s.CheckAsync();
        Assert.Equal(UpdateState.Failed, s.Info.State);
        using UpdateService source = Service(supported: false);
        await source.CheckAsync();
        Assert.Equal(UpdateState.Unsupported, source.Info.State);
    }
}
