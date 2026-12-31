using System.Diagnostics;
using System.Globalization;
using Avalonia.Controls;
using Avalonia.Input;
using LeopardBar.Core.Ipc;
using LeopardBar.Core.Settings;

namespace LeopardBar.App.Pages;

public sealed partial class SettingsPage : UserControl, IPage
{
    private readonly AppServices _app;
    private bool _updating;
    private string? _musicThemeSignature;
    private string _musicThemeSelected = string.Empty;

    public SettingsPage(AppServices app)
    {
        _app = app;
        InitializeComponent();
        RefreshAutostart();
        AboutText.Text = $"Version {typeof(SettingsPage).Assembly.GetName().Version?.ToString(3)}";
        SettingsPathText.Text = $"Settings: {AgentSettings.FilePath}";
        BuildAppearance();

        AutostartSwitch.IsCheckedChanged += (_, _) =>
        {
            if (_updating)
            {
                return;
            }

            try
            {
                StartupEntry.Set(AutostartSwitch.IsChecked == true);
                Report(null);
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException)
            {
                Report("Could not change the startup entry: " + ex.Message);
            }

            RefreshAutostart();
        };

        DisplaysSwitch.IsCheckedChanged += async (_, _) =>
        {
            if (!_updating)
            {
                bool on = DisplaysSwitch.IsChecked == true;
                Report(await _app.ChangeSettingsAsync(s => s.SleepWithDisplays = on));
            }
        };

        NightSwitch.IsCheckedChanged += async (_, _) =>
        {
            NightFields.IsEnabled = NightSwitch.IsChecked == true;
            if (!_updating)
            {
                bool on = NightSwitch.IsChecked == true;
                Report(await _app.ChangeSettingsAsync(s => s.NightDimming = on));
            }
        };
        NightStart.LostFocus += async (_, _) => await CommitTimeAsync(NightStart, start: true);
        NightEnd.LostFocus += async (_, _) => await CommitTimeAsync(NightEnd, start: false);
        NightStart.KeyDown += async (_, e) => { if (e.Key == Key.Enter) { await CommitTimeAsync(NightStart, start: true); } };
        NightEnd.KeyDown += async (_, e) => { if (e.Key == Key.Enter) { await CommitTimeAsync(NightEnd, start: false); } };
        NightLevel.PropertyChanged += async (_, e) =>
        {
            if (e.Property != Avalonia.Controls.Primitives.RangeBase.ValueProperty)
            {
                return;
            }

            NightLevelLabel.Text = $"Brightness {(int)NightLevel.Value}";
            if (!_updating)
            {
                int level = (int)NightLevel.Value;
                Report(await _app.ChangeSettingsAsync(s => s.NightBrightness = level));
            }
        };

        MaxFps.SelectionChanged += async (_, _) =>
        {
            if (!_updating && MaxFps.SelectedItem is ComboBoxItem { Tag: string tag })
            {
                int fps = int.Parse(tag, CultureInfo.InvariantCulture);
                Report(await _app.ChangeSettingsAsync(s => s.MaxFps = fps));
            }
        };
        BatterySwitch.IsCheckedChanged += async (_, _) =>
        {
            if (!_updating)
            {
                bool on = BatterySwitch.IsChecked == true;
                Report(await _app.ChangeSettingsAsync(s => s.Battery = on));
            }
        };
        HiddenTitles.LostFocus += async (_, _) => await CommitHiddenTitlesAsync();
        HiddenTitles.KeyDown += async (_, e) => { if (e.Key == Key.Enter) { await CommitHiddenTitlesAsync(); } };
        MusicTheme.SelectionChanged += async (_, _) =>
        {
            if (!_updating && MusicTheme.SelectedItem is ComboBoxItem { Tag: string id })
            {
                Report(await _app.ChangeSettingsAsync(s => s.MusicTheme = id));
            }
        };
        AudioSource.SelectionChanged += async (_, _) =>
        {
            if (!_updating && AudioSource.SelectedItem is ComboBoxItem { Tag: string mode })
            {
                Report(await _app.ChangeSettingsAsync(s => s.AudioSource = mode));
            }
        };

        UpdateSwitch.IsCheckedChanged += async (_, _) =>
        {
            if (!_updating)
            {
                bool on = UpdateSwitch.IsChecked == true;
                Report(await _app.ChangeSettingsAsync(s => s.CheckForUpdates = on));
            }
        };
        UpdateButton.Click += async (_, _) => Report(await _app.SendAsync(_updateReady ? IpcCommands.InstallUpdate : IpcCommands.CheckUpdate));

        SideSwitch.IsCheckedChanged += async (_, _) => await CommitSideAsync();
        SideScreen.SelectionChanged += async (_, _) => await CommitSideAsync();
        SideEdge.SelectionChanged += async (_, _) => await CommitSideAsync();
        SideWidth.LostFocus += async (_, _) => await CommitSideAsync();
        SideLocation.LostFocus += async (_, _) => await CommitSideAsync();
        SideWidth.KeyDown += async (_, e) => { if (e.Key == Key.Enter) { await CommitSideAsync(); } };
        SideLocation.KeyDown += async (_, e) => { if (e.Key == Key.Enter) { await CommitSideAsync(); } };

        OpenProject.Click += (_, _) => OpenUrl("https://github.com/finnwasabi/leopard-bar");
        OpenDeveloper.Click += (_, _) => OpenUrl("https://github.com/finnwasabi");
        OpenNotices.Click += (_, _) => OpenUrl("https://github.com/finnwasabi/leopard-bar/blob/main/THIRD_PARTY_NOTICES.md");
        OpenIssues.Click += (_, _) => OpenUrl("https://github.com/finnwasabi/leopard-bar/issues/new/choose");
        OpenSettings.Click += (_, _) => OpenFolder(AgentSettings.Directory);
        OpenLogs.Click += (_, _) => OpenFolder(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LeopardBar", "logs"));
    }

    public Control View => this;

    private bool _updateReady;

    private void ShowUpdate(UpdateInfo u)
    {
        _updateReady = u.State == UpdateState.Ready;
        UpdateButton.Content = _updateReady ? "Update now" : "Check now";
        UpdateButton.Classes.Set("primary", _updateReady);
        UpdateButton.IsEnabled = u.State is not (UpdateState.Unsupported or UpdateState.Checking or UpdateState.Downloading);
        UpdateSwitch.IsEnabled = u.State != UpdateState.Unsupported;
        string last = u.LastCheck is { } t ? $", checked {t.ToLocalTime().ToString("d MMM HH:mm", CultureInfo.InvariantCulture)}" : string.Empty;
        UpdateText.Text = u.State switch
        {
            UpdateState.Unsupported => "This copy was built from source, so it does not update itself.",
            UpdateState.Checking => "Checking",
            UpdateState.Current => "You have the newest version" + last,
            UpdateState.Downloading => $"Downloading {u.Version}, {u.Percent}%",
            UpdateState.Ready => $"Version {u.Version} is ready",
            UpdateState.Failed => "Could not check: " + u.Error,
            _ => u.LastCheck is null ? "Not checked yet" : "No new version" + last,
        };
    }

    /// <summary>The screens of this PC by size, plus the saved size when no such screen is connected.</summary>
    private void FillScreens(SideColumnSettings s)
    {
        var sizes = (TopLevel.GetTopLevel(this)?.Screens?.All ?? []).Select(x => (x.Bounds.Width, x.Bounds.Height, x.IsPrimary)).ToList();
        var items = sizes.Select(x => ($"{x.Width} by {x.Height}{(x.IsPrimary ? ", main screen" : string.Empty)}", $"{x.Width}x{x.Height}")).DistinctBy(x => x.Item2).ToList();
        string saved = $"{s.ScreenWidth}x{s.ScreenHeight}";
        if (items.All(i => i.Item2 != saved))
        {
            items.Add(($"{s.ScreenWidth} by {s.ScreenHeight}, not connected", saved));
        }

        if (!SideScreen.Items.OfType<ComboBoxItem>().Select(i => (string?)i.Tag).SequenceEqual(items.Select(i => (string?)i.Item2)))
        {
            SideScreen.Items.Clear();
            foreach ((string name, string tag) in items)
            {
                SideScreen.Items.Add(new ComboBoxItem { Content = name, Tag = tag });
            }
        }

        SideScreen.SelectedItem = SideScreen.Items.OfType<ComboBoxItem>().First(i => (string?)i.Tag == saved);
        SideNote.Text = (sizes.Count(x => x.Width == s.ScreenWidth && x.Height == s.ScreenHeight) > 1
                ? "Two screens have this size, so the column cannot tell them apart and stays hidden. " : string.Empty)
            + (s.Command.Count > 0 ? $"Runs your command every {s.PollSeconds} seconds." : "Pictures and a status line need a command in config.json; the project page explains how.");
    }

    private void ShowSide(SideColumnSettings s)
    {
        SideSwitch.IsChecked = s.Enabled;
        SideFields.IsVisible = s.Enabled;
        if (!SideScreen.IsDropDownOpen)
        {
            FillScreens(s);
        }

        SideEdge.SelectedItem = SideEdge.Items.OfType<ComboBoxItem>().First(i => (string?)i.Tag == s.Edge);
        if (!SideWidth.IsKeyboardFocusWithin)
        {
            SideWidth.Text = s.Width.ToString(CultureInfo.InvariantCulture);
        }

        if (!SideLocation.IsKeyboardFocusWithin)
        {
            SideLocation.Text = s is { Latitude: { } lat, Longitude: { } lon } ? string.Create(CultureInfo.InvariantCulture, $"{lat}, {lon}") : string.Empty;
        }
    }

    private async Task CommitSideAsync()
    {
        if (_updating || _app.Client.LastStatus?.Settings.SideColumn is not { } current)
        {
            return;
        }

        if (!int.TryParse(SideWidth.Text, NumberStyles.None, CultureInfo.InvariantCulture, out int width) || width < 100)
        {
            Report($"\"{SideWidth.Text}\" is not a width. Use a number of pixels, at least 100.");
            return;
        }

        double? lat = null, lon = null;
        string place = (SideLocation.Text ?? string.Empty).Trim();
        if (place.Length > 0)
        {
            string[] parts = place.Split(',', StringSplitOptions.TrimEntries);
            if (parts.Length != 2 || !double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out double a) || a is < -90 or > 90
                || !double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out double o) || o is < -180 or > 180)
            {
                Report($"\"{place}\" is not a place. Use latitude and longitude, like 48.8584, 2.2945.");
                return;
            }

            (lat, lon) = (a, o);
        }

