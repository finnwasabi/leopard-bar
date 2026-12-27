using LeopardBar.Core.State;
using LeopardBar.Core.Themes;
using LeopardBar.Render;
using LeopardBar.Render.Themes;
using SkiaSharp;

namespace LeopardBar.Render.Tests;

public class ThemeRendererTests
{
    private static ThemeLayer Box(float x, float y, float w, float h, string color = "#FF0000FF") => new()
    {
        Id = "box",
        Type = LayerType.Shape,
        X = x,
        Y = y,
        Width = w,
        Height = h,
        Colors = [color],
    };

    private static SKBitmap Render(LbTheme theme, int width, int height, Action<SKCanvas>? setup = null)
    {
        var bitmap = new SKBitmap(width, height, SKColorType.Bgra8888, SKAlphaType.Opaque);
        using var canvas = new SKCanvas(bitmap);
        setup?.Invoke(canvas);
        using var renderer = new ThemeRenderer(theme, Path.GetTempPath());
        renderer.Draw(canvas, new AppState(), DateTimeOffset.UnixEpoch);
        return bitmap;
    }

    [Fact]
    public void Scale_IsAroundTheBoxCenter_AfterTranslation()
    {
        // Box 20x10 at (40, 40), translated by (10, 0) and scaled 2x around its center (50, 45) + (10, 0):
        // it covers x 40..80, y 35..55.
        ThemeLayer box = Box(40, 40, 20, 10);
        box.Tx = 10;
        box.ScaleX = 2;
        box.ScaleY = 2;
        var theme = new LbTheme { Width = 200, Height = 100, Layers = [box] };

        using SKBitmap bmp = Render(theme, 200, 100);

        Assert.Equal(SKColors.Red, bmp.GetPixel(42, 37));
        Assert.Equal(SKColors.Red, bmp.GetPixel(78, 53));
        Assert.Equal(SKColors.Black, bmp.GetPixel(38, 45));
        Assert.Equal(SKColors.Black, bmp.GetPixel(82, 45));
        Assert.Equal(SKColors.Black, bmp.GetPixel(60, 33));
    }

    [Fact]
    public void PortraitTheme_TopEndsUpAtTheRightEdge()
    {
        var theme = new LbTheme { Width = 10, Height = 40, Layers = [Box(0, 0, 10, 5)] };

        using SKBitmap bmp = Render(theme, 40, 10, c => ThemeRenderer.ApplyOrientation(c, theme, 40, 10));

        Assert.Equal(SKColors.Red, bmp.GetPixel(37, 5));
        Assert.Equal(SKColors.Black, bmp.GetPixel(2, 5));
    }

    [Fact]
    public void StaticCache_OnRotatedPanelSurface_LandsWhereADirectDrawWould()
    {
        // Text, shapes and images are cached in device pixels; on the panel's 270 degree surface landscape (X, Y) maps
        // to bitmap (Y, 1919 - X).
        var theme = new LbTheme { Width = 1920, Height = 462, Layers = [Box(100, 20, 50, 30)] };
        using var surface = new PanelSurface(1920, 462, 270);
        using var renderer = new ThemeRenderer(theme, Path.GetTempPath());

        for (int frame = 0; frame < 2; frame++)
        {
            SKCanvas canvas = surface.BeginFrame();
            ThemeRenderer.ApplyOrientation(canvas, theme, surface.Width, surface.Height);
            renderer.Draw(canvas, new AppState(), DateTimeOffset.UnixEpoch);
        }

        Assert.Equal(SKColors.Red, surface.Bitmap.GetPixel(30, 1919 - 120));
        Assert.Equal(SKColors.Black, surface.Bitmap.GetPixel(30, 1919 - 200));
    }

    [Fact]
    public void CroppedCache_AfterADynamicLayer_LandsWhereADirectDrawWould()
    {
        // The box is in a run after a dynamic layer, so its cache is cropped to its bounds and drawn at an offset.
        var bar = new ThemeLayer { Id = "bar", Type = LayerType.Bar, Key = "cpu.usage", X = 1000, Y = 300, Width = 100, Height = 20 };
        ThemeLayer box = Box(100, 20, 50, 30);
        box.Rotate = 90;
        var theme = new LbTheme { Width = 1920, Height = 462, Layers = [bar, box] };
        using var surface = new PanelSurface(1920, 462, 270);
        using var renderer = new ThemeRenderer(theme, Path.GetTempPath());

        SKCanvas canvas = surface.BeginFrame();
        ThemeRenderer.ApplyOrientation(canvas, theme, surface.Width, surface.Height);
        renderer.Draw(canvas, new AppState(), DateTimeOffset.UnixEpoch);

        // Rotated 90 degrees about its center (125, 35): landscape x 110..140, y 10..60. Bitmap (Y, 1919 - X).
        Assert.Equal(SKColors.Red, surface.Bitmap.GetPixel(15, 1919 - 112));
        Assert.Equal(SKColors.Red, surface.Bitmap.GetPixel(55, 1919 - 138));
        Assert.Equal(SKColors.Black, surface.Bitmap.GetPixel(35, 1919 - 105));
        Assert.Equal(SKColors.Black, surface.Bitmap.GetPixel(35, 1919 - 145));
    }

    [Fact]
    public void Value_RightAligned_EndsAtX()
    {
        var value = new ThemeLayer
        {
            Id = "v",
            Type = LayerType.Value,
            Key = "cpu.usage",
            X = 150,
            Y = 10,
            Align = "right",
            Color = "#FFFFFFFF",
            Font = new ThemeFont { Family = "Arial", Size = 40 },
        };
        var theme = new LbTheme { Width = 200, Height = 80, Layers = [value] };
        var state = new AppState { System = new SystemSnapshot { Source = "t", CpuPercent = 88 } };
        using var bitmap = new SKBitmap(200, 80, SKColorType.Bgra8888, SKAlphaType.Opaque);
        using (var canvas = new SKCanvas(bitmap))
        using (var renderer = new ThemeRenderer(theme, Path.GetTempPath()))
        {
            renderer.Draw(canvas, state, DateTimeOffset.UnixEpoch);
        }

        int rightmost = -1;
        for (int x = 0; x < 200; x++)
        {
            for (int y = 0; y < 80; y++)
            {
                if (bitmap.GetPixel(x, y).Red > 128)
                {
                    rightmost = x;
                }
            }
        }

        // "88%" ends at x = 150 (the glyph ink stops a pixel or two before the advance).
        Assert.InRange(rightmost, 140, 150);
    }

    [Theory]
    [InlineData("#FF800080", 255, 128, 0, 128)]
    [InlineData("#102030", 16, 32, 48, 255)]
    public void ParseColor_ReadsHex(string hex, byte r, byte g, byte b, byte a)
    {
        Assert.Equal(new SKColor(r, g, b, a), ThemeRenderer.ParseColor(hex, SKColors.Empty));
    }
}
