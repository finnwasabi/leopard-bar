using LeopardBar.Core.Side;
using SkiaSharp;

namespace LeopardBar.Render.Tests;

public class SideColumnPageTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 29, 1, 0, 0, TimeSpan.FromHours(7));

    private static SKBitmap Draw(SideState state, int w = 407, int h = 480)
    {
        var bitmap = new SKBitmap(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul));
        using var canvas = new SKCanvas(bitmap);
        using var page = new SideColumnPage();
        page.Draw(canvas, w, h, state, Now);
        return bitmap;
    }

    private static byte[] Jpeg(SKColor color)
    {
        using var bmp = new SKBitmap(175, 175);
        bmp.Erase(color);
        using SKData data = bmp.Encode(SKEncodedImageFormat.Jpeg, 90);
        return data.ToArray();
    }

    [Fact]
    public void DrawsBeforeTheFirstFetch()
    {
        using SKBitmap b = Draw(new SideState());
        Assert.Equal(SKColors.Black, b.GetPixel(200, 220)); // no tiles yet
        Assert.Equal(255, b.GetPixel(0, 0).Alpha); // opaque: the layered window must not show what is behind it
    }

    [Fact]
    public void DrawsFourTilesWithTheirPictures()
    {
        var events = new List<SideTile>
        {
            new("a", "person", Now.AddMinutes(-5), Jpeg(new SKColor(200, 30, 30))),
            new("b", "cat", Now.AddMinutes(-50), Jpeg(new SKColor(30, 200, 30))),
            new("c", "dog", Now.AddDays(-1), null),
            new("d", "person", Now.AddDays(-2), [1, 2, 3]), // broken JPEG: drawn without a picture
        };
        var weather = new WeatherJson
        {
            Temp = 25.1,
            Code = 81,
            IsDay = 0,
            Hours = [new() { Time = "01:00", Temp = 25, Rain = 85, Code = 81 }, new() { Time = "02:00", Temp = 24.5, Rain = 10, Code = 0, IsDay = 1 }],
        };
        var state = new SideState { Version = 2, LastSuccess = Now, Tiles = events, Weather = weather, WeatherAt = Now };
        using SKBitmap b = Draw(state);
        SKColor first = b.GetPixel(80, 200), second = b.GetPixel(290, 200);
        Assert.True(first.Red > 150 && first.Green < 80, $"first tile {first}");
        Assert.True(second.Green > 150 && second.Red < 80, $"second tile {second}");
    }

    [Fact]
    public void AlertLineIsRed()
    {
        using SKBitmap b = Draw(new SideState { Version = 1, HasCommand = true, LastSuccess = Now, Status = "disk full", Alert = true });
        SKColor dot = b.GetPixel(22, 463);
        Assert.True(dot.Red > 200 && dot.Green < 120, $"dot {dot}");
    }
}
