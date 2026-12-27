using System.Globalization;
using System.Text.Json;
using LeopardBar.Core.Audio;
using LeopardBar.Core.Devices;
using LeopardBar.Core.Sensors;
using LeopardBar.Sources.Aida;
using LeopardBar.Sources.Sensors;
using LeopardBar.Sources.Battery;
using LeopardBar.Sources.Dsx;
using LeopardBar.Sources.Media;
using LeopardBar.Sources.Sonar;

namespace LeopardBar.Probe;

internal static class Program
{
    private static async Task<int> Main(string[] args)
    {
        Console.OutputEncoding = System.Text.Encoding.UTF8;
        if (args.Length == 0)
        {
            Console.WriteLine("Usage: lbprobe <panel|media|sonar|aida|battery|dsx> [options]");
            Console.WriteLine("  panel info | show [--rot 0|90|180|270] [--seconds N] | bench [--frames N] | soak [--fps N --seconds N --noise N] | brightness <0-100>");
            Console.WriteLine("  media [--watch N]   sonar   aida [--all]   sensors   battery   dsx");
            Console.WriteLine("  side [--out side.png]");
            return 0;
        }

        return args[0] switch
        {
            "panel" => PanelProbe.Run(args),
            "media" => await Media(args).ConfigureAwait(false),
            "sonar" => await Sonar().ConfigureAwait(false),
            "aida" => Aida(args),
            "sensors" => Sensors(),
            "battery" => await Battery().ConfigureAwait(false),
            "dsx" => await Dsx().ConfigureAwait(false),
            "bench" => RenderBench.Run(args),
            "stream" => StreamProbe.Run(args),
            "themes" => await ThemeProbe.Run(args).ConfigureAwait(false),
            "side" => SideProbe.Run(args),
            _ => Unknown(args[0]),
        };
    }

    private static int Unknown(string name)
    {
        Console.Error.WriteLine($"Unknown probe '{name}'.");
        return 2;
    }

    private static async Task<int> Media(string[] args)
    {
        int watch = PanelProbe.Int(args, "--watch", 0);
        DateTime end = DateTime.UtcNow.AddSeconds(watch);
        do
        {
            List<MediaSnapshot> sessions = await MediaSessionReader.ReadAllAsync().ConfigureAwait(false);
            Console.WriteLine($"{DateTime.Now:HH:mm:ss} sessions: {sessions.Count}");
            foreach (MediaSnapshot s in sessions)
            {
                Console.WriteLine($"  [{(s.IsCurrent ? "current" : "other")}] app='{s.AppId}' status={s.PlaybackStatus}");
                Console.WriteLine($"    title='{s.Title}' artist='{s.Artist}' album='{s.AlbumTitle}' thumbnail={s.ThumbnailBytes} bytes");
                Console.WriteLine($"    timeline pos={s.Position} start={s.Start} end={s.End} updated={s.LastUpdated:HH:mm:ss.fff}");
                Console.WriteLine($"    controls pause={s.CanPause} next={s.CanNext} prev={s.CanPrevious}");
            }

            if (watch > 0)
            {
                await Task.Delay(2000).ConfigureAwait(false);
            }
        }
        while (DateTime.UtcNow < end);

        return 0;
    }

    private static async Task<int> Sonar()
    {
        using var client = new SonarClient();
        Uri? web = await client.ResolveAsync().ConfigureAwait(false);
        if (web is null)
        {
            Console.WriteLine("Sonar not reachable (GG or Sonar not running).");
            return 1;
        }

        Console.WriteLine($"sonar web server: {web}");
        string mode = (await client.GetAsync(web, "/mode/").ConfigureAwait(false)).Trim('"');
        Console.WriteLine($"mode: {mode}");
        string redirPath = mode == "stream" ? "/streamRedirections" : "/classicRedirections";
        string redirJson = await client.GetAsync(web, redirPath).ConfigureAwait(false);
        List<SonarRedirection> redirs = SonarParser.ParseRedirections(redirJson);
        List<SonarDevice> devices = SonarParser.ParseDevices(await client.GetAsync(web, "/audioDevices").ConfigureAwait(false));
        foreach (SonarRedirection r in redirs)
        {
            string name = devices.FirstOrDefault(d => string.Equals(d.Id, r.DeviceId, StringComparison.OrdinalIgnoreCase))?.FriendlyName ?? "?";
            Console.WriteLine($"  {r.Channel,-6} -> {name} (running {r.IsRunning})");
        }

        Console.WriteLine($"active output: {SonarParser.ActiveOutput(redirs, devices)?.FriendlyName ?? "(none)"}");
        if (mode == "stream")
        {
            Console.WriteLine($"raw {redirPath}: {redirJson}");
        }

        return 0;
    }

