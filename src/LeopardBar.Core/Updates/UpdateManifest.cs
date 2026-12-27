using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace LeopardBar.Core.Updates;

/// <summary>
/// <c>update.json</c> of a release: which version it is and the size and hash of its installer. The file is signed
/// (<c>update.json.sig</c>), so everything it says can be trusted once <see cref="TryRead"/> accepted it.
/// </summary>
public sealed class UpdateManifest
{
    public const string FileName = "update.json";
    public const string SignatureName = "update.json.sig";

    /// <summary>ECDSA P-256 public key (SubjectPublicKeyInfo, Base64). The private key is only in the release environment.</summary>
    public const string PublicKey = "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEo23VNBP7Xw9G07235GwssefOh9Z6JyJPJeRLx3qdXGuhy7ByUh9Q7G0toijxq3Bphi76NR4bAPuf7s19AFwgKg==";

    /// <summary>An installer larger than this is refused before anything is downloaded.</summary>
    private const long MaxInstallerBytes = 300L << 20;

    public string Version { get; set; } = string.Empty;

    public long Size { get; set; }

    /// <summary>SHA-256 of the installer, hex.</summary>
    public string Sha256 { get; set; } = string.Empty;

    /// <summary>The installer's name. Built from the version, never read from the file.</summary>
    [JsonIgnore]
    public string InstallerName => $"LeopardBar-Setup-{Version}.exe";

    /// <summary>Checks the signature first and only then looks at the content. Returns null and a reason when anything is off.</summary>
    public static UpdateManifest? TryRead(ReadOnlySpan<byte> manifest, string signature, string publicKey, out string error)
    {
        ArgumentNullException.ThrowIfNull(signature);
        ArgumentNullException.ThrowIfNull(publicKey);
        try
        {
            using var key = ECDsa.Create();
            key.ImportSubjectPublicKeyInfo(Convert.FromBase64String(publicKey), out _);
            if (!key.VerifyData(manifest, Convert.FromBase64String(signature.Trim()), HashAlgorithmName.SHA256))
            {
                error = "the signature does not match";
                return null;
            }

            UpdateManifest? m = JsonSerializer.Deserialize(manifest, UpdateJsonContext.Default.UpdateManifest);
            if (m is null || !System.Version.TryParse(m.Version, out System.Version? v) || v.Build < 0 || v.Revision >= 0 || v.ToString(3) != m.Version
                || m.Size is <= 0 or > MaxInstallerBytes || m.Sha256.Length != 64 || !m.Sha256.All(char.IsAsciiHexDigit))
            {
                error = "the manifest is not complete";
                return null;
            }

            error = string.Empty;
            return m;
        }
        catch (Exception ex) when (ex is FormatException or CryptographicException or JsonException)
        {
            error = "the manifest or its signature cannot be read: " + ex.Message;
            return null;
        }
    }

    /// <summary>Newer than <paramref name="current"/>. An older signed release is never offered.</summary>
    public bool IsNewerThan(Version current)
    {
        ArgumentNullException.ThrowIfNull(current);
        return System.Version.Parse(Version) > new Version(current.Major, current.Minor, Math.Max(0, current.Build));
    }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(UpdateManifest))]
internal sealed partial class UpdateJsonContext : JsonSerializerContext;
