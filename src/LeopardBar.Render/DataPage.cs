using System.Globalization;
using LeopardBar.Core.State;
using SkiaSharp;

namespace LeopardBar.Render;

/// <summary>
/// Prints the live <see cref="AppState"/> as plain text lines, to check every source end to end
/// on the panel, and to have something to show when a theme is missing.
/// </summary>
public sealed class DataPage : IDisposable
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    private readonly SKFont _clock;
    private readonly SKFont _text;
    private readonly SKPaint _paint = new() { IsAntialias = true };
    private readonly SKColor _background = new(0x0E, 0x2A, 0x33);
    private readonly SKColor _ink = new(0xE6, 0xF0, 0xF1);
    private readonly SKColor _accent = new(0xFF, 0xB5, 0x47);
    private readonly SKColor _muted = new(0x8F, 0xA9, 0xAE);

    public DataPage()
    {
        SKTypeface bold = SKTypeface.FromFamilyName("Segoe UI", SKFontStyle.Bold) ?? SKTypeface.Default;
        SKTypeface regular = SKTypeface.FromFamilyName("Segoe UI") ?? SKTypeface.Default;
        _clock = new SKFont(bold, 96);
        _text = new SKFont(regular, 36);
    }

    public void Draw(SKCanvas canvas, int width, int height, AppState state, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        ArgumentNullException.ThrowIfNull(state);
        canvas.Clear(_background);
        _paint.Color = _accent;
        canvas.DrawText(now.ToString("HH:mm:ss", Inv), width - 40, 110, SKTextAlign.Right, _clock, _paint);

        float y = 60;
        void Line(string text, SKColor color)
        {
            _paint.Color = color;
            canvas.DrawText(text, 40, y, SKTextAlign.Left, _text, _paint);
            y += 50;
        }

        if (state.System is { } s)
        {
            Line(string.Create(Inv, $"CPU {s.CpuPercent:F0}%  {s.CpuTempC:F0}°C  {s.CpuPowerW:F0} W      GPU {s.GpuPercent:F0}%  {s.GpuTempC:F0}°C  {s.GpuPowerW:F0} W      RAM {s.RamPercent:F0}%"), _ink);
        }

        if (state.Media is { } m)
        {
            TimeSpan pos = m.PositionNow(now);
            Line(string.Create(Inv, $"{(m.IsPlaying ? "Playing" : "Paused")}: {m.Title}  ({m.Artist})  {pos:m\\:ss} / {m.Duration:m\\:ss}"), _ink);
        }
        else
        {
            Line("Nothing playing", _muted);
        }

        if (state.Output is { } o)
        {
            string format = o.SampleRate is { } rate ? string.Create(Inv, $"  {rate / 1000.0:0.#} kHz {o.BitsPerSample} bit") : string.Empty;
            Line($"Output: {o.Name}{format}", _ink);
        }

        string devices = string.Join("     ", state.Devices.Select(d =>
            string.Create(Inv, $"{d.Name} {(d.Percent is { } p ? p + "%" : "?")}{(d.Charging ? " +" : string.Empty)}")));
        Line(devices.Length > 0 ? devices : "No wireless devices", state.Devices.Count > 0 ? _ink : _muted);

        if (state.TopProcesses.Count > 0)
        {
            Line("Top: " + string.Join("   ", state.TopProcesses.Take(4).Select(p => string.Create(Inv, $"{p.Name} {p.CpuPercent:F1}%"))), _muted);
        }

        string failing = string.Join("   ", state.Sources.Where(x => !x.Ok).Select(x => $"{x.Name}: {x.Detail}"));
        if (failing.Length > 0)
        {
            Line(failing, _accent);
        }

        if (state.Media is { Duration.TotalSeconds: > 0 } media)
        {
            float progress = (float)(media.PositionNow(now) / media.Duration);
            _paint.Color = _muted.WithAlpha(0x60);
            canvas.DrawRect(0, height - 8, width, 8, _paint);
            _paint.Color = _accent;
            canvas.DrawRect(0, height - 8, width * Math.Clamp(progress, 0, 1), 8, _paint);
        }
    }

    public void Dispose()
    {
        _clock.Dispose();
        _text.Dispose();
        _paint.Dispose();
    }
}
