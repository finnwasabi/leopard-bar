using System.Collections.Concurrent;
using SkiaSharp;

namespace LeopardBar.Render;

/// <summary>
/// Bundled OFL fonts (assets/fonts, copied next to the binary under fonts/). Variable fonts are instanced once per
/// (file, width, weight) and cached for the life of the process.
/// </summary>
public static class BundledFonts
{
    private static readonly ConcurrentDictionary<(string File, float Wdth, float Wght), SKTypeface> Cache = new();
    private static readonly SKFourByteTag WidthAxis = SKFourByteTag.Parse("wdth");
    private static readonly SKFourByteTag WeightAxis = SKFourByteTag.Parse("wght");

    /// <summary>The families themes can name, besides every font installed in Windows.</summary>
    public static IReadOnlyList<string> Families { get; } =
        ["Archivo", "Archivo Condensed", "Archivo Expanded", "Be Vietnam Pro", "Saira", "Saira Condensed", "Saira Expanded"];

    /// <summary>A bundled family by name, or null. "Bold" is 800 and normal 500: thinner strokes fade on the panel.</summary>
    public static SKTypeface? Find(string family, bool bold)
    {
        float weight = bold ? 800 : 500;
        try
        {
            return family switch
            {
                "Archivo" => Archivo(100, weight),
                "Archivo Condensed" => Archivo(75, weight),
                "Archivo Expanded" => Archivo(125, weight),
                "Be Vietnam Pro" => BeVietnamPro(bold ? "Bold" : "Medium"),
                "Saira" => Saira(100, weight),
                "Saira Condensed" => Saira(75, weight),
                "Saira Expanded" => Saira(125, weight),
                _ => null,
            };
        }
        catch (FileNotFoundException)
        {
            return null; // a build without the fonts folder: an installed font takes over
        }
    }

    public static string Directory => Path.Combine(AppContext.BaseDirectory, "fonts");

    /// <summary>Saira variable font (width 50 to 125, weight 100 to 900).</summary>
    public static SKTypeface Saira(float wdth, float wght) => Variable(Path.Combine("saira", "Saira[wdth,wght].ttf"), wdth, wght);

    /// <summary>Archivo variable font (width 62 to 125, weight 100 to 900).</summary>
    public static SKTypeface Archivo(float wdth, float wght) => Variable(Path.Combine("archivo", "Archivo[wdth,wght].ttf"), wdth, wght);

    /// <summary>Be Vietnam Pro static weights: Regular, Medium, SemiBold, Bold, ExtraBold.</summary>
    public static SKTypeface BeVietnamPro(string weight) => Variable(Path.Combine("bevietnampro", $"BeVietnamPro-{weight}.ttf"), 0, 0);

    private static SKTypeface Variable(string file, float wdth, float wght) => Cache.GetOrAdd((file, wdth, wght), key =>
    {
        string path = Path.Combine(Directory, key.File);
        SKTypeface baseFace = SKTypeface.FromFile(path) ?? throw new FileNotFoundException("Bundled font missing.", path);
        if (key.Wdth <= 0 && key.Wght <= 0)
        {
            return baseFace;
        }

        SKFontVariationPositionCoordinate[] coords =
        [
            new() { Axis = WidthAxis, Value = key.Wdth },
            new() { Axis = WeightAxis, Value = key.Wght },
        ];
        SKTypeface instance = baseFace.Clone(coords) ?? baseFace;
        if (!ReferenceEquals(instance, baseFace))
        {
            baseFace.Dispose();
        }

        return instance;
    });
}
