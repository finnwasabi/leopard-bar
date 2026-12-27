using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LeopardBar.App.Controls;
using LeopardBar.Core.Ipc;
using LeopardBar.Core.State;
using LeopardBar.Core.Themes;
using LeopardBar.Render.Themes;
using LeopardBar.Sources.Themes;
using SkiaSharp;

namespace LeopardBar.App.Pages;

/// <summary>
/// The theme library in <c>%APPDATA%\LeopardBar\themes</c> and the vendor's public collection. Importing, exporting and
/// removing happen here in the app; applying a theme asks the agent through IPC, which loads it without a restart.
/// </summary>
public sealed partial class ThemesPage : UserControl, IPage, IDisposable
{
    private const string CheckIcon = "M5 12.5l4.5 4.5L19 7";
    private const string DownloadIcon = "M12 4v11 M7 10l5 5 5-5 M5 20h14";
    private const string ExportIcon = "M12 15V4 M7.5 8.5 12 4l4.5 4.5 M5 14v5h14v-5";
    private const string TrashIcon = "M4 7h16 M10 11v6 M14 11v6 M6 7l1 13h10l1-13 M9 7V4h6v3";

    private readonly AppServices _app;
    private readonly ThemeLibrary _library = ThemeLibrary.Default;
    private readonly CloudThemeStore _store = new();
    private readonly CancellationTokenSource _closing = new();
    private readonly List<Bitmap> _libraryBitmaps = [];
    private readonly List<Bitmap> _cloudBitmaps = [];
    private readonly Dictionary<string, Button> _exportButtons = new(StringComparer.Ordinal);
    private readonly DispatcherTimer _searchDelay;
    private IReadOnlyList<CloudTheme>? _cloud;
    private Dictionary<string, string> _cloudNames = new(StringComparer.Ordinal);
    private string _page = string.Empty;
    private string _theme = string.Empty;
    private bool _libraryLoaded;
    private bool _busy;

    public ThemesPage(AppServices app)
    {
        _app = app;
        InitializeComponent();
        ImportButton.Click += async (_, _) => await ImportFileAsync();
        LoadCloud.Click += async (_, _) => await LoadCloudAsync(refresh: _cloud is not null);
        CloudFilter.SelectionChanged += (_, _) => ShowCloud();

        // The collection loads by itself the first time its tab opens (the list is cached for 6 hours).
        Tabs.SelectionChanged += async (_, _) =>
        {
            bool cloud = Tabs.SelectedIndex == 1;
            if (!cloud && _libraryLoaded)
            {
                RefreshLibraryIfChanged();
            }

            LibraryBar.IsVisible = !cloud;
            LibraryScroll.IsVisible = !cloud;
            CloudBar.IsVisible = cloud;
            CloudScroll.IsVisible = cloud;
            UpdateHeaderShadow();
            if (cloud && _cloud is null && LoadCloud.IsEnabled)
            {
                await LoadCloudAsync(refresh: false);
            }
        };
        LibraryScroll.ScrollChanged += (_, _) => UpdateHeaderShadow();
        CloudScroll.ScrollChanged += (_, _) => UpdateHeaderShadow();

        // Search as you type, after a short pause so each key does not rebuild the grid.
        _searchDelay = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _searchDelay.Tick += (_, _) =>
        {
            _searchDelay.Stop();
            ShowCloud();
        };
        CloudSearch.TextChanged += (_, _) =>
        {
            _searchDelay.Stop();
            _searchDelay.Start();
        };
    }

    public Control View => this;

    /// <summary>Opens the vendor collection tab (which loads the list the first time).</summary>
    public void ShowVendorCollection() => Tabs.SelectedIndex = 1;

    public bool WantsAllStatus => true;

    public void OnShown()
    {
        // Every visit: the editor may have renamed, saved or added themes since the grid was built.
        RefreshLibraryIfChanged();
        if (!_libraryLoaded)
        {
            _libraryLoaded = true;
            _ = LoadNamesAsync();
        }
    }

