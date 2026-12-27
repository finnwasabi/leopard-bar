using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace LeopardBar.Core.Themes;

/// <summary>Result of converting a vendor theme: the theme, the media it needs, the vendor preview, and notes.</summary>
public sealed class HtImport
{
    public required LbTheme Theme { get; init; }

    /// <summary>Asset file name (under <c>assets/</c>) to bytes.</summary>
    public required Dictionary<string, byte[]> Assets { get; init; }

    /// <summary>The vendor's full resolution preview (JPEG), if the package has one.</summary>
    public byte[]? Preview { get; init; }

    /// <summary>Every font family the theme asks for (so the renderer can report missing ones).</summary>
    public required HashSet<string> FontFamilies { get; init; }
}

/// <summary>
/// Converts a vendor <c>.ht</c> package to a Leopard Bar theme, following docs/HT-FORMAT.md. Pure logic: no fonts or
/// files are touched here; the caller stores the result and checks fonts.
/// </summary>
public static class HtImporter
{
    public const string PackagePassword = "ht";

    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    /// <summary>Reads a <c>.ht</c> package (ZipCrypto outer archive holding <c>temp.zip</c>) and converts it.</summary>
    /// <exception cref="InvalidDataException">Not a vendor theme package.</exception>
    public static HtImport ImportPackage(ReadOnlySpan<byte> package)
    {
        List<ZipEntryData> outer = ZipCryptoReader.ReadAll(package, PackagePassword);
        ZipEntryData? temp = outer.Find(e => e.Name.EndsWith("temp.zip", StringComparison.OrdinalIgnoreCase));
        List<ZipEntryData> files = temp is null ? outer : ZipCryptoReader.ReadAll(temp.Data);
        return ImportFiles(files);
    }

    /// <summary>Converts the unpacked files of a theme (the content of <c>temp.zip</c>).</summary>
    public static HtImport ImportFiles(IReadOnlyList<ZipEntryData> files)
    {
        ArgumentNullException.ThrowIfNull(files);
        ZipEntryData json = files.FirstOrDefault(f => f.Name.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            ?? throw new InvalidDataException("The package has no theme JSON.");
        JsonObject root = JsonNode.Parse(json.Data)?.AsObject() ?? throw new InvalidDataException("The theme JSON is empty.");

        var byName = new Dictionary<string, ZipEntryData>(StringComparer.OrdinalIgnoreCase);
        foreach (ZipEntryData f in files)
        {
            byName[FileName(f.Name)] = f;
        }

        var assets = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
        var warnings = new List<string>();
        var fonts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        string? Asset(string? path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return null;
            }

            string name = FileName(path);
            if (!byName.TryGetValue(name, out ZipEntryData? entry))
            {
                warnings.Add($"Media file {name} is missing from the package.");
                return null;
            }

            assets[name] = entry.Data;
            return name;
        }

        string themeId = Str(root, "id") ?? FileName(json.Name);
        var theme = new LbTheme
        {
            Name = Str(root, "title") ?? Str(root, "label") ?? themeId,
            Width = Int(root, "deviceWidth") ?? 1920,
            Height = Int(root, "deviceHeight") ?? 462,
            Origin = new ThemeOrigin { Kind = "vendor", VendorThemeId = themeId, VendorName = Str(root, "label") ?? string.Empty },
        };

        theme.Background.Color = Color(Str(root, "backgroundColor")) ?? "#000000FF";
        JsonObject? bgConfig = root["bgConfig"] as JsonObject;
        string? bgPath = (root["bgMedia"] as JsonArray)?.FirstOrDefault()?.GetValueKind() == JsonValueKind.String
            ? (string?)root["bgMedia"]![0] : Str(bgConfig, "src");
        theme.Background.Media = Asset(bgPath);
        if (bgConfig is not null)
        {
            theme.Background.Crop = new ThemeCrop
            {
                X = Finite(Float(bgConfig, "x"), 0),
                Y = Finite(Float(bgConfig, "y"), 0),
                Width = Finite(Float(bgConfig, "width"), 100),
                Height = Finite(Float(bgConfig, "height"), 100),
            };
            theme.Background.Fill = Str(bgConfig, "fit") == "fill";
        }

        var elements = (root["children"] as JsonArray ?? []).OfType<JsonObject>().ToList();
        theme.Layers = Convert(elements, null, Asset, warnings, fonts, 0);

        string? previewName = Str(root, "preView") is { } pv ? FileName(pv) : themeId + ".jpg";
        byte[]? preview = byName.TryGetValue(previewName, out ZipEntryData? p) ? p.Data : null;
        theme.Origin.Warnings = warnings;
        return new HtImport { Theme = theme, Assets = assets, Preview = preview, FontFamilies = fonts };
    }

