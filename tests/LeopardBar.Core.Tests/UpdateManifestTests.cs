using System.Security.Cryptography;
using System.Text;
using LeopardBar.Core.Updates;

namespace LeopardBar.Core.Tests;

public sealed class UpdateManifestTests : IDisposable
{
    private readonly ECDsa _key = ECDsa.Create(ECCurve.NamedCurves.nistP256);

    public void Dispose() => _key.Dispose();

    private UpdateManifest? Read(string json, out string error, string? signature = null)
    {
        byte[] data = Encoding.UTF8.GetBytes(json);
        signature ??= Convert.ToBase64String(_key.SignData(data, HashAlgorithmName.SHA256)) + "\n";
        return UpdateManifest.TryRead(data, signature, Convert.ToBase64String(_key.ExportSubjectPublicKeyInfo()), out error);
    }

    private static string Json(string version = "1.2.3", long size = 10, string? hash = null) =>
        $$"""{"version":"{{version}}","size":{{size}},"sha256":"{{hash ?? new string('a', 64)}}"}""";

    [Fact]
    public void AcceptsASignedManifest()
    {
        UpdateManifest m = Read(Json(), out _)!;
        Assert.Equal("LeopardBar-Setup-1.2.3.exe", m.InstallerName);
        Assert.True(m.IsNewerThan(new Version(1, 2, 2, 0)));
        Assert.False(m.IsNewerThan(new Version(1, 2, 3, 0)));
        Assert.False(m.IsNewerThan(new Version(1, 10, 0, 0)));
    }

    [Fact]
    public void RefusesAnotherKeyOrChangedContent()
    {
        using var other = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        byte[] data = Encoding.UTF8.GetBytes(Json());
        Assert.Null(Read(Json(), out string error, Convert.ToBase64String(other.SignData(data, HashAlgorithmName.SHA256))));
        Assert.Contains("signature", error, StringComparison.Ordinal);
        Assert.Null(Read(Json("9.9.9"), out _, Convert.ToBase64String(_key.SignData(data, HashAlgorithmName.SHA256))));
        Assert.Null(Read(Json(), out _, "not base64!"));
        Assert.Null(Read(Json(), out _, string.Empty));
    }

    [Theory]
    [InlineData("1.2")]
    [InlineData("1.2.3.4")]
    [InlineData("01.2.3")]
    [InlineData("../../evil")]
    [InlineData("")]
    public void RefusesOddVersions(string version) => Assert.Null(Read(Json(version), out _));

    [Fact]
    public void RefusesBadSizesHashesAndJson()
    {
        Assert.Null(Read(Json(size: 0), out _));
        Assert.Null(Read(Json(size: long.MaxValue), out _));
        Assert.Null(Read(Json(hash: "zz"), out _));
        Assert.Null(Read("{", out _));
    }

    [Fact]
    public void TheBuiltInKeyIsAP256Key()
    {
        using var key = ECDsa.Create();
        key.ImportSubjectPublicKeyInfo(Convert.FromBase64String(UpdateManifest.PublicKey), out _);
        Assert.Equal(256, key.KeySize);
    }
}
