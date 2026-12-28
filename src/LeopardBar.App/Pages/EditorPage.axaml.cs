using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using LeopardBar.App.Editor;
using LeopardBar.Core.Editor;
using LeopardBar.Core.Ipc;
using LeopardBar.Core.State;
using LeopardBar.Core.Themes;
using LeopardBar.Render.Themes;
using LeopardBar.Sources.Video;

namespace LeopardBar.App.Pages;

/// <summary>
/// The drag and drop theme editor. The preview is drawn by the panel renderer into a panel-oriented bitmap (what the
/// agent sends, see <see cref="EditorPreview"/>), with live data from the agent's <c>state</c> command once a second.
/// Saving writes the library folder; Apply also shows the theme on the panel.
/// </summary>
public sealed partial class EditorPage : UserControl, IPage, IDisposable
{
    private readonly AppServices _app;
    private readonly ThemeLibrary _library = ThemeLibrary.Default;
    private readonly PropertyPanel _props;
    private readonly DispatcherTimer _statePoll;
    private readonly DispatcherTimer _tick;
    private readonly List<string> _addedAssets = [];
    private readonly List<double> _frameMs = [];
    private readonly Stopwatch _fpsWatch = Stopwatch.StartNew();
    private ThemeEntry? _entry;
    private ThemeDocument? _doc;
    private EditorPreview? _preview;
    private AppState _state = new();
    private string _listSignature = string.Empty;
    private string _propsSignature = string.Empty;
    private bool _syncingList;
    private bool _statePolling;
    private bool _shown;
    private bool _fit = true;
    private int _framesSinceFps;

    public EditorPage(AppServices app)
    {
        _app = app;
        InitializeComponent();
        _props = new PropertyPanel(PropHost)
        {
            State = () => _state,
            PickMedia = PickMediaAsync,
            AssetPath = name => Path.Combine(_entry?.AssetDirectory ?? string.Empty, name),
        };
        Canvas.State = () => _state;
        Canvas.StatusChanged += s => StatusText.Text = s;
        Canvas.FrameDrawn += OnFrameDrawn;
        Canvas.LayerActivated += _ => Dispatcher.UIThread.Post(() => PropHost.Children.OfType<Grid>().SelectMany(g => g.Children).OfType<TextBox>().FirstOrDefault()?.Focus());
        Canvas.KeyDown += OnCanvasKey;

        ThemeList.SelectionChanged += async (_, _) =>
        {
            if (_fillingThemeList || ThemeList.SelectedItem is not ListBoxItem { Tag: string id })
            {
                return;
            }

            ((Flyout)ThemeMenu.Flyout!).Hide();
            if (id != _entry?.Id)
            {
                await OpenAsync(id);
            }
        };
        ThemeMenu.Flyout!.Opened += (_, _) => RefreshPicker();
        ThemeName.TextChanged += (_, _) =>
        {
            if (!_settingName && _doc is not null && ThemeName.Text is { } name && name != _doc.Theme.Name)
            {
                _doc.Edit("Rename theme", t => t.Name = name, "theme:name");
            }
        };
        NewButton.Click += async (_, _) => await NewThemeAsync();
        EmptyNewButton.Click += async (_, _) => await NewThemeAsync();
        SaveButton.Click += async (_, _) => await SaveAsync();
        ApplyButton.Click += async (_, _) => await ApplyAsync();
        SaveCopyItem.Click += async (_, _) => await SaveCopyAsync();
        ExportItem.Click += async (_, _) => await ExportAsync();
        RevertItem.Click += async (_, _) =>
        {
            if (_entry is not null && _doc is { IsDirty: true } && await ConfirmAsync("Discard changes?", "The theme goes back to how it was last saved.", "Discard"))
            {
                string id = _entry.Id;
                _doc = null;
                await OpenAsync(id);
            }
        };
        UndoButton.Click += (_, _) => _doc?.Undo();
        RedoButton.Click += (_, _) => _doc?.Redo();
        DuplicateButton.Click += (_, _) => Duplicate();
        DeleteButton.Click += (_, _) => Delete();
        GroupButton.Click += (_, _) => Group();
        UngroupButton.Click += (_, _) => Ungroup();
        foreach (MenuItem item in ((MenuFlyout)AddButton.Flyout!).Items.OfType<MenuItem>())
        {
            item.Click += async (_, _) => await AddLayerAsync((string)item.Tag!);
        }

        foreach (MenuItem item in ((MenuFlyout)AlignButton.Flyout!).Items.OfType<MenuItem>())
        {
            item.Click += (_, _) => Align(Enum.Parse<AlignMode>((string)item.Tag!));
        }

        foreach (MenuItem item in ((MenuFlyout)OrderButton.Flyout!).Items.OfType<MenuItem>())
        {
            item.Click += (_, _) => Order(Enum.Parse<OrderMove>((string)item.Tag!));
        }

        SnapSwitch.IsCheckedChanged += (_, _) => Canvas.Snap = SnapSwitch.IsChecked == true;
        ZoomBox.SelectionChanged += (_, _) => ApplyZoom();
        CanvasFrame.SizeChanged += (_, _) => ApplyZoom();
        LayerList.SelectionChanged += OnListSelection;
        LayerList.KeyDown += (_, e) =>
        {
            if (e.Key == Key.Delete && _doc is { Selection.Count: > 0 })
            {
                Delete();
                e.Handled = true;
            }
        };
        AddHandler(KeyDownEvent, OnPageKey, RoutingStrategies.Tunnel);

        _statePoll = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _statePoll.Tick += async (_, _) => await PollStateAsync();

        // Clocks, media progress and video need frames without edits: 30 fps for video, otherwise each second.
        _tick = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _tick.Tick += (_, _) => Canvas.RequestFrame();
        UpdateCommands();
    }

    public Control View => this;

    public void OnStatus(AgentStatus status)
    {
    }

    public void OnShown()
    {
        _shown = true;
        if (_entry is not null && !File.Exists(Path.Combine(_entry.Directory, ThemeLibrary.ThemeFile)))
        {
            // Removed from the library (Themes page or Explorer) while it was open here.
            string gone = DisplayName(_doc?.Theme ?? _entry.Theme, _entry.Id);
            CloseDocument();
            Report($"{gone} was removed from your themes, so it was closed here.");
        }

        RefreshPicker();
        _statePoll.Start();
        _ = PollStateAsync();
        UpdateTick();
        Canvas.RequestFrame();
    }

