using System.Text.Json;
using System.Text.Json.Serialization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Styling;

namespace LeopardBar.App;

/// <summary>Window-only preferences in <c>%APPDATA%\LeopardBar\app.json</c>. The agent never reads them.</summary>
public sealed class AppPreferences
{
    /// <summary>Accent preset key (see <see cref="Appearance.Presets"/>) or "windows" for the Windows accent color.</summary>
    public string Accent { get; set; } = "amber";

    /// <summary>"system", "light" or "dark".</summary>
    public string Mode { get; set; } = "system";

    public static string FilePath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "LeopardBar", "app.json");

    public static AppPreferences Load()
    {
        try
        {
            return File.Exists(FilePath)
                ? JsonSerializer.Deserialize(File.ReadAllText(FilePath), AppPreferencesJson.Default.AppPreferences) ?? new AppPreferences()
                : new AppPreferences();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return new AppPreferences();
        }
    }

    public void Save()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        File.WriteAllText(FilePath + ".tmp", JsonSerializer.Serialize(this, AppPreferencesJson.Default.AppPreferences));
        File.Move(FilePath + ".tmp", FilePath, overwrite: true);
    }
}

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(AppPreferences))]
internal sealed partial class AppPreferencesJson : JsonSerializerContext;

/// <summary>
/// Turns one accent color into every token the window uses, for light and dark separately: the accent itself is
/// darkened (light) or lightened (dark) until it keeps 4.5:1 against the surface, the soft tint is mixed into the
/// surface, and the text on accent fills is black or white, whichever reads better.
/// </summary>
public static class Appearance
{
    public static readonly (string Key, string Name, Color Color)[] Presets =
    [
        ("white", "White", Color.Parse("#F2F3F5")),
        ("gray", "Gray", Color.Parse("#8A929B")),
        ("amber", "Leopard amber", Color.Parse("#F5A524")),
        ("teal", "Eyeshine mint", Color.Parse("#2FB893")),
        ("blue", "Blue", Color.Parse("#2F6FDE")),
        ("violet", "Violet", Color.Parse("#7B5CD6")),
        ("rose", "Rose", Color.Parse("#D0497A")),
    ];

    private static readonly Color LightSurface = Color.Parse("#FFFFFF");
    private static readonly Color DarkSurface = Color.Parse("#1D1A17");

    public static AppPreferences Current { get; private set; } = new();

    /// <summary>The base color for a preference: a preset, or the Windows accent color.</summary>
    public static Color BaseColor(Application app, string accent)
    {
        ArgumentNullException.ThrowIfNull(app);
        if (accent == "windows" && app.PlatformSettings?.GetColorValues() is { } values)
        {
            return values.AccentColor1;
        }

        // An unknown key (a preset that was renamed) falls back to the default, Leopard amber.
        return Presets.FirstOrDefault(p => p.Key == accent).Color is { A: > 0 } c ? c : Presets.First(p => p.Key == "amber").Color;
    }

    public static void Apply(Application app, AppPreferences prefs)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(prefs);
        Current = prefs;
        app.RequestedThemeVariant = prefs.Mode switch
        {
            "light" => ThemeVariant.Light,
            "dark" => ThemeVariant.Dark,
            _ => ThemeVariant.Default,
        };

        Color baseColor = BaseColor(app, prefs.Accent);

        // White has no darker shade of itself that reads on a light surface: in light mode it becomes ink, so the
        // accent stays monochrome (white on dark, near black on light).
        Color lightAccent = prefs.Accent == "white" ? Color.Parse("#1B1E21") : Readable(baseColor, LightSurface, darken: true);
        Fill(app, ThemeVariant.Light, lightAccent, LightSurface);

        // Fluent keeps its light brushes under "Default" and looks their colors up there, not under "Light".
        Fill(app, ThemeVariant.Default, lightAccent, LightSurface);
        Fill(app, ThemeVariant.Dark, Readable(baseColor, DarkSurface, darken: false), DarkSurface);
    }

    private static void Fill(Application app, ThemeVariant variant, Color accent, Color surface)
    {
        if (!app.Resources.ThemeDictionaries.TryGetValue(variant, out IThemeVariantProvider? provider))
        {
            app.Resources.ThemeDictionaries[variant] = provider = new ResourceDictionary();
        }

        if (provider is not IResourceDictionary d)
        {
            return;
        }

        d["LbAccent"] = accent;
        d["LbAccentSoft"] = Mix(accent, surface, variant == ThemeVariant.Dark ? 0.22 : 0.16);
        d["LbOnAccent"] = Contrast(Colors.White, accent) >= Contrast(Color.Parse("#111315"), accent) ? Colors.White : Color.Parse("#111315");

        // Fluent controls (slider, switch, check box, focus) read these instead of the Windows accent.
        d["SystemAccentColor"] = accent;
        d["SystemAccentColorDark1"] = Shade(accent, -0.08);
        d["SystemAccentColorDark2"] = Shade(accent, -0.16);
        d["SystemAccentColorDark3"] = Shade(accent, -0.24);
        d["SystemAccentColorLight1"] = Shade(accent, 0.08);
        d["SystemAccentColorLight2"] = Shade(accent, 0.16);
        d["SystemAccentColorLight3"] = Shade(accent, 0.24);
    }

    /// <summary>Moves the color's lightness until it reaches 4.5:1 against <paramref name="surface"/>.</summary>
    private static Color Readable(Color c, Color surface, bool darken)
    {
        Color current = c;
        for (int i = 0; i < 40 && Contrast(current, surface) < 4.5; i++)
        {
            current = Shade(current, darken ? -0.025 : 0.025);
        }

        return current;
    }

    private static Color Shade(Color c, double amount)
    {
        HslColor hsl = c.ToHsl();
        return HslColor.ToRgb(hsl.H, hsl.S, Math.Clamp(hsl.L + amount, 0, 1));
    }

    private static Color Mix(Color a, Color b, double amountOfA) => Color.FromRgb(
        (byte)Math.Round((a.R * amountOfA) + (b.R * (1 - amountOfA))),
        (byte)Math.Round((a.G * amountOfA) + (b.G * (1 - amountOfA))),
        (byte)Math.Round((a.B * amountOfA) + (b.B * (1 - amountOfA))));

    public static double Contrast(Color a, Color b)
    {
        double la = Luminance(a), lb = Luminance(b);
        return (Math.Max(la, lb) + 0.05) / (Math.Min(la, lb) + 0.05);
    }

    private static double Luminance(Color c)
    {
        static double Channel(byte v)
        {
            double s = v / 255.0;
            return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }

        return (0.2126 * Channel(c.R)) + (0.7152 * Channel(c.G)) + (0.0722 * Channel(c.B));
    }
}
