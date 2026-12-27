using LeopardBar.Core.Settings;
using LeopardBar.Core.Side;
using LeopardBar.Render;
using LeopardBar.Sources.Side;
using SkiaSharp;

namespace LeopardBar.Probe;

/// <summary><c>lbprobe side [--out side.png]</c>: one real fetch with the settings in config.json, drawn to a PNG.</summary>
internal static class SideProbe
{
    public static int Run(string[] args)
    {
        int at = Array.IndexOf(args, "--out");
        string output = at >= 0 && at + 1 < args.Length ? args[at + 1] : "side.png";
        SideColumnSettings settings = AgentSettings.Load(Console.WriteLine).SideColumn;
        using var feed = new SideFeed(settings, AgentSettings.Directory, Console.WriteLine);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        feed.Start();
        while (settings.Command.Count > 0 && feed.State is { LastSuccess: null, LastError: null } && watch.Elapsed < TimeSpan.FromSeconds(60))
        {
            Thread.Sleep(50);
        }

        SideState state = feed.State;
        Console.WriteLine($"fetch {watch.ElapsedMilliseconds} ms, error: {state.LastError ?? "none"}, tiles {state.Tiles.Count}, weather {(state.Weather is null ? "no" : "yes")}");
        Console.WriteLine("line: " + SideRules.Line(state, DateTimeOffset.Now));
        using var surface = SKSurface.Create(new SKImageInfo(settings.Width, settings.ScreenHeight, SKColorType.Bgra8888, SKAlphaType.Premul));
        using var page = new SideColumnPage();
        page.Draw(surface.Canvas, settings.Width, settings.ScreenHeight, state, DateTimeOffset.Now);
        using SKImage image = surface.Snapshot();
        using SKData png = image.Encode(SKEncodedImageFormat.Png, 100);
        File.WriteAllBytes(output, png.ToArray());
        Console.WriteLine("wrote " + Path.GetFullPath(output));
        return 0;
    }
}
