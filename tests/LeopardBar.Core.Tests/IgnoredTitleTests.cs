using LeopardBar.Core.Settings;
using LeopardBar.Core.State;

namespace LeopardBar.Core.Tests;

public sealed class IgnoredTitleTests
{
    private static readonly string[] Facebook = ["Facebook"];

    [Theory]
    [InlineData("Facebook")]
    [InlineData("facebook")]
    [InlineData("(1) Facebook")]
    [InlineData("(12) Facebook")]
    [InlineData("Watch | Facebook")]
    [InlineData("Some reel - Facebook")]
    public void Matches(string title) => Assert.True(StateRules.IsIgnoredTitle(title, Facebook));

    [Theory]
    [InlineData("Facebook Remix (Live)")]
    [InlineData("Em Vội Quên Drill")]
    [InlineData("(Live) Facebook Song Edit")]
    [InlineData("")]
    [InlineData(null)]
    public void DoesNotMatch(string? title) => Assert.False(StateRules.IsIgnoredTitle(title, Facebook));

    [Fact]
    public void EmptyListHidesNothing() => Assert.False(StateRules.IsIgnoredTitle("Facebook", []));

    [Fact]
    public void DefaultHidesFacebook()
    {
        Assert.Equal(["Facebook"], new AgentSettings().IgnoredMediaTitles);
        var cleaned = new AgentSettings { IgnoredMediaTitles = [" Facebook ", "facebook", "", "Instagram"] }.Normalize();
        Assert.Equal(["Facebook", "Instagram"], cleaned.IgnoredMediaTitles);
    }

    [Fact]
    public void MissingKeyKeepsTheDefault()
    {
        string path = Path.Combine(Path.GetTempPath(), $"lb-settings-{Guid.NewGuid():N}.json");
        File.WriteAllText(path, "{ \"brightness\": 50 }");
        try
        {
            AgentSettings s = AgentSettings.Load(_ => { }, path);
            Assert.Equal(["Facebook"], s.IgnoredMediaTitles);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