    public void OnHidden()
    {
        _shown = false;
        _videoLoop = false;
        _statePoll.Stop();
        _tick.Stop();
    }

    public void Dispose()
    {
        _statePoll.Stop();
        _tick.Stop();
        Canvas.Attach(null, null);
        Canvas.Dispose();
        CleanUpAssets(saved: _entry is null ? null : _library.TryLoad(_entry.Id)?.Theme);
        _preview?.Dispose();
    }

    /// <summary>Back to the empty state: no theme open.</summary>
    private void CloseDocument()
    {
        if (_doc is not null)
        {
            _doc.Changed -= OnDocChanged;
        }

        _doc = null;
        _entry = null;
        _addedAssets.Clear();
        Canvas.Attach(null, null);
        _preview?.Dispose();
        _preview = null;
        LayerList.Items.Clear();
        _props.Build(null);
        _listSignature = "<unset>";
        _propsSignature = "<unset>";
        CanvasFrame.IsVisible = false;
        Workbench.IsVisible = false;
        EmptyState.IsVisible = true;
        ThemeTitle.Text = "No theme open";
        ShowName();
        DirtyDot.IsVisible = false;
        StatusText.Text = string.Empty;
        FpsText.Text = string.Empty;
        UpdateCommands();
        UpdateTick();
        RefreshPicker();
    }

    /// <summary>True when the theme has unsaved changes (the window asks before closing).</summary>
    public bool HasUnsavedChanges => _doc?.IsDirty == true;

    /// <summary>Asks whether to save unsaved changes. Returns false when the user cancelled.</summary>
    public async Task<bool> ConfirmLeaveAsync()
    {
        if (_doc is not { IsDirty: true } || _entry is null)
        {
            return true;
        }

        int answer = await AskAsync($"Save changes to {DisplayName(_doc.Theme, _entry.Id)}?",
            "Your edits are not saved yet.", ["Save", "Don't save", "Cancel"]);
        return answer switch
        {
            0 => await SaveAsync(),
            1 => true,
            _ => false,
        };
    }

    // ---------------------------------------------------------------- opening

    private bool _fillingThemeList;
    private bool _settingName;