    public void OnHidden()
    {
    }

    public void Dispose()
    {
        _searchDelay.Stop();
        _closing.Cancel();
        _store.Dispose();
        _closing.Dispose();
    }

    public void OnStatus(AgentStatus status)
    {
        string page = status.Settings.Page;
        string theme = status.Settings.Theme;
        if (page != _page || theme != _theme)
        {
            _page = page;
            _theme = theme;
            if (_libraryLoaded)
            {
                RefreshLibrary();
            }
        }
    }

    /// <summary>
    /// Vendor packages carry no readable name; the collection list does. Read it (cached for 6 hours) so themes added
    /// before names were saved still show theirs.
    /// </summary>
    private async Task LoadNamesAsync()
    {
        try
        {
            // The saved list only: names are worth no wait on the vendor's slow server (the collection tab refreshes it).
            IReadOnlyList<CloudTheme>? list = _cloud ?? await CloudThemeStore.CachedAsync(_closing.Token);
            if (list is null)
            {
                return;
            }

            _cloudNames = list.Where(t => !string.IsNullOrWhiteSpace(t.Name))
                .GroupBy(t => ThemeLibrary.SafeId(t.ThemeId)).ToDictionary(g => g.Key, g => g.First().Name.Trim(), StringComparer.Ordinal);
            RefreshLibrary();
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidDataException or System.Text.Json.JsonException or TaskCanceledException)
        {
            // Names stay as ids; the library still works.
        }
    }

    /// <summary>A hairline and soft shadow under the header only while the grid has scrolled beneath it.</summary>
    private void UpdateHeaderShadow()
    {
        ScrollViewer active = Tabs.SelectedIndex == 1 ? CloudScroll : LibraryScroll;
        Header.Classes.Set("scrolled", active.Offset.Y > 1);
    }

    private bool IsShown(string? id) => id is null ? _page != "theme" : _page == "theme" && string.Equals(_theme, id, StringComparison.Ordinal);

    private string _librarySignature = string.Empty;

