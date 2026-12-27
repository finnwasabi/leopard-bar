namespace LeopardBar.Core.State;

/// <summary>
/// Picks the theme to show: the music theme while music plays, and for a short hold after it stops (so a pause
/// between tracks or a skip does not flip the panel back and forth), otherwise the main theme.
/// Pure logic with an injected clock, so it is tested without a panel.
/// </summary>
public sealed class MusicPageSwitch
{
    private TimeSpan? _lastPlaying;

    /// <summary>When the choice will change on its own (the hold runs out), or null when nothing is pending.</summary>
    public TimeSpan? NextChange { get; private set; }

    /// <param name="mainTheme">Theme shown without music.</param>
    /// <param name="musicTheme">Theme shown while music plays; empty turns the switch off.</param>
    /// <param name="hold">How long the music theme stays after playback stops.</param>
    /// <param name="playing">Whether a followed media app is playing now.</param>
    /// <param name="now">Monotonic time.</param>
    public string Choose(string mainTheme, string musicTheme, TimeSpan hold, bool playing, TimeSpan now)
    {
        ArgumentNullException.ThrowIfNull(mainTheme);
        NextChange = null;
        if (string.IsNullOrWhiteSpace(musicTheme) || string.Equals(musicTheme, mainTheme, StringComparison.Ordinal))
        {
            _lastPlaying = null;
            return mainTheme;
        }

        if (playing)
        {
            _lastPlaying = now;
            return musicTheme;
        }

        if (_lastPlaying is { } last && now - last < hold)
        {
            NextChange = last + hold;
            return musicTheme;
        }

        _lastPlaying = null;
        return mainTheme;
    }
}
