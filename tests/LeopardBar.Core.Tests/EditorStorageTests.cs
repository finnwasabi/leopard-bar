using LeopardBar.Core.Ipc;
using LeopardBar.Core.State;
using LeopardBar.Core.Themes;

namespace LeopardBar.Core.Tests;

public class EditorStorageTests
{
    [Fact]
    public void SaveTheme_Duplicate_AddAsset()
    {
        string root = Path.Combine(Path.GetTempPath(), "lb-lib-" + Guid.NewGuid().ToString("N"));
        try
        {
            var library = new ThemeLibrary(root);
            ThemeEntry entry = library.Save("orig", new LbTheme { Name = "Orig" }, new Dictionary<string, byte[]> { ["a.png"] = [1, 2, 3] }, null);

            LbTheme edited = new() { Name = "Edited", Layers = [new ThemeLayer { Id = "t", Text = "x" }] };
            ThemeLibrary.SaveTheme(entry, edited, [9, 9]);
            Assert.Equal("Edited", library.TryLoad("orig")!.Theme.Name);
            Assert.Equal([9, 9], File.ReadAllBytes(entry.PreviewPath));
            Assert.False(File.Exists(Path.Combine(entry.Directory, ThemeLibrary.ThemeFile + ".tmp")));

            string src = Path.Combine(root, "pic.png");
            File.WriteAllBytes(src, [7]);
            Assert.Equal("pic.png", ThemeLibrary.AddAsset(entry, src));
            Assert.Equal("pic-2.png", ThemeLibrary.AddAsset(entry, src));

            string id = library.UniqueId("My theme");
            Assert.Equal("My-theme", id);
            ThemeEntry copy = library.Duplicate(entry, edited, id, null);
            Assert.Equal("My-theme-2", library.UniqueId("My theme"));
            Assert.True(File.Exists(Path.Combine(copy.AssetDirectory, "a.png")));
            Assert.True(File.Exists(Path.Combine(copy.AssetDirectory, "pic-2.png")));
            Assert.Throws<IOException>(() => library.Duplicate(entry, edited, id, null));
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void FrameDump_RoundTrip_KeepsStateForTheRenderer()
    {
        var state = new AppState
        {
            System = new SystemSnapshot { Source = "aida", CpuPercent = 12.5, GpuTempC = 44 },
            Media = new NowPlaying { AppId = "Chrome", Title = "Ừ thì", IsPlaying = true, Duration = TimeSpan.FromSeconds(200), Position = TimeSpan.FromSeconds(3), PositionAt = DateTimeOffset.UnixEpoch, Artwork = new byte[] { 1, 2, 3 } },
            Output = new AudioOutput("Speakers", "sonar", 48000, 24),
            Devices = new ValueList<DeviceBattery>([new DeviceBattery { Key = "k", Name = "Mouse", Kind = PeripheralKind.Mouse, Percent = 70 }]),
        };
        var dump = new FrameDump { ThemeId = "x", Now = DateTimeOffset.UnixEpoch, Width = 1920, Height = 462, Angle = 270, State = StateSnapshot.From(state) };

        FrameDump back = FrameDump.Parse(FrameDump.Serialize(dump))!;
        AppState restored = back.State.ToState();

        Assert.Equal(state, restored);
        Assert.Equal([1, 2, 3], restored.Media!.Artwork.ToArray());
        Assert.Equal(270, back.Angle);
    }
}