    /// <summary>Folder names and the times theme.json and preview.jpg changed, plus what the panel shows.</summary>
    private string LibrarySignature()
    {
        var sb = new System.Text.StringBuilder(_page).Append('|').Append(_theme).Append('|').Append(_cloudNames.Count);
        try
        {
            if (Directory.Exists(_library.Root))
            {
                foreach (string dir in Directory.EnumerateDirectories(_library.Root).Order(StringComparer.Ordinal))
                {
                    sb.Append('|').Append(Path.GetFileName(dir))
                        .Append(':').Append(File.GetLastWriteTimeUtc(Path.Combine(dir, ThemeLibrary.ThemeFile)).Ticks)
                        .Append(':').Append(File.GetLastWriteTimeUtc(Path.Combine(dir, ThemeLibrary.PreviewFile)).Ticks);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            sb.Append("|error");
        }

        return sb.ToString();
    }

    private void RefreshLibraryIfChanged()
    {
        if (LibrarySignature() != _librarySignature)
        {
            RefreshLibrary();
        }
    }

    private void RefreshLibrary()
    {
        _librarySignature = LibrarySignature();
        // Rebuilding drops the focused button. When keyboard focus was in the list (or already lost, after the clicked
        // button turned disabled), put it back on the card now on the panel so Tab keeps working from there.
        IInputElement? focused = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement();
        bool restoreFocus = IsEffectivelyVisible && (focused is null || (focused is Visual v && Library.IsVisualAncestorOf(v)));

        foreach (Bitmap b in _libraryBitmaps)
        {
            b.Dispose();
        }

        _libraryBitmaps.Clear();
        _exportButtons.Clear();
        Library.Children.Clear();
        Library.Children.Add(DataPageCard());
        int count = 0;
        try
        {
            foreach (ThemeEntry entry in _library.List())
            {
                Library.Children.Add(LibraryCard(entry));
                count++;
            }

            LibraryNote.Text = count == 0
                ? "No themes yet. Import a .ht or .lbtheme file, or add one from the vendor collection."
                : $"{count} theme{(count == 1 ? string.Empty : "s")}";
            ToolTip.SetTip(LibraryNote, _library.Root);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            Report("Could not read the theme folder: " + ex.Message);
        }

        if (restoreFocus)
        {
            Control target = _page == "theme" && _exportButtons.TryGetValue(_theme, out Button? export) ? export : ImportButton;
            Dispatcher.UIThread.Post(() => target.Focus(NavigationMethod.Tab), DispatcherPriority.Loaded);
        }
    }

    private Border DataPageCard()
    {
        var body = new Border
        {
            Background = Ui.Brush(this, "LbSurfaceAlt"),
            Child = new TextBlock
            {
                Text = "CPU, GPU, music, output and batteries as plain text",
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(16, 0),
                VerticalAlignment = VerticalAlignment.Center,
                Classes = { "muted", "small" },
            },
        };
        return LibraryTile(new RatioBox { Child = body }, "Live data page", "Built in, always available", [], ApplyButton(null, "the live data page"), null, null, null);
    }

    private Border LibraryCard(ThemeEntry entry)
    {
        LbTheme t = entry.Theme;
        Control image = Preview(entry);
        string name = DisplayName(entry);
        bool video = (t.Background.Media is { } m && HtImporter.IsVideo(m)) || t.Layers.Any(l => l.Type == "video");
        string size = t.IsPortrait ? "tall, turned sideways" : $"{t.Width} by {t.Height}";
        string detail = $"{(entry.BuiltIn ? "Built in, " : t.Origin is null || name == entry.Id ? string.Empty : entry.Id + ", ")}{size}, {t.Layers.Count} layers{(video ? ", video" : string.Empty)}";
        List<string> notes = t.Origin?.Warnings ?? [];

        var edit = new Button { Content = "Edit", Height = 34, Classes = { "quiet" } };
        AutomationProperties.SetName(edit, $"Edit {name} in the editor");
        edit.Click += (_, _) => _app.OpenInEditor(entry.Id);

        Button export = IconButton(ExportIcon, $"Export {name} as a .lbtheme file", "Export as a .lbtheme file");
        _exportButtons[entry.Id] = export;
        export.Click += async (_, _) => await ExportAsync(entry, name);

        if (entry.BuiltIn)
        {
            return LibraryTile(image, name, detail, notes, ApplyButton(entry.Id, name), edit, export, null);
        }

        bool shown = IsShown(entry.Id);
        Button remove = IconButton(TrashIcon, $"Remove {name}", shown ? "Apply another theme first" : _library.HasBuiltIn(entry.Id) ? "Go back to the built-in version" : "Remove");
        remove.Classes.Add("danger");
        remove.IsEnabled = !shown;
        remove.Click += async (_, _) =>
        {
            if (!await RemoveAsync(entry, name))
            {
                // Cancelled: the dialog took focus away; give it back to the button that opened it.
                remove.Focus(NavigationMethod.Tab);
            }
        };
        return LibraryTile(image, name, detail, notes, ApplyButton(entry.Id, name), edit, export, remove);
    }

    /// <summary>
    /// A theme's own name (vendor names are in Chinese, which still tells themes apart); the id goes on the second line.
    /// Names that are only the vendor's internal number fall back to the id.
    /// </summary>
    private string DisplayName(ThemeEntry entry)
    {
        string name = entry.Theme.Name.Trim();
        if (string.IsNullOrWhiteSpace(name) || name.All(char.IsAsciiDigit))
        {
            return _cloudNames.TryGetValue(entry.Id, out string? vendor) ? vendor : entry.Id;
        }

        return name;
    }

    private Button ApplyButton(string? id, string name)
    {
        bool shown = IsShown(id);
        var button = new Button { IsEnabled = !shown, Height = 34 };
        if (shown)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
            row.Children.Add(Icon(CheckIcon, 14));
            row.Children.Add(new TextBlock { Text = "Applied", VerticalAlignment = VerticalAlignment.Center });
            button.Content = row;
            button.Classes.Add("applied");
        }
        else
        {
            button.Content = "Apply";
            button.Classes.Add("primary");
        }

        AutomationProperties.SetName(button, shown ? $"{name} is on the panel" : $"Apply {name} to the panel");
        button.Click += async (_, _) =>
        {
            button.IsEnabled = false;
            string? error = await _app.ChangeSettingsAsync(s =>
            {
                s.Page = id is null ? "data" : "theme";
                if (id is not null)
                {
                    s.Theme = id;
                }
            });
            Report(error);
            if (error is not null)
            {
                button.IsEnabled = true;
            }
        };
        return button;
    }

    private static Button IconButton(string data, string name, string tip)
    {
        var b = new Button { Classes = { "icon" }, Content = Icon(data, 16) };
        AutomationProperties.SetName(b, name);
        ToolTip.SetTip(b, tip);
        return b;
    }

    private static Viewbox Icon(string data, double size) => new()
    {
        Width = size,
        Height = size,
        Child = new Canvas
        {
            Width = 24,
            Height = 24,
            Children = { new Avalonia.Controls.Shapes.Path { Data = Geometry.Parse(data), Classes = { "icon" } } },
        },
    };

    private Border LibraryTile(Control image, string title, string detail, List<string> notes, Button apply, Button? edit, Button? export, Button? remove)
    {
        var stack = new StackPanel { Spacing = 3 };
        stack.Children.Add(new Border { Classes = { "shot" }, Child = image, Margin = new Thickness(0, 0, 0, 10) });
        var titleBlock = new TextBlock { Text = title, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
        ToolTip.SetTip(titleBlock, title);
        stack.Children.Add(titleBlock);
        stack.Children.Add(new TextBlock { Text = detail, Classes = { "muted", "small" }, TextTrimming = TextTrimming.CharacterEllipsis });
        if (notes.Count > 0)
        {
            var note = new TextBlock
            {
                Text = notes.Count == 1 ? notes[0] : $"{notes.Count} import notes, hover to read",
                Classes = { "small" },
                Foreground = Ui.Brush(this, "LbWarn"),
                TextTrimming = TextTrimming.CharacterEllipsis,
            };
            ToolTip.SetTip(note, string.Join(Environment.NewLine, notes));
            stack.Children.Add(note);
        }

        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,Auto,*,Auto,Auto"), Margin = new Thickness(0, 12, 0, 0) };
        row.Children.Add(apply);
        if (edit is not null)
        {
            edit.Margin = new Thickness(8, 0, 0, 0);
            Grid.SetColumn(edit, 1);
            row.Children.Add(edit);
        }

        if (export is not null)
        {
            Grid.SetColumn(export, 3);
            row.Children.Add(export);
        }

        if (remove is not null)
        {
            remove.Margin = new Thickness(4, 0, 0, 0);
            Grid.SetColumn(remove, 4);
            row.Children.Add(remove);
        }

        stack.Children.Add(row);
        return new Border { Classes = { "card", "tile" }, Padding = new Thickness(14), Margin = new Thickness(0), Child = stack };
    }

    /// <summary>The theme's own preview picture, or one drawn with the panel renderer when it has none.</summary>
    private RatioBox Preview(ThemeEntry entry)
    {
        Bitmap? bitmap = null;
        try
        {
            if (File.Exists(entry.PreviewPath))
            {
                // Close the file at once: an open handle blocks removing or re-importing the theme.
                using FileStream file = File.OpenRead(entry.PreviewPath);
                bitmap = Bitmap.DecodeToWidth(file, entry.Theme.IsPortrait ? 300 : 960);
            }
            else
            {
                bitmap = Render(entry);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException)
        {
            bitmap = null;
        }

        if (bitmap is null)
        {
            return new RatioBox { Child = new Border { Background = Ui.Brush(this, "LbSurfaceAlt") } };
        }

        _libraryBitmaps.Add(bitmap);
        return Picture(bitmap, bitmap.PixelSize.Height > bitmap.PixelSize.Width);
    }

    /// <summary>A panel picture at the panel's proportions, filling the tile width. Tall themes turn as on the panel.</summary>
    private static RatioBox Picture(Bitmap bitmap, bool portrait)
    {
        var image = new Image { Source = bitmap, Stretch = Stretch.UniformToFill };
        RenderOptions.SetBitmapInterpolationMode(image, BitmapInterpolationMode.HighQuality);
        Control child = portrait
            ? new LayoutTransformControl { LayoutTransform = new RotateTransform(90), Child = image }
            : image;
        return new RatioBox { Child = child, Classes = { "fadein" } };
    }

    private static Bitmap? Render(ThemeEntry entry)
    {
        // Same renderer as the agent, without video (the first frame needs a decoder) and with empty data.
        using var surface = new SKBitmap(960, 231, SKColorType.Bgra8888, SKAlphaType.Premul);
        using (var canvas = new SKCanvas(surface))
        using (var renderer = new ThemeRenderer(entry.Theme, entry.AssetDirectory))
        {
            canvas.Clear(SKColors.Black);
            ThemeRenderer.ApplyOrientation(canvas, entry.Theme, 960, 231);
            renderer.Draw(canvas, new AppState(), DateTimeOffset.Now);
        }

        using SKData png = surface.Encode(SKEncodedImageFormat.Png, 90);
        using Stream stream = png.AsStream();
        return new Bitmap(stream);
    }

    private async Task ImportFileAsync()
    {
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage || _busy)
        {
            return;
        }

        IReadOnlyList<IStorageFile> files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "Import theme",
            AllowMultiple = true,
            FileTypeFilter = [new FilePickerFileType("Themes") { Patterns = ["*.ht", "*.lbtheme"] }],
        });
        if (files.Count == 0)
        {
            return;
        }

        _busy = true;
        var done = new List<string>();
        var failed = new List<string>();
        foreach (IStorageFile file in files)
        {
            string? path = file.TryGetLocalPath();
            if (path is null)
            {
                failed.Add($"{file.Name}: not a local file");
                continue;
            }

            try
            {
                ThemeEntry entry = await Task.Run(() => Path.GetExtension(path).Equals(".lbtheme", StringComparison.OrdinalIgnoreCase)
                    ? _library.ImportLbTheme(path, ThemeLibrary.SafeId(Path.GetFileNameWithoutExtension(path)))
                    : _library.ImportHt(File.ReadAllBytes(path)));
                done.Add(entry.Id);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException or ArgumentException or NotSupportedException or OverflowException or InvalidOperationException)
            {
                failed.Add($"{file.Name}: {ex.Message}");
            }
        }

        _busy = false;
        RefreshLibrary();
        await ReloadIfShownAsync(done);
        Report(failed.Count == 0 ? null : "Could not import " + string.Join("; ", failed));
        if (done.Count > 0)
        {
            LibraryNote.Text = $"Imported {string.Join(", ", done)}.";
        }
    }