    /// <summary>Converts the siblings under <paramref name="parentId"/> to layers in paint order (bottom first).</summary>
    private static List<ThemeLayer> Convert(List<JsonObject> all, string? parentId, Func<string?, string?> asset,
        List<string> warnings, HashSet<string> fonts, int depth)
    {
        List<JsonObject> siblings = all.Where(e => Str(e, "parentId") == parentId).ToList();
        V8Sort(siblings, (a, b) => (Float(a, "index") ?? double.NaN) - (Float(b, "index") ?? double.NaN));

        // The vendor gives the first sibling the highest z-index, so it paints last.
        siblings.Reverse();
        var layers = new List<ThemeLayer>(siblings.Count);
        foreach (JsonObject e in siblings)
        {
            ThemeLayer? layer = Element(e, asset, warnings, fonts);
            if (layer is null)
            {
                continue;
            }

            if (layer.Type == LayerType.Group)
            {
                layer.Children = depth < 10 ? Convert(all, layer.Id, asset, warnings, fonts, depth + 1) : [];
            }

            layers.Add(layer);
        }

        return layers;
    }

    /// <summary>
    /// Sorts like V8's <c>Array.prototype.sort</c>, which the vendor app runs with <c>(a, b) => a.index - b.index</c>.
    /// Many themes mix elements with and without <c>index</c>, so the comparator returns NaN and the result depends on
    /// the exact algorithm. For fewer than 64 elements (every vendor theme so far, at most 42) V8 runs one
    /// CountAndMakeRun followed by a binary insertion sort, reproduced here step by step. NaN is neither less than nor
    /// greater or equal to zero, which matters in both steps. Larger lists fall back to a stable sort.
    /// </summary>
    public static void V8Sort<T>(List<T> list, Func<T, T, double> compare)
    {
        int n = list.Count;
        if (n < 2)
        {
            return;
        }

        if (n >= 64)
        {
            List<T> stable = [.. list.Select((item, i) => (item, i)).OrderBy(p => p, Comparer<(T Item, int I)>.Create((a, b) =>
            {
                double o = compare(a.Item, b.Item);
                return o < 0 ? -1 : o > 0 ? 1 : a.I.CompareTo(b.I);
            })).Select(p => p.item)];
            list.Clear();
            list.AddRange(stable);
            return;
        }

        // CountAndMakeRun(0, n)
        int run = 2;
        bool descending = compare(list[1], list[0]) < 0;
        T previous = list[1];
        for (int i = 2; i < n; i++)
        {
            double order = compare(list[i], previous);
            if (descending ? order >= 0 : order < 0)
            {
                break;
            }

            previous = list[i];
            run++;
        }

        if (descending)
        {
            list.Reverse(0, run);
        }

        // BinaryInsertionSort(0, run, n)
        for (int start = run; start < n; start++)
        {
            int left = 0, right = start;
            T pivot = list[start];
            while (left < right)
            {
                int mid = left + ((right - left) >> 1);
                if (compare(pivot, list[mid]) < 0)
                {
                    right = mid;
                }
                else
                {
                    left = mid + 1;
                }
            }

            for (int p = start; p > left; p--)
            {
                list[p] = list[p - 1];
            }

            list[left] = pivot;
        }
    }

