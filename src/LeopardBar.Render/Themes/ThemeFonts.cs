using System.Collections.Concurrent;
using SkiaSharp;

namespace LeopardBar.Render.Themes;

/// <summary>A resolved font: the typeface to use and whether it is a substitute for the requested family.</summary>
public sealed record ResolvedFont(SKTypeface Typeface, string Requested, string Used, bool Substituted);

/// <summary>
/// Maps theme font families to installed typefaces (docs/HT-FORMAT.md, "Colors and fonts"). Vendor themes name Windows
/// and Office fonts, which usually exist, and Chinese display fonts, which usually do not; those are substituted and
/// reported so the UI can warn.
/// </summary>
public static class ThemeFonts
{
    private static readonly ConcurrentDictionary<(string Family, bool Bold, bool Italic), ResolvedFont> Cache = new();

    private static readonly Dictionary<string, string> Aliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["宋体"] = "SimSun",
        ["新宋体"] = "NSimSun",
        ["黑体"] = "SimHei",
        ["楷体"] = "KaiTi",
        ["仿宋"] = "FangSong",
        ["微软雅黑"] = "Microsoft YaHei",
        ["等线"] = "DengXian",
        ["Franklin Gothic"] = "Franklin Gothic Medium",
        ["Bauhaus"] = "Bauhaus 93",
        ["Arial Rounded MT"] = "Arial Rounded MT Bold",
        ["Berlin Sans FB"] = "Berlin Sans FB",
        ["Britannic"] = "Britannic Bold",
    };

    public static ResolvedFont Resolve(string family, bool bold, bool italic) =>
        Cache.GetOrAdd((family ?? "Arial", bold, italic), key => Load(key.Family, key.Bold, key.Italic));

    private static ResolvedFont Load(string family, bool bold, bool italic)
    {
        var style = new SKFontStyle(bold ? SKFontStyleWeight.Bold : SKFontStyleWeight.Normal, SKFontStyleWidth.Normal,
            italic ? SKFontStyleSlant.Italic : SKFontStyleSlant.Upright);
        string name = Aliases.TryGetValue(family, out string? alias) ? alias : family;
        if (BundledFonts.Find(name, bold) is { } bundled)
        {
            return new ResolvedFont(bundled, family, family, Substituted: false);
        }

        SKTypeface? face = Match(name, style);
        if (face is not null)
        {
            return new ResolvedFont(face, family, face.FamilyName, Substituted: false);
        }

        bool cjk = family.Any(c => c >= 0x2E80);
        string fallback = cjk ? "Microsoft YaHei" : "Bahnschrift";
        var fallbackStyle = new SKFontStyle(cjk ? SKFontStyleWeight.Bold : (SKFontStyleWeight)style.Weight, SKFontStyleWidth.Normal, style.Slant);
        SKTypeface substitute = Match(fallback, fallbackStyle) ?? SKTypeface.Default;
        return new ResolvedFont(substitute, family, substitute.FamilyName, Substituted: true);
    }

    /// <summary>Exact family match only; Skia's MatchFamily returns null for unknown names on Windows.</summary>
    private static SKTypeface? Match(string family, SKFontStyle style)
    {
        SKTypeface? face = SKFontManager.Default.MatchFamily(family, style);
        if (face is null)
        {
            return null;
        }

        // DirectWrite may hand back a different family for some names; accept only a real match.
        return string.Equals(face.FamilyName, family, StringComparison.OrdinalIgnoreCase)
            || family.StartsWith(face.FamilyName, StringComparison.OrdinalIgnoreCase)
            || face.FamilyName.StartsWith(family, StringComparison.OrdinalIgnoreCase)
            || family.Any(c => c >= 0x2E80)
            ? face
            : null;
    }

    /// <summary>Warnings for every substituted family, for the import report.</summary>
    public static List<string> Check(IEnumerable<string> families)
    {
        var warnings = new List<string>();
        foreach (string family in families.Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.Ordinal))
        {
            ResolvedFont f = Resolve(family, bold: false, italic: false);
            if (f.Substituted)
            {
                warnings.Add($"Font {family} is not installed; using {f.Used}.");
            }
        }

        return warnings;
    }
}
