using System.Globalization;
using LeopardBar.Core.Side;
using SkiaSharp;

namespace LeopardBar.Render;

/// <summary>
/// The column on a second screen (designed at 400x480), top to bottom: a large clock with the date, the weather for the
/// next hours, up to four pictures and one status line from the user's command, dim when all is well and red when not.
/// Black background. Grayscale text edges only: such a screen may be mounted rotated, and subpixel edges would fringe.
/// </summary>
public sealed class SideColumnPage : IDisposable
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private static readonly SKColor Background = SKColors.Black;
    private static readonly SKColor Ink = new(0xF2, 0xF4, 0xF5);
    private static readonly SKColor Muted = new(0x8A, 0x93, 0x99);
    private static readonly SKColor Dim = new(0x5C, 0x64, 0x6A);
    private static readonly SKColor Tile = new(0x16, 0x1A, 0x1D);
    private static readonly SKColor Alert = new(0xFF, 0x5A, 0x52);
    private static readonly SKColor Sun = new(0xFF, 0xC2, 0x4B);
    private static readonly SKColor Cloud = new(0xC9, 0xD1, 0xD6);
    private static readonly SKColor Water = new(0x5A, 0xB4, 0xFF);

    private const float Pad = 18;
    private readonly SKFont _clock = new(BundledFonts.Saira(100, 600), 78) { Edging = SKFontEdging.Antialias, Subpixel = true };
    private readonly SKFont _date = new(BundledFonts.BeVietnamPro("SemiBold"), 19) { Edging = SKFontEdging.Antialias };
    private readonly SKFont _temp = new(BundledFonts.Saira(100, 500), 30) { Edging = SKFontEdging.Antialias };
    private readonly SKFont _small = new(BundledFonts.BeVietnamPro("Medium"), 13) { Edging = SKFontEdging.Antialias };
    private readonly SKFont _hourTemp = new(BundledFonts.Saira(100, 500), 17) { Edging = SKFontEdging.Antialias };
    private readonly SKFont _label = new(BundledFonts.BeVietnamPro("SemiBold"), 14) { Edging = SKFontEdging.Antialias };
    private readonly SKFont _line = new(BundledFonts.BeVietnamPro("Medium"), 14) { Edging = SKFontEdging.Antialias };
    private readonly SKPaint _fill = new() { IsAntialias = true, Style = SKPaintStyle.Fill };
    private readonly SKPaint _stroke = new() { IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeCap = SKStrokeCap.Round };
    private readonly Dictionary<string, SKImage?> _images = new(StringComparer.Ordinal);

    public void Draw(SKCanvas canvas, int width, int height, SideState state, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        ArgumentNullException.ThrowIfNull(state);
        canvas.Clear(Background);

        // Fixed bands, scaled to the column height (designed at 480).
        float s = height / 480f;
        float topBottom = 146 * s;
        float lineTop = height - 34 * s;
        DrawClockAndWeather(canvas, width, s, state, now);
        DrawTiles(canvas, new SKRect(Pad, topBottom + 8 * s, width - Pad, lineTop - 6 * s), state, now);
        DrawLine(canvas, width, lineTop, height, state, now);
    }

    private void DrawClockAndWeather(SKCanvas canvas, int width, float s, SideState state, DateTimeOffset now)
    {
        DateTimeOffset local = now.ToLocalTime();
        _fill.Color = Ink;
        canvas.DrawText(local.ToString("HH:mm", Inv), Pad - 3, 74 * s, SKTextAlign.Left, _clock, _fill);
        _fill.Color = Muted;
        canvas.DrawText(local.ToString("dddd", Inv), width - Pad, 38 * s, SKTextAlign.Right, _date, _fill);
        canvas.DrawText(local.ToString("d MMM", Inv), width - Pad, 64 * s, SKTextAlign.Right, _date, _fill);

        WeatherJson? w = state.Weather;
        if (w is null || state.WeatherAt is not { } at || now - at > SideRules.WeatherMaxAge)
        {
            return;
        }

        // Now: icon and temperature as reported (Open-Meteo gives one decimal).
        DrawWeatherIcon(canvas, new SKRect(Pad, 92 * s, Pad + 36 * s, 128 * s), WeatherCodes.Kind(w.Code), w.IsDay != 0);
        _fill.Color = Ink;
        string temp = w.Temp.ToString("0.#", Inv) + "°";
        canvas.DrawText(temp, Pad + 44 * s, 122 * s, SKTextAlign.Left, _temp, _fill);
        WeatherHourJson? thisHour = w.Hours.FirstOrDefault();
        if (thisHour?.Rain is int rainNow)
        {
            _fill.Color = rainNow >= 30 ? Water : Dim;
            float tw = _temp.MeasureText(temp);
            canvas.DrawText(rainNow.ToString(Inv) + "%", Pad + 50 * s + tw, 122 * s, SKTextAlign.Left, _small, _fill);
        }

        // The next four hours, after the current one.
        List<WeatherHourJson> next = [.. w.Hours.Skip(1).Take(4)];
        if (next.Count == 0)
        {
            return;
        }

        float left = 176 * s;
        float cell = (width - Pad - left) / 4;
        for (int i = 0; i < next.Count; i++)
        {
            WeatherHourJson h = next[i];
            float cx = left + cell * i + cell / 2;
            _fill.Color = Dim;
            string hour = h.Time.Length >= 2 ? h.Time[..2] + "h" : h.Time;
            canvas.DrawText(hour, cx, 96 * s, SKTextAlign.Center, _small, _fill);
            DrawWeatherIcon(canvas, new SKRect(cx - 11 * s, 101 * s, cx + 11 * s, 123 * s), WeatherCodes.Kind(h.Code), h.IsDay != 0);
            bool wet = h.Rain is >= 30;
            _fill.Color = wet ? Water : Muted;
            string under = wet ? h.Rain!.Value.ToString(Inv) + "%" : h.Temp.ToString("0.#", Inv) + "°";
            canvas.DrawText(under, cx, 141 * s, SKTextAlign.Center, _hourTemp, _fill);
        }
    }

    private void DrawTiles(SKCanvas canvas, SKRect area, SideState state, DateTimeOffset now)
    {
        IReadOnlyList<SideTile> tiles = state.Tiles;
        ForgetImages(tiles);
        if (tiles.Count == 0)
        {
            return;
        }

        const float gap = 8;
        float tw = (area.Width - gap) / 2;
        float th = (area.Height - gap) / 2;
        for (int i = 0; i < Math.Min(4, tiles.Count); i++)
        {
            SideTile e = tiles[i];
            float x = area.Left + (i % 2) * (tw + gap);
            float y = area.Top + (i / 2) * (th + gap);
            var rect = new SKRect(x, y, x + tw, y + th);
            var round = new SKRoundRect(rect, 10);
            canvas.Save();
            canvas.ClipRoundRect(round, antialias: true);
            _fill.Color = Tile;
            canvas.DrawRect(rect, _fill);
            if (Image(e) is { } img)
            {
                // Cover: fill the tile, crop the longer side around the centre.
                float scale = Math.Max(rect.Width / img.Width, rect.Height / img.Height);
                float dw = img.Width * scale, dh = img.Height * scale;
                var dest = new SKRect(rect.MidX - dw / 2, rect.MidY - dh / 2, rect.MidX + dw / 2, rect.MidY + dh / 2);
                canvas.DrawImage(img, dest, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None));
            }

            // Shade under the caption so it reads on any picture.
            using (var shader = SKShader.CreateLinearGradient(new SKPoint(0, rect.Bottom - 34), new SKPoint(0, rect.Bottom),
                [SKColors.Black.WithAlpha(0), SKColors.Black.WithAlpha(0xC8)], SKShaderTileMode.Clamp))
            {
                _fill.Shader = shader;
                canvas.DrawRect(new SKRect(rect.Left, rect.Bottom - 34, rect.Right, rect.Bottom), _fill);
                _fill.Shader = null;
            }

            canvas.Restore();
            _fill.Color = Ink;
            canvas.DrawText(SideRules.LabelText(e.Label), rect.Left + 9, rect.Bottom - 9, SKTextAlign.Left, _label, _fill);
            _fill.Color = Cloud;
            canvas.DrawText(e.Time is { } time ? SideRules.TileTime(time, now) : string.Empty, rect.Right - 9, rect.Bottom - 9, SKTextAlign.Right, _label, _fill);
        }
    }

    private void DrawLine(SKCanvas canvas, int width, float top, int height, SideState state, DateTimeOffset now)
    {
        if (SideRules.Line(state, now) is not { } line)
        {
            return;
        }

        float mid = (top + height) / 2;
        _fill.Color = line.Alert ? Alert : Dim;
        canvas.DrawCircle(Pad + 4, mid, 4, _fill);
        float left = Pad + 16;
        float room = width - Pad - left;
        string text = line.Text;
        _line.Size = 14;
        while (_line.MeasureText(text) > room && _line.Size > 11)
        {
            _line.Size -= 0.5f;
        }

        if (_line.MeasureText(text) > room)
        {
            while (text.Length > 1 && _line.MeasureText(text + "…") > room)
            {
                text = text[..^1];
            }

            text = text.TrimEnd(' ', '·') + "…";
        }

        _fill.Color = line.Alert ? Alert : Dim;
        SKRect bounds = default;
        _line.MeasureText("0", out bounds);
        canvas.DrawText(text, left, mid - bounds.MidY, SKTextAlign.Left, _line, _fill);
    }

    private SKImage? Image(SideTile e)
    {
        if (_images.TryGetValue(e.Id, out SKImage? cached))
        {
            return cached;
        }

        SKImage? img = e.Image is { Length: > 0 } bytes ? SKImage.FromEncodedData(bytes) : null;
        _images[e.Id] = img;
        return img;
    }

    private void ForgetImages(IReadOnlyList<SideTile> tiles)
    {
        foreach (string id in _images.Keys.Where(id => !tiles.Any(e => e.Id == id)).ToList())
        {
            _images[id]?.Dispose();
            _images.Remove(id);
        }
    }

    private void DrawWeatherIcon(SKCanvas canvas, SKRect r, WeatherKind kind, bool day)
    {
        float u = r.Width / 24f; // drawn on a 24 unit grid
        float X(float v) => r.Left + v * u;
        float Y(float v) => r.Top + v * u;
        _stroke.StrokeWidth = Math.Max(1.2f, 1.8f * u);
        switch (kind)
        {
            case WeatherKind.Clear:
                DrawSunOrMoon(canvas, X(12), Y(12), 5.5f * u, day, rays: true);
                return;
            case WeatherKind.PartlyCloudy:
                DrawSunOrMoon(canvas, X(8.5f), Y(8.5f), 4.5f * u, day, rays: day);
                DrawCloud(canvas, X(4), Y(10), u);
                return;
            case WeatherKind.Fog:
                _stroke.Color = Cloud;
                for (int i = 0; i < 3; i++)
                {
                    canvas.DrawLine(X(4 + i % 2 * 2), Y(8 + i * 4.5f), X(20 - (i + 1) % 2 * 2), Y(8 + i * 4.5f), _stroke);
                }

                return;
            default:
                DrawCloud(canvas, X(2), Y(4), u);
                break;
        }

        switch (kind)
        {
            case WeatherKind.Drizzle or WeatherKind.Rain:
                _stroke.Color = Water;
                int drops = kind == WeatherKind.Rain ? 3 : 2;
                for (int i = 0; i < drops; i++)
                {
                    float x0 = X(8 + i * 4.5f - (drops == 2 ? -2 : 0));
                    canvas.DrawLine(x0, Y(18), x0 - 1.5f * u, Y(kind == WeatherKind.Rain ? 23 : 21), _stroke);
                }

                break;
            case WeatherKind.Snow:
                _fill.Color = Ink;
                for (int i = 0; i < 3; i++)
                {
                    canvas.DrawCircle(X(7.5f + i * 4.5f), Y(20.5f), 1.3f * u, _fill);
                }

                break;
            case WeatherKind.Thunder:
                using (var bolt = new SKPathBuilder())
                {
                    bolt.MoveTo(X(13), Y(15));
                    bolt.LineTo(X(9.5f), Y(20));
                    bolt.LineTo(X(12.5f), Y(20));
                    bolt.LineTo(X(10.5f), Y(24));
                    bolt.LineTo(X(16), Y(18.5f));
                    bolt.LineTo(X(13), Y(18.5f));
                    bolt.LineTo(X(15), Y(15));
                    bolt.Close();
                    using SKPath boltPath = bolt.Detach();
                    _fill.Color = Sun;
                    canvas.DrawPath(boltPath, _fill);
                }

                break;
        }
    }

    private void DrawSunOrMoon(SKCanvas canvas, float cx, float cy, float radius, bool day, bool rays)
    {
        if (!day)
        {
            using var moonBuilder = new SKPathBuilder();
            moonBuilder.AddCircle(cx, cy, radius, SKPathDirection.Clockwise);
            using SKPath moon = moonBuilder.Detach();
            using var biteBuilder = new SKPathBuilder();
            biteBuilder.AddCircle(cx + radius * 0.6f, cy - radius * 0.45f, radius * 0.85f, SKPathDirection.Clockwise);
            using SKPath bite = biteBuilder.Detach();
            using SKPath crescent = moon.Op(bite, SKPathOp.Difference) ?? new SKPath();
            _fill.Color = Cloud;
            canvas.DrawPath(crescent, _fill);
            return;
        }

        _fill.Color = Sun;
        canvas.DrawCircle(cx, cy, radius * 0.72f, _fill);
        if (!rays)
        {
            return;
        }

        _stroke.Color = Sun;
        for (int i = 0; i < 8; i++)
        {
            double a = i * Math.PI / 4;
            float c = (float)Math.Cos(a), sn = (float)Math.Sin(a);
            canvas.DrawLine(cx + c * radius * 1.05f, cy + sn * radius * 1.05f, cx + c * radius * 1.45f, cy + sn * radius * 1.45f, _stroke);
        }
    }

    /// <summary>A cloud about 20x12 units with its top left at (x, y).</summary>
    private void DrawCloud(SKCanvas canvas, float x, float y, float u)
    {
        // Same winding direction everywhere, so the overlaps fill (non-zero rule).
        using var builder = new SKPathBuilder();
        builder.AddCircle(x + 6 * u, y + 7.5f * u, 4.5f * u, SKPathDirection.Clockwise);
        builder.AddCircle(x + 11 * u, y + 5 * u, 5.5f * u, SKPathDirection.Clockwise);
        builder.AddCircle(x + 15.5f * u, y + 8 * u, 4 * u, SKPathDirection.Clockwise);
        builder.AddRoundRect(new SKRoundRect(new SKRect(x + 1.5f * u, y + 7 * u, x + 19.5f * u, y + 12 * u), 2.5f * u), SKPathDirection.Clockwise);
        using SKPath path = builder.Detach();
        _fill.Color = Cloud;
        canvas.DrawPath(path, _fill);
    }

    public void Dispose()
    {
        foreach (SKImage? img in _images.Values)
        {
            img?.Dispose();
        }

        _images.Clear();
        _clock.Dispose();
        _date.Dispose();
        _temp.Dispose();
        _small.Dispose();
        _hourTemp.Dispose();
        _label.Dispose();
        _line.Dispose();
        _fill.Dispose();
        _stroke.Dispose();
    }
}
