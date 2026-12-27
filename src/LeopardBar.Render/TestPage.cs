using System.Globalization;
using SkiaSharp;

namespace LeopardBar.Render;

/// <summary>
/// Test page: a clock with seconds, a bar sweeping across the panel and a status line. It is roughly as
/// heavy as a real dashboard frame (gradients, text, shapes) so the stats line reflects realistic costs.
/// Static parts are drawn once into a cached image.
/// </summary>
public sealed class TestPage : IDisposable
{
    private readonly SKFont _big;
    private readonly SKFont _small;
    private readonly SKPaint _paint = new() { IsAntialias = true };
    private SKImage? _background;
    private int _bgWidth;
    private int _bgHeight;

    public TestPage()
    {
        SKTypeface face = SKTypeface.FromFamilyName("Segoe UI", SKFontStyle.Bold) ?? SKTypeface.Default;
        _big = new SKFont(face, 150);
        _small = new SKFont(face, 40);
    }

    public string Status { get; set; } = string.Empty;

    public void Draw(SKCanvas canvas, int width, int height, double seconds)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        canvas.DrawImage(Background(width, height), 0, 0, SKSamplingOptions.Default);

        float x = (float)(seconds * 360 % (width + 200)) - 200;
        using (SKShader sweep = SKShader.CreateLinearGradient(
            new SKPoint(x, 0), new SKPoint(x + 200, 0),
            [new SKColor(0xFF, 0xB5, 0x47, 0), new SKColor(0xFF, 0xB5, 0x47, 0xFF)], SKShaderTileMode.Clamp))
        {
            _paint.Shader = sweep;
            canvas.DrawRect(x, height - 70, 200, 24, _paint);
            _paint.Shader = null;
        }

        _paint.Color = new SKColor(0xE6, 0xF0, 0xF1);
        string clock = DateTime.Now.ToString("HH:mm:ss.f", CultureInfo.InvariantCulture);
        canvas.DrawText(clock, 60, 230, SKTextAlign.Left, _big, _paint);
        _paint.Color = new SKColor(0xFF, 0xB5, 0x47);
        canvas.DrawText(Status, width - 60, 120, SKTextAlign.Right, _small, _paint);
    }

    public void Dispose()
    {
        _background?.Dispose();
        _big.Dispose();
        _small.Dispose();
        _paint.Dispose();
    }

    private SKImage Background(int width, int height)
    {
        if (_background is not null && _bgWidth == width && _bgHeight == height)
        {
            return _background;
        }

        _background?.Dispose();
        using var surface = SKSurface.Create(new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Opaque));
        SKCanvas c = surface.Canvas;
        using var paint = new SKPaint { IsAntialias = true };
        paint.Shader = SKShader.CreateLinearGradient(new SKPoint(0, 0), new SKPoint(width, height),
            [new SKColor(0x0E, 0x2A, 0x33), new SKColor(0x16, 0x40, 0x4C)], SKShaderTileMode.Clamp);
        c.DrawRect(0, 0, width, height, paint);
        paint.Shader = null;
        paint.Color = new SKColor(0xE6, 0xF0, 0xF1, 0x40);
        paint.StrokeWidth = 2;
        for (int x = 0; x < width; x += 40)
        {
            c.DrawLine(x, height - 40, x, height - (x % 200 == 0 ? 10 : 30), paint);
        }

        _background = surface.Snapshot();
        _bgWidth = width;
        _bgHeight = height;
        return _background;
    }
}
