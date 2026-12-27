using LeopardBar.Core.State;

namespace LeopardBar.Core.Tests;

public sealed class MusicPageSwitchTests
{
    private static readonly TimeSpan Hold = TimeSpan.FromSeconds(15);

    [Fact]
    public void OffWhenNoMusicTheme()
    {
        var pages = new MusicPageSwitch();
        Assert.Equal("main", pages.Choose("main", string.Empty, Hold, playing: true, TimeSpan.Zero));
        Assert.Null(pages.NextChange);
    }

    [Fact]
    public void OffWhenMusicThemeIsTheMainTheme()
    {
        var pages = new MusicPageSwitch();
        Assert.Equal("main", pages.Choose("main", "main", Hold, playing: true, TimeSpan.Zero));
    }

    [Fact]
    public void ShowsMusicWhilePlayingAndHoldsAfterStop()
    {
        var pages = new MusicPageSwitch();
        Assert.Equal("main", pages.Choose("main", "music", Hold, playing: false, TimeSpan.Zero));
        Assert.Equal("music", pages.Choose("main", "music", Hold, playing: true, TimeSpan.FromSeconds(10)));
        Assert.Null(pages.NextChange);

        // Paused at 20 s: the last playing moment was 10 s, so the hold runs out at 25 s.
        Assert.Equal("music", pages.Choose("main", "music", Hold, playing: false, TimeSpan.FromSeconds(20)));
        Assert.Equal(TimeSpan.FromSeconds(25), pages.NextChange);
        Assert.Equal("main", pages.Choose("main", "music", Hold, playing: false, TimeSpan.FromSeconds(25)));
        Assert.Null(pages.NextChange);
    }

    [Fact]
    public void ResumingWithinTheHoldStaysOnMusic()
    {
        var pages = new MusicPageSwitch();
        pages.Choose("main", "music", Hold, playing: true, TimeSpan.Zero);
        pages.Choose("main", "music", Hold, playing: false, TimeSpan.FromSeconds(5));
        Assert.Equal("music", pages.Choose("main", "music", Hold, playing: true, TimeSpan.FromSeconds(12)));
        Assert.Equal("music", pages.Choose("main", "music", Hold, playing: false, TimeSpan.FromSeconds(26)));
        Assert.Equal("main", pages.Choose("main", "music", Hold, playing: false, TimeSpan.FromSeconds(27)));
    }

    [Fact]
    public void ZeroHoldSwitchesBackAtOnce()
    {
        var pages = new MusicPageSwitch();
        pages.Choose("main", "music", TimeSpan.Zero, playing: true, TimeSpan.Zero);
        Assert.Equal("main", pages.Choose("main", "music", TimeSpan.Zero, playing: false, TimeSpan.FromMilliseconds(1)));
    }
}
