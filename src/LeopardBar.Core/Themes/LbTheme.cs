using System.Text.Json.Serialization;

namespace LeopardBar.Core.Themes;

/// <summary>
/// A Leopard Bar theme (<c>theme.json</c> inside a <c>.lbtheme</c> package or a library folder). Layers are listed in
/// paint order: the first is drawn first (bottom), and a group's children are painted in place of the group.
/// Colors are <c>#RRGGBBAA</c>. Media paths are relative to the theme's <c>assets/</c> folder.
/// Properties use <c>set</c>, not <c>init</c>: the source-generated deserializer leaves missing <c>init</c> members at
/// default(T) instead of the initializer value.
/// </summary>
public sealed class LbTheme
{
    public const int CurrentSchema = 1;

    public int SchemaVersion { get; set; } = CurrentSchema;

    public string Name { get; set; } = string.Empty;

    public int Width { get; set; } = 1920;

    public int Height { get; set; } = 462;

    public ThemeBackground Background { get; set; } = new();

    public List<ThemeLayer> Layers { get; set; } = [];

    /// <summary>Where the theme came from, for imported themes.</summary>
    public ThemeOrigin? Origin { get; set; }

    [JsonIgnore]
    public bool IsPortrait => Height > Width;

    /// <summary>
    /// Repairs what JSON can put in a theme that the C# types do not allow: the source generator assigns an explicit
    /// <c>null</c> even to non-nullable members, and a hand-edited or shared file may list <c>null</c> layers. Media names
    /// that are not plain file names inside <c>assets/</c> (rooted, UNC, "..") are dropped, so a shared theme can never make
    /// the agent open a file elsewhere or connect to a network share. Returns the same instance.
    /// </summary>
    public LbTheme Normalize()
    {
        Name ??= string.Empty;
        if (Width <= 0 || Height <= 0)
        {
            Width = 1920;
            Height = 462;
        }

        Background ??= new ThemeBackground();
        Background.Color ??= "#000000FF";
        Background.Crop ??= new ThemeCrop();
        Background.Media = SafeMediaName(Background.Media);
        Layers = NormalizeLayers(Layers);
        if (Origin is not null)
        {
            Origin.Kind ??= string.Empty;
            Origin.VendorThemeId ??= string.Empty;
            Origin.VendorName ??= string.Empty;
            Origin.Warnings = [.. (Origin.Warnings ?? []).Where(w => w is not null)];
        }

        return this;
    }

    /// <summary>The name when it is a plain file name, otherwise null.</summary>
    public static string? SafeMediaName(string? name) =>
        string.IsNullOrWhiteSpace(name) || name != Path.GetFileName(name) || name is "." or ".." || Path.IsPathRooted(name)
            || name.Contains(':', StringComparison.Ordinal)
            ? null
            : name;

    private static List<ThemeLayer> NormalizeLayers(List<ThemeLayer>? layers)
    {
        var list = new List<ThemeLayer>(layers?.Count ?? 0);
        foreach (ThemeLayer? layer in layers ?? [])
        {
            if (layer is null)
            {
                continue;
            }

            layer.Id ??= string.Empty;
            layer.Type ??= LayerType.Text;
            layer.Align ??= "left";
            layer.Fill ??= FillKind.Solid;
            layer.Media = SafeMediaName(layer.Media);
            if (layer.Font is { } font)
            {
                font.Family ??= "Arial";
            }

            if (layer.Colors is not null)
            {
                layer.Colors = [.. layer.Colors.Where(c => c is not null)];
            }

            if (layer.Children is not null)
            {
                layer.Children = NormalizeLayers(layer.Children);
            }

            list.Add(layer);
        }

        return list;
    }
}

public sealed class ThemeOrigin
{
    /// <summary>"vendor-cloud" or "vendor-file".</summary>
    public string Kind { get; set; } = string.Empty;

    public string VendorThemeId { get; set; } = string.Empty;

    public string VendorName { get; set; } = string.Empty;

    public DateTimeOffset ImportedAt { get; set; }

    /// <summary>Import notes shown to the user (missing fonts, unsupported widgets).</summary>
    public List<string> Warnings { get; set; } = [];
}

public sealed class ThemeBackground
{
    public string Color { get; set; } = "#000000FF";

    /// <summary>Image or video under <c>assets/</c>, or null.</summary>
    public string? Media { get; set; }

    /// <summary>Crop window in percent of the media, vendor semantics (see docs/HT-FORMAT.md).</summary>
    public ThemeCrop Crop { get; set; } = new();

    /// <summary>Stretch to the canvas instead of keeping the aspect ratio.</summary>
    public bool Fill { get; set; }
}

public sealed class ThemeCrop
{
    public float X { get; set; }

    public float Y { get; set; }

    public float Width { get; set; } = 100;

    public float Height { get; set; } = 100;
}

public sealed class ThemeFont
{
    public string Family { get; set; } = "Arial";

    public float Size { get; set; } = 24;

    public bool Bold { get; set; }

    public bool Italic { get; set; }

    public bool Underline { get; set; }
}

/// <summary>Layer kinds. Strings in JSON so themes stay readable.</summary>
public static class LayerType
{
    public const string Text = "text";
    public const string Value = "value";
    public const string Lyric = "lyric";
    public const string Bar = "bar";
    public const string Ring = "ring";
    public const string Sparkline = "sparkline";
    public const string Image = "image";
    public const string Video = "video";
    public const string Shape = "shape";
    public const string Group = "group";
    public const string NowPlaying = "nowPlaying";
}

/// <summary>Fill of bars, rings and shapes.</summary>
public static class FillKind
{
    /// <summary>First color only.</summary>
    public const string Solid = "solid";

