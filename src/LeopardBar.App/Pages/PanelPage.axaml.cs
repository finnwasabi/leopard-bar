using System.Diagnostics;
using System.Globalization;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using LeopardBar.Core.Ipc;

namespace LeopardBar.App.Pages;

public sealed partial class PanelPage : UserControl, IPage
{
    private readonly AppServices _app;
    private readonly DispatcherTimer _framePoll;
    private readonly DispatcherTimer _brightnessDebounce;
    private Bitmap? _frame;
    private long _frameNumber = -1;

    /// <summary>Shortest time between two pictures. Well under 1/30 s, so a 30 fps theme never waits a clock tick too long.</summary>
    private static readonly TimeSpan LivePeriod = TimeSpan.FromMilliseconds(20);

    /// <summary>New pictures shown so far.</summary>
    private int _shown;
    private bool _live;
    private bool _liveLoop;
    private bool _fetching;
    private bool _polling;
    private bool _updating;
    private bool _paused;
    private int _angle = -1;

    public PanelPage(AppServices app)
    {
        _app = app;
        InitializeComponent();
        _framePoll = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _framePoll.Tick += async (_, _) =>
        {
            if (!_liveLoop)
            {
                await PollFrameAsync();
            }
        };
        _brightnessDebounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) };
        _brightnessDebounce.Tick += async (_, _) =>
        {
            _brightnessDebounce.Stop();
            int level = (int)BrightnessSlider.Value;
            Report(await _app.ChangeSettingsAsync(s => s.Brightness = level));
        };

        BrightnessSlider.PropertyChanged += (_, e) =>
        {
            if (e.Property == Slider.ValueProperty)
            {
                BrightnessValue.Text = ((int)BrightnessSlider.Value).ToString(CultureInfo.InvariantCulture);
                if (!_updating)
                {
                    _brightnessDebounce.Stop();
                    _brightnessDebounce.Start();
                }
            }
        };

        PowerSwitch.IsCheckedChanged += async (_, _) =>
        {
            if (_updating || !_app.Client.Connected)
            {
                return;
            }

            try
            {
                await _app.Client.RequestAsync(IpcCommands.SetScreen, screenOn: PowerSwitch.IsChecked == true);
                Report(null);
            }
            catch (Exception ex) when (ex is IOException or TimeoutException or InvalidOperationException)
            {
                Report("Could not reach the agent: " + ex.Message);
            }
        };

        PauseButton.Click += async (_, _) =>
        {
            if (!_app.Client.Connected)
            {
                return;
            }

            try
            {
                await _app.Client.RequestAsync(IpcCommands.SetPaused, paused: !_paused);
                Report(null);
            }
            catch (Exception ex) when (ex is IOException or TimeoutException or InvalidOperationException)
            {
                Report("Could not change streaming: " + ex.Message);
            }
        };

        StartAgentButton.Click += (_, _) =>
        {
            AgentBannerDetail.Text = AgentClient.StartAgent()
                ? "Starting the agent..."
                : "LeopardBar.Agent.exe is not next to this app. Install Leopard Bar again to bring it back.";
        };

        AgentBanner.IsVisible = !_app.Client.Connected;
    }

    public Control View => this;

    /// <summary>Plain-language line for an agent link state, with what to do about it.</summary>
    public static string Describe(string link) => link switch
    {
        "Connected" => "Panel connected",
        "Panel not found" => "Panel not found",
        "Port busy" => "Panel port is busy",
        "Reconnecting" => "Reconnecting to the panel",
        "Connect failed" => "Cannot talk to the panel",
        "Paused" => "Streaming paused",
        "Off" => "Panel turned off",
        "Sleeping" => "PC is going to sleep",
        "Displays off" => "Off together with your displays",
        "Starting" => "Agent is starting",
        _ => link,
    };

    private string _themeId = string.Empty;
    private string _themeName = string.Empty;

    /// <summary>The name of the theme on the panel; the library is only read when the theme changes.</summary>
    private string ThemeName(string id)
    {
        if (_themeId != id)
        {
            _themeId = id;
            _themeName = LeopardBar.Core.Themes.ThemeLibrary.Default.TryLoad(id)?.Theme.Name is { Length: > 0 } name ? name : id;
        }

        return _themeName;
    }

    private static string? Hint(string link) => link switch
    {
        "Panel not found" => "Plug the Jungle Leopard 9.16 inch display into a USB port. It connects within a few seconds. Themes and settings work without it too.",
        "Port busy" => "Another program holds the panel's COM port. Quit Jungle Leopard Display (the vendor app) from its tray icon and turn off its start with Windows, then wait a moment.",
        "Connect failed" => "The panel did not answer. Unplug it, wait five seconds and plug it back in.",
        "Reconnecting" => "The link dropped. The agent is opening it again.",
        _ => null,
    };

    public void OnStatus(AgentStatus status)
    {
        _updating = true;
        try
        {
            AgentBanner.IsVisible = false;
            string? hint = Hint(status.Link);
            LinkBanner.IsVisible = hint is not null;
            LinkTitle.Text = Describe(status.Link);
            LinkHint.Text = hint;

            if (!BrightnessSlider.IsPointerOver && !BrightnessSlider.IsKeyboardFocusWithin && !_brightnessDebounce.IsEnabled)
            {
                BrightnessSlider.Value = status.Settings.Brightness;
            }

            BrightnessValue.Text = ((int)BrightnessSlider.Value).ToString(CultureInfo.InvariantCulture);
            NightNote.Text = status.Settings.NightDimming
                ? status.NightActive
                    ? $"Night dimming is on: the panel uses {status.Settings.NightBrightness} until {status.Settings.NightEnd}. This slider sets the daytime level."
                    : $"Night dimming lowers it to {status.Settings.NightBrightness} from {status.Settings.NightStart} to {status.Settings.NightEnd}."
                : "Night dimming is off. Turn it on in Settings.";
            _paused = status.Paused;
            PowerSwitch.IsChecked = status.ScreenOn;
            PauseButton.Content = status.Paused ? "Continue" : "Pause";
            ToolTip.SetTip(PauseButton, status.Paused ? "Send live pictures again" : "Hold the picture on the panel as it is");
            AutomationProperties.SetName(PauseButton, status.Paused ? "Continue streaming" : "Pause streaming");
            PauseButton.IsEnabled = status.ScreenOn;
            BrightnessSlider.IsEnabled = status.ScreenOn;
            BrightnessLabel.Opacity = status.ScreenOn ? 1 : 0.5;

            ThemeLine.Text = status.Settings.Page switch
            {
                "theme" when status.ActiveTheme.Length > 0 => ThemeName(status.ActiveTheme),
                "theme" => $"Theme {status.Settings.Theme} is missing, showing live data instead",
                "test" => "Test pattern",
                _ => "Live data page",
            };
            PreviewNote.Text = !status.ScreenOn ? "Panel off" : status.Link == "Displays off" ? "Off with your displays" : status.Paused ? "Paused, last picture" : status.Fps > 0 ? $"{status.Fps:0.#} frames per second" : "Changes only when data changes";

            // A moving theme is followed by a loop: a timer at 33 ms showed only 21 to 23 of its 30 pictures a second.
            // A still screen is checked 4 times a second. The agent leaves out a frame the app already has.
            _framePoll.Interval = TimeSpan.FromMilliseconds(status.Paused ? 500 : 250);
            _live = !status.Paused && status.ScreenOn && status.Fps > 5;
            StartLiveLoop();

            Facts.Children.Clear();
            int row = 0;
            Fact(ref row, "Status", Describe(status.Link));
            Fact(ref row, "Port", status.Port ?? "None");
            if (status.Panel is { } p)
            {
                Fact(ref row, "Size", $"{Math.Max(p.Width, p.Height)} by {Math.Min(p.Width, p.Height)} px, mounted at {p.Angle} degrees");
                Fact(ref row, "Firmware", p.Firmware);
                Fact(ref row, "Model", p.Model);
                SetAngle(p.Angle);
            }

            Fact(ref row, "Agent", $"{status.CpuPercent:0.00}% CPU, {status.WorkingSetMb} MB memory");
        }
        finally
        {
            _updating = false;
        }
    }

    private void Fact(ref int row, string label, string value)
    {
        var l = new TextBlock { Text = label, Classes = { "muted" }, Margin = new Avalonia.Thickness(0, 3) };
        var v = new TextBlock { Text = value, TextWrapping = TextWrapping.Wrap, Margin = new Avalonia.Thickness(0, 3) };
        Grid.SetRow(l, row);
        Grid.SetRow(v, row);
        Grid.SetColumn(v, 2);
        Facts.Children.Add(l);
        Facts.Children.Add(v);
        row++;
    }

    private void SetAngle(int angle)
    {
        if (angle == _angle)
        {
            return;
        }

        // The agent sends portrait frames rotated by the mount angle; turn them back to landscape for the preview.
        _angle = angle;
        PreviewRotate.LayoutTransform = new RotateTransform((360 - angle) % 360);
    }

    public void OnConnection(bool connected)
    {
        AgentBanner.IsVisible = !connected;
        if (!connected)
        {
            LinkBanner.IsVisible = false;
            AgentBannerDetail.Text = "The agent drives the panel in the background. Start it to see the preview and change settings.";
        }
    }

    public void OnShown()
    {
        _polling = true;
        _framePoll.Start();
        StartLiveLoop();
    }

    /// <summary>
    /// Follows a moving theme while the window is in front. It asks every tick of the system clock (about 15 ms), which is
    /// often enough to catch each picture of a 30 fps theme; a question the agent has no new picture for costs no bytes.
    /// </summary>
    private async void StartLiveLoop()
    {
        if (_liveLoop)
        {
            return;
        }

        _liveLoop = true;
        try
        {
            long last = 0;
            while (_live && _polling && _app.Client.Connected && TopLevel.GetTopLevel(this) is Window { IsActive: true })
            {
                int before = _shown;
                if (Stopwatch.GetElapsedTime(last) >= LivePeriod)
                {
                    await PollFrameAsync();
                    if (_shown != before)
                    {
                        last = Stopwatch.GetTimestamp();
                    }
                }

                await Task.Delay(5);
            }
        }
        finally
        {
            // The timer goes on; the next status or activation starts the loop again.
            _liveLoop = false;
        }
    }

    public void OnHidden()
    {
        _polling = false;
        _framePoll.Stop();
        _brightnessDebounce.Stop();
    }

    private async Task PollFrameAsync()
    {
        if (_fetching || !_polling || !_app.Client.Connected || TopLevel.GetTopLevel(this) is not Window { IsActive: true } && _frame is not null)
        {
            return;
        }

        _fetching = true;
        try
        {
            IpcMessage reply = await _app.Client.RequestAsync(IpcCommands.Frame, sinceFrame: _frameNumber);
            if (reply.Frame is { Length: > 0 } jpeg && reply.FrameNumber != _frameNumber)
            {
                // Decoding takes several ms; off the UI thread, so scrolling and hover stay smooth while a video plays.
                Bitmap bitmap = await Task.Run(() =>
                {
                    using MemoryStream stream = AgentClient.OpenFrame(jpeg);
                    return new Bitmap(stream);
                });
                Preview.Source = bitmap;
                Preview.Width = bitmap.PixelSize.Width;
                Preview.Height = bitmap.PixelSize.Height;
                _frame?.Dispose();
                _frame = bitmap;
                _frameNumber = reply.FrameNumber;
                _shown++;
                PreviewEmpty.IsVisible = false;
            }
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or InvalidOperationException or FormatException)
        {
            // Next tick tries again; the connection banner explains a missing agent.
        }
        finally
        {
            _fetching = false;
        }
    }

    private void Report(string? error) => ErrorText.Text = error;

    /// <summary>
    /// "--preview-bench": for <paramref name="seconds"/>, counts the new pictures the preview shows and the time between two
    /// animation frames of the window, which grows when something holds the UI thread.
    /// </summary>
    public async Task<string> RunPreviewBenchAsync(double seconds)
    {
        if (TopLevel.GetTopLevel(this) is not { } top)
        {
            return "Not shown.";
        }

        var gaps = new List<double>();
        var done = new TaskCompletionSource();
        var clock = Stopwatch.StartNew();
        int shown = _shown;
        double last = 0;
        void Step(TimeSpan _)
        {
            double now = clock.Elapsed.TotalMilliseconds;
            gaps.Add(now - last);
            last = now;
            if (now >= seconds * 1000)
            {
                done.TrySetResult();
                return;
            }

            // Without something to draw the window falls back to a slow idle beat; that is not what this measures.
            PreviewNote.InvalidateVisual();
            top.RequestAnimationFrame(Step);
        }

        top.RequestAnimationFrame(Step);
        await done.Task;
        double elapsed = clock.Elapsed.TotalSeconds;
        gaps.Sort();
        double P(double pct) => gaps[Math.Min(gaps.Count - 1, (int)Math.Ceiling(pct / 100 * gaps.Count) - 1)];
        return string.Create(CultureInfo.InvariantCulture,
            $"preview-bench active={(top as Window)?.IsActive} panelFps={_app.Client.LastStatus?.Fps:0.0} previewFps={(_shown - shown) / elapsed:F1} screenFps={gaps.Count / elapsed:F1} frameGapMs p50/p95/p99/max={P(50):F1}/{P(95):F1}/{P(99):F1}/{gaps[^1]:F1}");
    }
}
