using LeopardBar.Core.Protocol;
using SkiaSharp;

namespace LeopardBar.Render.Tests;

public class PanelSurfaceTests
{
    [Fact]
    public void Angle270_MapsLandscapeTopLeftToPortraitBottomLeft()
    {
        // TOP-LEFT of the landscape design showed in the top left of the mounted panel with this rotation.
        using var surface = new PanelSurface(1920, 462, 270);
        SKCanvas c = surface.BeginFrame();
        c.Clear(SKColors.Black);
        using var red = new SKPaint { Color = SKColors.Red };
        c.DrawRect(0, 0, 10, 10, red);

        Assert.Equal((462, 1920), (surface.Bitmap.Width, surface.Bitmap.Height));
        Assert.Equal(SKColors.Red, surface.Bitmap.GetPixel(2, 1920 - 3));
        Assert.Equal(SKColors.Black, surface.Bitmap.GetPixel(2, 2));
    }

    [Fact]
    public void BeginFrame_ResetsTransformEachTime()
    {
        using var surface = new PanelSurface(1920, 462, 270);
        surface.BeginFrame().Translate(100, 100);
        SKCanvas c = surface.BeginFrame();
        c.Clear(SKColors.Black);
        using var red = new SKPaint { Color = SKColors.Red };
        c.DrawRect(0, 0, 10, 10, red);

        Assert.Equal(SKColors.Red, surface.Bitmap.GetPixel(2, 1920 - 3));
    }
}

public class JpegEncoderTests
{
    [Fact]
    public void TurboJpeg_WritesCleanBaselineJfifThatDecodes()
    {
        using var surface = new PanelSurface(1920, 462, 270);
        using var page = new TestPage { Status = "test" };
        page.Draw(surface.BeginFrame(), 1920, 462, 1.25);
        using var encoder = new TurboJpegEncoder();

        byte[] jpeg = encoder.Encode(surface.Bitmap, 85).ToArray();

        Assert.True(JpegSanitizer.IsClean(jpeg));
        Assert.Equal(new byte[] { 0xE0, 0xDB, 0xC0, 0xC4, 0xDA }, JpegSanitizer.Markers(jpeg).Distinct().ToArray());
        using SKBitmap decoded = SKBitmap.Decode(jpeg);
        Assert.Equal((462, 1920), (decoded.Width, decoded.Height));
    }

    [Fact]
    public void TurboJpeg_QualityChangesSize()
    {
        using var surface = new PanelSurface(1920, 462, 270);
        using var page = new TestPage();
        page.Draw(surface.BeginFrame(), 1920, 462, 0);
        using var encoder = new TurboJpegEncoder();

        int low = encoder.Encode(surface.Bitmap, 50).Length;
        int high = encoder.Encode(surface.Bitmap, 95).Length;

        Assert.True(high > low);
    }
}
