using System.Text.Json;
using LeopardBar.Core.Settings;
using LeopardBar.Core.Themes;

namespace LeopardBar.Core.Tests;

public sealed class ThemeHardeningTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "lb-theme-tests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public void Normalize_ExplicitNulls_BecomeDefaults()
    {
        const string json = """{ "name": null, "background": null, "layers": [ null, { "id": null, "type": null, "align": null, "fill": null, "children": [ null ] } ] }""";
        LbTheme theme = JsonSerializer.Deserialize(json, ThemeJsonContext.Default.LbTheme)!.Normalize();

        Assert.Equal(string.Empty, theme.Name);
        Assert.NotNull(theme.Background);
        Assert.NotNull(theme.Background.Crop);
        ThemeLayer layer = Assert.Single(theme.Layers);
        Assert.Equal(LayerType.Text, layer.Type);
        Assert.Equal(string.Empty, layer.Id);
        Assert.Empty(layer.Children!);
    }

    [Fact]
    public void Normalize_LayersNull_Empty()
    {
        LbTheme theme = JsonSerializer.Deserialize("""{ "layers": null }""", ThemeJsonContext.Default.LbTheme)!.Normalize();
        Assert.Empty(theme.Layers);
    }

    [Theory]
    [InlineData(@"\\host\share\a.png")]
    [InlineData(@"C:\Windows\a.png")]
    [InlineData(@"..\a.png")]
    [InlineData("../a.png")]
    [InlineData("sub/a.png")]
    [InlineData("C:a.png")]
    [InlineData("..")]
    public void SafeMediaName_Unsafe_Null(string name) => Assert.Null(LbTheme.SafeMediaName(name));

    [Theory]
    [InlineData("ht_0123abcd.mp4")]
    [InlineData("background picture.png")]
    public void SafeMediaName_PlainFile_Kept(string name) => Assert.Equal(name, LbTheme.SafeMediaName(name));

    [Fact]
    public void Save_OverThemeWithOpenUnchangedVideo_Replaces()
    {
        var library = new ThemeLibrary(_root);
        byte[] video = [1, 2, 3, 4];
        library.Save("t", new LbTheme { Name = "old" }, new Dictionary<string, byte[]> { ["v.mp4"] = video, ["old.png"] = [9] }, null);
        string videoPath = Path.Combine(_root, "t", ThemeLibrary.AssetFolder, "v.mp4");

        // Like the agent playing it: open without delete sharing, so the folder can be neither renamed nor deleted.
        using (new FileStream(videoPath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            library.Save("t", new LbTheme { Name = "new" }, new Dictionary<string, byte[]> { ["v.mp4"] = video }, null);
        }

        ThemeEntry entry = library.TryLoad("t")!;
        Assert.Equal("new", entry.Theme.Name);
        Assert.False(File.Exists(Path.Combine(entry.AssetDirectory, "old.png")));
        Assert.Single(library.List());
    }

    [Fact]
    public void Save_OverThemeWithOpenChangedVideo_FailsAndKeepsOldTheme()
    {
        var library = new ThemeLibrary(_root);
        library.Save("t", new LbTheme { Name = "old" }, new Dictionary<string, byte[]> { ["v.mp4"] = [1, 2, 3] }, null);
        string videoPath = Path.Combine(_root, "t", ThemeLibrary.AssetFolder, "v.mp4");
        using (new FileStream(videoPath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            Assert.Throws<IOException>(() =>
                library.Save("t", new LbTheme { Name = "new" }, new Dictionary<string, byte[]> { ["v.mp4"] = [7, 7, 7] }, null));
        }

        Assert.Equal("old", library.TryLoad("t")!.Theme.Name);
    }

    [Theory]
    [InlineData(0, 32 * 1024)]
    [InlineData(300 * 1024, 300 * 1024)]
    [InlineData(int.MaxValue, 1024 * 1024)]
    public void Settings_MaxFrameBytes_Clamped(int value, int expected) =>
        Assert.Equal(expected, new AgentSettings { MaxFrameBytes = value }.Normalize().MaxFrameBytes);

    [Fact]
    public void Import_FileThatUnpacksToTooMuch_Refused()
    {
        Directory.CreateDirectory(_root);
        string path = Path.Combine(_root, "bomb.lbtheme");
        using (var zip = System.IO.Compression.ZipFile.Open(path, System.IO.Compression.ZipArchiveMode.Create))
        using (Stream s = zip.CreateEntry(ThemeLibrary.ThemeFile).Open())
        {
            byte[] spaces = new byte[1 << 20];
            Array.Fill(spaces, (byte)' ');
            for (int i = 0; i < 17; i++)
            {
                s.Write(spaces);
            }
        }

        var library = new ThemeLibrary(Path.Combine(_root, "library"));
        Assert.Throws<InvalidDataException>(() => library.ImportLbTheme(path, "bomb"));
        Assert.Empty(library.List());
    }

    [Fact]
    public void ExportThenImport_KeepsThemeAndPictures()
    {
        var library = new ThemeLibrary(_root);
        ThemeEntry saved = library.Save("mine", new LbTheme { Name = "Mine" }, new Dictionary<string, byte[]> { ["a.png"] = [1, 2, 3] }, null);
        string path = Path.Combine(_root, "mine.lbtheme");
        ThemeLibrary.Export(saved, path);

        ThemeEntry again = library.ImportLbTheme(path, "again");
        Assert.Equal("Mine", again.Theme.Name);
        Assert.Equal([1, 2, 3], File.ReadAllBytes(Path.Combine(again.AssetDirectory, "a.png")));
    }
}
