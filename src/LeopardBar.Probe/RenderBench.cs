using System.Diagnostics;
using System.Globalization;
using LeopardBar.Core.Panel;
using LeopardBar.Core.Protocol;
using LeopardBar.Render;

namespace LeopardBar.Probe;

/// <summary>
/// <c>lbprobe bench [--frames N] [--mode all|draw|encode|text]</c>: runs the agent's render path without a panel and
/// prints timing plus private memory every 10 % so native leaks show up.
/// </summary>
internal static class RenderBench
{
    public static int Run(string[] args)
    {
        int frames = PanelProbe.Int(args, "--frames", 20000);
        string mode = PanelProbe.Opt(args, "--mode") ?? "all";
        using var surface = new PanelSurface(1920, 462, 270);
        using var page = new TestPage { Status = "COM3" };
        using var encoder = new TurboJpegEncoder();
        var pool = new FramePool();
        using Process self = Process.GetCurrentProcess();
        var times = new List<double>(frames);
        var gcMs = new List<double>();
        Console.WriteLine($"mode {mode}, {frames} frames");
        for (int i = 0; i < frames; i++)
        {
            long start = Stopwatch.GetTimestamp();
            if (mode == "begin")
            {
                _ = surface.BeginFrame();
            }

            if (mode is "text" or "shader" or "image")
            {
                Micro(surface, mode, i);
            }

            if (mode is "all" or "draw")
            {
                page.Draw(surface.BeginFrame(), surface.Width, surface.Height, i / 60.0);
            }

            if (mode is "all" or "encode")
            {
                ReadOnlySpan<byte> jpeg = encoder.Encode(surface.Bitmap, 92);
                FrameBuffer frame = ImageFrame.WrapInto(jpeg, pool);
                _ = frame.Length;
            }

            if (args.Contains("--gc") && i % 600 == 599)
            {
                long g = Stopwatch.GetTimestamp();
                GC.Collect(0);
                gcMs.Add(Stopwatch.GetElapsedTime(g).TotalMilliseconds);
            }

            times.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
            if ((i + 1) % (frames / 10) == 0)
            {
                self.Refresh();
                var sorted = times.Order().ToList();
                Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                    $"{i + 1,6} frames  p50 {sorted[sorted.Count / 2]:F2} ms  p95 {sorted[(int)(sorted.Count * 0.95)]:F2} ms  private {self.PrivateMemorySize64 / 1048576} MB  ws {self.WorkingSet64 / 1048576} MB  gc0 {GC.CollectionCount(0)}"));
                times.Clear();
            }
        }

        if (gcMs.Count > 0)
        {
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"gen0 collect: {gcMs.Count} times, avg {gcMs.Average():F3} ms, max {gcMs.Max():F3} ms"));
        }

        return 0;
    }

    private static readonly SkiaSharp.SKFont MicroFont = new(SkiaSharp.SKTypeface.FromFamilyName("Segoe UI"), 150);
    private static readonly SkiaSharp.SKPaint MicroPaint = new() { IsAntialias = true, Color = SkiaSharp.SKColors.White };
    private static SkiaSharp.SKImage? _microImage;

    private static void Micro(PanelSurface surface, string mode, int i)
    {
        SkiaSharp.SKCanvas c = surface.BeginFrame();
        switch (mode)
        {
            case "text":
                c.DrawText(i.ToString(CultureInfo.InvariantCulture), 60, 230, SkiaSharp.SKTextAlign.Left, MicroFont, MicroPaint);
                break;
            case "shader":
                using (var sh = SkiaSharp.SKShader.CreateLinearGradient(new SkiaSharp.SKPoint(0, 0), new SkiaSharp.SKPoint(200, 0),
                    [SkiaSharp.SKColors.Red, SkiaSharp.SKColors.Blue], SkiaSharp.SKShaderTileMode.Clamp))
                {
                    MicroPaint.Shader = sh;
                    c.DrawRect(i % 1000, 300, 200, 24, MicroPaint);
                    MicroPaint.Shader = null;
                }

                break;
            default:
                _microImage ??= SkiaSharp.SKImage.FromBitmap(surface.Bitmap.Copy());
                c.DrawImage(_microImage, 0, 0, SkiaSharp.SKSamplingOptions.Default);
                break;
        }
    }
}
