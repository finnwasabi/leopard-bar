using LeopardBar.Core.Editor;
using LeopardBar.Core.State;
using LeopardBar.Core.Themes;
using LeopardBar.Render.Themes;

namespace LeopardBar.Render.Tests;

public class TextFitTests
{
    private static readonly AppState State = new()
    {
        Output = new AudioOutput("Speakers (Realtek High Definition Audio)", "windows", 48000, 16),
    };

    private static ThemeLayer Output(float? maxWidth, string align = "left") => new()
    {
        Id = "o",
        Type = LayerType.Value,
        Key = "audio.output.name",
        X = 1000,
        Y = 100,
        Align = align,
        MaxWidth = maxWidth,
        Font = new ThemeFont { Family = "Arial", Size = 40 },
    };

    private static LayerBox Measure(ThemeLayer layer)
    {
        var theme = new LbTheme { Layers = [layer] };
        using var renderer = new ThemeRenderer(theme, Path.GetTempPath());
        return renderer.Measure(layer, State, DateTimeOffset.UnixEpoch);
    }

    [Fact]
    public void NoMaxWidth_KeepsTheFullText()
    {
        Assert.True(Measure(Output(null)).Width > 500);
    }

    [Fact]
    public void LongText_ShrinksAndCutsToMaxWidth()
    {
        float full = Measure(Output(null)).Width;
        LayerBox fitted = Measure(Output(300));
        Assert.True(fitted.Width <= 300.5f, $"width {fitted.Width}");
        Assert.True(fitted.Width < full);
        Assert.True(fitted.Width > 200, "the ellipsis cut should keep most of the room");
    }

    [Fact]
    public void SlightlyLongText_OnlyShrinks()
    {
        float full = Measure(Output(null)).Width;
        LayerBox fitted = Measure(Output(full * 0.9f));
        Assert.True(fitted.Width <= (full * 0.9f) + 0.5f);
        Assert.True(fitted.Width > full * 0.85f, "shrinking alone keeps nearly all of the width");
    }

    [Fact]
    public void RightAligned_StillEndsAtX()
    {
        LayerBox box = Measure(Output(300, "right"));
        Assert.Equal(1000, box.Left + box.Width, 1);
    }
}
