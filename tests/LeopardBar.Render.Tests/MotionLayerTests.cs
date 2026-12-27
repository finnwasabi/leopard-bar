using LeopardBar.Core.Editor;
using LeopardBar.Core.State;
using LeopardBar.Core.Themes;
using LeopardBar.Render.Themes;
using SkiaSharp;

namespace LeopardBar.Render.Tests;

public class MotionLayerTests
{
    private static readonly DateTimeOffset T0 = new(2026, 11, 25, 18, 0, 0, TimeSpan.FromHours(7));

    private static AppState Music(bool playing) => new()
    {
        Media = new NowPlaying { AppId = "Chrome", Title = "Song", IsPlaying = playing },
        Output = new AudioOutput("Speakers (Realtek High Definition Audio)", "windows"),
    };

    private static LbTheme PanelTheme() => new()
    {
        Background = new ThemeBackground { Color = "#000000FF" },
        Layers = [new ThemeLayer { Id = "p", Type = LayerType.Shape, X = 0, Y = 0, Width = 100, Height = 100, Colors = ["#FF0000FF"], ShowWhen = LayerOptions.Music }],
    };

    private static SKColor Pixel(ThemeRenderer renderer, AppState state, DateTimeOffset now)
    {
        using var bitmap = new SKBitmap(1920, 462, SKColorType.Bgra8888, SKAlphaType.Opaque);
        using var canvas = new SKCanvas(bitmap);
        renderer.Draw(canvas, state, now);
        return bitmap.GetPixel(50, 50);
    }

    [Fact]
    public void MusicLayer_HiddenWithoutMusic_ShownWhilePlaying()
    {
        using var renderer = new ThemeRenderer(PanelTheme(), Path.GetTempPath());
        Assert.Equal(SKColors.Black, Pixel(renderer, new AppState(), T0));

        // Fades in over 350 ms (steps of at most 100 ms per frame).
        SKColor mid = Pixel(renderer, Music(true), T0.AddMilliseconds(100));
        Assert.True(mid.Red is > 0 and < 255, $"red {mid.Red}");
        Assert.True(renderer.Animating);
        for (int ms = 200; ms <= 600; ms += 100)
        {
            Pixel(renderer, Music(true), T0.AddMilliseconds(ms));
        }

        Assert.Equal(255, Pixel(renderer, Music(true), T0.AddMilliseconds(700)).Red);
        Assert.False(renderer.Animating);
    }

    [Fact]
    public void MusicLayer_StaysForTheHold_ThenFadesOut()
    {
        using var renderer = new ThemeRenderer(PanelTheme(), Path.GetTempPath());
        Assert.Equal(255, Pixel(renderer, Music(true), T0).Red);

        // Paused (or a track change reporting nothing) within the hold: still shown.
        Assert.Equal(255, Pixel(renderer, new AppState(), T0 + ThemeRenderer.MusicHold - TimeSpan.FromMilliseconds(100)).Red);

        DateTimeOffset t = T0 + ThemeRenderer.MusicHold;
        for (int i = 0; i < 6; i++)
        {
            Pixel(renderer, new AppState(), t);
            t = t.AddMilliseconds(100);
        }

        Assert.Equal(0, Pixel(renderer, new AppState(), t).Red);
    }

    [Fact]
    public void ShowMusicLayers_DrawsThemWithoutMusic()
    {
        using var renderer = new ThemeRenderer(PanelTheme(), Path.GetTempPath()) { ShowMusicLayers = true };
        Assert.Equal(255, Pixel(renderer, new AppState(), T0).Red);
    }

    [Fact]
    public void ScrollingText_KeepsSizeInsideMaxWidth_AndAnimates()
    {
        var layer = new ThemeLayer
        {
            Id = "o", Type = LayerType.Value, Key = "audio.output.name", X = 100, Y = 100, MaxWidth = 150,
            Overflow = LayerOptions.Scroll, Font = new ThemeFont { Family = "Arial", Size = 40 },
        };
        var theme = new LbTheme { Layers = [layer] };
        using var renderer = new ThemeRenderer(theme, Path.GetTempPath());
        LayerBox box = renderer.Measure(layer, Music(true), T0);
        Assert.Equal(150, box.Width, 1);
        Assert.True(box.Height > 40, "the font keeps its size");

        Pixel(renderer, Music(true), T0);
        Assert.True(renderer.Animating);
        Assert.True(renderer.HasMotion);
    }

    [Fact]
    public void ShortScrollingText_DoesNotAnimate()
    {
        var layer = new ThemeLayer
        {
            Id = "o", Type = LayerType.Text, Text = "Hi", X = 100, Y = 100, MaxWidth = 500,
            Overflow = LayerOptions.Scroll, Font = new ThemeFont { Family = "Arial", Size = 40 },
        };
        using var renderer = new ThemeRenderer(new LbTheme { Layers = [layer] }, Path.GetTempPath());
        Pixel(renderer, new AppState(), T0);
        Assert.False(renderer.Animating);
    }
}
