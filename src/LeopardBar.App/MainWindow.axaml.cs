using Avalonia.Controls;
using Avalonia.Threading;
using LeopardBar.App.Pages;
using LeopardBar.Core.Ipc;

namespace LeopardBar.App;

public sealed partial class MainWindow : Window, IDisposable
{
    private readonly AppServices _context = new();
    private readonly IPage[] _pages;
    private readonly EventWaitHandle _activate = new(false, EventResetMode.AutoReset, Program.ActivateEventName);
    private readonly RegisteredWaitHandle _activateWait;
    private IPage? _current;
    private readonly DispatcherTimer _miniPoll;
    private Avalonia.Media.Imaging.Bitmap? _mini;
    private long _miniFrame = -1;
    private int _miniAngle = -1;
    private bool _miniBusy;

    public MainWindow()
    {
        InitializeComponent();
        _editor = new EditorPage(_context);
        _pages = [new PanelPage(_context), new SourcesPage(_context), new DevicesPage(_context), new ThemesPage(_context), _editor, new SettingsPage(_context)];
        _context.EditRequested += id => Dispatcher.UIThread.Post(async () =>
        {
            Nav.SelectedIndex = ItemOf(4);
            await _editor.OpenAsync(id);
        });
        Closing += OnClosing;
        UpdateButton.Click += async (_, _) =>
        {
            if (_editor.HasUnsavedChanges)
            {
                Nav.SelectedIndex = ItemOf(4);
                if (!await _editor.ConfirmLeaveAsync())
                {
                    return;
                }
            }

            UpdateButton.IsEnabled = false;
            string? error = await _context.SendAsync(IpcCommands.InstallUpdate);
            UpdateError.IsVisible = error is not null;
            UpdateError.Text = error;
            UpdateButton.IsEnabled = error is not null;
        };
        VersionText.Text = $"App {typeof(MainWindow).Assembly.GetName().Version?.ToString(3)}";
        // List items: four sections, a hairline (never selectable), then Settings at the bottom.
        Nav.SelectionChanged += (_, _) => Show(PageOf(Nav.SelectedIndex));

        // AlwaysSelected already picked the first item while loading, so no SelectionChanged comes for it.
        Nav.SelectedIndex = 0;
        Show(0);

        _context.Client.ConnectionChanged += connected => Dispatcher.UIThread.Post(() => OnConnection(connected));
        _context.Client.StatusReceived += status => Dispatcher.UIThread.Post(() => OnStatus(status));
        _context.Client.Start();

        // A second launch signals this event: come to the front instead of opening another window.
        _activateWait = ThreadPool.RegisterWaitForSingleObject(_activate, (_, _) => Dispatcher.UIThread.Post(BringToFront), null, -1, false);
        Activated += (_, _) => _current?.OnShown();
        Closed += (_, _) => Dispose();

        // Sidebar thumbnail of the panel: once a second while the window is in front, decoded small.
        _miniPoll = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _miniPoll.Tick += async (_, _) => await PollMiniAsync();
        _miniPoll.Start();

        // "LeopardBar.exe --section themes" opens at that section.
        string[] args = Environment.GetCommandLineArgs();
        Opened += async (_, _) => await RunEditorArgsAsync(args);
        int at = Array.IndexOf(args, "--section");
        if (at > 0 && at + 1 < args.Length)
        {
            int index = Array.FindIndex(["panel", "sources", "devices", "themes", "editor", "settings"], s => s.Equals(args[at + 1], StringComparison.OrdinalIgnoreCase));
            if (index >= 0)
            {
                Nav.SelectedIndex = ItemOf(index);
            }
            else if (args[at + 1].Equals("vendor", StringComparison.OrdinalIgnoreCase))
            {
                // "--section vendor": the Themes section at its vendor collection tab.
                Nav.SelectedIndex = ItemOf(3);
                (_pages[3] as ThemesPage)?.ShowVendorCollection();
            }
        }
    }

    private const int SeparatorItem = 5;
    private readonly EditorPage _editor;
    private bool _closeConfirmed;

    /// <summary>Unsaved editor changes: ask before the window closes.</summary>
    private async void OnClosing(object? sender, WindowClosingEventArgs e)
    {
        if (_closeConfirmed || !_editor.HasUnsavedChanges)
        {
            return;
        }

        e.Cancel = true;
        Nav.SelectedIndex = ItemOf(4);
        if (await _editor.ConfirmLeaveAsync())
        {
            _closeConfirmed = true;
            Close();
        }
    }

