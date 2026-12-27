namespace LeopardBar.Core.Frames;

/// <summary>How much is moving on screen right now; picks the frame rate.</summary>
public enum ScreenActivity
{
    /// <summary>Nothing animates: draw only when state changes.</summary>
    Static,

    /// <summary>Slow ambient motion (gliding bars, blinking warnings): 20 fps.</summary>
    Ambient,

    /// <summary>Music playing (progress, beat): 30 fps.</summary>
    Playing,

    /// <summary>Transitions and full animations: 60 fps.</summary>
    Full,
}

/// <summary>
/// Decides when to draw. A dirty state draws at once; otherwise frames follow the activity's rate on a fixed grid
/// (no drift), and a static screen sends no frames at all.
/// </summary>
public sealed class FrameScheduler
{
    private int _maxFps;
    private TimeSpan _next;
    private bool _dirty = true;

    public FrameScheduler(int maxFps = 60)
    {
        _maxFps = Math.Clamp(maxFps, 1, 60);
    }

    public ScreenActivity Activity { get; set; } = ScreenActivity.Static;

    /// <summary>Upper bound for the frame rate, 1 to 60. Takes effect on the next frame.</summary>
    public int MaxFps
    {
        get => _maxFps;
        set => _maxFps = Math.Clamp(value, 1, 60);
    }

    public int TargetFps => Math.Min(_maxFps, Activity switch
    {
        ScreenActivity.Ambient => 20,
        ScreenActivity.Playing => 30,
        ScreenActivity.Full => 60,
        _ => 0,
    });

    public void MarkDirty() => _dirty = true;

    /// <summary>When the next frame is due, or null when nothing will be drawn until <see cref="MarkDirty"/>.</summary>
    public TimeSpan? NextDeadline(TimeSpan now)
    {
        if (_dirty)
        {
            return now;
        }

        return TargetFps == 0 ? null : (_next > now ? _next : now);
    }

    public bool ShouldRender(TimeSpan now) => _dirty || (TargetFps > 0 && now >= _next);

    /// <summary>Call after a frame was drawn at <paramref name="now"/>.</summary>
    public void OnRendered(TimeSpan now)
    {
        _dirty = false;
        int fps = TargetFps;
        if (fps == 0)
        {
            return;
        }

        var period = TimeSpan.FromTicks(TimeSpan.TicksPerSecond / fps);
        _next += period;
        if (_next <= now || _next > now + period)
        {
            // First frame, a missed slot, or a rate change: restart the grid from now.
            _next = now + period;
        }
    }
}
