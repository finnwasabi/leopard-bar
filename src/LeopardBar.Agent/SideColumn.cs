using LeopardBar.Core.Settings;
using LeopardBar.Sources.Side;

namespace LeopardBar.Agent;

/// <summary>The column on a second screen: starts, stops and restarts its window and feed as the settings change.</summary>
internal sealed class SideColumn(Action<string> log) : IDisposable
{
    private readonly Lock _gate = new();
    private SideColumnSettings _settings = new();
    private SideFeed? _feed;
    private SideWindow? _window;

    public void Apply(SideColumnSettings settings)
    {
        lock (_gate)
        {
            if (settings.SameAs(_settings))
            {
                return;
            }

            _settings = settings;
            Stop();
            if (!settings.Enabled)
            {
                log("side column: off");
                return;
            }

            log($"side column: on, {settings.Width} px wide on the {settings.ScreenWidth}x{settings.ScreenHeight} screen, {(settings.Command.Count == 0 ? "no command" : $"command every {settings.PollSeconds} s")}");
            _feed = new SideFeed(settings, AgentSettings.Directory, log);
            _window = new SideWindow(settings, _feed, log);
            _window.Start();
            _feed.Start();
        }
    }

    public void PollNow()
    {
        lock (_gate)
        {
            _feed?.PollNow();
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            Stop();
        }
    }

    private void Stop()
    {
        _window?.Dispose();
        _feed?.Dispose();
        _window = null;
        _feed = null;
    }
}
