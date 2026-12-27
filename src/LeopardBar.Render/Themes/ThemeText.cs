using System.Text;
using SkiaSharp;

namespace LeopardBar.Render.Themes;

/// <summary>
/// One-line text for theme layers: per character font fallback (Vietnamese, CJK, emoji), synthetic bold and italic
/// like a browser, CSS "normal" line height, and caches so a frame allocates almost nothing.
/// </summary>
public sealed class ThemeText : IDisposable
{
    private const int MaxFonts = 256;
    private readonly Dictionary<(IntPtr Face, float Size, bool Embolden, bool Skew), SKFont> _fonts = [];
    private readonly List<SKFont> _retiredFonts = [];
    private readonly Dictionary<(string Text, IntPtr Face), Run[]> _runs = [];
    private readonly Dictionary<int, SKTypeface> _fallback = [];
    private readonly SKPaint _paint = new() { IsAntialias = true };

    private readonly record struct Run(SKTypeface Face, string Text);

    /// <summary>A styled font: typeface plus browser-style synthesis flags.</summary>
    public readonly record struct Style(SKTypeface Face, float Size, bool Embolden, bool Skew, bool Underline);

    public static Style StyleFor(string family, float size, bool bold, bool italic, bool underline)
    {
        ResolvedFont f = ThemeFonts.Resolve(family, bold, italic);
        bool embolden = bold && f.Typeface.FontWeight < 600;
        bool skew = italic && f.Typeface.FontSlant == SKFontStyleSlant.Upright;
        return new Style(f.Typeface, Math.Max(1, size), embolden, skew, underline);
    }

    /// <summary>Width and CSS "normal" line height of <paramref name="text"/>.</summary>
    public (float Width, float Height) Measure(string text, Style style)
    {
        SKFont font = Font(style.Face, style);
        float width = 0;
        foreach (Run run in Runs(text, style.Face))
        {
            width += Font(run.Face, style).MeasureText(run.Text);
        }

        SKFontMetrics m = font.Metrics;
        return (width, m.Descent - m.Ascent + m.Leading);
    }

    /// <summary>Draws one line with its line box's top left at (x, y).</summary>
    public void Draw(SKCanvas canvas, string text, float x, float y, Style style, SKColor color)
    {
        SKFontMetrics m = Font(style.Face, style).Metrics;
        float baseline = y + (m.Leading / 2) - m.Ascent;
        _paint.Color = color;
        float start = x;
        foreach (Run run in Runs(text, style.Face))
        {
            SKFont font = Font(run.Face, style);
            canvas.DrawText(run.Text, start, baseline, SKTextAlign.Left, font, _paint);
            start += font.MeasureText(run.Text);
        }

        if (style.Underline)
        {
            float thickness = m.UnderlineThickness is { } t and > 0 ? t : style.Size / 14;
            float offset = m.UnderlinePosition is { } p ? p : style.Size / 10;
            canvas.DrawRect(x, baseline + offset, start - x, thickness, _paint);
        }
    }

    private SKFont Font(SKTypeface face, Style style)
    {
        var key = (face.Handle, style.Size, style.Embolden, style.Skew);
        if (!_fonts.TryGetValue(key, out SKFont? font))
        {
            if (_fonts.Count >= MaxFonts)
            {
                // Long titles are shrunk to fit, so every new title can add a size. Retire the cache instead of letting it
                // grow; a retired font may still be in use by the draw in progress, so it is disposed one trim later.
                foreach (SKFont old in _retiredFonts)
                {
                    old.Dispose();
                }

                _retiredFonts.Clear();
                _retiredFonts.AddRange(_fonts.Values);
                _fonts.Clear();
            }

            font = new SKFont(face, style.Size)
            {
                Embolden = style.Embolden,
                SkewX = style.Skew ? -0.25f : 0,
                Subpixel = true,
                Edging = SKFontEdging.Antialias,
            };
            _fonts[key] = font;
        }

        return font;
    }

    private Run[] Runs(string text, SKTypeface primary)
    {
        var key = (text, primary.Handle);
        if (_runs.TryGetValue(key, out Run[]? cached))
        {
            return cached;
        }

        if (_runs.Count > 2048)
        {
            _runs.Clear();
        }

        var probe = new Style(primary, 12, false, false, false);
        var runs = new List<Run>();
        var sb = new StringBuilder();
        SKTypeface? current = null;
        foreach (Rune rune in text.EnumerateRunes())
        {
            SKTypeface face;
            bool joiner = rune.Value is 0xFE0F or 0x200D || (rune.Value >= 0x1F3FB && rune.Value <= 0x1F3FF);
            if (joiner && current is not null)
            {
                face = current;
            }
            else if (Rune.IsWhiteSpace(rune) || Font(primary, probe).ContainsGlyph(rune.Value))
            {
                face = primary;
            }
            else if (!_fallback.TryGetValue(rune.Value, out face!))
            {
                face = SKFontManager.Default.MatchCharacter("Segoe UI", SKFontStyle.Normal, ["vi", "ja", "zh"], rune.Value) ?? primary;
                _fallback[rune.Value] = face;
            }

            if (current is not null && !ReferenceEquals(face, current))
            {
                runs.Add(new Run(current, sb.ToString()));
                sb.Clear();
            }

            current = face;
            sb.Append(rune.ToString());
        }

        if (current is not null && sb.Length > 0)
        {
            runs.Add(new Run(current, sb.ToString()));
        }

        Run[] result = [.. runs];
        _runs[key] = result;
        return result;
    }

    public void Dispose()
    {
        foreach (SKFont f in _fonts.Values.Concat(_retiredFonts))
        {
            f.Dispose();
        }

        _fonts.Clear();
        _retiredFonts.Clear();
        _paint.Dispose();
    }
}
