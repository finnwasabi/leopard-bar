using LeopardBar.Core.Editor;
using LeopardBar.Core.State;
using LeopardBar.Core.Themes;
using LeopardBar.Render.Themes;
using SkiaSharp;

namespace LeopardBar.Render.Tests;

public class EditorPreviewTests
{
    private static LbTheme Sample() => new()
    {
        Background = new ThemeBackground { Color = "#203040FF" },
        Layers =
        [
            new ThemeLayer { Id = "s", Type = LayerType.Shape, X = 100, Y = 50, Width = 400, Height = 200, Colors = ["#FF000080"], Radius = 30, Rotate = 12 },
            new ThemeLayer { Id = "t", Type = LayerType.Text, Text = "Ừ thì đường về", X = 600, Y = 100, Font = new ThemeFont { Family = "Arial", Size = 60 }, Color = "#FFFFFFFF" },
            new ThemeLayer { Id = "v", Type = LayerType.Value, Key = "cpu.usage", X = 1800, Y = 300, Align = "right", Font = new ThemeFont { Family = "Arial", Size = 80 } },
            new ThemeLayer { Id = "b", Type = LayerType.Bar, Key = "cpu.usage", X = 900, Y = 380, Width = 600, Height = 30, Colors = ["#00FF00FF"] },
            new ThemeLayer { Id = "t2", Type = LayerType.Text, Text = "Top", X = 120, Y = 300, Opacity = 0.6f, Font = new ThemeFont { Family = "Arial", Size = 48 } },
        ],
    };

    private static readonly AppState State = new() { System = new SystemSnapshot { Source = "aida", CpuPercent = 42 } };

    private static byte[] Pixels(EditorPreview p) => p.Bitmap.GetPixelSpan().ToArray();

    [Fact]
    public void Draw_CachedAndUncached_DifferOnlyByRounding()
    {
        // The editor draws without caches while dragging and with them at rest (as the agent does). A cached run is
        // composited as one premultiplied image, so half transparent edges can round differently by a step or two.
        using var preview = new EditorPreview(1920, 462, 270);
        preview.Load(Sample(), Path.GetTempPath(), null);

        preview.Draw(State, DateTimeOffset.UnixEpoch, interactive: false);
        byte[] cached = Pixels(preview);
        preview.Draw(State, DateTimeOffset.UnixEpoch, interactive: true);
        byte[] direct = Pixels(preview);

        int max = 0;
        int differ = 0;
        for (int i = 0; i < cached.Length; i++)
        {
            int d = Math.Abs(cached[i] - direct[i]);
            max = Math.Max(max, d);
            differ += d > 0 ? 1 : 0;
        }

        Assert.True(max <= 2, $"largest difference {max}, {differ} bytes differ");
    }

    [Fact]
    public void Draw_MatchesThePanelSurfacePath()
    {
        LbTheme theme = Sample();
        using var preview = new EditorPreview(1920, 462, 270);
        preview.Load(theme, Path.GetTempPath(), null);
        preview.Draw(State, DateTimeOffset.UnixEpoch, interactive: false);

        using var surface = new PanelSurface(1920, 462, 270);
        using var renderer = new ThemeRenderer(theme, Path.GetTempPath());
        surface.DrawTheme(renderer, State, DateTimeOffset.UnixEpoch);

        Assert.Equal(surface.Bitmap.GetPixelSpan().ToArray(), Pixels(preview));
    }

    [Fact]
    public void Reset_AfterEdit_DrawsTheEditedTheme()
    {
        var doc = new ThemeDocument(Sample());
        using var preview = new EditorPreview(1920, 462, 270);
        preview.Load(doc.Theme, Path.GetTempPath(), null);
        preview.Draw(State, DateTimeOffset.UnixEpoch, interactive: false);
        byte[] before = Pixels(preview);

        doc.Edit("Move", t => LayerTree.Move(LayerTree.Find(t, "s")!.Value.Layer, 300, 0));
        preview.Reset(doc.Theme);
        preview.Draw(State, DateTimeOffset.UnixEpoch, interactive: false);
        Assert.NotEqual(before, Pixels(preview));

        doc.Undo();
        preview.Reset(doc.Theme);
        preview.Draw(State, DateTimeOffset.UnixEpoch, interactive: false);
        Assert.Equal(before, Pixels(preview));
    }

    [Fact]
    public void Measure_RightAlignedValue_EndsAtX()
    {
        LbTheme theme = Sample();
        using var renderer = new ThemeRenderer(theme, Path.GetTempPath());
        ThemeLayer value = theme.Layers.Single(l => l.Id == "v");

        LayerBox box = renderer.Measure(value, State, DateTimeOffset.UnixEpoch);

        Assert.Equal(1800, box.Left + box.Width, 2);
        Assert.True(box.Width > 40);
        Assert.Equal(300, box.Top);
    }

    [Fact]
    public void OrientationMatrix_MatchesApplyOrientation()
    {
        var tall = new LbTheme { Width = 462, Height = 1920 };
        using var bitmap = new SKBitmap(1920, 462);
        using var canvas = new SKCanvas(bitmap);
        ThemeRenderer.ApplyOrientation(canvas, tall, 1920, 462);
        SKMatrix expected = canvas.TotalMatrix;
        SKMatrix actual = ThemeRenderer.OrientationMatrix(tall, 1920, 462);

        foreach (SKPoint p in new[] { new SKPoint(0, 0), new SKPoint(462, 0), new SKPoint(100, 1500) })
        {
            SKPoint a = expected.MapPoint(p);
            SKPoint b = actual.MapPoint(p);
            Assert.Equal(a.X, b.X, 2);
            Assert.Equal(a.Y, b.Y, 2);
        }
    }
}
