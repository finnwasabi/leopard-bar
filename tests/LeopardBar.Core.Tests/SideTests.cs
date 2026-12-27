using LeopardBar.Core.Settings;
using LeopardBar.Core.Side;

namespace LeopardBar.Core.Tests;

public class SideTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 29, 1, 0, 0, TimeSpan.Zero);

    private static SideState State(string? status, bool alert = false, DateTimeOffset? ok = null) =>
        new() { Version = 1, Name = "server", HasCommand = true, LastSuccess = ok ?? Now.AddSeconds(-30), Status = status, Alert = alert };

    [Fact]
    public void ParsesACompleteFeed()
    {
        SideFeedJson feed = SideFeedJson.Parse("""
            {"status":"12/12 up","alert":false,"tiles":[{"id":"a-1","label":"door","time":1795886140.04,"image":"AAEC"}],
             "weather":{"temp":25.1,"code":81,"isDay":0,"hours":[{"time":"00:00","temp":25.0,"rain":85,"code":81,"isDay":0}]}}
            """)!;
        Assert.Equal("12/12 up", feed.Status);
        Assert.Equal("AAEC", feed.Tiles![0].Image);
        Assert.Equal(85, feed.Weather!.Hours[0].Rain);
    }

    [Fact]
    public void EveryPartIsOptional()
    {
        SideFeedJson feed = SideFeedJson.Parse("{}")!;
        Assert.Null(feed.Tiles);
        Assert.Null(feed.Weather);
        Assert.False(feed.Alert);
    }

    [Fact]
    public void TheLineSaysWhatTheCommandSays()
    {
        Assert.Equal(new SideLine("all good", false), SideRules.Line(State("all good"), Now));
        Assert.Equal(new SideLine("disk full", true), SideRules.Line(State("disk full", alert: true), Now));
        Assert.Null(SideRules.Line(State(null), Now));
        Assert.Null(SideRules.Line(new SideState(), Now));
    }

    [Fact]
    public void AnOldAnswerIsAnAlert()
    {
        SideLine line = SideRules.Line(State("all good", ok: Now.AddMinutes(-6)), Now)!;
        Assert.True(line.Alert);
        Assert.StartsWith("server unreachable since", line.Text, StringComparison.Ordinal);
        Assert.EndsWith("all good", line.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void BeforeTheFirstAnswer()
    {
        var state = new SideState { Name = "server", HasCommand = true };
        Assert.Equal(new SideLine("server: connecting", false), SideRules.Line(state, Now));
        SideLine failed = SideRules.Line(state with { LastError = "exit code 255: Permission denied" }, Now)!;
        Assert.True(failed.Alert);
        Assert.Contains("Permission denied", failed.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void TileTimeShowsTheDayOnlyForEarlierDays()
    {
        DateTimeOffset local = DateTimeOffset.Now;
        Assert.Equal(local.ToString("HH:mm", System.Globalization.CultureInfo.InvariantCulture), SideRules.TileTime(local, local));
        Assert.Matches(@"^[A-Z][a-z]{2} \d\d:\d\d$", SideRules.TileTime(local.AddDays(-1), local));
    }

    [Fact]
    public void ReadsAnOpenMeteoForecast()
    {
        WeatherJson w = OpenMeteoJson.Parse("""
            {"current":{"time":"2026-12-28T02:00","interval":900,"temperature_2m":4.2,"weather_code":3,"is_day":0},
             "hourly":{"time":["2026-12-28T02:00","2026-12-28T03:00"],"temperature_2m":[4.2,3.9],"precipitation_probability":[10,null],"weather_code":[3,61],"is_day":[0,0]}}
            """)!;
        Assert.Equal(4.2, w.Temp);
        Assert.Equal("03:00", w.Hours[1].Time);
        Assert.Null(w.Hours[1].Rain);
        Assert.Equal(61, w.Hours[1].Code);
        Assert.Null(OpenMeteoJson.Parse("""{"error":true,"reason":"no"}"""));
    }

    [Theory]
    [InlineData(0, WeatherKind.Clear)]
    [InlineData(2, WeatherKind.PartlyCloudy)]
    [InlineData(3, WeatherKind.Cloudy)]
    [InlineData(45, WeatherKind.Fog)]
    [InlineData(53, WeatherKind.Drizzle)]
    [InlineData(63, WeatherKind.Rain)]
    [InlineData(81, WeatherKind.Rain)]
    [InlineData(95, WeatherKind.Thunder)]
    public void WeatherCodesMapToIcons(int code, WeatherKind kind) => Assert.Equal(kind, WeatherCodes.Kind(code));

    [Fact]
    public void SettingsAreOffByDefaultAndKeptInRange()
    {
        Assert.False(new AgentSettings().SideColumn.Enabled);
        SideColumnSettings s = new() { Width = 5000, PollSeconds = 1, Edge = "Left", Latitude = 91, Longitude = 10, Name = " ", Command = null!, Stdin = " " };
        s.Normalize();
        Assert.Equal(1280, s.Width);
        Assert.Equal(10, s.PollSeconds);
        Assert.Equal("left", s.Edge);
        Assert.Null(s.Latitude);
        Assert.Equal("feed", s.Name);
        Assert.Empty(s.Command);
        Assert.Null(s.Stdin);
    }
}
