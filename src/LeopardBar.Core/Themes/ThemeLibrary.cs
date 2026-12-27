using System.IO.Compression;
using System.Text.Json;

namespace LeopardBar.Core.Themes;

/// <summary>A theme stored in the library: its folder holds <c>theme.json</c>, <c>assets/</c> and an optional <c>preview.jpg</c>.</summary>
public sealed record ThemeEntry(string Id, string Directory, LbTheme Theme)
{
    /// <summary>Shipped with the app. Its folder is replaced by updates, so <see cref="ThemeLibrary.Editable"/> copies it before a change.</summary>
    public bool BuiltIn { get; init; }

    public string AssetDirectory => Path.Combine(Directory, ThemeLibrary.AssetFolder);

    public string PreviewPath => Path.Combine(Directory, ThemeLibrary.PreviewFile);
}

/// <summary>
/// The theme library, one folder per theme under <c>%APPDATA%\LeopardBar\themes</c>, and the themes that ship beside the
/// program. A user theme with the id of a built-in one hides it; removing the user's copy brings the original back. <c>.lbtheme</c> files are the
/// exchange format (an unencrypted ZIP with the same layout). Vendor <c>.ht</c> packages are converted on import.
/// </summary>
public sealed class ThemeLibrary
{
    public const string ThemeFile = "theme.json";
    public const string AssetFolder = "assets";
    public const string PreviewFile = "preview.jpg";
    private const string OldSuffix = ".old";
    private const string StagingSuffix = ".tmp";

    public ThemeLibrary(string root, string? builtInRoot = null)
    {
        Root = root ?? throw new ArgumentNullException(nameof(root));
        BuiltInRoot = builtInRoot;
    }

    /// <summary>The user's themes and the built-in ones.</summary>
    public static ThemeLibrary Default { get; } = new(DefaultRoot, Path.Combine(AppContext.BaseDirectory, "themes"));

    public string Root { get; }

    public string? BuiltInRoot { get; }

    public static string DefaultRoot => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LeopardBar", "themes");

    public IEnumerable<ThemeEntry> List()
    {
        if (BuiltInRoot is not null && Directory.Exists(BuiltInRoot))
        {
            foreach (string dir in Directory.EnumerateDirectories(BuiltInRoot).Order(StringComparer.OrdinalIgnoreCase))
            {
                string id = Path.GetFileName(dir);
                if (!File.Exists(Path.Combine(Root, id, ThemeFile)) && TryLoad(id) is { } builtIn)
                {
                    yield return builtIn;
                }
            }
        }

        if (!Directory.Exists(Root))
        {
            yield break;
        }

        foreach (string dir in Directory.EnumerateDirectories(Root).Order(StringComparer.OrdinalIgnoreCase))
        {
            if (dir.EndsWith(OldSuffix, StringComparison.OrdinalIgnoreCase) || dir.EndsWith(StagingSuffix, StringComparison.OrdinalIgnoreCase))
            {
                // Leftovers of a save that could not clean up (a file was open then).
                DeleteBestEffort(dir);
                continue;
            }

            ThemeEntry? entry = TryLoad(Path.GetFileName(dir));
            if (entry is not null)
            {
                yield return entry;
            }
        }
    }

    public ThemeEntry? TryLoad(string id) =>
        TryLoad(Root, id) ?? (BuiltInRoot is null ? null : TryLoad(BuiltInRoot, id) is { } e ? e with { BuiltIn = true } : null);

    /// <summary>True when a theme with this id ships with the app, also while a copy of the user hides it.</summary>
    public bool HasBuiltIn(string id) => BuiltInRoot is not null && File.Exists(Path.Combine(BuiltInRoot, SafeId(id), ThemeFile));

    /// <summary>The entry itself, or for a built-in theme a copy in the user's library under the same id.</summary>
    public ThemeEntry Editable(ThemeEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (!entry.BuiltIn)
        {
            return entry;
        }

        byte[]? preview = File.Exists(entry.PreviewPath) ? File.ReadAllBytes(entry.PreviewPath) : null;
        return Duplicate(entry, entry.Theme, entry.Id, preview);
    }

