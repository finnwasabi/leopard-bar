using System.Diagnostics;
using System.Globalization;
using System.Text;
using LeopardBar.Core.State;
using LeopardBar.Sources;

namespace LeopardBar.Probe;

/// <summary>
/// <c>lbprobe stream [--seconds N] [--no-battery]</c>: runs every data source through <see cref="SourceHub"/> and prints
/// the merged state whenever it changes, plus the probe's own CPU and memory at the end.
/// </summary>
internal static class StreamProbe
{
    public static int Run(string[] args)
    {
        int seconds = PanelProbe.Int(args, "--seconds", 60);
        var options = new SourceHubOptions { Battery = !args.Contains("--no-battery") };
        var gate = new object();
        string last = string.Empty;
        int changes = 0;
        using var hub = new SourceHub(options, msg => Console.WriteLine($"{Stamp()} log    {msg}"));
        hub.StateChanged += state =>
        {
            string text = Describe(state);
            lock (gate)
            {
                changes++;
                if (text != last)
                {
                    Console.WriteLine(text);
                    last = text;
                }
            }
        };

        using Process self = Process.GetCurrentProcess();
        TimeSpan cpuStart = self.TotalProcessorTime;
        var wall = Stopwatch.StartNew();
        hub.Start();
        Thread.Sleep(TimeSpan.FromSeconds(seconds));
        self.Refresh();
        double cpu = (self.TotalProcessorTime - cpuStart).TotalMilliseconds / wall.Elapsed.TotalMilliseconds / Environment.ProcessorCount * 100;
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"{Stamp()} done: {changes} state changes in {wall.Elapsed.TotalSeconds:F0} s, probe cpu {cpu:F2}% of the machine, ws {self.WorkingSet64 / 1048576} MB, private {self.PrivateMemorySize64 / 1048576} MB"));
        return 0;
    }

    private static string Stamp() => DateTime.Now.ToString("HH:mm:ss.fff", CultureInfo.InvariantCulture);

    private static string Describe(AppState s)
    {
        var b = new StringBuilder();
        CultureInfo inv = CultureInfo.InvariantCulture;
        b.Append(Stamp()).Append(" state\n");
        if (s.System is { } sys)
        {
            b.Append(inv, $"  system  [{sys.Source}] cpu {sys.CpuPercent:F0}% {sys.CpuTempC:F0}C {sys.CpuPowerW:F0}W | gpu {sys.GpuPercent:F0}% {sys.GpuTempC:F0}C hot {sys.GpuHotspotC:F0}C {sys.GpuPowerW:F0}W | ram {sys.RamPercent:F0}% {sys.RamUsedMb:F0}MB | net down {sys.NetDownKBps:F0} up {sys.NetUpKBps:F0} KB/s\n");
            b.Append(inv, $"          cpu '{sys.CpuName}' gpu '{sys.GpuName}' ram total {sys.RamTotalMb:F0}MB mem {sys.MemClockMhz:F0}MT/s | disk {sys.DiskPercent:F0}% r {sys.DiskReadMBps:F1} w {sys.DiskWriteMBps:F1} MB/s {sys.DiskTempC:F0}C C: {sys.DiskUsedGb:F0}/{sys.DiskTotalGb:F0}GB | volt {sys.CpuVoltage:F3}/{sys.GpuVoltage:F3} | pump {sys.PumpRpm:F0} fan {sys.ChassisFanRpm:F0}\n");
        }

        if (s.TopProcesses.Count > 0)
        {
            b.Append("  top     ").Append(string.Join(", ", s.TopProcesses.Select(p => string.Create(inv, $"{p.Name} {p.CpuPercent:F1}%")))).Append('\n');
        }

        if (s.Media is { } m)
        {
            b.Append(inv, $"  media   [{m.AppId}] {(m.IsPlaying ? "playing" : "paused")} '{m.Title}' by '{m.Artist}' {m.PositionNow(DateTimeOffset.Now):mm\\:ss}/{m.Duration:mm\\:ss} art v{m.ArtworkVersion} {m.Artwork.Length} B\n");
        }
        else
        {
            b.Append("  media   (nothing)\n");
        }

        if (s.Output is { } o)
        {
            b.Append(inv, $"  output  [{o.Source}] {o.Name} {o.SampleRate} Hz {o.BitsPerSample} bit {o.Channels} ch\n");
        }

        foreach (DeviceBattery d in s.Devices)
        {
            string pct = d.Percent?.ToString(inv) ?? "?";
            b.Append(inv, $"  device  [{d.Source}] {d.Kind} '{d.Name}' {pct}%{(d.Charging ? " charging" : string.Empty)}{(d.Asleep ? " asleep" : string.Empty)} via {d.Via}\n");
        }

        foreach (SourceStatus st in s.Sources.Where(x => !x.Ok))
        {
            b.Append(inv, $"  source  {st.Name} failing: {st.Detail}\n");
        }

        return b.ToString().TrimEnd();
    }
}
