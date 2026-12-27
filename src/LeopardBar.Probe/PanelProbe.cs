using System.Diagnostics;
using System.Globalization;
using LeopardBar.Core.Protocol;
using LeopardBar.Render;
using LeopardBar.Sources.Panel;
using SkiaSharp;

namespace LeopardBar.Probe;

/// <summary>
/// Panel probes. Sends only CLEAR, getInfo (0x06), brightness (0x03), live (0x11) and image frames.
/// The vendor app must be closed first because it holds the COM port.
/// </summary>
internal static class PanelProbe
{
    private static readonly TimeSpan Keepalive = TimeSpan.FromSeconds(1.5);

    public static int Run(string[] args)
    {
        string sub = args.Length > 1 ? args[1] : "info";
        string? port = Opt(args, "--port") ?? SerialPanelPort.FindPortName();
        if (port is null)
        {
            Console.Error.WriteLine("Panel not found (no COM port with VID 33C3 and PID 7792 or 7788).");
            return 1;
        }

        Console.WriteLine($"port: {port}");
        using var panel = new SerialPanelPort(port);
        try
        {
            panel.Open();
        }
        catch (UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"{port} is busy. Close Jungle Leopard Display (it holds the port) and try again.");
            return 1;
        }

        PanelInfo? info = Handshake(panel, enterLive: sub != "info");
        if (info is null)
        {
            Console.Error.WriteLine("No usable getInfo reply.");
            return 1;
        }

        int code = sub switch
        {
            "info" => 0,
            "show" => Show(panel, info, args),
            "bench" => Bench(panel, info, args),
            "soak" => Soak(panel, info, args),
            "brightness" => Brightness(panel, info, args),
            "brightness-live" => BrightnessLive(panel, info, args),
            _ => Unknown(sub),
        };

        if (!args.Contains("--keep"))
        {
            panel.Write(ImageFrame.Clear);
            panel.Flush();
            Console.WriteLine("sent CLEAR");
        }