    /// <summary>Fills the theme list behind the arrow (read when it opens, so it always matches the library).</summary>
    private void RefreshPicker()
    {
        string? current = _entry?.Id;
        _fillingThemeList = true;
        ThemeList.Items.Clear();
        try
        {
            foreach (ThemeEntry e in _library.List())
            {
                var row = new StackPanel { Spacing = 1 };
                row.Children.Add(new TextBlock { Text = DisplayName(e.Theme, e.Id), TextTrimming = TextTrimming.CharacterEllipsis });
                row.Children.Add(new TextBlock { Text = e.Id, Classes = { "muted", "small" }, TextTrimming = TextTrimming.CharacterEllipsis });
                var item = new ListBoxItem { Content = row, Tag = e.Id, IsSelected = e.Id == current };
                AutomationProperties.SetName(item, DisplayName(e.Theme, e.Id));
                ThemeList.Items.Add(item);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            Report("Could not read the theme folder: " + ex.Message);
        }
        finally
        {
            _fillingThemeList = false;
        }
    }

    /// <summary>Shows the open theme's name in the name box, unless the user is typing in it.</summary>
    private void ShowName()
    {
        string name = _doc is null ? string.Empty : _doc.Theme.Name;
        ThemeName.IsReadOnly = _doc is null;
        if (ThemeName.IsFocused && _doc is not null)
        {
            return;
        }

        _settingName = true;
        ThemeName.Text = name;
        _settingName = false;
    }

    public static string DisplayName(LbTheme theme, string id)
    {
        ArgumentNullException.ThrowIfNull(theme);
        string name = theme.Name;
        return string.IsNullOrWhiteSpace(name) || name.All(char.IsAsciiDigit) ? id : name;
    }

    /// <summary>Opens a library theme (asks about unsaved changes first).</summary>
    public async Task OpenAsync(string id)
    {
        if (_doc is not null && !await ConfirmLeaveAsync())
        {
            return;
        }

        ThemeEntry? entry;
        try
        {
            entry = _library.TryLoad(id);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            Report($"Could not open {id}: {ex.Message}");
            return;
        }

        if (entry is null)
        {
            Report($"Theme {id} is not in the library any more.");
            return;
        }

        CleanUpAssets(saved: _entry is null ? null : _library.TryLoad(_entry.Id)?.Theme);
        _entry = entry;
        if (_doc is not null)
        {
            _doc.Changed -= OnDocChanged;
        }

        _doc = new ThemeDocument(entry.Theme);
        _doc.Changed += OnDocChanged;
        PanelDetails? panel = _app.Client.LastStatus?.Panel;
        _preview?.Dispose();
        _preview = new EditorPreview(panel?.Width is > 0 ? Math.Max(panel.Width, panel.Height) : 1920,
            panel?.Height is > 0 ? Math.Min(panel.Width, panel.Height) : 462, panel?.Angle ?? 270);
        _preview.Load(_doc.Theme, entry.AssetDirectory, path => VideoPlayer.Open(path, preferHardware: true, maxFps: 30));
        _preview.ShowMusicLayers = true;
        Canvas.Attach(_doc, _preview);
        _listSignature = "<unset>";
        _propsSignature = "<unset>";
        EmptyState.IsVisible = false;
        Workbench.IsVisible = true;
        CanvasFrame.IsVisible = true;
        Report(entry.Theme.Origin?.Warnings is { Count: > 0 } w ? "Import notes: " + string.Join(" ", w) : null);
        RefreshPicker();
        OnDocChanged();
        ApplyZoom();
        UpdateTick();
        Canvas.Focus();
    }

    private async Task NewThemeAsync()
    {
        if (_doc is not null && !await ConfirmLeaveAsync())
        {
            return;
        }

        var theme = new LbTheme { Name = "My theme", Background = new ThemeBackground { Color = "#000000FF" } };
        string id = _library.UniqueId("my-theme");
        try
        {
            _library.Save(id, theme, new Dictionary<string, byte[]>(), null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Report("Could not create the theme: " + ex.Message);
            return;
        }

        _doc = null;
        await OpenAsync(id);
    }

    // ---------------------------------------------------------------- document changes

    private void OnDocChanged()
    {
        if (_doc is null)
        {
            return;
        }

        Canvas.RequestFrame();
        UpdateCommands();
        DirtyDot.IsVisible = _doc.IsDirty;
        ThemeTitle.Text = _entry!.Id;
        ShowName();

        string listSig = string.Join('|', LayerTree.Walk(_doc.Theme).Select(s => $"{s.Depth}:{s.Layer.Id}:{s.Layer.Label}:{s.Layer.Visible}:{s.Layer.Type}")) + $"|bg:{_doc.Theme.Background.Color}:{_doc.Theme.Background.Media}";
        if (listSig != _listSignature)
        {
            _listSignature = listSig;
            RebuildList();
        }
        else
        {
            SyncListSelection();
        }

        // Properties are rebuilt when the selection or the tree changes (undo can do both); otherwise refreshed in place.
        // Only structure, not names or visibility: typing a layer name must not rebuild the box being typed in.
        string structure = string.Join('|', LayerTree.Walk(_doc.Theme).Select(s => $"{s.Depth}:{s.Layer.Id}:{s.Layer.Type}"));
        string propSig = string.Join(',', _doc.Selection) + "#" + structure + "#" + PropertyPanel.Shape(_doc) + "#" + RuntimeHelpersId(_doc.Theme);
        if (propSig != _propsSignature)
        {
            _propsSignature = propSig;
            _props.Build(_doc);
        }
        else if (!_doc.InGesture || Canvas.Dragging)
        {
            _props.Refresh();
        }

        UpdateTick();
    }

    private static int RuntimeHelpersId(object o) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(o);

    private void UpdateCommands()
    {
        bool open = _doc is not null;
        bool any = _doc?.Selection.Count > 0;
        UndoButton.IsEnabled = _doc?.CanUndo == true;
        RedoButton.IsEnabled = _doc?.CanRedo == true;
        ToolTip.SetTip(UndoButton, _doc?.UndoLabel is { } u ? $"Undo {u.ToLowerInvariant()} (Ctrl+Z)" : "Undo (Ctrl+Z)");
        ToolTip.SetTip(RedoButton, _doc?.RedoLabel is { } r ? $"Redo {r.ToLowerInvariant()} (Ctrl+Y)" : "Redo (Ctrl+Y)");
        AddButton.IsEnabled = open;
        DuplicateButton.IsEnabled = any;
        DeleteButton.IsEnabled = any;
        AlignButton.IsEnabled = any;
        OrderButton.IsEnabled = any;
        GroupButton.IsEnabled = _doc?.Selection.Count > 1;
        UngroupButton.IsEnabled = _doc is not null && LayerTree.Roots(_doc.Theme, _doc.Selection).Any(l => l.Type == LayerType.Group);
        SaveButton.IsEnabled = _doc?.IsDirty == true;
        ApplyButton.IsEnabled = open;
        MoreButton.IsEnabled = open;
        SnapSwitch.IsEnabled = open;
        ZoomBox.IsEnabled = open;
    }

    private void UpdateTick()
    {
        ThemeRenderer? r = _preview?.Renderer;
        bool moving = r is { HasVideo: true } or { HasMotion: true };
        bool ticking = r is not null && (r.HasClock || r.HasMedia || r.HasSparkline);

        // Video: drawn on the screen's own animation frames at the panel's video rate (a dispatcher timer at 33 ms
        // drifted to about 24 fps). Clocks and graphs: a timer is enough.
        if (moving && _shown)
        {
            StartVideoLoop();
        }
        else
        {
            _videoLoop = false;
        }

        _tick.Interval = TimeSpan.FromMilliseconds(r?.HasSparkline == true ? 500 : 1000);
        bool run = _shown && !moving && ticking;
        if (run && !_tick.IsEnabled)
        {
            _tick.Start();
        }
        else if (!run && _tick.IsEnabled)
        {
            _tick.Stop();
        }
    }

    /// <summary>The agent plays theme videos at 30 fps (VideoPlayer, capped by the max frame rate setting).</summary>
    private const double VideoFps = 30;
    private bool _videoLoop;
    private TimeSpan _lastVideoFrame;

    private void StartVideoLoop()
    {
        if (_videoLoop || TopLevel.GetTopLevel(this) is not { } top)
        {
            return;
        }

        _videoLoop = true;
        _lastVideoFrame = TimeSpan.Zero;
        double fps = Math.Min(VideoFps, _app.Client.LastStatus?.Settings.MaxFps ?? VideoFps);
        TimeSpan period = TimeSpan.FromSeconds(1 / fps);
        void Frame(TimeSpan now)
        {
            if (!_videoLoop)
            {
                return;
            }

            // Draw when a video frame is due; the 3 ms slack keeps a 30 fps beat on 60, 120 or 144 Hz screens.
            if (now - _lastVideoFrame >= period - TimeSpan.FromMilliseconds(3))
            {
                _lastVideoFrame = now;
                if (!Canvas.Dragging)
                {
                    Canvas.DrawNow();
                }
            }

            top.RequestAnimationFrame(Frame);
        }

        top.RequestAnimationFrame(Frame);
    }

    private void OnFrameDrawn(double ms)
    {
        _frameMs.Add(ms);
        _framesSinceFps++;
        if (_fpsWatch.Elapsed.TotalSeconds >= 1)
        {
            double fps = _framesSinceFps / _fpsWatch.Elapsed.TotalSeconds;
            _frameMs.Sort();
            double p50 = _frameMs.Count == 0 ? 0 : _frameMs[_frameMs.Count / 2];
            FpsText.Text = Canvas.Dragging || fps > 5
                ? string.Create(CultureInfo.InvariantCulture, $"Preview {fps:0} fps, {p50:0.0} ms a frame")
                : string.Create(CultureInfo.InvariantCulture, $"Preview {p50:0.0} ms a frame");
            _frameMs.Clear();
            _framesSinceFps = 0;
            _fpsWatch.Restart();
        }
    }

    private async Task PollStateAsync()
    {
        if (_statePolling || !_app.Client.Connected)
        {
            return;
        }

        _statePolling = true;
        try
        {
            IpcMessage reply = await _app.Client.RequestAsync(IpcCommands.State);
            if (reply.State is { } s)
            {
                AppState next = s.ToState();
                if (next != _state)
                {
                    _state = next;
                    Canvas.RequestFrame();
                    if (_doc is not null && !Canvas.Dragging)
                    {
                        _props.Refresh();
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or InvalidOperationException)
        {
            // Next tick.
        }
        finally
        {
            _statePolling = false;
        }
    }

    // ---------------------------------------------------------------- layer list

    private void RebuildList()
    {
        _syncingList = true;
        LayerList.Items.Clear();
        if (_doc is not null)
        {
            AddRows(_doc.Theme.Layers, 0);
            LayerList.Items.Add(BackgroundRow(_doc.Theme));
        }

        _syncingList = false;
        SyncListSelection();
    }

    private void AddRows(List<ThemeLayer> layers, int depth)
    {
        // Top of the list is the top of the picture: walk each list from its last (topmost) layer.
        for (int i = layers.Count - 1; i >= 0; i--)
        {
            ThemeLayer layer = layers[i];
            string id = layer.Id;
            bool visible = layer.Visible;
            var eye = new Button { Classes = { "eye" }, Content = EyeIcon(visible) };
            ToolTip.SetTip(eye, visible ? "Hide" : "Show");
            AutomationProperties.SetName(eye, $"{(visible ? "Hide" : "Show")} {LayerName(layer)}");
            eye.Click += (_, _) => _doc?.Edit(visible ? "Hide layer" : "Show layer", t =>
            {
                if (LayerTree.Find(t, id) is { } s)
                {
                    s.Layer.Visible = !visible;
                }
            });
            var kind = new TextBlock { Text = PropertyPanel.TypeName(layer.Type), Classes = { "muted", "small" }, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 4, 0) };
            var name = new TextBlock { Text = LayerName(layer), TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center, Opacity = visible ? 1 : 0.45 };
            var row = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,Auto"), Margin = new Thickness(depth * 16, 0, 0, 0) };
            Grid.SetColumn(kind, 1);
            Grid.SetColumn(eye, 2);
            row.Children.Add(name);
            row.Children.Add(kind);
            row.Children.Add(eye);
            var item = new ListBoxItem { Content = row, Tag = id };
            AutomationProperties.SetName(item, $"{LayerName(layer)}, {PropertyPanel.TypeName(layer.Type)}{(layer.Visible ? string.Empty : ", hidden")}");
            LayerList.Items.Add(item);
            if (layer.Type == LayerType.Group && layer.Children is { } children)
            {
                AddRows(children, depth + 1);
            }
        }
    }

    private const string BackgroundTag = "<background>";

    /// <summary>The theme background as the last row (it is drawn under every layer). Picking it shows its properties.</summary>
    private static ListBoxItem BackgroundRow(LbTheme theme)
    {
        string kind = theme.Background.Media is { } m ? (HtImporter.IsVideo(m) ? "Video" : "Picture") : "Color";
        var kindText = new TextBlock { Text = kind, Classes = { "muted", "small" }, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 32, 0) };
        var swatch = new Border
        {
            Width = 14,
            Height = 14,
            CornerRadius = new CornerRadius(3),
            Margin = new Thickness(0, 0, 8, 0),
            VerticalAlignment = VerticalAlignment.Center,
            Background = new SolidColorBrush(Color.TryParse(PropertyPanel.Normalize(theme.Background.Color) is { } hex ? "#" + hex[7..9] + hex[1..7] : "#000000", out Color c) ? c : Colors.Black),
        };
        var row = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto") };
        var name = new TextBlock { Text = "Background", VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(name, 1);
        Grid.SetColumn(kindText, 2);
        row.Children.Add(swatch);
        row.Children.Add(name);
        row.Children.Add(kindText);
        var item = new ListBoxItem { Content = row, Tag = BackgroundTag, Classes = { "background" } };
        AutomationProperties.SetName(item, $"Background, {kind.ToLowerInvariant()}");
        return item;
    }

    private static Viewbox EyeIcon(bool open) => new()
    {
        Width = 15,
        Height = 15,
        Child = new Canvas
        {
            Width = 24,
            Height = 24,
            Children =
            {
                new Avalonia.Controls.Shapes.Path
                {
                    Classes = { "icon", open ? "muted" : "off" },
                    Data = Geometry.Parse(open
                        ? "M2.5 12s3.5-6.5 9.5-6.5S21.5 12 21.5 12s-3.5 6.5-9.5 6.5S2.5 12 2.5 12z M12 15a3 3 0 1 0 0-6 3 3 0 0 0 0 6z"
                        : "M3 3l18 18 M10.6 5.6A9.7 9.7 0 0 1 12 5.5c6 0 9.5 6.5 9.5 6.5a17 17 0 0 1-3 3.8 M6.6 6.6C3.9 8.4 2.5 12 2.5 12s3.5 6.5 9.5 6.5c1.7 0 3.2-.5 4.4-1.2"),
                },
            },
        },
    };

    private static string LayerName(ThemeLayer layer)
    {
        if (!string.IsNullOrWhiteSpace(layer.Label) && !layer.Label.Any(c => c >= 0x2E80))
        {
            return layer.Label;
        }

        return layer.Type switch
        {
            LayerType.Text when !string.IsNullOrWhiteSpace(layer.Text) => layer.Text.Length > 28 ? layer.Text[..28] : layer.Text,
            LayerType.Value or LayerType.Bar or LayerType.Ring or LayerType.Sparkline when layer.Key is not null =>
                DataKeys.Label(layer.Key),
            LayerType.Image or LayerType.Video when layer.Media is not null => layer.Media,
            _ => PropertyPanel.TypeName(layer.Type),
        };
    }

    private void SyncListSelection()
    {
        if (_doc is null)
        {
            return;
        }

        _syncingList = true;
        var wanted = new HashSet<string>(_doc.Selection, StringComparer.Ordinal);
        if (wanted.Count == 0)
        {
            // Nothing picked: the properties show the theme and its background, so mark the background row.
            wanted.Add(BackgroundTag);
        }

        foreach (ListBoxItem item in LayerList.Items.OfType<ListBoxItem>())
        {
            item.IsSelected = wanted.Contains((string)item.Tag!);
        }

        _syncingList = false;
        if (LayerList.Items.OfType<ListBoxItem>().FirstOrDefault(i => i.IsSelected) is { } first)
        {
            LayerList.ScrollIntoView(first);
        }
    }

    private void OnListSelection(object? sender, SelectionChangedEventArgs e)
    {
        if (_syncingList || _doc is null)
        {
            return;
        }

        // Picking the background row (alone or newly) means "edit the theme": clear the layer selection.
        bool background = e.AddedItems.OfType<ListBoxItem>().Any(i => (string?)i.Tag == BackgroundTag);
        _doc.Select(background ? [] : LayerList.Items.OfType<ListBoxItem>().Where(i => i.IsSelected && (string?)i.Tag != BackgroundTag).Select(i => (string)i.Tag!));
        if (background || _doc.Selection.Count == 0)
        {
            SyncListSelection();
        }
    }

    // ---------------------------------------------------------------- commands

    private Vector2 CenterOfView() => _doc is null ? Vector2.Zero : new Vector2(_doc.Theme.Width / 2f, _doc.Theme.Height / 2f);

    private async Task AddLayerAsync(string type)
    {
        if (_doc is null || _entry is null)
        {
            return;
        }

        Vector2 c = CenterOfView();
        var layer = new ThemeLayer { Type = type };
        switch (type)
        {
            case LayerType.Text:
                layer.Text = "Text";
                layer.Font = new ThemeFont { Family = "Bahnschrift", Size = 56 };
                layer.Color = "#FFFFFFFF";
                break;
            case LayerType.Value:
                layer.Key = "cpu.usage";
                layer.Font = new ThemeFont { Family = "Bahnschrift", Size = 64, Bold = true };
                layer.Color = "#FFFFFFFF";
                break;
            case LayerType.Lyric:
                layer.Key = "media.lyric";
                layer.Font = new ThemeFont { Family = "Bahnschrift", Size = 40 };
                layer.Color = "#FFFFFFFF";
                break;
            case LayerType.Bar:
                layer.Key = "cpu.usage";
                (layer.Width, layer.Height) = (420, 22);
                layer.Colors = ["#FFFFFFFF"];
                layer.TrackColor = "#FFFFFF2E";
                layer.Radius = 11;
                break;
            case LayerType.Ring:
                layer.Key = "gpu.usage";
                (layer.Width, layer.Height) = (180, 180);
                layer.Colors = ["#FFFFFFFF"];
                layer.TrackColor = "#FFFFFF2E";
                layer.StrokeWidth = 9;
                break;
            case LayerType.Sparkline:
                layer.Key = "cpu.usage";
                (layer.Width, layer.Height) = (420, 120);
                layer.Color = "#FFFFFFFF";
                layer.Area = true;
                break;
            case LayerType.Shape:
                (layer.Width, layer.Height) = (360, 140);
                layer.Colors = ["#FFFFFF1F"];
                layer.Radius = 18;
                break;
            case LayerType.NowPlaying:
                (layer.Width, layer.Height) = (900, 220);
                layer.NowPlaying = new NowPlayingStyle();
                break;
            case LayerType.Image:
            case LayerType.Video:
                string? asset = await PickMediaAsync(type == LayerType.Video);
                if (asset is null)
                {
                    return;
                }

                layer.Media = asset;
                (layer.Width, layer.Height) = type == LayerType.Video ? (480f, 270f) : (360f, (float?)null);
                break;
        }

        string? above = _doc.Selection.Count == 1 ? _doc.Selection[0] : null;
        _doc.Edit("Add " + PropertyPanel.TypeName(type).ToLowerInvariant(), t =>
        {
            layer.Id = LayerTree.NewId(t, type);
            LayerBox box = _preview!.Renderer!.Measure(layer, _state, DateTimeOffset.Now);
            layer.X = MathF.Round(c.X - (box.Width / 2) + EditorGeometry.AlignOffset(layer, box.Width));
            layer.Y = MathF.Round(c.Y - (box.Height / 2));
            LayerTree.Insert(t, layer, above is not null && LayerTree.Find(t, above) is { Layer.Type: not LayerType.Group } ? above : null);
        });
        _doc.Select([layer.Id]);
        Canvas.Focus();
    }

    /// <summary>Copies a picked file into the theme's assets. Returns its asset name, or null when cancelled.</summary>
    private async Task<string?> PickMediaAsync(bool video)
    {
        if (_entry is null || TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage)
        {
            return null;
        }

        IReadOnlyList<IStorageFile> files = await storage.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = video ? "Add a video" : "Add a picture",
            FileTypeFilter = video
                ? [new FilePickerFileType("Videos") { Patterns = ["*.mp4", "*.mov", "*.webm"] }]
                : [new FilePickerFileType("Pictures") { Patterns = ["*.png", "*.jpg", "*.jpeg", "*.webp", "*.gif", "*.bmp"] }],
        });
        string? path = files.Count == 0 ? null : files[0].TryGetLocalPath();
        if (path is null)
        {
            return null;
        }

        try
        {
            _entry = _library.Editable(_entry);
            string asset = ThemeLibrary.AddAsset(_entry, path);
            _addedAssets.Add(asset);
            return asset;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Report("Could not copy the file into the theme: " + ex.Message);
            return null;
        }
    }

    private void Duplicate()
    {
        if (_doc is not { Selection.Count: > 0 })
        {
            return;
        }

        List<string> ids = [.. _doc.Selection];
        List<string> copies = [];
        _doc.Edit("Duplicate", t => copies = LayerTree.Duplicate(t, ids, 20, 20));
        _doc.Select(copies);
    }

    private void Delete()
    {
        if (_doc is not { Selection.Count: > 0 })
        {
            return;
        }

        List<string> ids = [.. _doc.Selection];
        _doc.Edit("Delete", t => LayerTree.Delete(t, ids));
        _doc.Select([]);
    }

    private void Group()
    {
        if (_doc is not { Selection.Count: > 1 })
        {
            return;
        }

        List<string> ids = [.. _doc.Selection];
        string? group = null;
        _doc.Edit("Group", t => group = LayerTree.Group(t, ids));
        if (group is null)
        {
            Report("Only layers in the same list can be grouped. Ungroup first, or pick layers at one level.");
            return;
        }

        _doc.Select([group]);
    }

    private void Ungroup()
    {
        if (_doc is null)
        {
            return;
        }

        List<string> ids = [.. _doc.Selection];
        List<string> freed = [];
        _doc.Edit("Ungroup", t => freed = LayerTree.Ungroup(t, ids));
        _doc.Select(freed);
    }

    private void Align(AlignMode mode)
    {
        if (_doc is not { Selection.Count: > 0 } || _preview?.Renderer is not { } r)
        {
            return;
        }

        List<ThemeLayer> roots = LayerTree.Roots(_doc.Theme, _doc.Selection);
        List<Bounds> bounds = [.. roots.Select(l => BoundsOf(l, r))];
        Bounds reference = roots.Count == 1
            ? new Bounds(0, 0, _doc.Theme.Width, _doc.Theme.Height)
            : bounds.Aggregate(default(Bounds), (a, b) => a.Union(b));
        List<Vector2> offsets = EditorGeometry.Align(bounds, mode, reference);
        List<string> ids = [.. roots.Select(l => l.Id)];
        _doc.Edit("Align", t =>
        {
            for (int i = 0; i < ids.Count; i++)
            {
                if (LayerTree.Find(t, ids[i]) is { } s)
                {
                    LayerTree.Move(s.Layer, MathF.Round(offsets[i].X), MathF.Round(offsets[i].Y));
                }
            }
        });
    }

    private Bounds BoundsOf(ThemeLayer layer, ThemeRenderer r)
    {
        Bounds b = default;
        foreach (ThemeLayer leaf in LayerTree.Leaves(layer))
        {
            b = b.Union(EditorGeometry.Aabb(leaf, r.Measure(leaf, _state, DateTimeOffset.Now)));
        }

        return b;
    }

    private void Order(OrderMove move)
    {
        if (_doc is not { Selection.Count: > 0 })
        {
            return;
        }

        List<string> ids = [.. _doc.Selection];
        _doc.Edit("Change order", t => LayerTree.Reorder(t, ids, move));
    }

    private void Nudge(float dx, float dy)
    {
        if (_doc is not { Selection.Count: > 0 })
        {
            return;
        }

        List<string> ids = [.. _doc.Selection];
        _doc.Edit("Nudge", t =>
        {
            foreach (ThemeLayer l in LayerTree.Roots(t, ids))
            {
                LayerTree.Move(l, dx, dy);
            }
        }, "nudge:" + string.Join(',', ids));
    }

    // ---------------------------------------------------------------- keyboard

    private void OnCanvasKey(object? sender, KeyEventArgs e)
    {
        if (_doc is null)
        {
            return;
        }

        float step = e.KeyModifiers.HasFlag(KeyModifiers.Shift) ? 10 : 1;
        switch (e.Key)
        {
            case Key.Left:
                Nudge(-step, 0);
                break;
            case Key.Right:
                Nudge(step, 0);
                break;
            case Key.Up:
                Nudge(0, -step);
                break;
            case Key.Down:
                Nudge(0, step);
                break;
            case Key.Delete:
            case Key.Back:
                Delete();
                break;
            case Key.Escape:
                if (!Canvas.CancelOrDeselect())
                {
                    return;
                }

                break;
            case Key.A when e.KeyModifiers.HasFlag(KeyModifiers.Control):
                _doc.Select(_doc.Theme.Layers.Select(l => l.Id));
                break;
            default:
                return;
        }

        e.Handled = true;
    }

    private async void OnPageKey(object? sender, KeyEventArgs e)
    {
        if (_doc is null || !e.KeyModifiers.HasFlag(KeyModifiers.Control))
        {
            return;
        }

        // Inside a text box, Ctrl+Z and friends belong to the box.
        bool typing = TopLevel.GetTopLevel(this)?.FocusManager?.GetFocusedElement() is TextBox;
        bool shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        switch (e.Key)
        {
            case Key.S:
                e.Handled = true;
                await SaveAsync();
                return;
            case Key.Z when !typing:
                if (shift)
                {
                    _doc.Redo();
                }
                else
                {
                    _doc.Undo();
                }

                break;
            case Key.Y when !typing:
                _doc.Redo();
                break;
            case Key.D when !typing:
                Duplicate();
                break;
            case Key.G when !typing:
                if (shift)
                {
                    Ungroup();
                }
                else
                {
                    Group();
                }

                break;
            case Key.OemCloseBrackets when !typing:
                Order(shift ? OrderMove.Front : OrderMove.Forward);
                break;
            case Key.OemOpenBrackets when !typing:
                Order(shift ? OrderMove.Back : OrderMove.Backward);
                break;
            default:
                return;
        }

        e.Handled = true;
    }

    // ---------------------------------------------------------------- zoom

    private void ApplyZoom()
    {
        if (_preview is null)
        {
            return;
        }

        double width = Math.Max(100, CanvasFrame.Bounds.Width - 2);
        double fit = width / _preview.Width;
        double zoom = ZoomBox.SelectedIndex switch
        {
            1 => 0.5,
            2 => 0.75,
            3 => 1,
            4 => 1.5,
            _ => fit,
        };
        _fit = ZoomBox.SelectedIndex <= 0;
        Canvas.SetZoom(zoom);
        CanvasFrame.Height = (_preview.Height * zoom) + 2 + (_fit ? 0 : 14);
    }

    // ---------------------------------------------------------------- saving

    private async Task<bool> SaveAsync()
    {
        if (_doc is null || _entry is null)
        {
            return false;
        }

        if (!_doc.IsDirty)
        {
            return true;
        }

        try
        {
            LbTheme theme = LayerTree.Copy(_doc.Theme);
            AppState state = _state;
            string assets = _entry.AssetDirectory;
            byte[] picture = await Task.Run(() => EditorPreview.RenderPicture(theme, assets, state, DateTimeOffset.Now));
            _entry = ThemeLibrary.SaveTheme(_library.Editable(_entry), theme, picture);
            _doc.MarkSaved();
            CleanUpAssets(theme);
            RefreshPicker();
            Report(null);
            StatusText.Text = $"Saved {DateTime.Now:HH:mm:ss}.";
            await ReloadIfShownAsync();
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Report("Could not save: " + ex.Message);
            return false;
        }
    }

    private bool IsOnPanel => _app.Client.LastStatus is { } s && s.Settings.Page == "theme" && s.Settings.Theme == _entry?.Id;

    private async Task ReloadIfShownAsync()
    {
        if (!IsOnPanel || !_app.Client.Connected)
        {
            return;
        }

        try
        {
            await _app.Client.RequestAsync(IpcCommands.ReloadTheme);
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or InvalidOperationException)
        {
            Report("Saved, but the agent did not reload it: " + ex.Message);
        }
    }

    private async Task ApplyAsync()
    {
        if (_entry is null || !await SaveAsync())
        {
            return;
        }

        if (IsOnPanel)
        {
            await ReloadIfShownAsync();
            StatusText.Text = "On the panel now.";
            return;
        }

        string id = _entry.Id;
        string? error = await _app.ChangeSettingsAsync(s =>
        {
            s.Page = "theme";
            s.Theme = id;
        });
        Report(error);
        if (error is null)
        {
            StatusText.Text = "On the panel now.";
        }
    }

    private async Task SaveCopyAsync()
    {
        if (_doc is null || _entry is null)
        {
            return;
        }

        // A name typed in the box (not saved yet) is the copy's name as it is; otherwise suggest "<name> copy".
        string savedName = _library.TryLoad(_entry.Id)?.Theme.Name ?? string.Empty;
        string current = string.IsNullOrWhiteSpace(_doc.Theme.Name) ? _entry.Id : _doc.Theme.Name.Trim();
        string suggested = current != savedName.Trim() ? current : current + " copy";
        string? name = await AskTextAsync("Save as a copy", "Name of the new theme. The theme open now stays as it was last saved.", suggested, "Save copy");
        if (string.IsNullOrWhiteSpace(name))
        {
            return;
        }

        try
        {
            LbTheme theme = LayerTree.Copy(_doc.Theme);
            theme.Name = name.Trim();
            string id = _library.UniqueId(theme.Name);
            byte[] picture = EditorPreview.RenderPicture(theme, _entry.AssetDirectory, _state, DateTimeOffset.Now);
            ThemeEntry copy = _library.Duplicate(_entry, theme, id, picture);

            // The copy carries the edits; the original stays as it was saved.
            _doc.MarkSaved();
            _doc = null;
            await OpenAsync(copy.Id);
            StatusText.Text = $"Saved a copy as {copy.Id}.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Report("Could not save a copy: " + ex.Message);
        }
    }

    private async Task ExportAsync()
    {
        if (_entry is null || !await SaveAsync() || TopLevel.GetTopLevel(this)?.StorageProvider is not { } storage)
        {
            return;
        }

        IStorageFile? file = await storage.SaveFilePickerAsync(new FilePickerSaveOptions
        {
            Title = "Export theme",
            SuggestedFileName = _entry.Id + ".lbtheme",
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
            ThemeEntry entry = _entry;
            await Task.Run(() => ThemeLibrary.Export(entry, path));
            StatusText.Text = $"Exported to {path}.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Report("Could not export: " + ex.Message);
        }
    }

    /// <summary>
    /// Removes pictures and videos this session copied into the theme that the saved theme does not use (added, then
    /// deleted or never saved). Files that were there before are never touched.
    /// </summary>
    private void CleanUpAssets(LbTheme? saved)
    {
        if (_entry is null || _addedAssets.Count == 0)
        {
            return;
        }

        string json = saved is null ? string.Empty : System.Text.Json.JsonSerializer.Serialize(saved, ThemeJsonContext.Default.LbTheme);
        foreach (string asset in _addedAssets.ToList())
        {
            if (json.Contains('"' + asset + '"', StringComparison.Ordinal))
            {
                continue;
            }

            try
            {
                File.Delete(Path.Combine(_entry.AssetDirectory, asset));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // Still in use by a video decoder; it stays until the next cleanup.
                continue;
            }

            _addedAssets.Remove(asset);
        }
    }

    // ---------------------------------------------------------------- dialogs

    private void Report(string? error)
    {
        ErrorText.Text = error;
        ErrorText.IsVisible = !string.IsNullOrEmpty(error);
    }

    private async Task<bool> ConfirmAsync(string title, string message, string action) =>
        await AskAsync(title, message, [action, "Cancel"]) == 0;

    /// <summary>Asks for a line of text; returns null when cancelled.</summary>
    private async Task<string?> AskTextAsync(string title, string message, string initial, string action)
    {
        if (TopLevel.GetTopLevel(this) is not Window owner)
        {
            return null;
        }

        var dialog = new Window
        {
            Title = title,
            Width = 460,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false,
        };
        var box = new TextBox { Text = initial, Height = 36, VerticalContentAlignment = VerticalAlignment.Center };
        AutomationProperties.SetName(box, title);
        var ok = new Button { Content = action, Classes = { "primary" }, IsDefault = true };
        var cancel = new Button { Content = "Cancel", IsCancel = true };
        ok.Click += (_, _) => dialog.Close(box.Text);
        cancel.Click += (_, _) => dialog.Close(null);
        box.TextChanged += (_, _) => ok.IsEnabled = !string.IsNullOrWhiteSpace(box.Text);
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 6, 0, 0) };
        row.Children.Add(cancel);
        row.Children.Add(ok);
        var body = new StackPanel { Margin = new Thickness(24), Spacing = 10 };
        body.Children.Add(new TextBlock { Text = title, FontSize = 18, FontWeight = FontWeight.SemiBold });
        body.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap, Classes = { "muted" } });
        body.Children.Add(box);
        body.Children.Add(row);
        dialog.Content = body;
        dialog.Opened += (_, _) =>
        {
            box.Focus(NavigationMethod.Tab);
            box.SelectAll();
        };
        return await dialog.ShowDialog<string?>(owner);
    }

    /// <summary>A small dialog; returns the index of the pressed button (the last one on Escape or close).</summary>
    private async Task<int> AskAsync(string title, string message, string[] buttons)
    {
        if (TopLevel.GetTopLevel(this) is not Window owner)
        {
            return buttons.Length - 1;
        }

        var dialog = new Window
        {
            Title = title,
            Width = 460,
            SizeToContent = SizeToContent.Height,
            CanResize = false,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            ShowInTaskbar = false,
        };
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, HorizontalAlignment = HorizontalAlignment.Right };
        Button? cancel = null;
        for (int i = buttons.Length - 1; i >= 0; i--)
        {
            int index = i;
            var b = new Button { Content = buttons[i] };
            if (i == 0)
            {
                b.Classes.Add("primary");
            }

            if (i == buttons.Length - 1)
            {
                b.IsCancel = true;
                cancel = b;
            }

            b.Click += (_, _) => dialog.Close(index);
            row.Children.Insert(0, b);
        }

        var body = new StackPanel { Margin = new Thickness(24), Spacing = 12 };
        body.Children.Add(new TextBlock { Text = title, FontSize = 18, FontWeight = FontWeight.SemiBold, TextWrapping = TextWrapping.Wrap });
        body.Children.Add(new TextBlock { Text = message, TextWrapping = TextWrapping.Wrap });
        body.Children.Add(row);
        dialog.Content = body;
        dialog.Opened += (_, _) => (cancel ?? row.Children[0] as Button)?.Focus(NavigationMethod.Tab);
        return await dialog.ShowDialog<int?>(owner) ?? buttons.Length - 1;
    }

    /// <summary>"--editor-selftest": new theme, one layer of each kind, undo, redo; reports what the layer list shows.</summary>
    public async Task<string> RunSelfTestAsync()
    {
        var log = new System.Text.StringBuilder();
        await NewThemeAsync();
        log.Append(CultureInfo.InvariantCulture, $"new: layers={_doc?.Theme.Layers.Count} rows={LayerList.Items.Count}; ");
        foreach (string type in new[] { LayerType.Sparkline, LayerType.Text, LayerType.Value, LayerType.Bar, LayerType.Ring, LayerType.Shape, LayerType.NowPlaying, LayerType.Lyric })
        {
            await AddLayerAsync(type);
            await Task.Delay(50);
            log.Append(CultureInfo.InvariantCulture, $"{type}: layers={_doc!.Theme.Layers.Count} rows={LayerList.Items.Count} selected={string.Join('+', _doc.Selection)}; ");
        }

        _doc!.Undo();
        log.Append(CultureInfo.InvariantCulture, $"undo: layers={_doc.Theme.Layers.Count} rows={LayerList.Items.Count}; ");
        _doc.Redo();
        log.Append(CultureInfo.InvariantCulture, $"redo: layers={_doc.Theme.Layers.Count} rows={LayerList.Items.Count}");

        // Leave the library as it was: drop the theme this test created.
        string dir = _entry!.Directory;
        _doc.MarkSaved();
        CloseDocument();
        try
        {
            Directory.Delete(dir, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            log.Append("; could not remove the test theme: ").Append(ex.Message);
        }

        return log.ToString();
    }

    // ---------------------------------------------------------------- benchmark

    /// <summary>
    /// "--editor-bench": drags the selected (or the largest) layer in a circle on every animation frame for
    /// <paramref name="seconds"/>, through the same code as a pointer drag, then reports animation frames (screenFps),
    /// preview frames, composed frames and draw times. A layer held by a snap line draws nothing, so previewFps can be far
    /// below screenFps without a dropped frame.
    /// </summary>
    public async Task<string> RunDragBenchAsync(double seconds)
    {
        if (_doc is null || _preview?.Renderer is null || TopLevel.GetTopLevel(this) is not { } top)
        {
            return "No theme open.";
        }

        if (_doc.Selection.Count == 0)
        {
            ThemeLayer? biggest = LayerTree.Walk(_doc.Theme).Select(s => s.Layer)
                .Where(l => l.Type != LayerType.Group && l.Visible)
                .OrderByDescending(l => { LayerBox b = _preview.Renderer.Measure(l, _state, DateTimeOffset.Now); return b.Width * b.Height; })
                .FirstOrDefault(l => { LayerBox b = _preview.Renderer.Measure(l, _state, DateTimeOffset.Now); return b.Width < 1800; });
            if (biggest is null)
            {
                return "No layer to drag.";
            }

            _doc.Select([biggest.Id]);
        }

        await Task.Delay(500);
        var times = new List<double>();
        void OnFrame(double ms) => times.Add(ms);
        Canvas.FrameDrawn += OnFrame;
        long paints0 = Canvas.Paints;
        var origin = new Vector2(400, 200);
        Canvas.BenchBegin(origin);
        var done = new TaskCompletionSource();
        var clock = Stopwatch.StartNew();
        int ticks = 0;
        void Step(TimeSpan _)
        {
            ticks++;
            double t = clock.Elapsed.TotalSeconds;
            if (t >= seconds)
            {
                done.TrySetResult();
                return;
            }

            // A circle of 120 theme units, one turn every 2 s.
            float a = (float)(t * Math.PI);
            Canvas.BenchMove(origin + new Vector2(120 * MathF.Cos(a), 60 * MathF.Sin(a)));
            Canvas.InvalidateVisual(); // keeps the window off its slow idle beat while a snap line holds the layer
            top.RequestAnimationFrame(Step);
        }

        top.RequestAnimationFrame(Step);
        await done.Task;
        double elapsed = clock.Elapsed.TotalSeconds;
        Canvas.BenchEnd();
        _doc.Undo();
        Canvas.FrameDrawn -= OnFrame;
        long paints = Canvas.Paints - paints0;
        times.Sort();
        double P(int pct) => times.Count == 0 ? 0 : times[Math.Min(times.Count - 1, (int)Math.Ceiling(pct / 100.0 * times.Count) - 1)];
        return string.Create(CultureInfo.InvariantCulture,
            $"editor-bench theme={_entry!.Id} layer={_doc.Selection.FirstOrDefault()} seconds={elapsed:F2} active={(top as Window)?.IsActive} screenFps={ticks / elapsed:F1} previewFrames={times.Count} previewFps={times.Count / elapsed:F1} " +
            $"composedFrames={paints} composedFps={paints / elapsed:F1} drawMs p50/p95/p99/max={P(50):F2}/{P(95):F2}/{P(99):F2}/{(times.Count > 0 ? times[^1] : 0):F2}");
    }
}