    private static int Aida(string[] args)
    {
        string? text = AidaSharedMemory.TryRead();
        if (text is null)
        {
            Console.WriteLine("AIDA64 shared memory not available (AIDA64 closed or shared memory off).");
            return 1;
        }

        List<AidaReading> readings = AidaParser.Parse(text);
        Console.WriteLine($"{readings.Count} readings, {text.Length} chars");
        bool all = args.Contains("--all");
        foreach (AidaReading r in readings)
        {
            if (all || r.Group != "sys" || r.Id.StartsWith("SCPU", StringComparison.Ordinal) || r.Id.StartsWith("SGPU", StringComparison.Ordinal)
                || r.Id.StartsWith("SMEM", StringComparison.Ordinal) || r.Id == "SUSEDMEM")
            {
                Console.WriteLine($"  {r.Group,-4} {r.Id,-18} {r.Label,-32} {r.Value}");
            }
        }

        return 0;
    }

    /// <summary>What Windows gives without a sensor program, and what one read costs.</summary>
    private static int Sensors()
    {
        using var gpu = new GpuKernelStats();
        using var windows = new WindowsStats();
        gpu.Read();
        windows.Refresh();
        for (int i = 0; i < 3; i++)
        {
            Thread.Sleep(1000);
            var watch = System.Diagnostics.Stopwatch.StartNew();
            GpuReading g = gpu.Read();
            double gpuMs = watch.Elapsed.TotalMilliseconds;
            windows.Refresh();
            Console.WriteLine($"{g} in {gpuMs:F3} ms");
            Console.WriteLine($"  cpu {windows.CpuClockMhz:F0} MHz, memory {windows.MemoryMhz} MT/s, disk {windows.DiskPercent:F1} % {windows.DiskReadMBps:F2}/{windows.DiskWriteMBps:F2} MB/s {windows.DiskTempC} C {windows.DiskUsedGb:F1}/{windows.DiskTotalGb:F1} GB, net {windows.NetDownKBps:F1}/{windows.NetUpKBps:F1} KB/s, all in {watch.Elapsed.TotalMilliseconds:F3} ms");
        }

        using var all = new SystemSensors();
        Console.WriteLine(all.Read());

        // What a PC without any sensor program shows.
        using var alone = new SystemSensors(readPrograms: false);
        for (int i = 0; i < 3; i++)
        {
            Thread.Sleep(1000);
            var watch = System.Diagnostics.Stopwatch.StartNew();
            Core.State.SystemSnapshot s = alone.Read();
            Console.WriteLine($"{watch.Elapsed.TotalMilliseconds:F2} ms, {s}");
        }

        return 0;
    }

    private static async Task<int> Battery()
    {
        string? json = await BatteryHubCli.RunJsonAsync().ConfigureAwait(false);
        if (json is null)
        {
            Console.WriteLine("BatteryHub not found.");
            return 1;
        }

        using JsonDocument doc = JsonDocument.Parse(json);
        foreach (JsonElement d in doc.RootElement.EnumerateArray())
        {
            Console.WriteLine($"  {d.GetProperty("key").GetString(),-24} kind={d.GetProperty("kind").GetString(),-8} percent={d.GetProperty("percent").GetInt32(),4} asleep={d.GetProperty("asleep").GetBoolean()} charging={d.GetProperty("charging").GetBoolean()} via='{d.GetProperty("via").GetString()}' name='{d.GetProperty("name").GetString()}'");
        }

        return 0;
    }

    private static async Task<int> Dsx()
    {
        (bool Success, string Text)? result = await DsxPipeClient.QueryAsync("/listDevices").ConfigureAwait(false);
        if (result is null)
        {
            // DSX 3.2.0.11 and later: no DSX_Pipe, the agent asks DSX_Console instead.
            if (DsxConsoleClient.FindConsole() is not { } console)
            {
                Console.WriteLine("DSX not running (no DSX_Pipe, no DSX.exe or DSX engine with a console).");
                return 1;
            }

            Console.WriteLine($"console: {console}");
            string? json = await DsxConsoleClient.ListDevicesJsonAsync(console, CancellationToken.None).ConfigureAwait(false);
            if (json is null)
            {
                Console.WriteLine("DSX_Console: DSX offline (exit code 3).");
                return 1;
            }

            List<DsxDevice>? pads = DsxParser.ParseConsoleJson(json);
            Console.WriteLine(pads is null ? "DSX_Console reported a failure." : $"{pads.Count} controller(s)");
            foreach (DsxDevice d in pads ?? [])
            {
                string pct = d.BatteryPercent?.ToString(CultureInfo.InvariantCulture) ?? "?";
                Console.WriteLine($"  parsed: power='{d.PowerState}' battery={pct}% conn='{d.ConnectionType}' type='{d.DeviceType}'");
            }

            return pads is null ? 1 : 0;
        }

        Console.WriteLine($"success: {result.Value.Success}");
        Console.WriteLine("raw:");
        Console.WriteLine(result.Value.Text);
        foreach (DsxDevice d in DsxParser.ParseListDevices(result.Value.Text))
        {
            string pct = d.BatteryPercent?.ToString(CultureInfo.InvariantCulture) ?? "?";
            Console.WriteLine($"  parsed: name='{d.Name}' profile='{d.ActiveProfile}' power='{d.PowerState}' battery='{d.BatteryLevel}' ({pct}%) conn='{d.ConnectionType}' type='{d.DeviceType}'");
        }

        return 0;
    }
}