    /// <summary>"--edit &lt;id&gt;" opens a theme in the editor; "--editor-bench &lt;id&gt;" then drags for 10 s, logs and quits.</summary>
    private async Task RunEditorArgsAsync(string[] args)
    {
        if (Array.IndexOf(args, "--editor-selftest") > 0)
        {
            Nav.SelectedIndex = ItemOf(4);
            await Task.Delay(800);
            string result = await _editor.RunSelfTestAsync();
            string file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LeopardBar", "logs", "editor-bench.txt");
            await File.AppendAllTextAsync(file, $"{DateTimeOffset.Now:O} selftest {result}{Environment.NewLine}");
            return;
        }

        if (Array.IndexOf(args, "--preview-bench") > 0)
        {
            await Task.Delay(3000);
            string result = await ((PanelPage)_pages[0]).RunPreviewBenchAsync(10);
            string file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LeopardBar", "logs", "editor-bench.txt");
            await File.AppendAllTextAsync(file, $"{DateTimeOffset.Now:O} {result}{Environment.NewLine}");
            Close();
            return;
        }

        int edit = Array.IndexOf(args, "--edit");
        int bench = Array.IndexOf(args, "--editor-bench");
        int at = bench > 0 ? bench : edit;
        if (at <= 0 || at + 1 >= args.Length)
        {
            return;
        }

        Nav.SelectedIndex = ItemOf(4);
        await Task.Delay(800);
        await _editor.OpenAsync(args[at + 1]);
        if (bench > 0)
        {
            await Task.Delay(1500);
            string result = await _editor.RunDragBenchAsync(10);
            string log = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LeopardBar", "logs", "editor-bench.txt");
            Directory.CreateDirectory(Path.GetDirectoryName(log)!);
            await File.AppendAllTextAsync(log, $"{DateTimeOffset.Now:O} {result}{Environment.NewLine}");
            _closeConfirmed = true;
            Close();
        }
    }

    /// <summary>Page index for a list item: items after the hairline are one page lower.</summary>
    private static int PageOf(int item) => item < SeparatorItem ? item : item - 1;

    private static int ItemOf(int page) => page < SeparatorItem ? page : page + 1;

    private async Task PollMiniAsync()
    {
        if (_miniBusy || !IsActive || !_context.Client.Connected)
        {
            return;
        }

        _miniBusy = true;
        try
        {
            IpcMessage reply = await _context.Client.RequestAsync(IpcCommands.Frame, sinceFrame: _miniFrame);
            if (reply.Frame is { Length: > 0 } jpeg && reply.FrameNumber != _miniFrame)
            {
                using var stream = AgentClient.OpenFrame(jpeg);
                var bitmap = Avalonia.Media.Imaging.Bitmap.DecodeToWidth(stream, 120);
                MiniImage.Source = bitmap;
                MiniImage.Width = 462;
                MiniImage.Height = 1920;
                _mini?.Dispose();
                _mini = bitmap;
                _miniFrame = reply.FrameNumber;
            }

            int angle = _context.Client.LastStatus?.Panel?.Angle ?? 270;
            if (angle != _miniAngle)
            {
                _miniAngle = angle;
                MiniRotate.LayoutTransform = new Avalonia.Media.RotateTransform((360 - angle) % 360);
            }
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or InvalidOperationException or FormatException)
        {
            // Next tick.
        }
        finally
        {
            _miniBusy = false;
        }
    }

    public void Dispose()
    {
        _miniPoll.Stop();
        _mini?.Dispose();
        _activateWait.Unregister(null);
        _activate.Dispose();
        foreach (IPage page in _pages)
        {
            page.OnHidden();
            (page as IDisposable)?.Dispose();
        }

        _context.Dispose();
    }

    private void Show(int index)
    {
        if (index < 0 || index >= _pages.Length)
        {
            return;
        }

        _current?.OnHidden();
        _current = _pages[index];
        PageHost.Content = _current.View;
        if (_context.Client.LastStatus is { } status)
        {
            _current.OnStatus(status);
        }

        _current.OnShown();
    }

    private void OnConnection(bool connected)
    {
        if (!connected)
        {
            LinkDot.Background = Ui.Brush(this, "LbDanger");
            LinkText.Text = "Agent not running";
        }

        foreach (IPage page in _pages)
        {
            page.OnConnection(connected);
        }
    }

    private void OnStatus(AgentStatus status)
    {
        bool good = status.Link == "Connected";
        string key = good ? "LbOk" : status.Link is "Paused" or "Sleeping" or "Starting" or "Displays off" ? "LbWarn" : "LbDanger";
        LinkDot.Background = Ui.Brush(this, key);
        LinkText.Text = good ? $"Panel connected on {status.Port}" : PanelPage.Describe(status.Link);
        UpdateCard.IsVisible = status.Update.State == UpdateState.Ready;
        UpdateText.Text = $"Version {status.Update.Version} is ready";
        foreach (IPage page in _pages)
        {
            if (ReferenceEquals(page, _current) || page.WantsAllStatus)
            {
                page.OnStatus(status);
            }
        }
    }

    private void BringToFront()
    {
        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }

        Activate();
        Topmost = true;
        Topmost = false;
    }
}
