using SkiaSharp;

namespace LeopardBar.Render;

/// <summary>Probe images: an orientation chart and an animated soak frame. Not part of the product UI.</summary>
public static class TestPattern
{
    /// <summary>
    /// Draws a landscape chart (<paramref name="width"/> × <paramref name="height"/>) and returns it rotated by
    /// <paramref name="rotateDegrees"/> (0, 90, 180 or 270, clockwise) as the bitmap to encode.
    /// </summary>
    public static SKBitmap Orientation(int width, int height, int rotateDegrees, string caption)
    {
        using var landscape = new SKBitmap(width, height, SKColorType.Bgra8888, SKAlphaType.Opaque);
        using (var c = new SKCanvas(landscape))
        {
            c.Clear(new SKColor(0x10, 0x14, 0x1C));
            SKColor[] bars = [SKColors.Red, SKColors.Orange, SKColors.Yellow, SKColors.Lime, SKColors.Cyan, SKColors.Blue, SKColors.Magenta, SKColors.White];
            float barW = width / (float)bars.Length;
            using var paint = new SKPaint { IsAntialias = true };
            for (int i = 0; i < bars.Length; i++)
            {
                paint.Color = bars[i];
                c.DrawRect(i * barW, height - 60, barW, 60, paint);
            }

            paint.Color = SKColors.White;
            paint.Style = SKPaintStyle.Stroke;
            paint.StrokeWidth = 4;
            c.DrawRect(2, 2, width - 4, height - 4, paint);
            for (int x = 0; x < width; x += 100)
            {
                c.DrawLine(x, 0, x, x % 500 == 0 ? 40 : 20, paint);
            }

            paint.Style = SKPaintStyle.Fill;
            using var font = new SKFont(SKTypeface.FromFamilyName("Segoe UI", SKFontStyle.Bold), 56);
            c.DrawText("TOP-LEFT", 24, 110, SKTextAlign.Left, font, paint);
            c.DrawText("TOP-RIGHT", width - 24, 110, SKTextAlign.Right, font, paint);
            c.DrawText("BOTTOM-LEFT", 24, height - 84, SKTextAlign.Left, font, paint);
            using var big = new SKFont(SKTypeface.FromFamilyName("Segoe UI", SKFontStyle.Bold), 96);
            paint.Color = SKColors.Gold;
            c.DrawText(caption, width / 2f, height / 2f + 32, SKTextAlign.Center, big, paint);
        }

        return Rotate(landscape, rotateDegrees);
    }

    /// <summary>Animated soak frame: moving bar, frame counter and noise to reach a realistic JPEG size.</summary>
    public static void DrawSoak(SKCanvas c, int width, int height, long frame, double seconds, int noiseLevel)
    {
        c.Clear(new SKColor(0x0E, 0x2A, 0x33));
        using var paint = new SKPaint { IsAntialias = true };
        if (noiseLevel > 0)
        {
            var rng = new Random((int)(frame % int.MaxValue));
            int cells = noiseLevel;
            float cw = width / (float)cells;
            float ch = height / (float)Math.Max(1, cells / 4);
            for (int y = 0; y < cells / 4; y++)
            {
                for (int x = 0; x < cells; x++)
                {
                    paint.Color = new SKColor((byte)rng.Next(256), (byte)rng.Next(256), (byte)rng.Next(256));
                    c.DrawRect(x * cw, y * ch, cw, ch, paint);
                }
            }
        }

        float pos = (float)(seconds * 400 % width);
        paint.Color = SKColors.Gold;
        c.DrawRect(pos, 0, 24, height, paint);
        paint.Color = SKColors.White;
        using var font = new SKFont(SKTypeface.FromFamilyName("Segoe UI", SKFontStyle.Bold), 80);
        c.DrawText($"frame {frame}", 40, 120, SKTextAlign.Left, font, paint);
        c.DrawText(DateTime.Now.ToString("HH:mm:ss.f", System.Globalization.CultureInfo.InvariantCulture), width - 40, 120, SKTextAlign.Right, font, paint);
    }

    public static SKBitmap Rotate(SKBitmap source, int degrees)
    {
        ArgumentNullException.ThrowIfNull(source);
        degrees = ((degrees % 360) + 360) % 360;
        bool swap = degrees is 90 or 270;
        var result = new SKBitmap(swap ? source.Height : source.Width, swap ? source.Width : source.Height, SKColorType.Bgra8888, SKAlphaType.Opaque);
        using var c = new SKCanvas(result);
        switch (degrees)
        {
            case 90:
                c.Translate(result.Width, 0);
                c.RotateDegrees(90);
                break;
            case 180:
                c.Translate(result.Width, result.Height);
                c.RotateDegrees(180);
                break;
            case 270:
                c.Translate(0, result.Height);
                c.RotateDegrees(270);
                break;
        }

        using SKImage image = SKImage.FromBitmap(source);
        c.DrawImage(image, 0, 0, SKSamplingOptions.Default);
        return result;
    }

    /// <summary>Baseline JPEG through Skia's encoder (libjpeg-turbo). Callers must still run it through the sanitizer.</summary>
    public static byte[] EncodeJpeg(SKBitmap bitmap, int quality)
    {
        ArgumentNullException.ThrowIfNull(bitmap);
        using SKData data = bitmap.Encode(SKEncodedImageFormat.Jpeg, quality);
        return data.ToArray();
    }
}