    private static ThemeLayer? Element(JsonObject e, Func<string?, string?> asset, List<string> warnings, HashSet<string> fonts)
    {
        string type = Str(e, "type") ?? string.Empty;
        JsonObject s = e["children"] as JsonObject ?? [];
        (float sx, float sy) = Scale(e["scale"]);
        var layer = new ThemeLayer
        {
            Id = Str(e, "id") ?? Guid.NewGuid().ToString("N"),
            Label = Str(e, "label"),
            Visible = e["isShow"] is not JsonValue show || show.GetValueKind() != JsonValueKind.False,
            X = Finite(Float(s, "x"), 0),
            Y = Finite(Float(s, "y"), 0),
            Rotate = Finite(Float(s, "rotate"), 0),
            Tx = Finite(Float(e, "tx"), 0),
            Ty = Finite(Float(e, "ty"), 0),
            ScaleX = sx,
            ScaleY = sy,
            Align = Str(s, "align") ?? "left",
        };

        string? vendorKey = Str(s, "dataSource");
        string? key = null;
        string? unit = null;
        if (vendorKey is not null)
        {
            if (DataKeys.Vendor.TryGetValue(vendorKey, out (string Key, string Unit) mapped))
            {
                (key, unit) = mapped;
            }
            else
            {
                key = "vendor." + vendorKey;
                warnings.Add($"Data source {vendorKey} is not supported; it shows no value.");
            }
        }

        switch (type)
        {
            case "text":
                layer.Type = LayerType.Text;
                layer.Text = Str(s, "text") ?? string.Empty;
                Typography(layer, s, fonts);
                break;
            case "data":
                bool lyric = s["isLyric"] is JsonValue l && l.GetValueKind() == JsonValueKind.True || vendorKey == "lyric_current";
                layer.Type = lyric ? LayerType.Lyric : LayerType.Value;
                layer.Key = lyric ? "media.lyric" : key;
                layer.Unit = unit;
                layer.HideUnit = s["hideUnit"] is JsonValue h && h.GetValueKind() == JsonValueKind.True;
                layer.Decimals = vendorKey is "cpuLayout_vid" or "graphics_vid" ? 2 : Int(s, "tofixCount") ?? 0;
                if (key is "time.now" or "time.now12")
                {
                    string? moment = Str(s, "format");
                    layer.Format = moment is null ? null : DataKeys.MomentToDotNet(moment);
                }

                Typography(layer, s, fonts);
                break;
            case "progress":
                layer.Type = LayerType.Bar;
                layer.Key = key;
                Box(layer, s, 100, 100);
                Gauge(layer, s);
                layer.Radius = Finite(Float(s, "borderRadius"), 0);
                layer.BorderWidth = Finite(Float(s, "borderWidth"), 0);
                layer.BorderColor = Color(Str(s, "borderColor"));
                if (Str(s, "progressType") == "circle")
                {
                    layer.Type = LayerType.Ring;
                    layer.StrokeWidth = Finite(Float(s, "strokeWidth"), 6);
                    layer.GapDegree = Finite(Float(s, "gapDegree"), 0);
                }

                break;
            case "arc":
                layer.Type = LayerType.Ring;
                layer.Key = key;
                Box(layer, s, 100, 100);
                Gauge(layer, s);
                layer.StrokeWidth = Finite(Float(s, "strokeWidth"), 6);

                // Ant Design: a dashboard without gapDegree uses 75 degrees; 0 is honored (full circle from the bottom).
                layer.GapDegree = Float(s, "gapDegree") is { } gap && float.IsFinite(gap) ? gap : 75;
                break;
            case "lineChart":
                layer.Type = LayerType.Sparkline;
                layer.Key = key;
                Box(layer, s, 200, 200);
                Range(layer, s);
                layer.Color = Color(Str(s, "areaStyle")) ?? "#FFFFFFFF";
                string[] config = (s["xyLineConfig"] as JsonArray ?? []).Select(n => n?.ToString() ?? string.Empty).ToArray();
                layer.Area = config.Contains("showAreaStyle");
                layer.Axes = config.Contains("showXY");
                layer.Grid = config.Contains("splitLine");
                layer.BackgroundColor = Color(Str(s, "backgroundColor"));
                layer.Radius = Finite(Float(s, "borderRadius"), 0);
                layer.BorderWidth = Finite(Float(s, "borderWidth"), 0);
                layer.BorderColor = Color(Str(s, "borderColor"));
                break;
            case "media":
            case "image":
                string? path = (s["media"] as JsonArray)?.FirstOrDefault()?.ToString();
                string? media = asset(path);
                if (media is null)
                {
                    return null;
                }

                layer.Media = media;
                layer.Type = IsVideo(media) ? LayerType.Video : LayerType.Image;
                layer.Width = Float(s, "width") is { } w && float.IsFinite(w) ? w : 100;

                // Measured against the previews: "image" with a height fills its box like CSS object-fit: cover (theme
                // 1747301660000_RsAm, a 480x1920 PNG in a 462x1920 box shows 1920 tall, not 1848), while "media" ignores
                // its height and keeps the aspect ratio (themes 1755065899000_83fy and five more drop to SSIM 0.08 to 0.22 otherwise).
                layer.Height = type == "image" && Float(s, "height") is { } mh && float.IsFinite(mh) && mh > 0 ? mh : null;
                break;
            case "block":
                layer.Type = LayerType.Shape;
                Box(layer, s, 100, 100);
                layer.Radius = Finite(Float(s, "borderRadius"), 0);
                layer.BorderWidth = Finite(Float(s, "borderWidth"), 0);
                layer.BorderColor = Color(Str(s, "borderColor"));
                layer.Colors = ColorList(s["backgroundColor"]);
                layer.GradientDirection = Str(s, "linearGradient");
                layer.Fill = layer.GradientDirection is not null && layer.Colors?.Count > 1 ? FillKind.Gradient : FillKind.Solid;
                break;
            case "group":
                layer.Type = LayerType.Group;
                break;
            case "SongDisplay":
                layer.Type = LayerType.NowPlaying;
                Box(layer, s, 480, 480);
                layer.NowPlaying = Song(s, fonts);
                break;
            default:
                warnings.Add($"Widget type {type} is not supported and was skipped.");
                return null;
        }

        return layer;
    }

