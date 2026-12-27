using LeopardBar.Core.State;
using LeopardBar.Core.Themes;
using LeopardBar.Render.Themes;
using SkiaSharp;

namespace LeopardBar.Render.Tests;

public sealed class BuiltInThemeTests : IDisposable
{
    private static readonly string Shipped = Path.Combine(AppContext.BaseDirectory, "themes");
    private readonly string _user = Path.Combine(Path.GetTempPath(), "lb-themes-" + Guid.NewGuid().ToString("N"));

    public static TheoryData<string> Ids => [.. new ThemeLibrary(Shipped).List().Select(e => e.Id)];

    public void Dispose()
    {
        if (Directory.Exists(_user))
        {
            Directory.Delete(_user, recursive: true);
        }
    }

    [Theory]
    [MemberData(nameof(Ids))]
    public void DrawsWithNothingButWindowsReadings(string id)
    {
        ThemeEntry entry = new ThemeLibrary(Shipped).TryLoad(id)!;
        Assert.True(File.Exists(entry.PreviewPath));
        using var renderer = new ThemeRenderer(entry.Theme, entry.AssetDirectory);
        using var bitmap = new SKBitmap(entry.Theme.Width, entry.Theme.Height, SKColorType.Bgra8888, SKAlphaType.Opaque);
        using var canvas = new SKCanvas(bitmap);
        renderer.Draw(canvas, new AppState { System = new SystemSnapshot { Source = "windows", CpuPercent = 20, GpuPercent = 30, RamPercent = 40 } }, DateTimeOffset.Now);
        Assert.Empty(renderer.Warnings);
        Assert.Equal((1920, 462), (entry.Theme.Width, entry.Theme.Height));

        // Only values every PC has: a stranger's first look must not be a row of dashes.
        string[] needsSensorProgram = ["cpu.temp", "cpu.power", "cpu.voltage", "gpu.power", "gpu.voltage", "gpu.hotspot", "board.temp", "pump.speed", "fan.speed", "disk.temp"];
        Assert.DoesNotContain(entry.Theme.Layers, l => needsSensorProgram.Contains(l.Key));
    }

    [Fact]
    public void TheDefaultThemeShips() => Assert.NotNull(new ThemeLibrary(Shipped).TryLoad(new Core.Settings.AgentSettings().Theme));

    [Fact]
    public void EditingABuiltInThemeWorksOnACopy()
    {
        var library = new ThemeLibrary(_user, Shipped);
        ThemeEntry original = library.TryLoad("eyeshine")!;
        Assert.True(original.BuiltIn);
        Assert.NotEqual("eyeshine", library.UniqueId("eyeshine"));

        ThemeEntry copy = library.Editable(original);
        Assert.False(copy.BuiltIn);
        copy.Theme.Name = "Mine";
        ThemeLibrary.SaveTheme(copy, copy.Theme, null);
        Assert.Equal("Mine", library.TryLoad("eyeshine")!.Theme.Name);
        Assert.Single(library.List(), e => e.Id == "eyeshine");
        Assert.True(File.Exists(Path.Combine(copy.AssetDirectory, "background.jpg")));
        Assert.Same(copy, library.Editable(copy));

        Directory.Delete(copy.Directory, recursive: true);
        Assert.Equal("Eyeshine", library.TryLoad("eyeshine")!.Theme.Name);
        Assert.True(library.HasBuiltIn("eyeshine"));
    }
}