    /// <summary>Re-importing the theme on the panel replaces its files; ask the agent to load them again.</summary>
    private async Task ReloadIfShownAsync(IEnumerable<string> ids)
    {
        if (ids.Any(IsShown) && _app.Client.Connected)
        {
            try
            {
                await _app.Client.RequestAsync(IpcCommands.ReloadTheme);
            }
            catch (Exception ex) when (ex is IOException or TimeoutException or InvalidOperationException)
            {
                Report("Imported, but the agent did not reload it: " + ex.Message);
            }
        }
    }

    private async Task ExportAsync(ThemeEntry entry, string name)
    {
        if (TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage)
        {
            return;
        }

        IStorageFile? file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = $"Export {name}",
            SuggestedFileName = entry.Id + ".lbtheme",
            DefaultExtension = "lbtheme",
            FileTypeChoices = [new FilePickerFileType("Leopard Bar theme") { Patterns = ["*.lbtheme"] }],
        });
        string? path = file?.TryGetLocalPath();
        if (path is null)
        {
            return;
        }

        try
        {
            await Task.Run(() => ThemeLibrary.Export(entry, path));
            LibraryNote.Text = $"Exported {name} to {path}.";
            Report(null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Report("Could not export: " + ex.Message);
        }
    }

    /// <summary>Asks, then deletes the theme folder. Returns false when nothing was removed.</summary>
    private async Task<bool> RemoveAsync(ThemeEntry entry, string name)
    {
        if (IsShown(entry.Id))
        {
            return false;
        }

        bool sure = await ConfirmAsync($"Remove {name}?",
            "This deletes the theme folder and its pictures and videos from this PC. Export it first if you want to keep a copy.",
            "Remove");
        if (!sure)
        {
            return false;
        }

        try
        {
            Directory.Delete(entry.Directory, recursive: true);
            LibraryNote.Text = $"Removed {name}.";
            Report(null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Report("Could not remove: " + ex.Message);
        }

        RefreshLibrary();
        return true;
    }

    private async Task<bool> ConfirmAsync(string title, string message, string action)
    {
        if (TopLevel.GetTopLevel(this) is not Window owner)
        {
            return false;
        }

        var dialog = new Window
        {
            Title = title,
            Width = 440,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false,
        };
        var yes = new Button { Content = action, Classes = { "danger-fill" } };
        var no = new Button { Content = "Cancel", IsCancel = true, IsDefault = true };
        yes.Click += (_, _) => dialog.Close(true);
        no.Click += (_, _) => dialog.Close(false);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 8, 0, 0) };
        buttons.Children.Add(no);
        buttons.Children.Add(yes);
        var body = new StackPanel { Margin = new Thickness(24), Spacing = 10 };
        body.Children.Add(new TextBlock { Text = title, FontSize = 18, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap });
        body.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, Classes = { "muted" } });
        body.Children.Add(buttons);
        dialog.Content = body;

        // Start on the safe answer, so Enter right away cancels.
        dialog.Opened += (_, _) => no.Focus(NavigationMethod.Tab);
        return await dialog.ShowDialog<bool>(owner);
    }

    private async Task LoadCloudAsync(bool refresh)
    {
        if (LoadCloud.Classes.Contains("spinning"))
        {
            return;
        }

        bool hadFocus = LoadCloud.IsFocused;
        LoadCloud.IsEnabled = false;
        LoadCloud.Classes.Add("spinning");
        Task minimum = Task.Delay(650);

        // Show the saved list at once, even an old one; the vendor's server can take many seconds to answer.
        if (_cloud is null && await CloudThemeStore.CachedAsync(_closing.Token) is { } saved)
        {
            _cloud = saved;
            ShowCloud();
            if (CloudThemeStore.CacheIsFresh && !refresh)
            {
                await minimum;
                LoadCloud.IsEnabled = true;
                LoadCloud.Classes.Remove("spinning");
                return;
            }

            refresh = true;
        }

        string shownNote = CloudNote.Text ?? string.Empty;
        CloudNote.Text = _cloud is null ? "Loading the list from the vendor..." : "Checking the vendor for new themes...";
        try
        {
            _cloud = await _store.ListAsync(refresh, _closing.Token);

            // A cached list answers at once; let the refresh icon turn once so the press shows.
            await minimum;
            Report(null);
            ShowCloud();
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidDataException or System.Text.Json.JsonException or TaskCanceledException)
        {
            CloudNote.Text = shownNote;
            Report(_cloud is null
                ? "Could not load the vendor collection. The vendor's server did not answer in time; press refresh to try again."
                : "Showing the saved list: the vendor's server did not answer in time. Press refresh to try again.");
        }
        finally
        {
            LoadCloud.IsEnabled = true;
            LoadCloud.Classes.Remove("spinning");

            // A refresh pressed from the keyboard lost focus while the button was disabled; give it back.
            if (hadFocus)
            {
                LoadCloud.Focus(NavigationMethod.Tab);
            }
        }
    }

    private void ShowCloud()
    {
        if (_cloud is null)
        {
            CloudNote.Text = "Free themes published by the panel's vendor. The list is read from their public catalogue.";
            return;
        }

        foreach (Bitmap b in _cloudBitmaps)
        {
            b.Dispose();
        }

        _cloudBitmaps.Clear();
        Cloud.Children.Clear();
        IEnumerable<CloudTheme> list = CloudFilter.SelectedIndex switch
        {
            0 => _cloud.Where(t => t.Width > t.Height),
            1 => _cloud.Where(t => t.Height > t.Width),
            _ => _cloud,
        };
        string query = (CloudSearch.Text ?? string.Empty).Trim();
        if (query.Length > 0)
        {
            list = list.Where(t => t.ThemeId.Contains(query, StringComparison.OrdinalIgnoreCase) || t.Name.Contains(query, StringComparison.OrdinalIgnoreCase));
        }

        var shown = list.ToList();
        var have = new HashSet<string>(_library.List().Select(e => e.Id), StringComparer.Ordinal);
        CloudNote.Text = shown.Count == 0 && query.Length > 0
            ? $"No theme matches \"{query}\". Try part of the Chinese name or the last four letters of an id."
            : $"{shown.Count} of {_cloud.Count} themes, newest first.";
        var cards = new List<(CloudTheme Theme, Border Slot)>();
        foreach (CloudTheme theme in shown)
        {
            var slot = new Border { Background = Ui.Brush(this, "LbSurfaceAlt") };
            bool inLibrary = have.Contains(ThemeLibrary.SafeId(theme.ThemeId));
            Cloud.Children.Add(CloudTile(theme, slot, inLibrary));
            cards.Add((theme, slot));
        }

        _ = LoadCoversAsync(cards);
    }

    /// <summary>
    /// A collection tile: the cover is the content. A round download button rests on the cover's top right corner and
    /// shows on hover or keyboard focus; themes already added show a quiet check instead.
    /// </summary>
    private Border CloudTile(CloudTheme theme, Border slot, bool inLibrary)
    {
        string name = string.IsNullOrWhiteSpace(theme.Name) ? theme.ThemeId : theme.Name.Trim();
        var shot = new Grid();
        shot.Children.Add(new RatioBox { Child = slot });
        Control badge;
        if (inLibrary)
        {
            var check = new Border { Classes = { "badge" }, Child = Icon(CheckIcon, 14) };
            ToolTip.SetTip(check, "In your themes");
            AutomationProperties.SetName(check, $"{name} is in your themes");
            badge = check;
        }
        else
        {
            var add = new Button { Classes = { "overlay" }, Content = Icon(DownloadIcon, 16) };
            ToolTip.SetTip(add, "Add to your themes");
            AutomationProperties.SetName(add, $"Download {name} to your themes");
            add.Click += async (_, _) => await AddFromCloudAsync(theme, add);
            badge = add;
        }

        badge.HorizontalAlignment = HorizontalAlignment.Right;
        badge.VerticalAlignment = VerticalAlignment.Top;
        badge.Margin = new Thickness(8);
        shot.Children.Add(badge);

        var stack = new StackPanel { Spacing = 2 };
        stack.Children.Add(new Border { Classes = { "shot" }, Child = shot, Margin = new Thickness(0, 0, 0, 10) });
        var title = new TextBlock { Text = name, FontWeight = FontWeight.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis };
        ToolTip.SetTip(title, name);
        stack.Children.Add(title);
        string when = theme.UpdatedAt == default ? string.Empty : $", {theme.UpdatedAt.LocalDateTime.ToString("d MMM yyyy", CultureInfo.InvariantCulture)}";
        stack.Children.Add(new TextBlock
        {
            Text = $"{theme.ThemeId}{(theme.Height > theme.Width ? ", tall" : string.Empty)}{when}",
            Classes = { "muted", "small" },
            TextTrimming = TextTrimming.CharacterEllipsis,
        });
        return new Border { Classes = { "card", "tile", "cloud" }, Padding = new Thickness(10, 10, 10, 12), Margin = new Thickness(0), Child = stack };
    }

    private async Task LoadCoversAsync(List<(CloudTheme Theme, Border Slot)> cards)
    {
        // Covers are small (480 by 116) and cached on disk; four at a time keeps the list responsive.
        using var gate = new SemaphoreSlim(4);
        await Task.WhenAll(cards.Select(async card =>
        {
            await gate.WaitAsync(_closing.Token).ConfigureAwait(false);
            try
            {
                byte[]? bytes = await _store.CoverAsync(card.Theme, _closing.Token).ConfigureAwait(false);
                if (bytes is null)
                {
                    return;
                }

                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    using var stream = new MemoryStream(bytes);
                    var bitmap = new Bitmap(stream);
                    _cloudBitmaps.Add(bitmap);
                    card.Slot.Child = Picture(bitmap, card.Theme.Height > card.Theme.Width);
                    card.Slot.Background = null;
                });
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException or ArgumentException)
            {
                // Leave the empty slot.
            }
            finally
            {
                gate.Release();
            }
        })).ConfigureAwait(false);
    }

    private async Task AddFromCloudAsync(CloudTheme theme, Button button)
    {
        button.IsEnabled = false;
        button.Classes.Add("busy");
        ToolTip.SetTip(button, "Downloading...");
        try
        {
            string path = await _store.DownloadAsync(theme, cancel: _closing.Token);
            ToolTip.SetTip(button, "Importing...");
            string? vendorName = string.IsNullOrWhiteSpace(theme.Name) ? null : theme.Name.Trim();
            ThemeEntry entry = await Task.Run(() => _library.ImportHt(File.ReadAllBytes(path), vendorName));
            Report(null);
            RefreshLibrary();

            // The button turns into a check: move focus on to the next theme that can still be added.
            Control next = Cloud.GetVisualDescendants().OfType<Button>().SkipWhile(b => !ReferenceEquals(b, button)).Skip(1)
                .FirstOrDefault(b => b.IsEnabled) ?? LoadCloud;
            await ReloadIfShownAsync([entry.Id]);
            if (button.Parent is Grid shot)
            {
                var check = new Border { Classes = { "badge" }, Child = Icon(CheckIcon, 14), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(8) };
                ToolTip.SetTip(check, "In your themes");
                shot.Children.Remove(button);
                shot.Children.Add(check);
            }

            next.Focus(NavigationMethod.Tab);
            CloudNote.Text = $"Added {entry.Id}. Find it under Your themes.";
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidDataException or System.Text.Json.JsonException or TaskCanceledException or ArgumentException or OverflowException or InvalidOperationException)
        {
            button.Classes.Remove("busy");
            button.IsEnabled = true;
            ToolTip.SetTip(button, "Add to your themes");
            Report($"Could not add {theme.ThemeId}: {ex.Message}");
        }
    }

    private void Report(string? error)
    {
        ErrorText.Text = error;
        ErrorText.IsVisible = !string.IsNullOrEmpty(error);
    }
}