        return code;
    }

    private static int Unknown(string sub)
    {
        Console.Error.WriteLine($"Unknown panel probe '{sub}'. Use info, show, bench, soak or brightness.");
        return 2;
    }

    private static PanelInfo? Handshake(SerialPanelPort panel, bool enterLive)
    {
        panel.Write(ImageFrame.Clear);
        Thread.Sleep(300);
        byte[] early = panel.ReadAvailable(50);
        if (early.Length > 0)
        {
            Console.WriteLine($"bytes after CLEAR: {early.Length}");
        }

        var sw = Stopwatch.StartNew();
        panel.Write(ControlFrame.Build(PanelOp.GetInfo));
        byte[] reply = panel.ReadAvailable(1500);
        Console.WriteLine($"getInfo reply: {reply.Length} bytes in <= {sw.ElapsedMilliseconds} ms");
        PanelInfo? info = null;
        ReadOnlySpan<byte> rest = reply;
        while (PanelReply.TryTake(rest, out int consumed, out byte op, out string json))
        {
            Console.WriteLine($"reply op 0x{op:X2}: {json}");
            info ??= PanelReply.ParseInfo(json);
            rest = rest[consumed..];
        }

        if (rest.Length > 0)
        {
            Console.WriteLine($"unparsed tail ({rest.Length} bytes): {Convert.ToHexString(rest[..Math.Min(64, rest.Length)])}");
        }

        if (info is not null)
        {
            Console.WriteLine($"panel: {info.Width}x{info.Height} angle {info.Angle} version {info.Version} model '{info.Model}' brightness {info.Brightness} lengthHeader {info.UsesLengthHeader}");
        }

        if (enterLive && info is not null)
        {
            panel.Write(ControlFrame.Build(PanelOp.Live));
            byte[] ack = panel.ReadAvailable(200);
            Console.WriteLine($"live ack: {ack.Length} bytes {Describe(ack)}");
        }

        return info;
    }

    /// <summary>Landscape design size from the panel info: the longer side is the width.</summary>
    private static (int W, int H) Landscape(PanelInfo info) =>
        (Math.Max(info.Width, info.Height), Math.Min(info.Width, info.Height));

    private static byte[] Frame(PanelInfo info, SKBitmap bitmap, int quality)
    {
        byte[] jpeg = JpegSanitizer.Strip(TestPattern.EncodeJpeg(bitmap, quality));
        return info.UsesLengthHeader ? ImageFrame.Wrap(jpeg) : jpeg;
    }

    /// <summary>
    /// Shows landscape PNGs (as designed, 1920×462) on the panel. With <c>--watch ctl.txt</c> the probe keeps the port
    /// open and shows whatever PNG path the control file names, re-reading it every 500 ms, until the file says "quit".
    /// </summary>
    private static int ShowPng(SerialPanelPort panel, PanelInfo info, string[] args)
    {
        (int w, int h) = Landscape(info);
        int quality = Int(args, "--quality", 90);
        using var surface = new PanelSurface(w, h, info.Angle);
        string? watch = Opt(args, "--watch");
        string? current = null;
        var keepalive = Stopwatch.StartNew();
        var total = Stopwatch.StartNew();
        int seconds = Int(args, "--seconds", 30);
        while (true)
        {
            string next = watch is null ? Opt(args, "--png")! : (File.Exists(watch) ? File.ReadAllText(watch).Trim() : string.Empty);
            if (next == "quit" || (watch is null && total.Elapsed.TotalSeconds > seconds))
            {
                return 0;
            }

            if (next.Length > 0 && next != current && File.Exists(next))
            {
                using SKBitmap png = SKBitmap.Decode(next);
                SKCanvas canvas = surface.BeginFrame();
                canvas.Clear(SKColors.Black);
                canvas.DrawBitmap(png, new SKRect(0, 0, w, h), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None));
                byte[] frame = Frame(info, surface.Bitmap, quality);
                var sw = Stopwatch.StartNew();
                panel.Write(frame);
                Console.WriteLine($"{DateTime.Now:HH:mm:ss} showing {Path.GetFileName(next)}: {frame.Length} bytes, write {sw.Elapsed.TotalMilliseconds:F1} ms");
                panel.ReadAvailable(50);
                current = next;
                keepalive.Restart();
            }

            Thread.Sleep(500);
            if (keepalive.Elapsed >= Keepalive)
            {
                panel.Write(ControlFrame.Build(PanelOp.Live));
                panel.ReadAvailable(20);
                keepalive.Restart();
            }
        }
    }

    private static int Show(SerialPanelPort panel, PanelInfo info, string[] args)
    {
        if (Opt(args, "--png") is not null || Opt(args, "--watch") is not null)
        {
            return ShowPng(panel, info, args);
        }

        int rot = Int(args, "--rot", 270);
        int seconds = Int(args, "--seconds", 15);
        int quality = Int(args, "--quality", 90);
        (int w, int h) = Landscape(info);
        using SKBitmap bmp = TestPattern.Orientation(w, h, rot, $"rot {rot}");
        byte[] frame = Frame(info, bmp, quality);
        Console.WriteLine($"show: landscape {w}x{h}, rotated {rot} -> {bmp.Width}x{bmp.Height}, frame {frame.Length} bytes");
        var sw = Stopwatch.StartNew();
        panel.Write(frame);
        Console.WriteLine($"write {sw.Elapsed.TotalMilliseconds:F1} ms; ack {Describe(panel.ReadAvailable(300))}");
        HoldWithKeepalive(panel, TimeSpan.FromSeconds(seconds));
        return 0;
    }

    private static void HoldWithKeepalive(SerialPanelPort panel, TimeSpan duration)
    {
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed < duration)
        {
            Thread.Sleep(Keepalive);
            panel.Write(ControlFrame.Build(PanelOp.Live));
            panel.ReadAvailable(20);
        }
    }

    private static int Bench(SerialPanelPort panel, PanelInfo info, string[] args)
    {
        (int w, int h) = Landscape(info);
        int rot = Int(args, "--rot", 270);
        int frames = Int(args, "--frames", 40);
        using var landscape = new SKBitmap(w, h, SKColorType.Bgra8888, SKAlphaType.Opaque);
        using var canvas = new SKCanvas(landscape);
        Console.WriteLine("noise  quality  frameKB  write_p50_ms  write_p95_ms  write_max_ms  KB/s");
        foreach ((int noise, int quality) in new[] { (0, 90), (64, 85), (128, 85), (192, 88), (256, 90), (320, 92) })
        {
            var times = new List<double>();
            long bytes = 0;
            int size = 0;
            var total = Stopwatch.StartNew();
            for (int i = 0; i < frames; i++)
            {
                TestPattern.DrawSoak(canvas, w, h, i, i / 30.0, noise);
                using SKBitmap rotated = TestPattern.Rotate(landscape, rot);
                byte[] frame = Frame(info, rotated, quality);
                size = frame.Length;
                var sw = Stopwatch.StartNew();
                panel.Write(frame);
                times.Add(sw.Elapsed.TotalMilliseconds);
                bytes += frame.Length;
                panel.ReadAvailable(1);
            }

            double secs = total.Elapsed.TotalSeconds;
            times.Sort();
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"{noise,5}  {quality,7}  {size / 1024.0,7:F0}  {P(times, 50),12:F1}  {P(times, 95),12:F1}  {times[^1],12:F1}  {bytes / 1024.0 / secs,6:F0}"));
            panel.Write(ControlFrame.Build(PanelOp.Live));
        }

        return 0;
    }

    private static int Soak(SerialPanelPort panel, PanelInfo info, string[] args)
    {
        (int w, int h) = Landscape(info);
        int rot = Int(args, "--rot", 270);
        int fps = Int(args, "--fps", 30);
        int seconds = Int(args, "--seconds", 60);
        int noise = Int(args, "--noise", 128);
        int quality = Int(args, "--quality", 85);
        using var landscape = new SKBitmap(w, h, SKColorType.Bgra8888, SKAlphaType.Opaque);
        using var canvas = new SKCanvas(landscape);
        var period = TimeSpan.FromSeconds(1.0 / fps);
        var clock = Stopwatch.StartNew();
        var window = Stopwatch.StartNew();
        TimeSpan nextFrame = TimeSpan.Zero;
        TimeSpan lastKeepalive = TimeSpan.Zero;
        TimeSpan lastSent = TimeSpan.Zero;
        var write = new List<double>();
        var render = new List<double>();
        var gaps = new List<double>();
        long frame = 0;
        long windowBytes = 0;
        int windowFrames = 0;
        Process self = Process.GetCurrentProcess();
        TimeSpan cpuStart = self.TotalProcessorTime;
        while (clock.Elapsed < TimeSpan.FromSeconds(seconds))
        {
            TimeSpan now = clock.Elapsed;
            if (now < nextFrame)
            {
                Thread.Sleep(Math.Max(0, (int)(nextFrame - now).TotalMilliseconds - 1));
                continue;
            }

            nextFrame += period;
            if (nextFrame < now)
            {
                nextFrame = now + period;
            }

            var sw = Stopwatch.StartNew();
            TestPattern.DrawSoak(canvas, w, h, frame, now.TotalSeconds, noise);
            using SKBitmap rotated = TestPattern.Rotate(landscape, rot);
            byte[] data = Frame(info, rotated, quality);
            render.Add(sw.Elapsed.TotalMilliseconds);
            sw.Restart();
            panel.Write(data);
            write.Add(sw.Elapsed.TotalMilliseconds);
            if (frame > 0)
            {
                gaps.Add((clock.Elapsed - lastSent).TotalMilliseconds);
            }

            lastSent = clock.Elapsed;
            windowBytes += data.Length;
            windowFrames++;
            frame++;
            if (clock.Elapsed - lastKeepalive > Keepalive)
            {
                panel.Write(ControlFrame.Build(PanelOp.Live));
                lastKeepalive = clock.Elapsed;
            }

            panel.ReadAvailable(0);
            if (window.Elapsed >= TimeSpan.FromSeconds(10))
            {
                self.Refresh();
                double cpu = (self.TotalProcessorTime - cpuStart).TotalMilliseconds / window.Elapsed.TotalMilliseconds / Environment.ProcessorCount * 100;
                render.Sort();
                write.Sort();
                gaps.Sort();
                Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                    $"t={clock.Elapsed.TotalSeconds:F0}s fps={windowFrames / window.Elapsed.TotalSeconds:F1} frameKB={windowBytes / 1024.0 / windowFrames:F0} render+enc p50/p95={P(render, 50):F1}/{P(render, 95):F1} ms write p50/p95/max={P(write, 50):F1}/{P(write, 95):F1}/{write[^1]:F1} ms gap p99/max={P(gaps, 99):F1}/{(gaps.Count > 0 ? gaps[^1] : 0):F1} ms cpu={cpu:F2}% ws={self.WorkingSet64 / 1048576} MB"));
                render.Clear();
                write.Clear();
                gaps.Clear();
                windowBytes = 0;
                windowFrames = 0;
                cpuStart = self.TotalProcessorTime;
                window.Restart();
            }
        }

        Console.WriteLine($"soak done: {frame} frames");
        return 0;
    }

    private static int Brightness(SerialPanelPort panel, PanelInfo info, string[] args)
    {
        int level = Math.Clamp(args.Length > 2 && int.TryParse(args[2], CultureInfo.InvariantCulture, out int l) ? l : 80, 0, 100);
        int rot = Int(args, "--rot", 270);
        (int w, int h) = Landscape(info);
        using SKBitmap bmp = TestPattern.Orientation(w, h, rot, $"brightness {level}");
        byte[] frame = Frame(info, bmp, 90);
        panel.Write(frame);
        Thread.Sleep(1500);

        // The firmware ignores 0x03 while live: leave live (CLEAR + settle), set, re-enter live, repaint.
        panel.Write(ImageFrame.Clear);
        Thread.Sleep(300);
        panel.ReadAvailable(20);
        panel.Write(ControlFrame.Build(PanelOp.Brightness, [(byte)level]));
        Console.WriteLine($"brightness {level} ack: {Describe(panel.ReadAvailable(300))}");
        panel.Write(ControlFrame.Build(PanelOp.Live));
        panel.ReadAvailable(100);
        panel.Write(frame);
        HoldWithKeepalive(panel, TimeSpan.FromSeconds(Int(args, "--seconds", 8)));
        return 0;
    }

    /// <summary>
    /// Does the firmware take 0x03 while live? Stays live (keepalive and a frame per step) and steps the backlight
    /// down and up without CLEAR, printing each ack. Watch the panel: a smooth ramp means hardware fades need no blackout.
    /// </summary>
    private static int BrightnessLive(SerialPanelPort panel, PanelInfo info, string[] args)
    {
        int from = Math.Clamp(Int(args, "--from", 95), 0, 100), to = Math.Clamp(Int(args, "--to", 10), 0, 100);
        int step = Math.Clamp(Int(args, "--step", 5), 1, 100), ms = Int(args, "--ms", 150);
        (int w, int h) = Landscape(info);
        using SKBitmap bmp = TestPattern.Orientation(w, h, Int(args, "--rot", 270), "brightness while live");
        byte[] frame = Frame(info, bmp, 90);
        panel.Write(frame);
        Thread.Sleep(1000);
        var levels = new List<int>();
        for (int l = from; l >= to; l -= step)
        {
            levels.Add(l);
        }

        int down = levels.Count;
        for (int i = down - 2; i >= 0; i--)
        {
            levels.Add(levels[i]);
        }
        var clock = Stopwatch.StartNew();
        foreach (int level in levels)
        {
            panel.Write(ControlFrame.Build(PanelOp.Brightness, [(byte)level]));
            panel.Write(ControlFrame.Build(PanelOp.Live));
            panel.Write(frame);
            Console.WriteLine($"{clock.ElapsedMilliseconds,6} ms brightness {level} ack: {Describe(panel.ReadAvailable(ms))}");
        }

        HoldWithKeepalive(panel, TimeSpan.FromSeconds(Int(args, "--seconds", 3)));
        return 0;
    }

    private static string Describe(byte[] bytes)
    {
        var parts = new List<string>();
        ReadOnlySpan<byte> rest = bytes;
        while (PanelReply.TryTake(rest, out int consumed, out byte op, out string json))
        {
            parts.Add($"[0x{op:X2} {json}]");
            rest = rest[consumed..];
        }

        if (rest.Length > 0)
        {
            parts.Add($"raw {Convert.ToHexString(rest[..Math.Min(32, rest.Length)])}");
        }

        return parts.Count == 0 ? "(none)" : string.Join(' ', parts);
    }

    private static double P(List<double> sorted, int pct) =>
        sorted.Count == 0 ? 0 : sorted[Math.Min(sorted.Count - 1, (int)Math.Ceiling(pct / 100.0 * sorted.Count) - 1)];

    internal static string? Opt(string[] args, string name)
    {
        int i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }

    internal static string Str(string[] args, string name, string fallback) => Opt(args, name) ?? fallback;

    internal static int Int(string[] args, string name, int fallback) =>
        int.TryParse(Opt(args, name), NumberStyles.Integer, CultureInfo.InvariantCulture, out int v) ? v : fallback;
}
