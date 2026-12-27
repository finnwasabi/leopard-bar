using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using LeopardBar.Core.Editor;
using LeopardBar.Core.State;
using LeopardBar.Core.Themes;
using LeopardBar.Render;
using SkiaSharp;

namespace LeopardBar.App.Editor;

/// <summary>
/// The properties of the selection, built for its layer type: one control per property, each writing an undoable edit.
/// Edits from the panel merge per property, so typing a number is one undo step. Values refresh in place after canvas
/// drags and undo; the controls are rebuilt only when the selection or the layer tree changes.
/// </summary>
public sealed class PropertyPanel
{
    private static readonly Lazy<string[]> InstalledFamilies = new(() =>
        [.. SKFontManager.Default.FontFamilies.Concat(BundledFonts.Families).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase)]);

    private readonly StackPanel _host;
    private readonly List<Action> _refresh = [];
    private ThemeDocument? _doc;
    private bool _updating;

    public PropertyPanel(StackPanel host)
    {
        _host = host;
    }

    /// <summary>Live data for the data key list.</summary>
    public Func<AppState> State { get; set; } = () => new AppState();

    /// <summary>Full path of a theme asset by name, for exporting it.</summary>
    public Func<string, string>? AssetPath { get; set; }

    /// <summary>Asks the page to pick a picture or video and returns its asset name (null when cancelled).</summary>
    public Func<bool, Task<string?>>? PickMedia { get; set; }

    /// <summary>
    /// What decides which rows the panel shows besides the selection: the fill kind and the kind of data of a single
    /// layer, and whether the background has a picture. When this changes the panel is rebuilt.
    /// </summary>
    public static string Shape(ThemeDocument doc)
    {
        ArgumentNullException.ThrowIfNull(doc);
        List<ThemeLayer> picked = LayerTree.Roots(doc.Theme, doc.Selection);
        if (picked.Count != 1)
        {
            return doc.Theme.Background.Media is null ? "bg:none" : "bg:media";
        }

        ThemeLayer l = picked[0];
        return $"{l.Type}:{l.Fill}:{KeyKind(l.Key)}";
    }

    /// <summary>"time" for clock keys, "number" for readings, "text" for names and titles, empty for none.</summary>
    private static string KeyKind(string? key)
    {
        if (key is null)
        {
            return string.Empty;
        }

        if (key is "time.now" or "time.now12")
        {
            return "time";
        }

        bool text = key.EndsWith(".name", StringComparison.Ordinal)
            || (key.StartsWith("media.", StringComparison.Ordinal) && key != "media.progress")
            || key.StartsWith("audio.", StringComparison.Ordinal);
        return text ? "text" : "number";
    }

    /// <summary>Rebuilds the controls for the document's current selection.</summary>
    public void Build(ThemeDocument? doc)
    {
        _doc = doc;
        _refresh.Clear();
        _host.Children.Clear();
        if (doc is null)
        {
            return;
        }

        List<ThemeLayer> picked = LayerTree.Roots(doc.Theme, doc.Selection);
        if (picked.Count == 0)
        {
            BuildTheme();
        }
        else if (picked.Count > 1)
        {
            BuildMany(picked.Count);
        }
        else
        {
            BuildLayer(picked[0]);
        }

        Refresh();
    }

    /// <summary>Puts current values into the controls without writing edits back.</summary>
    public void Refresh()
    {
        _updating = true;
        try
        {
            foreach (Action a in _refresh)
            {
                a();
            }
        }
        finally
        {
            _updating = false;
        }
    }

    // ---------------------------------------------------------------- sections

    private void BuildTheme()
    {
        // The theme's name is edited in the box at the top of the editor; the canvas size is the panel's and fixed.
        Heading("Background");
        if (_doc!.Theme.IsPortrait)
        {
            Note(() => "A tall theme: the panel shows it turned sideways.");
        }

        Color("Color", t => t.Background.Color, (t, v) => t.Background.Color = v);
        MediaRow("Picture or video", t => t.Background.Media, (t, v) => t.Background.Media = v, allowVideo: true);
        if (_doc!.Theme.Background.Media is not null)
        {
            Check("Stretch to fill", t => t.Background.Fill, (t, v) => t.Background.Fill = v);
        }

        Hint("Select a layer on the canvas or in the list to change it. Drag on empty space to select several.");
    }

    private void BuildMany(int count)
    {
        Heading($"{count} layers selected");
        Hint("Drag on the canvas to move them together. Use Align in the toolbar, or Group to keep them together.");
        // Groups have no paint of their own: opacity goes to the layers inside.
        NumberAll("Opacity", l => (LayerTree.Leaves(l).FirstOrDefault()?.Opacity ?? 1) * 100, (l, v) =>
        {
            foreach (ThemeLayer leaf in LayerTree.Leaves(l))
            {
                leaf.Opacity = v / 100;
            }
        }, 0, 100, 5, "opacity");
        CheckAll("Visible", l => l.Visible, (l, v) => l.Visible = v);
    }

    private void BuildLayer(ThemeLayer layer)
    {
        string id = layer.Id;
        Heading(TypeName(layer.Type));
        LayerText(id, "Name in list", l => l.Label ?? string.Empty, (l, v) => l.Label = string.IsNullOrWhiteSpace(v) ? null : v);
        LayerCheck(id, "Visible", l => l.Visible, (l, v) => l.Visible = v);
        if (layer.Type == LayerType.Group)
        {
            // A group draws nothing itself; its opacity row sets every layer inside.
            LayerNumber(id, "Opacity %", l => (LayerTree.Leaves(l).FirstOrDefault()?.Opacity ?? 1) * 100, (l, v) =>
            {
                foreach (ThemeLayer leaf in LayerTree.Leaves(l))
                {
                    leaf.Opacity = v / 100;
                }
            }, 0, 100, 5);
            Note(() => $"{LayerTree.Find(_doc!.Theme, id)?.Layer.Children?.Count ?? 0} layers inside. Ungroup to edit them one by one, or double-click one on the canvas.");
            return;
        }

        LayerNumber(id, "Opacity %", l => l.Opacity * 100, (l, v) => l.Opacity = v / 100, 0, 100, 5);
        LayerChoice(id, "Show", [("always", "Always"), (LayerOptions.Music, "Only while music plays")],
            l => l.ShowWhen ?? "always", (l, v) => l.ShowWhen = v == LayerOptions.Music ? v : null);

        Heading("Place");
        LayerNumber(id, "X", l => l.X, (l, v) => l.X = v, -10000, 10000, 1);
        LayerNumber(id, "Y", l => l.Y, (l, v) => l.Y = v, -10000, 10000, 1);
        if (!EditorGeometry.IsTextLike(layer))
        {
            LayerNumber(id, "Width", l => l.Width ?? 100, (l, v) => l.Width = Math.Max(1, v), 1, 10000, 1);
            LayerNumber(id, "Height", l => l.Height ?? l.Width ?? 100, (l, v) => l.Height = Math.Max(1, v), 1, 10000, 1);
        }
        else
        {
            // 0 means no limit; longer text shrinks a little, then ends with an ellipsis.
            LayerNumber(id, "Max width (0: none)", l => l.MaxWidth ?? 0, (l, v) => l.MaxWidth = v >= 1 ? v : null, 0, 10000, 10);
            LayerChoice(id, "Too long", [("fit", "Shrink, then cut"), (LayerOptions.Scroll, "Slide back and forth")],
                l => l.Overflow ?? "fit", (l, v) => l.Overflow = v == LayerOptions.Scroll ? v : null);
        }

        LayerNumber(id, "Rotation", l => l.Rotate, (l, v) => l.Rotate = v, -180, 180, 1);
        LayerNumber(id, "Scale X %", l => l.ScaleX * 100, (l, v) => l.ScaleX = v / 100, -1000, 1000, 5);
        LayerNumber(id, "Scale Y %", l => l.ScaleY * 100, (l, v) => l.ScaleY = v / 100, -1000, 1000, 5);

        switch (layer.Type)
        {
            case LayerType.Text:
                Heading("Text");
                LayerText(id, "Text", l => l.Text ?? string.Empty, (l, v) => l.Text = v);
                FontRows(id);
                break;
            case LayerType.Value:
                Heading("Data");
                KeyRow(id);
                switch (KeyKind(layer.Key))
                {
                    case "time":
                        LayerText(id, "Time format", l => l.Format ?? string.Empty, (l, v) => l.Format = string.IsNullOrWhiteSpace(v) ? null : v, "Like HH:mm:ss or dd/MM HH:mm");
                        break;
                    case "number":
                        LayerNumber(id, "Decimals", l => l.Decimals, (l, v) => l.Decimals = (int)v, 0, 6, 1);
                        LayerText(id, "Unit", l => l.Unit ?? string.Empty, (l, v) => l.Unit = string.IsNullOrEmpty(v) ? null : v, "Default: " + (DataKeys.DefaultUnit(layer.Key!).Trim() is { Length: > 0 } u ? u : "none"));
                        LayerCheck(id, "Hide the unit", l => l.HideUnit, (l, v) => l.HideUnit = v);
                        break;
                }

                AlignRow(id);
                FontRows(id);
                if (layer.Key?.EndsWith(".battery", StringComparison.Ordinal) == true)
                {
                    LayerColor(id, "Low battery color", l => l.LowColor, (l, v) => l.LowColor = v);
                }

                break;
            case LayerType.Lyric:
                Heading("Song text");
                AlignRow(id);
                FontRows(id);
                break;
            case LayerType.Bar:
            case LayerType.Ring:
                Heading("Data");
                KeyRow(id);
                LayerNumber(id, "From", l => l.Min, (l, v) => l.Min = v, -100000, 100000, 1);
                LayerNumber(id, "To", l => l.Max, (l, v) => l.Max = v, -100000, 100000, 1);
                Heading("Look");
                FillRows(id, layer);
                LayerColor(id, "Track", l => l.TrackColor, (l, v) => l.TrackColor = v);
                if (layer.Type == LayerType.Ring)
                {
                    LayerNumber(id, "Thickness", l => l.StrokeWidth, (l, v) => l.StrokeWidth = v, 0.5f, 50, 0.5f);
                    LayerNumber(id, "Gap degrees", l => l.GapDegree, (l, v) => l.GapDegree = v, 0, 359, 5);
                }
                else
                {
                    LayerNumber(id, "Corner radius", l => l.Radius, (l, v) => l.Radius = v, 0, 1000, 1);
                    LayerNumber(id, "Border", l => l.BorderWidth, (l, v) => l.BorderWidth = v, 0, 100, 1);
                    LayerColor(id, "Border color", l => l.BorderColor, (l, v) => l.BorderColor = v);
                }

                break;
            case LayerType.Sparkline:
                Heading("Data");
                KeyRow(id);
                LayerNumber(id, "From", l => l.Min, (l, v) => l.Min = v, -100000, 100000, 1);
                LayerNumber(id, "To", l => l.Max, (l, v) => l.Max = v, -100000, 100000, 1);
                Heading("Look");
                LayerColor(id, "Line", l => l.Color, (l, v) => l.Color = v);
                LayerCheck(id, "Fill under the line", l => l.Area, (l, v) => l.Area = v);
                LayerCheck(id, "Axes", l => l.Axes, (l, v) => l.Axes = v);
                LayerCheck(id, "Grid lines", l => l.Grid, (l, v) => l.Grid = v);
                LayerColor(id, "Background", l => l.BackgroundColor, (l, v) => l.BackgroundColor = v);
                LayerNumber(id, "Corner radius", l => l.Radius, (l, v) => l.Radius = v, 0, 1000, 1);
                break;
            case LayerType.Shape:
                Heading("Look");
                FillRows(id, layer);
                if (layer.Fill == FillKind.Gradient)
                {
                    LayerText(id, "Direction", l => l.GradientDirection ?? string.Empty, (l, v) => l.GradientDirection = string.IsNullOrWhiteSpace(v) ? null : v, "to right, to bottom, 45deg, circle");
                }

                LayerNumber(id, "Corner radius", l => l.Radius, (l, v) => l.Radius = v, 0, 1000, 1);
                LayerNumber(id, "Border", l => l.BorderWidth, (l, v) => l.BorderWidth = v, 0, 100, 1);
                LayerColor(id, "Border color", l => l.BorderColor, (l, v) => l.BorderColor = v);
                break;
            case LayerType.Image:
            case LayerType.Video:
                Heading(layer.Type == LayerType.Image ? "Picture" : "Video");
                MediaRow("File", t => Find(t, id)?.Media, (t, v) =>
                {
                    if (Find(t, id) is { } l)
                    {
                        l.Media = v;
                    }
                }, allowVideo: layer.Type == LayerType.Video, removable: false);
                LayerNumber(id, "Corner radius", l => l.Radius, (l, v) => l.Radius = v, 0, 1000, 1);
                break;
            case LayerType.NowPlaying:
                NowPlayingRows(id);
                break;
        }
    }

    private void FontRows(string id)
    {
        Heading("Font");
        LayerFont(id);
        LayerNumber(id, "Size", l => l.Font?.Size ?? 24, (l, v) => (l.Font ??= new ThemeFont()).Size = Math.Max(1, v), 1, 1000, 1);
        LayerCheck(id, "Bold", l => l.Font?.Bold ?? false, (l, v) => (l.Font ??= new ThemeFont()).Bold = v);
        LayerCheck(id, "Italic", l => l.Font?.Italic ?? false, (l, v) => (l.Font ??= new ThemeFont()).Italic = v);
        LayerColor(id, "Color", l => l.Color, (l, v) => l.Color = v);
    }

    /// <summary>
    /// Fill kind and its colors. Bars and rings draw two (gradient start and end, or the two halves of the ten blocks);
    /// shapes draw every color as gradient stops.
    /// </summary>
    private void FillRows(string id, ThemeLayer layer)
    {
        // Only fills the renderer draws for this type, and only the colors that fill uses: one for a solid fill, start
        // and end for a bar or ring gradient, two halves for the bar's ten blocks, up to three stops for a shape.
        (string, string)[] kinds = layer.Type == LayerType.Bar
            ? [(FillKind.Solid, "One color"), (FillKind.Gradient, "Gradient"), (FillKind.Steps, "Ten blocks")]
            : [(FillKind.Solid, "One color"), (FillKind.Gradient, "Gradient")];
        LayerChoice(id, "Fill", kinds, l => l.Fill == FillKind.Steps && l.Type != LayerType.Bar ? FillKind.Solid : l.Fill, (l, v) => l.Fill = v);
        string[] names = layer.Fill switch
        {
            FillKind.Gradient when layer.Type == LayerType.Shape => ["Color 1", "Color 2", "Color 3"],
            FillKind.Gradient => ["Start color", "End color"],
            FillKind.Steps when layer.Type == LayerType.Bar => ["First five", "Last five"],
            _ => ["Color"],
        };
        int colors = names.Length;
        for (int i = 0; i < colors; i++)
        {
            int index = i;
            LayerColor(id, names[i], l => l.Colors is { } c && c.Count > index ? c[index] : null, (l, v) =>
            {
                l.Colors ??= [];
                while (l.Colors.Count <= index)
                {
                    l.Colors.Add(l.Colors.Count > 0 ? l.Colors[^1] : "#FFFFFFFF");
                }

                l.Colors[index] = v ?? "#FFFFFFFF";
            });
        }
    }

    private void AlignRow(string id) =>
        LayerChoice(id, "X is the", [("left", "Left edge"), ("center", "Center"), ("right", "Right edge")], l => l.Align, (l, v) => l.Align = v);

    private void NowPlayingRows(string id)
    {
        NowPlayingStyle S(ThemeLayer l) => l.NowPlaying ??= new NowPlayingStyle();
        Heading("Now playing");
        LayerChoice(id, "Layout", [("hFixed", "Cover left, text right"), ("hCenter", "Centered row"), ("vFixed", "Cover above text"), ("vCenter", "Centered column"), ("coverOnly", "Cover only"), ("lyricOnly", "Text only")],
            l => S(l).Mode, (l, v) => S(l).Mode = v);
        LayerCheck(id, "Cover", l => S(l).ShowCover, (l, v) => S(l).ShowCover = v);
        LayerCheck(id, "Title", l => S(l).ShowTitle, (l, v) => S(l).ShowTitle = v);
        LayerCheck(id, "Artist", l => S(l).ShowArtist, (l, v) => S(l).ShowArtist = v);
        LayerNumber(id, "Title size", l => S(l).TitleFont.Size, (l, v) => S(l).TitleFont.Size = Math.Max(1, v), 1, 400, 1);
        LayerColor(id, "Title color", l => S(l).TitleColor, (l, v) => S(l).TitleColor = v ?? "#FFFFFFFF");
        LayerNumber(id, "Artist size", l => S(l).ArtistFont.Size, (l, v) => S(l).ArtistFont.Size = Math.Max(1, v), 1, 400, 1);
        LayerColor(id, "Artist color", l => S(l).ArtistColor, (l, v) => S(l).ArtistColor = v ?? "#FFFFFFFF");
        LayerCheck(id, "Background", l => S(l).ShowBackground, (l, v) => S(l).ShowBackground = v);
        LayerColor(id, "Background color", l => S(l).BackgroundColor, (l, v) => S(l).BackgroundColor = v);
        LayerCheck(id, "Hint when nothing plays", l => S(l).ShowEmptyHint, (l, v) => S(l).ShowEmptyHint = v);
    }

    public static string TypeName(string type) => type switch
    {
        LayerType.Text => "Text",
        LayerType.Value => "Data value",
        LayerType.Lyric => "Song text",
        LayerType.Bar => "Bar",
        LayerType.Ring => "Ring",
        LayerType.Sparkline => "Graph",
        LayerType.Image => "Picture",
        LayerType.Video => "Video",
        LayerType.Shape => "Shape",
        LayerType.Group => "Group",
        LayerType.NowPlaying => "Now playing",
        _ => type,
    };

    // ---------------------------------------------------------------- edits

    private static ThemeLayer? Find(LbTheme t, string id) => LayerTree.Find(t, id)?.Layer;

    private ThemeLayer? Current(string id) => _doc is null ? null : Find(_doc.Theme, id);

    private void EditLayer(string id, string label, Action<ThemeLayer> set) =>
        _doc?.Edit(label, t =>
        {
            if (Find(t, id) is { } l)
            {
                set(l);
            }
        }, $"{id}:{label}");

    private void EditAll(string label, Action<ThemeLayer> set)
    {
        if (_doc is null)
        {
            return;
        }

        List<string> ids = [.. _doc.Selection];
        _doc.Edit(label, t =>
        {
            foreach (ThemeLayer l in LayerTree.Roots(t, ids))
            {
                set(l);
            }
        }, "many:" + label);
    }

    // ---------------------------------------------------------------- rows

    private void Heading(string text) =>
        _host.Children.Add(new TextBlock { Text = text, Classes = { "section" }, Margin = new Thickness(0, _host.Children.Count == 0 ? 0 : 14, 0, 8) });

    private void Hint(string text) =>
        _host.Children.Add(new TextBlock { Text = text, Classes = { "muted", "small" }, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0) });

    private void Note(Func<string> text)
    {
        var block = new TextBlock { Classes = { "muted", "small" }, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) };
        _host.Children.Add(block);
        _refresh.Add(() => block.Text = text());
    }

    private void Row(string label, Control control)
    {
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("118,*"), Margin = new Thickness(0, 0, 0, 6) };
        var name = new TextBlock { Text = label, Classes = { "muted", "small" }, VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 8, 0) };
        AutomationProperties.SetName(control, label);
        Grid.SetColumn(control, 1);
        grid.Children.Add(name);
        grid.Children.Add(control);
        _host.Children.Add(grid);
    }

    private void Text(string label, Func<LbTheme, string> get, Action<LbTheme, string> set)
    {
        var box = new TextBox { MinHeight = 32 };
        box.TextChanged += (_, _) =>
        {
            if (!_updating && _doc is not null)
            {
                _doc.Edit(label, t => set(t, box.Text ?? string.Empty), "theme:" + label);
            }
        };
        _refresh.Add(() => SetText(box, get(_doc!.Theme)));
        Row(label, box);
    }

    private static void SetText(TextBox box, string value)
    {
        // Leave a box being typed in alone: rewriting it would move the caret.
        if (box.IsFocused && box.Text == value)
        {
            return;
        }

        if (!box.IsFocused || box.Text != value)
        {
            box.Text = value;
        }
    }

    private void LayerText(string id, string label, Func<ThemeLayer, string> get, Action<ThemeLayer, string> set, string? placeholder = null)
    {
        var box = new TextBox { MinHeight = 32, PlaceholderText = placeholder };
        box.TextChanged += (_, _) =>
        {
            if (!_updating)
            {
                EditLayer(id, label, l => set(l, box.Text ?? string.Empty));
            }
        };
        _refresh.Add(() =>
        {
            if (Current(id) is { } l && !box.IsFocused)
            {
                box.Text = get(l);
            }
        });
        Row(label, box);
    }

    private void LayerNumber(string id, string label, Func<ThemeLayer, float> get, Action<ThemeLayer, float> set, float min, float max, float step)
    {
        NumericUpDown box = NumberBox(min, max, step);
        box.ValueChanged += (_, e) =>
        {
            if (!_updating && e.NewValue is { } v)
            {
                EditLayer(id, label, l => set(l, (float)v));
            }
        };
        _refresh.Add(() =>
        {
            if (Current(id) is { } l)
            {
                box.Value = (decimal)Math.Round(get(l), 2);
            }
        });
        Row(label, box);
    }

    private void NumberAll(string label, Func<ThemeLayer, float> get, Action<ThemeLayer, float> set, float min, float max, float step, string key)
    {
        NumericUpDown box = NumberBox(min, max, step);
        box.ValueChanged += (_, e) =>
        {
            if (!_updating && e.NewValue is { } v)
            {
                EditAll(label, l => set(l, (float)v));
            }
        };
        _refresh.Add(() =>
        {
            ThemeLayer? first = LayerTree.Roots(_doc!.Theme, _doc.Selection).FirstOrDefault();
            box.Value = first is null ? null : (decimal)Math.Round(get(first), 2);
        });
        Row(label, box);
    }

    private static NumericUpDown NumberBox(float min, float max, float step) => new()
    {
        Minimum = (decimal)min,
        Maximum = (decimal)max,
        Increment = (decimal)step,
        FormatString = "0.##",
        MinHeight = 32,
        HorizontalAlignment = HorizontalAlignment.Stretch,
    };

    private void Check(string label, Func<LbTheme, bool> get, Action<LbTheme, bool> set)
    {
        var box = new CheckBox { Content = label };
        box.IsCheckedChanged += (_, _) =>
        {
            if (!_updating && _doc is not null)
            {
                _doc.Edit(label, t => set(t, box.IsChecked == true));
            }
        };
        _refresh.Add(() => box.IsChecked = get(_doc!.Theme));
        _host.Children.Add(box);
    }

    private void LayerCheck(string id, string label, Func<ThemeLayer, bool> get, Action<ThemeLayer, bool> set)
    {
        var box = new CheckBox { Content = label, Margin = new Thickness(118, 0, 0, 2) };
        box.IsCheckedChanged += (_, _) =>
        {
            if (!_updating)
            {
                _doc?.Edit(label, t =>
                {
                    if (Find(t, id) is { } l)
                    {
                        set(l, box.IsChecked == true);
                    }
                });
            }
        };
        _refresh.Add(() =>
        {
            if (Current(id) is { } l)
            {
                box.IsChecked = get(l);
            }
        });
        _host.Children.Add(box);
    }

    private void CheckAll(string label, Func<ThemeLayer, bool> get, Action<ThemeLayer, bool> set)
    {
        var box = new CheckBox { Content = label };
        box.IsCheckedChanged += (_, _) =>
        {
            if (!_updating)
            {
                EditAll(label, l => set(l, box.IsChecked == true));
            }
        };
        _refresh.Add(() => box.IsChecked = LayerTree.Roots(_doc!.Theme, _doc.Selection).All(get));
        _host.Children.Add(box);
    }

    private void LayerChoice(string id, string label, (string Value, string Label)[] options, Func<ThemeLayer, string> get, Action<ThemeLayer, string> set)
    {
        var box = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, MinHeight = 32, ItemsSource = options.Select(o => o.Label).ToList() };
        box.SelectionChanged += (_, _) =>
        {
            if (!_updating && box.SelectedIndex >= 0)
            {
                EditLayer(id, label, l => set(l, options[box.SelectedIndex].Value));
            }
        };
        _refresh.Add(() =>
        {
            if (Current(id) is { } l)
            {
                box.SelectedIndex = Array.FindIndex(options, o => o.Value == get(l));
            }
        });
        Row(label, box);
    }

    private void Color(string label, Func<LbTheme, string?> get, Action<LbTheme, string> set) =>
        ColorRow(label, () => get(_doc!.Theme), v => _doc?.Edit(label, t => set(t, v), "theme:" + label));

    private void LayerColor(string id, string label, Func<ThemeLayer, string?> get, Action<ThemeLayer, string?> set) =>
        ColorRow(label, () => Current(id) is { } l ? get(l) : null, v => EditLayer(id, label, l => set(l, v)));

    private void ColorRow(string label, Func<string?> get, Action<string> apply)
    {
        var swatch = new Border { Width = 26, Height = 26, CornerRadius = new CornerRadius(5), BorderThickness = new Thickness(1), BorderBrush = Ui.Brush(_host, "LbLine") };
        var box = new TextBox { MinHeight = 32, PlaceholderText = "#RRGGBBAA", Margin = new Thickness(8, 0, 0, 0) };

        // The swatch opens a picker: wheel, spectrum, a ready palette and alpha. Typing a hex value still works.
        var picker = new ColorView { IsAlphaEnabled = true, IsColorPaletteVisible = true, Width = 300 };
        var open = new Button { Content = swatch, Padding = new Thickness(2), Width = 32, Height = 32, Classes = { "swatch" } };
        open.Flyout = new Flyout { Content = picker, Placement = PlacementMode.BottomEdgeAlignedLeft };
        ToolTip.SetTip(open, "Pick a color");
        AutomationProperties.SetName(open, label + ", pick a color");
        bool fromPicker = false;
        picker.ColorChanged += (_, e) =>
        {
            if (_updating || fromPicker)
            {
                return;
            }

            Avalonia.Media.Color c = e.NewColor;
            string hex = string.Create(CultureInfo.InvariantCulture, $"#{c.R:X2}{c.G:X2}{c.B:X2}{c.A:X2}");
            fromPicker = true;
            box.Text = hex;
            fromPicker = false;
        };
        open.Flyout.Opened += (_, _) =>
        {
            fromPicker = true;
            picker.Color = Normalize(box.Text) is { } current ? ToColor(current) : Colors.White;
            fromPicker = false;
        };
        box.TextChanged += (_, _) =>
        {
            string? hex = Normalize(box.Text);
            box.Classes.Set("invalid", hex is null && !string.IsNullOrEmpty(box.Text));
            if (hex is not null)
            {
                swatch.Background = new SolidColorBrush(ToColor(hex));
                if (!_updating)
                {
                    apply(hex);
                }
            }
        };
        _refresh.Add(() =>
        {
            string? v = get();
            if (!box.IsFocused)
            {
                box.Text = v ?? string.Empty;
            }

            swatch.Background = v is null ? Brushes.Transparent : new SolidColorBrush(ToColor(v));
        });
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*") };
        Grid.SetColumn(box, 1);
        row.Children.Add(open);
        row.Children.Add(box);
        AutomationProperties.SetName(box, label + ", hex color");
        Row(label, row);
    }

    private static Button IconButton(string data, string tip, string name)
    {
        var b = new Button
        {
            Classes = { "icon" },
            Margin = new Thickness(2, 0, 0, 0),
            Content = new Viewbox
            {
                Width = 16,
                Height = 16,
                Child = new Canvas { Width = 24, Height = 24, Children = { new Avalonia.Controls.Shapes.Path { Data = Geometry.Parse(data), Classes = { "icon" } } } },
            },
        };
        ToolTip.SetTip(b, tip);
        AutomationProperties.SetName(b, name);
        return b;
    }

    /// <summary><c>#RGB</c>, <c>#RRGGBB</c> or <c>#RRGGBBAA</c> to <c>#RRGGBBAA</c>; null when not a color.</summary>
    public static string? Normalize(string? text)
    {
        string t = (text ?? string.Empty).Trim();
        if (!t.StartsWith('#'))
        {
            t = "#" + t;
        }

        if (!uint.TryParse(t.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out _))
        {
            return null;
        }

        return t.Length switch
        {
            4 => string.Concat("#", new string(t[1], 2), new string(t[2], 2), new string(t[3], 2), "FF").ToUpperInvariant(),
            7 => (t + "FF").ToUpperInvariant(),
            9 => t.ToUpperInvariant(),
            _ => null,
        };
    }

    private static Avalonia.Media.Color ToColor(string hex)
    {
        SKColor c = LeopardBar.Render.Themes.ThemeRenderer.ParseColor(hex, SKColors.Transparent);
        return Avalonia.Media.Color.FromArgb(c.Alpha, c.Red, c.Green, c.Blue);
    }

    private void LayerFont(string id)
    {
        var box = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch, MinHeight = 32, MaxDropDownHeight = 360 };
        string current = Current(id)?.Font?.Family ?? "Arial";
        List<string> families = [.. InstalledFamilies.Value];
        if (!families.Contains(current, StringComparer.OrdinalIgnoreCase))
        {
            families.Insert(0, current);
        }

        box.ItemsSource = families;
        box.SelectionChanged += (_, _) =>
        {
            if (!_updating && box.SelectedItem is string family)
            {
                EditLayer(id, "Font", l => (l.Font ??= new ThemeFont()).Family = family);
            }
        };
        _refresh.Add(() =>
        {
            string f = Current(id)?.Font?.Family ?? "Arial";
            box.SelectedIndex = families.FindIndex(x => string.Equals(x, f, StringComparison.OrdinalIgnoreCase));
        });
        Row("Family", box);
    }

    private void KeyRow(string id)
    {
        var label = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        var value = new TextBlock { Classes = { "muted", "small" }, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) };
        var content = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
        Grid.SetColumn(value, 1);
        content.Children.Add(label);
        content.Children.Add(value);
        var button = new Button { Content = content, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch, MinHeight = 32 };

        var filter = new TextBox { PlaceholderText = "Search data", Margin = new Thickness(0, 0, 0, 8) };
        var list = new ListBox { Height = 320, Width = 360 };
        var panel = new StackPanel { Margin = new Thickness(4) };
        panel.Children.Add(filter);
        panel.Children.Add(list);
        var flyout = new Flyout { Content = panel, Placement = PlacementMode.BottomEdgeAlignedLeft };
        button.Flyout = flyout;
        AutomationProperties.SetName(filter, "Search data");
        AutomationProperties.SetName(list, "Data to show");

        void Fill()
        {
            AppState state = State();
            DateTimeOffset now = DateTimeOffset.Now;
            string q = (filter.Text ?? string.Empty).Trim();
            list.Items.Clear();
            string? group = null;
            foreach (DataKeys.KeyInfo k in DataKeys.Catalog(state))
            {
                if (q.Length > 0 && !k.Label.Contains(q, StringComparison.OrdinalIgnoreCase) && !k.Key.Contains(q, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (k.Group != group)
                {
                    group = k.Group;
                    list.Items.Add(new ListBoxItem { Content = new TextBlock { Text = group, FontWeight = FontWeight.SemiBold, Classes = { "small" } }, IsEnabled = false, Focusable = false });
                }

                var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto") };
                var v = new TextBlock { Text = DataKeys.Preview(k.Key, state, now), Classes = { "muted", "small" }, Margin = new Thickness(12, 0, 0, 0), MaxWidth = 140, TextTrimming = TextTrimming.CharacterEllipsis };
                Grid.SetColumn(v, 1);
                row.Children.Add(new TextBlock { Text = k.Label, TextTrimming = TextTrimming.CharacterEllipsis });
                row.Children.Add(v);
                var item = new ListBoxItem { Content = row, Tag = k.Key };
                AutomationProperties.SetName(item, $"{k.Label}, now {DataKeys.Preview(k.Key, state, now)}");
                list.Items.Add(item);
            }
        }

        flyout.Opened += (_, _) =>
        {
            filter.Text = string.Empty;
            Fill();
            filter.Focus();
        };
        filter.TextChanged += (_, _) => Fill();
        filter.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Down)
            {
                list.SelectedIndex = list.Items.Cast<ListBoxItem>().ToList().FindIndex(i => i.IsEnabled);
                (list.ContainerFromIndex(Math.Max(0, list.SelectedIndex)) as Control)?.Focus();
                e.Handled = true;
            }
        };
        void Pick()
        {
            if (list.SelectedItem is ListBoxItem { Tag: string key })
            {
                EditLayer(id, "Data", l => l.Key = key);
                flyout.Hide();
                Refresh();
            }
        }

        list.Tapped += (_, _) => Pick();
        list.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Enter)
            {
                Pick();
                e.Handled = true;
            }
        };

        _refresh.Add(() =>
        {
            string? key = Current(id)?.Key;
            AppState state = State();
            DataKeys.KeyInfo? info = key is null ? null : DataKeys.Catalog(state).FirstOrDefault(k => k.Key == key);
            label.Text = info?.Label ?? (key is null ? "Choose data" : DataKeys.Label(key));
            value.Text = key is null ? string.Empty : DataKeys.Preview(key, state, DateTimeOffset.Now);
            AutomationProperties.SetName(button, $"Data: {label.Text}, now {value.Text}. Press to change.");
        });
        Row("Shows", button);
    }

    private void MediaRow(string label, Func<LbTheme, string?> get, Action<LbTheme, string?> set, bool allowVideo, bool removable = true)
    {
        var name = new TextBlock { TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        string what = allowVideo ? "picture or video" : "picture";
        Button replace = IconButton("M12 16V4 M7 9l5-5 5 5 M4 15v4a1 1 0 0 0 1 1h14a1 1 0 0 0 1-1v-4", $"Replace with another {what}", $"Replace {label.ToLowerInvariant()}");
        Button export = IconButton("M12 4v11 M7 10l5 5 5-5 M4 15v4a1 1 0 0 0 1 1h14a1 1 0 0 0 1-1v-4", "Save a copy of the file", $"Export {label.ToLowerInvariant()}");
        Button remove = IconButton("M4 7h16 M10 11v6 M14 11v6 M6 7l1 13h10l1-13 M9 7V4h6v3", "Remove", $"Remove {label.ToLowerInvariant()}");
        remove.Classes.Add("danger");
        name.Margin = new Thickness(0, 0, 6, 0);
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto,Auto") };
        Grid.SetColumn(replace, 1);
        Grid.SetColumn(export, 2);
        Grid.SetColumn(remove, 3);
        row.Children.Add(name);
        row.Children.Add(replace);
        row.Children.Add(export);
        if (removable)
        {
            row.Children.Add(remove);
        }

        export.Click += async (_, _) =>
        {
            if (_doc is null || get(_doc.Theme) is not { } asset || AssetPath is null
                || TopLevel.GetTopLevel(_host)?.StorageProvider is not { } storage)
            {
                return;
            }

            string source = AssetPath(asset);
            string ext = Path.GetExtension(asset);
            IStorageFile? file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "Export " + what,
                SuggestedFileName = Path.GetFileName(asset),
                DefaultExtension = ext.TrimStart('.'),
                FileTypeChoices = [new FilePickerFileType(ext.ToUpperInvariant().TrimStart('.') + " file") { Patterns = ["*" + ext] }],
            });
            if (file?.TryGetLocalPath() is { } target)
            {
                try
                {
                    File.Copy(source, target, overwrite: true);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    name.Text = "Could not export: " + ex.Message;
                }
            }
        };
        replace.Click += async (_, _) =>
        {
            if (PickMedia is null || _doc is null)
            {
                return;
            }

            string? asset = await PickMedia(allowVideo);
            if (asset is not null)
            {
                _doc.Edit(label, t => set(t, asset));
                Refresh();
            }
        };
        remove.Click += (_, _) =>
        {
            _doc?.Edit(label, t => set(t, null));
            Refresh();
        };
        _refresh.Add(() =>
        {
            string? v = get(_doc!.Theme);
            name.Text = v ?? "None";
            ToolTip.SetTip(name, v);
            remove.IsEnabled = v is not null;
            export.IsEnabled = v is not null;
        });
        Row(label, row);
    }
}