    /// <summary>Gradient through <see cref="ThemeLayer.Colors"/>.</summary>
    public const string Gradient = "gradient";

    /// <summary>Ten blocks (vendor "cut" bars).</summary>
    public const string Steps = "steps";
}

/// <summary>Values of <see cref="ThemeLayer.Overflow"/> and <see cref="ThemeLayer.ShowWhen"/>.</summary>
public static class LayerOptions
{
    public const string Scroll = "scroll";

    public const string Music = "music";
}

public sealed class ThemeLayer
{
    public string Id { get; set; } = string.Empty;

    public string Type { get; set; } = LayerType.Text;

    /// <summary>Editor label.</summary>
    public string? Label { get; set; }

    public bool Visible { get; set; } = true;

    public float Opacity { get; set; } = 1;

    /// <summary>Top left of the box before alignment and transform.</summary>
    public float X { get; set; }

    public float Y { get; set; }

    /// <summary>Box size. Null: measured (text) or from the media aspect ratio (height of images).</summary>
    public float? Width { get; set; }

    public float? Height { get; set; }

    /// <summary>Translation, rotation (degrees) and scale applied around the box center, in that order (CSS semantics).</summary>
    public float Tx { get; set; }

    public float Ty { get; set; }

    public float Rotate { get; set; }

    public float ScaleX { get; set; } = 1;

    public float ScaleY { get; set; } = 1;

    /// <summary>"left", "center" or "right": where <see cref="X"/> sits on the box (values and lyrics only).</summary>
    public string Align { get; set; } = "left";

    /// <summary>Literal text of <see cref="LayerType.Text"/> layers.</summary>
    public string? Text { get; set; }

    /// <summary>Data key (see <see cref="DataKeys"/>).</summary>
    public string? Key { get; set; }

    /// <summary>Time format in .NET syntax for time keys.</summary>
    public string? Format { get; set; }

    public int Decimals { get; set; }

    /// <summary>Unit drawn after the value. Null: the key's default unit.</summary>
    public string? Unit { get; set; }

    public bool HideUnit { get; set; }

    /// <summary>
    /// Text, values and song text only: the widest the text may draw. Longer text first shrinks (down to 70 % of the
    /// font size), then ends with an ellipsis. Null: no limit (vendor themes never set it).
    /// </summary>
    public float? MaxWidth { get; set; }

    /// <summary>
    /// With <see cref="MaxWidth"/>: "scroll" slides text that is too long slowly back and forth at full size instead of
    /// shrinking it. Null or "fit": shrink, then ellipsis.
    /// </summary>
    public string? Overflow { get; set; }

    /// <summary>
    /// Battery values only: text color while a device it shows is at or below the low battery level and not charging.
    /// Null: the normal color.
    /// </summary>
    public string? LowColor { get; set; }

    /// <summary>"music": drawn only while music plays (fades in and out, stays a few seconds after it stops). Null: always.</summary>
    public string? ShowWhen { get; set; }

    public ThemeFont? Font { get; set; }

    /// <summary>Text color, or the line color of sparklines.</summary>
    public string? Color { get; set; }

    /// <summary>Fill colors of bars, rings and shapes.</summary>
    public List<string>? Colors { get; set; }

    /// <summary>See <see cref="FillKind"/>.</summary>
    public string Fill { get; set; } = FillKind.Solid;

    /// <summary>Shape gradient direction: "to right", "to bottom", an angle like "45deg", or "circle".</summary>
    public string? GradientDirection { get; set; }

    /// <summary>Value range mapped to 0..100 percent.</summary>
    public float Min { get; set; }

    public float Max { get; set; } = 100;

    public string? TrackColor { get; set; }

    /// <summary>Ring stroke in units of a 100 wide view box (vendor semantics).</summary>
    public float StrokeWidth { get; set; } = 6;

    /// <summary>Ring gap at the bottom, degrees.</summary>
    public float GapDegree { get; set; }

    public float BorderWidth { get; set; }

    public string? BorderColor { get; set; }

    public float Radius { get; set; }

    public string? BackgroundColor { get; set; }

    /// <summary>Image or video under <c>assets/</c>.</summary>
    public string? Media { get; set; }

    /// <summary>Sparkline: fill the area under the line.</summary>
    public bool Area { get; set; }

    /// <summary>Sparkline: draw axes.</summary>
    public bool Axes { get; set; }

    /// <summary>Sparkline: draw split lines.</summary>
    public bool Grid { get; set; }

    public NowPlayingStyle? NowPlaying { get; set; }

    public List<ThemeLayer>? Children { get; set; }
}

public sealed class NowPlayingStyle
{
    /// <summary>Vendor preset: hFixed, hCenter, vFixed, vCenter, coverOnly, lyricOnly.</summary>
    public string Mode { get; set; } = "hFixed";

    public bool ShowCover { get; set; } = true;

    public bool ShowTitle { get; set; } = true;

    public bool ShowArtist { get; set; } = true;

    public ThemeFont TitleFont { get; set; } = new() { Size = 42 };

    public string TitleColor { get; set; } = "#FFFFFFCC";

    public ThemeFont ArtistFont { get; set; } = new() { Size = 32 };

    public string ArtistColor { get; set; } = "#FFFFFFCC";

    public bool ShowBackground { get; set; }

    public string? BackgroundColor { get; set; }

    public float BackgroundOpacity { get; set; } = 0.3f;

    public float BackgroundRadius { get; set; }

    public bool ShowEmptyHint { get; set; } = true;
}

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull, ReadCommentHandling = System.Text.Json.JsonCommentHandling.Skip,
    AllowTrailingCommas = true)]
[JsonSerializable(typeof(LbTheme))]
public sealed partial class ThemeJsonContext : JsonSerializerContext;