    private static ThemeEntry? TryLoad(string root, string id)
    {
        string dir = Path.Combine(root, SafeId(id));
        string file = Path.Combine(dir, ThemeFile);
        if (!File.Exists(file))
        {
            return null;
        }

        LbTheme? theme = JsonSerializer.Deserialize(File.ReadAllText(file), ThemeJsonContext.Default.LbTheme);
        return theme is null ? null : new ThemeEntry(SafeId(id), dir, theme.Normalize());
    }

    /// <summary>Imports a vendor <c>.ht</c> package. The id is the vendor theme id; importing again replaces the copy.</summary>
    public ThemeEntry ImportHt(ReadOnlySpan<byte> package, string? name = null)
    {
        HtImport import = HtImporter.ImportPackage(package);
        if (!string.IsNullOrWhiteSpace(name))
        {
            import.Theme.Name = name;
        }

        import.Theme.Origin!.ImportedAt = DateTimeOffset.Now;
        string id = SafeId(import.Theme.Origin.VendorThemeId);
        return Save(id, import.Theme, import.Assets, import.Preview);
    }

    /// <summary>Writes a theme folder, replacing any previous content.</summary>
    public ThemeEntry Save(string id, LbTheme theme, IReadOnlyDictionary<string, byte[]> assets, byte[]? preview)
    {
        ArgumentNullException.ThrowIfNull(theme);
        ArgumentNullException.ThrowIfNull(assets);
        id = SafeId(id);
        string dir = Path.Combine(Root, id);
        string staging = dir + StagingSuffix;
        if (Directory.Exists(staging))
        {
            Directory.Delete(staging, recursive: true);
        }

        Directory.CreateDirectory(Path.Combine(staging, AssetFolder));
        foreach ((string file, byte[] data) in assets)
        {
            File.WriteAllBytes(Path.Combine(staging, AssetFolder, SafeFile(file)), data);
        }

        if (preview is not null)
        {
            File.WriteAllBytes(Path.Combine(staging, PreviewFile), preview);
        }

        File.WriteAllText(Path.Combine(staging, ThemeFile), JsonSerializer.Serialize(theme, ThemeJsonContext.Default.LbTheme));

        // The agent or an open editor may hold the old folder's video open. Then Windows refuses both a recursive delete
        // (it stops half way, leaving a theme with no theme.json) and a rename of the folder. So: rename
        // aside when nothing is open, otherwise replace file by file with theme.json last.
        string old = dir + OldSuffix;
        DeleteBestEffort(old);
        if (Directory.Exists(dir))
        {
            try
            {
                Directory.Move(dir, old);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                ReplaceInPlace(staging, dir);
                return new ThemeEntry(id, dir, theme);
            }
        }

        Directory.Move(staging, dir);
        DeleteBestEffort(old);
        return new ThemeEntry(id, dir, theme);
    }

    /// <summary>
    /// Copies a staged theme over a folder that has files open. Assets go first and theme.json last, so a failure leaves
    /// the old theme whole. A file that is open (the video being played) is kept when its bytes equal the new copy, which
    /// is the normal case: vendor asset names are content hashes. A changed file that is open fails the save.
    /// </summary>
    private static void ReplaceInPlace(string staging, string dir)
    {
        string[] staged = Directory.GetFiles(staging, "*", SearchOption.AllDirectories);
        IEnumerable<string> ordered = staged
            .OrderBy(f => Path.GetFileName(f).Equals(ThemeFile, StringComparison.OrdinalIgnoreCase) ? 1 : 0);
        foreach (string source in ordered)
        {
            string target = Path.Combine(dir, Path.GetRelativePath(staging, source));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            try
            {
                File.Copy(source, target, overwrite: true);
            }
            catch (IOException) when (SameBytes(source, target))
            {
                // Open elsewhere and unchanged.
            }
            catch (IOException ex)
            {
                throw new IOException($"{Path.GetFileName(target)} is in use and changed. Show another theme on the panel, close the editor, then import again.", ex);
            }
        }

        var keep = new HashSet<string>(staged.Select(f => Path.GetRelativePath(staging, f)), StringComparer.OrdinalIgnoreCase);
        foreach (string file in Directory.GetFiles(dir, "*", SearchOption.AllDirectories))
        {
            if (!keep.Contains(Path.GetRelativePath(dir, file)))
            {
                try
                {
                    File.Delete(file);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // Unused leftover that is open; harmless.
                }
            }
        }

        DeleteBestEffort(staging);
    }