        string[] size = ((SideScreen.SelectedItem as ComboBoxItem)?.Tag as string ?? $"{current.ScreenWidth}x{current.ScreenHeight}").Split('x');
        string edge = (SideEdge.SelectedItem as ComboBoxItem)?.Tag as string ?? current.Edge;
        bool on = SideSwitch.IsChecked == true;
        void Change(SideColumnSettings s)
        {
            s.Enabled = on;
            s.ScreenWidth = int.Parse(size[0], CultureInfo.InvariantCulture);
            s.ScreenHeight = int.Parse(size[1], CultureInfo.InvariantCulture);
            s.Edge = edge;
            s.Width = width;
            s.Latitude = lat;
            s.Longitude = lon;
        }

        AgentSettings trial = _app.Client.LastStatus.Settings.Clone();
        Change(trial.SideColumn);
        Report(trial.SideColumn.SameAs(current) ? null : await _app.ChangeSettingsAsync(s => Change(s.SideColumn)));
    }

    private void OpenUrl(string url)
    {
        try
        {
            using Process? _ = Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException)
        {
            Report("Could not open the browser: " + ex.Message);
        }
    }

    /// <summary>Accent swatches and light or dark mode. These are window preferences: saved by the app, applied at once.</summary>
    private void BuildAppearance()
    {
        AppPreferences prefs = Appearance.Current;
        List<(string Key, string Name)> choices = [.. Appearance.Presets.Select(p => (p.Key, p.Name)), ("windows", "Windows accent color")];
        foreach ((string key, string name) in choices)
        {
            var swatch = new RadioButton
            {
                GroupName = "accent",
                Classes = { "swatch" },
                Background = new Avalonia.Media.SolidColorBrush(Appearance.BaseColor(Avalonia.Application.Current!, key)),
                IsChecked = prefs.Accent == key,
                Tag = key,
            };
            ToolTip.SetTip(swatch, name);
            Avalonia.Automation.AutomationProperties.SetName(swatch, "Accent color: " + name);
            swatch.IsCheckedChanged += (_, _) =>
            {
                if (swatch.IsChecked == true)
                {
                    SavePrefs(p => p.Accent = key);
                    AccentName.Text = name;
                }
            };
            Swatches.Children.Add(swatch);
        }

        AccentName.Text = choices.FirstOrDefault(c => c.Key == prefs.Accent).Name ?? "White";
        ModeBox.SelectedItem = ModeBox.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (string?)i.Tag == prefs.Mode) ?? ModeBox.Items.OfType<ComboBoxItem>().First();
        ModeBox.SelectionChanged += (_, _) =>
        {
            if (ModeBox.SelectedItem is ComboBoxItem { Tag: string mode })
            {
                SavePrefs(p => p.Mode = mode);
            }
        };
    }

    private void SavePrefs(Action<AppPreferences> change)
    {
        AppPreferences prefs = Appearance.Current;
        change(prefs);
        Appearance.Apply(Avalonia.Application.Current!, prefs);
        try
        {
            prefs.Save();
            Report(null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Report("Applied, but could not save the choice: " + ex.Message);
        }
    }

    public void OnShown()
    {
        RefreshAutostart();
        _updating = true;
        try
        {
            UpdateMusicThemes(_musicThemeSelected, reload: true);
        }
        finally
        {
            _updating = false;
        }
    }

    public void OnStatus(AgentStatus status)
    {
        _updating = true;
        try
        {
            AgentSettings s = status.Settings;
            DisplaysSwitch.IsChecked = s.SleepWithDisplays;
            NightSwitch.IsChecked = s.NightDimming;
            NightFields.IsEnabled = s.NightDimming;
            if (!NightStart.IsKeyboardFocusWithin)
            {
                NightStart.Text = s.NightStart;
            }

            if (!NightEnd.IsKeyboardFocusWithin)
            {
                NightEnd.Text = s.NightEnd;
            }

            if (!NightLevel.IsPointerOver && !NightLevel.IsKeyboardFocusWithin)
            {
                NightLevel.Value = s.NightBrightness;
            }

            NightLevelLabel.Text = $"Brightness {(int)NightLevel.Value}";
            MaxFps.SelectedItem = MaxFps.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (string?)i.Tag == s.MaxFps.ToString(CultureInfo.InvariantCulture))
                ?? MaxFps.Items.OfType<ComboBoxItem>().Last();
            BatterySwitch.IsChecked = s.Battery;
            AudioSource.SelectedItem = AudioSource.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (string?)i.Tag == s.AudioSource)
                ?? AudioSource.Items.OfType<ComboBoxItem>().First();
            UpdateSwitch.IsChecked = s.CheckForUpdates;
            ShowUpdate(status.Update);
            ShowSide(s.SideColumn);
            UpdateMediaApps(status);
            UpdateMusicThemes(s.MusicTheme);
            if (!HiddenTitles.IsKeyboardFocusWithin)
            {
                HiddenTitles.Text = string.Join(", ", s.IgnoredMediaTitles);
            }
        }
        finally
        {
            _updating = false;
        }
    }

    /// <summary>One check box per media app seen, kept in place so focus and clicks survive the status events.</summary>
    private void UpdateMediaApps(AgentStatus status)
    {
        var apps = status.MediaApps.Union(status.Settings.IgnoredMediaApps, StringComparer.Ordinal).ToList();
        if (apps.Count == 0)
        {
            if (MediaApps.Children.Count == 0)
            {
                MediaApps.Children.Add(new TextBlock { Text = "Nothing has played yet.", Classes = { "muted" } });
            }

            return;
        }

        if (MediaApps.Children.Count > 0 && MediaApps.Children[0] is TextBlock)
        {
            MediaApps.Children.Clear();
        }

        var boxes = MediaApps.Children.OfType<CheckBox>().ToDictionary(b => (string)b.Tag!, StringComparer.Ordinal);
        foreach (string app in apps.OrderBy(StatusMapper.MediaAppName, StringComparer.OrdinalIgnoreCase))
        {
            if (!boxes.TryGetValue(app, out CheckBox? box))
            {
                string name = StatusMapper.MediaAppName(app);
                box = new CheckBox { Content = name, Tag = app };
                ToolTip.SetTip(box, app);
                Avalonia.Automation.AutomationProperties.SetName(box, "Show music from " + name);
                box.IsCheckedChanged += async (_, _) =>
                {
                    if (_updating)
                    {
                        return;
                    }

                    bool follow = box.IsChecked == true;
                    Report(await _app.ChangeSettingsAsync(s =>
                    {
                        s.IgnoredMediaApps.Remove(app);
                        if (!follow)
                        {
                            s.IgnoredMediaApps.Add(app);
                        }
                    }));
                };
                MediaApps.Children.Add(box);
            }

            box.IsChecked = !status.Settings.IgnoredMediaApps.Contains(app);
        }
    }

    /// <summary>"Keep the current theme" plus every library theme; rebuilt only when the library folders change.</summary>
    private void UpdateMusicThemes(string selected, bool reload = false)
    {
        _musicThemeSelected = selected;
        if (MusicTheme.IsDropDownOpen)
        {
            return;
        }

        // Status events come twice a second: read the library only when the page is shown or on the first status.
        if (reload || _musicThemeSignature is null)
        {
            ReloadMusicThemes();
        }

        MusicTheme.SelectedItem = MusicTheme.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (string?)i.Tag == selected)
            ?? MusicTheme.Items.OfType<ComboBoxItem>().First();
    }

    private void ReloadMusicThemes()
    {
        List<(string Id, string Name)> themes;
        try
        {
            themes = [.. LeopardBar.Core.Themes.ThemeLibrary.Default.List()
                .Select(e => (e.Id, string.IsNullOrWhiteSpace(e.Theme.Name) ? e.Id : e.Theme.Name.Trim()))
                .OrderBy(t => t.Item2, StringComparer.CurrentCultureIgnoreCase)];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            themes = [];
        }

        string signature = string.Join('|', themes.Select(t => t.Id + ":" + t.Name));
        if (signature != _musicThemeSignature)
        {
            _musicThemeSignature = signature;
            MusicTheme.Items.Clear();
            MusicTheme.Items.Add(new ComboBoxItem { Content = "Keep the current theme", Tag = string.Empty });
            foreach ((string id, string name) in themes)
            {
                MusicTheme.Items.Add(new ComboBoxItem { Content = name, Tag = id });
            }
        }
    }

    private async Task CommitHiddenTitlesAsync()
    {
        if (_updating)
        {
            return;
        }

        List<string> titles = [.. (HiddenTitles.Text ?? string.Empty).Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase)];
        AgentSettings? current = _app.Client.LastStatus?.Settings;
        if (current is not null && current.IgnoredMediaTitles.SequenceEqual(titles, StringComparer.OrdinalIgnoreCase))
        {
            return;
        }

        Report(await _app.ChangeSettingsAsync(s => s.IgnoredMediaTitles = titles));
    }

    private async Task CommitTimeAsync(TextBox box, bool start)
    {
        if (_updating)
        {
            return;
        }

        if (!AgentSettings.TryParseTime(box.Text, out TimeSpan time))
        {
            Report($"\"{box.Text}\" is not a time. Use 24 hour time such as 23:00.");
            return;
        }

        string text = AgentSettings.Format(time);
        box.Text = text;
        AgentSettings? current = _app.Client.LastStatus?.Settings;
        if (current is not null && (start ? current.NightStart : current.NightEnd) == text)
        {
            Report(null);
            return;
        }

        Report(await _app.ChangeSettingsAsync(s =>
        {
            if (start)
            {
                s.NightStart = text;
            }
            else
            {
                s.NightEnd = text;
            }
        }));
    }

    private void RefreshAutostart()
    {
        _updating = true;
        try
        {
            string? command = StartupEntry.Current();
            AutostartSwitch.IsChecked = command is not null;
            bool agentHere = File.Exists(StartupEntry.AgentPath);
            AutostartSwitch.IsEnabled = agentHere || command is not null;
            AutostartNote.Text = !agentHere
                ? "The agent is not installed next to this app. Install Leopard Bar again to bring it back."
                : command is not null && !command.Contains(StartupEntry.AgentPath, StringComparison.OrdinalIgnoreCase)
                    ? $"Windows starts a different copy: {command}. Turn this off and on to point it here."
                    : "Only for your Windows account. No administrator rights needed.";
        }
        finally
        {
            _updating = false;
        }
    }

    private void OpenFolder(string path)
    {
        try
        {
            Directory.CreateDirectory(path);
            using Process? _ = Process.Start(new ProcessStartInfo("explorer.exe", $"\"{path}\"") { UseShellExecute = false });
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException)
        {
            Report("Could not open the folder: " + ex.Message);
        }
    }

    private void Report(string? error) => ErrorText.Text = error;
}