    private static void Typography(ThemeLayer layer, JsonObject s, HashSet<string> fonts)
    {
        string[] style = (s["fontStyle"] as JsonArray ?? []).Select(n => n?.ToString() ?? string.Empty).ToArray();
        layer.Font = new ThemeFont
        {
            Family = Family(Str(s, "fontFamily")),
            Size = Finite(Float(s, "fontSize"), 12),
            Bold = style.Contains("bold"),
            Italic = style.Contains("italic"),
            Underline = style.Contains("underline"),
        };
        fonts.Add(layer.Font.Family);
        layer.Color = Color(Str(s, "color")) ?? "#FFFFFFFF";
    }

    private static NowPlayingStyle Song(JsonObject s, HashSet<string> fonts)
    {
        bool Bool(string name, bool fallback) => s[name] is JsonValue v ? v.GetValueKind() switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            _ => fallback,
        } : fallback;

        string mode = Str(s, "presetMode") ?? "vFixed";
        var style = new NowPlayingStyle
        {
            Mode = mode,
            ShowCover = mode is not "lyricOnly",
            ShowTitle = Bool("showTitle", true) || mode == "lyricOnly",
            ShowArtist = Bool("showArtist", true),
            TitleFont = new ThemeFont
            {
                Family = Family(Str(s, mode == "lyricOnly" ? "lyricFontFamily" : "titleFontFamily")),
                Size = Finite(Float(s, mode == "lyricOnly" ? "lyricActiveFontSize" : "titleFontSize"), 42),
            },
            TitleColor = Color(Str(s, mode == "lyricOnly" ? "lyricActiveColor" : "titleColor")) ?? "#FFFFFFCC",
            ArtistFont = new ThemeFont { Family = Family(Str(s, "artistFontFamily")), Size = Finite(Float(s, "artistFontSize"), 32) },
            ArtistColor = Color(Str(s, "artistColor")) ?? "#FFFFFFCC",
            ShowBackground = Bool("showBackground", false),
            BackgroundColor = Color(Str(s, "backgroundColor")),
            BackgroundOpacity = Finite(Float(s, "backgroundOpacity"), 0.3f),
            BackgroundRadius = Finite(Float(s, "backgroundBorderRadius"), 0),
            ShowEmptyHint = Bool("showNoMediaHint", true),
        };
        fonts.Add(style.TitleFont.Family);
        fonts.Add(style.ArtistFont.Family);
        return style;
    }

    private static void Box(ThemeLayer layer, JsonObject s, float width, float height)
    {
        layer.Width = Float(s, "width") is { } w && float.IsFinite(w) ? w : width;
        layer.Height = Float(s, "height") is { } h && float.IsFinite(h) ? h : height;
    }

    private static void Gauge(ThemeLayer layer, JsonObject s)
    {
        Range(layer, s);
        layer.TrackColor = Color(Str(s, "trailColor"));
        layer.Colors = ColorList(s["borderBgColor"]);
        layer.Fill = Str(s, "borderBgType") switch
        {
            "normal" => FillKind.Gradient,
            "cut" => FillKind.Steps,
            _ => FillKind.Solid,
        };
    }

    private static void Range(ThemeLayer layer, JsonObject s)
    {
        if (s["dataRange"] is JsonArray { Count: >= 2 } r)
        {
            layer.Min = Number(r[0]) ?? 0;
            layer.Max = Number(r[1]) ?? 100;
        }
    }

    public static bool IsVideo(string name) =>
        Path.GetExtension(name).ToLowerInvariant() is ".mp4" or ".webm" or ".mov" or ".m4v";

    /// <summary>"255,128,0,0.5" to "#FF800080". Returns null for empty or unparsable input.</summary>
    public static string? Color(string? rgba)
    {
        if (string.IsNullOrWhiteSpace(rgba))
        {
            return null;
        }

        string[] parts = rgba.Replace("rgba(", string.Empty, StringComparison.Ordinal).Replace("rgb(", string.Empty, StringComparison.Ordinal)
            .TrimEnd(')').Split(',', StringSplitOptions.TrimEntries);
        if (parts.Length < 3)
        {
            return null;
        }

        byte C(string v) => (byte)Math.Clamp(double.TryParse(v, NumberStyles.Float, Inv, out double d) ? Math.Round(d) : 0, 0, 255);
        double alpha = parts.Length > 3 && double.TryParse(parts[3], NumberStyles.Float, Inv, out double a) ? a : 1;
        byte A = (byte)Math.Clamp(Math.Round(alpha * 255), 0, 255);
        return string.Create(Inv, $"#{C(parts[0]):X2}{C(parts[1]):X2}{C(parts[2]):X2}{A:X2}");
    }

    private static List<string>? ColorList(JsonNode? node)
    {
        if (node is JsonArray array)
        {
            List<string> list = array.Select(n => Color(n?.ToString())).OfType<string>().ToList();
            return list.Count > 0 ? list : null;
        }

        return Color(node?.ToString()) is { } single ? [single] : null;
    }

    /// <summary>Strips CSS quotes and keeps the first family of a list.</summary>
    private static string Family(string? css)
    {
        if (string.IsNullOrWhiteSpace(css))
        {
            return "Arial";
        }

        string first = css.Split(',')[0].Trim().Trim('"', '\'').Trim();
        return first.Length > 0 ? first : "Arial";
    }

    private static (float X, float Y) Scale(JsonNode? node)
    {
        if (node is JsonArray { Count: >= 2 } a)
        {
            return (Finite(Number(a[0]), 1), Finite(Number(a[1]), 1));
        }

        float s = Finite(Number(node), 1);
        return (s, s);
    }

    private static string FileName(string path)
    {
        int slash = Math.Max(path.LastIndexOf('/'), path.LastIndexOf('\\'));
        return slash >= 0 ? path[(slash + 1)..] : path;
    }

    private static float Finite(float? value, float fallback) => value is { } v && float.IsFinite(v) ? v : fallback;

    private static string? Str(JsonObject? o, string name) =>
        o?[name] is JsonValue v && v.GetValueKind() == JsonValueKind.String ? (string?)v : null;

    private static int? Int(JsonObject? o, string name) => Float(o, name) is { } f && float.IsFinite(f) ? (int)Math.Round(f) : null;

    private static float? Float(JsonObject? o, string name) => Number(o?[name]);

    private static float? Number(JsonNode? node)
    {
        if (node is not JsonValue v)
        {
            return null;
        }

        return v.GetValueKind() switch
        {
            JsonValueKind.Number => (float)v.GetValue<double>(),
            JsonValueKind.String => float.TryParse((string?)v, NumberStyles.Float, Inv, out float f) ? f : null,
            _ => null,
        };
    }
}