    private static bool SameBytes(string a, string b)
    {
        try
        {
            using var fa = new FileStream(a, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var fb = new FileStream(b, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (fa.Length != fb.Length)
            {
                return false;
            }

            byte[] ba = new byte[81920];
            byte[] bb = new byte[81920];
            int n;
            while ((n = fa.Read(ba, 0, ba.Length)) > 0)
            {
                fb.ReadExactly(bb, 0, n);
                if (!ba.AsSpan(0, n).SequenceEqual(bb.AsSpan(0, n)))
                {
                    return false;
                }
            }

            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static void DeleteBestEffort(string dir)
    {
        if (!Directory.Exists(dir))
        {
            return;
        }

        try
        {
            Directory.Delete(dir, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Still open somewhere; the next save of this theme or the next library scan removes it.
        }
    }

    /// <summary>
    /// Saves an edited theme over its folder: <c>theme.json</c> through a temporary file (a crash never leaves half a
    /// file), and <paramref name="preview"/> as <c>preview.jpg</c> when given. Assets stay as they are.
    /// </summary>
    public static ThemeEntry SaveTheme(ThemeEntry entry, LbTheme theme, byte[]? preview)
    {
        ArgumentNullException.ThrowIfNull(entry);
        ArgumentNullException.ThrowIfNull(theme);
        Directory.CreateDirectory(entry.Directory);
        string file = Path.Combine(entry.Directory, ThemeFile);
        string temp = file + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(theme, ThemeJsonContext.Default.LbTheme));
        File.Move(temp, file, overwrite: true);
        if (preview is not null)
        {
            string previewTemp = entry.PreviewPath + ".tmp";
            File.WriteAllBytes(previewTemp, preview);
            File.Move(previewTemp, entry.PreviewPath, overwrite: true);
        }

        return entry with { Theme = theme };
    }

    /// <summary>A library id based on <paramref name="name"/> that no theme folder uses yet.</summary>
    public string UniqueId(string name)
    {
        string baseId = SafeId(string.IsNullOrWhiteSpace(name) ? "theme" : name.Trim().Replace(' ', '-'));
        string id = baseId;
        for (int n = 2; Directory.Exists(Path.Combine(Root, id)) || HasBuiltIn(id); n++)
        {
            id = SafeId(baseId + "-" + n.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        return id;
    }

    /// <summary>Copies a theme folder (with its assets) under a new id and saves <paramref name="theme"/> there.</summary>
    public ThemeEntry Duplicate(ThemeEntry source, LbTheme theme, string newId, byte[]? preview)
    {
        ArgumentNullException.ThrowIfNull(source);
        newId = SafeId(newId);
        string dir = Path.Combine(Root, newId);
        if (Directory.Exists(dir))
        {
            throw new IOException($"A theme with the id {newId} already exists.");
        }

        Directory.CreateDirectory(Path.Combine(dir, AssetFolder));
        if (Directory.Exists(source.AssetDirectory))
        {
            foreach (string file in Directory.EnumerateFiles(source.AssetDirectory))
            {
                File.Copy(file, Path.Combine(dir, AssetFolder, Path.GetFileName(file)));
            }
        }

        return SaveTheme(new ThemeEntry(newId, dir, theme), theme, preview);
    }

    /// <summary>Copies a picture or video into the theme's assets under a name not taken yet. Returns that name.</summary>
    public static string AddAsset(ThemeEntry entry, string sourcePath)
    {
        ArgumentNullException.ThrowIfNull(entry);
        Directory.CreateDirectory(entry.AssetDirectory);
        string name = SafeFile(Path.GetFileName(sourcePath));
        string stem = Path.GetFileNameWithoutExtension(name);
        string ext = Path.GetExtension(name);
        for (int n = 2; File.Exists(Path.Combine(entry.AssetDirectory, name)); n++)
        {
            name = stem + "-" + n.ToString(System.Globalization.CultureInfo.InvariantCulture) + ext;
        }

        File.Copy(sourcePath, Path.Combine(entry.AssetDirectory, name));
        return name;
    }

    /// <summary>Writes the theme as a <c>.lbtheme</c> file.</summary>
    public static void Export(ThemeEntry entry, string path)
    {
        ArgumentNullException.ThrowIfNull(entry);
        if (File.Exists(path))
        {
            File.Delete(path);
        }

        using ZipArchive zip = ZipFile.Open(path, ZipArchiveMode.Create);
        zip.CreateEntryFromFile(Path.Combine(entry.Directory, ThemeFile), ThemeFile, CompressionLevel.Optimal);
        if (Directory.Exists(entry.AssetDirectory))
        {
            foreach (string file in Directory.EnumerateFiles(entry.AssetDirectory))
            {
                // Video and images are already compressed.
                zip.CreateEntryFromFile(file, AssetFolder + "/" + Path.GetFileName(file), CompressionLevel.NoCompression);
            }
        }
    }

    /// <summary>Imports a <c>.lbtheme</c> file under <paramref name="id"/>.</summary>
    public ThemeEntry ImportLbTheme(string path, string id)
    {
        using ZipArchive zip = ZipFile.OpenRead(path);
        ZipArchiveEntry themeEntry = zip.GetEntry(ThemeFile) ?? throw new InvalidDataException("The file has no theme.json.");
        LbTheme theme;
        using (Stream s = themeEntry.Open())
        {
            theme = JsonSerializer.Deserialize(ReadLimited(s, MaxThemeJson), ThemeJsonContext.Default.LbTheme) ?? throw new InvalidDataException("theme.json is empty.");
        }

        if (theme.SchemaVersion > LbTheme.CurrentSchema)
        {
            throw new InvalidDataException($"This theme needs a newer Leopard Bar (schema {theme.SchemaVersion}).");
        }

        var assets = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        long left = MaxImport;
        foreach (ZipArchiveEntry e in zip.Entries)
        {
            if (e.FullName.StartsWith(AssetFolder + "/", StringComparison.Ordinal) && e.Name.Length > 0)
            {
                using Stream s = e.Open();
                byte[] data = ReadLimited(s, left);
                left -= data.Length;
                assets[e.Name] = data;
            }
        }

        return Save(id, theme, assets, null);
    }

    /// <summary>Theme files are shared between people: a small file that unpacks to gigabytes must not take the memory.</summary>
    private const long MaxImport = 512L << 20, MaxThemeJson = 16L << 20;

    /// <summary>Reads to the end. The size in the archive is not trusted, only what really comes out.</summary>
    private static byte[] ReadLimited(Stream source, long limit)
    {
        using var result = new MemoryStream();
        byte[] buffer = new byte[81920];
        int read;
        while ((read = source.Read(buffer, 0, buffer.Length)) > 0)
        {
            if (result.Length + read > limit)
            {
                throw new InvalidDataException("The theme file unpacks to more than a theme needs.");
            }

            result.Write(buffer, 0, read);
        }

        return result.ToArray();
    }

    public static string SafeId(string id)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        string safe = new([.. id.Select(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' ? c : '_')]);
        return safe.Length > 80 ? safe[..80] : safe;
    }

    private static string SafeFile(string name)
    {
        string file = Path.GetFileName(name);
        foreach (char bad in Path.GetInvalidFileNameChars())
        {
            file = file.Replace(bad, '_');
        }

        return file;
    }
}
