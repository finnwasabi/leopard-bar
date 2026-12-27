using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using LeopardBar.Core.Ipc;
using LeopardBar.Core.State;

namespace LeopardBar.App.Pages;

public sealed partial class SourcesPage : UserControl, IPage
{
    private static readonly (string Key, string Title, string What, string Fix)[] Known =
    [
        ("sensors", "Sensors", "Works by itself: load, clocks, power, memory, disk and network, GPU and drive temperature. Only the CPU temperature, case fans and pump need a helper, "
            + "because Windows keeps them behind a kernel driver. If you want those, run AIDA64 (Preferences, External Applications, Enable shared memory), HWiNFO (Shared Memory Support) or LibreHardwareMonitor (Options, Remote Web Server, Run).",
            "Windows gave no readings. Restart the agent; if it stays like this, open the log from Settings."),
        ("media", "Now playing", "Title, artist, artwork and progress from Windows media sessions (Chrome, YouTube Music, Spotify). Choose the apps in Settings.",
            "Play something in a browser or music app. If nothing shows, check that media keys work in Windows and that the app is ticked in Settings."),
        ("audio", "Audio output", "The output you listen on, from RustySteel, SteelSeries Sonar or the Windows default device. Choose the source in Settings.",
            "Start RustySteel, or set Audio output to Automatic in Settings."),
        ("battery", "Wireless batteries", "Mouse, headset and other devices, read the same way BatteryHub does.",
            "Turn the device on and move it. Some dongles only report while the device is awake."),
        ("dsx", "DualSense controllers", "Controller names and battery through DSX.",
            "Start DSX and turn the controllers on."),
    ];

    public SourcesPage(AppServices app)
    {
        _ = app;
        InitializeComponent();
    }

    public Control View => this;

    public void OnConnection(bool connected)
    {
        if (!connected)
        {
            List.Children.Clear();
            LiveCard.IsVisible = false;
            Empty.IsVisible = true;
            Empty.Text = "The agent is not running. Start it from the Panel page.";
        }
    }

    public void OnStatus(AgentStatus status)
    {
        Empty.IsVisible = false;
        List.Children.Clear();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach ((string key, string title, string what, string fix) in Known)
        {
            SourceInfo? info = status.Sources.FirstOrDefault(s => s.Name == key);
            seen.Add(key);
            List.Children.Add(Row(title, what, info, fix));
        }

        // Top processes only feed the built-in data page; it is off by default and not listed.
        foreach (SourceInfo other in status.Sources.Where(s => !seen.Contains(s.Name) && s.Name != "processes"))
        {
            List.Children.Add(Row(other.Name, string.Empty, other, "See the agent log for details."));
        }

        LiveCard.IsVisible = true;
        Live.Children.Clear();
        Live.RowDefinitions.Clear();
        int row = 0;
        if (status.System is { } s)
        {
            Add(ref row, "CPU", Join([(s.CpuPercent, "0", "% load"), (s.CpuTempC, "0", " °C"), (s.CpuPowerW, "0", " W")]));
            Add(ref row, "GPU", Join([(s.GpuPercent, "0", "% load"), (s.GpuTempC, "0", " °C"), (s.GpuPowerW, "0", " W")]));
            Add(ref row, "Memory", F(s.RamPercent, "0", "% used"));
            Add(ref row, "Drive", Join([(s.DiskPercent, "0", "% load"), (s.DiskTempC, "0", " °C")]));
            Add(ref row, "Sensor source", s.Source switch { "aida" => "AIDA64", "hwinfo" => "HWiNFO", "librehardwaremonitor" => "LibreHardwareMonitor", _ => "Windows" });
        }

        Add(ref row, "Playing", status.Media is { } m ? $"{m.Title}{(m.Artist.Length > 0 ? " by " + m.Artist : string.Empty)} ({(m.Playing ? "playing" : "paused")}, {m.App})" : "Nothing");
        Add(ref row, "Output", status.Output is { } o
            ? $"{o.Name}{(o.SampleRate is int r ? $", {r / 1000.0:0.#} kHz" : string.Empty)}{(o.BitsPerSample is int b ? $" {b} bit" : string.Empty)} (via {AudioOutput.SourceLabel(o.Source)})"
            : "Unknown");
    }

    private static string F(double? value, string format, string unit) =>
        value is double v ? v.ToString(format, CultureInfo.InvariantCulture) + unit : "not available";

    /// <summary>The values that exist, so a missing one leaves no hole.</summary>
    private static string Join(params (double? Value, string Format, string Unit)[] parts)
    {
        string text = string.Join(", ", parts.Where(p => p.Value is not null).Select(p => F(p.Value, p.Format, p.Unit)));
        return text.Length > 0 ? text : "not available";
    }

    private void Add(ref int row, string label, string value)
    {
        Live.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        var l = new TextBlock { Text = label, Classes = { "muted" }, Margin = new Thickness(0, 3) };
        var v = new TextBlock { Text = value, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 3) };
        Grid.SetRow(l, row);
        Grid.SetRow(v, row);
        Grid.SetColumn(v, 2);
        Live.Children.Add(l);
        Live.Children.Add(v);
        row++;
    }

    private Border Row(string title, string what, SourceInfo? info, string fix)
    {
        bool ok = info?.Ok == true;
        string state = info is null ? "Not started" : ok ? "Working" : "Not working";
        var dot = new Border { Classes = { "dot" }, Background = Ui.Brush(this, info is null ? "LbMuted" : ok ? "LbOk" : "LbDanger"), Margin = new Thickness(0, 6, 0, 0), VerticalAlignment = VerticalAlignment.Top };
        var text = new StackPanel { Spacing = 3 };
        var head = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        head.Children.Add(new TextBlock { Text = title, FontWeight = FontWeight.SemiBold });
        head.Children.Add(new TextBlock { Text = state, Classes = { "muted" } });
        text.Children.Add(head);
        if (what.Length > 0)
        {
            text.Children.Add(new TextBlock { Text = what, Classes = { "muted", "small" }, TextWrapping = TextWrapping.Wrap });
        }

        if (info is not null && info.Detail.Length > 0)
        {
            text.Children.Add(new TextBlock { Text = info.Detail, Classes = { "small" }, TextWrapping = TextWrapping.Wrap });
        }

        if (!ok)
        {
            text.Children.Add(new TextBlock { Text = fix, Classes = { "small" }, Foreground = Ui.Brush(this, "LbWarn"), TextWrapping = TextWrapping.Wrap });
        }

        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("Auto,14,*") };
        grid.Children.Add(dot);
        Grid.SetColumn(text, 2);
        grid.Children.Add(text);
        return new Border { Classes = { "card" }, Padding = new Thickness(18, 14), Margin = new Thickness(0, 0, 0, 10), Child = grid };
    }
}
