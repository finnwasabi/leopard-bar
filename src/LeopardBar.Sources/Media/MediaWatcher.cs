using LeopardBar.Core.State;
using Windows.Foundation;
using Windows.Media.Control;
using Windows.Storage.Streams;

namespace LeopardBar.Sources.Media;

/// <summary>
/// Follows every Windows media session (SMTC) through events, so a track change reaches the panel without polling.
/// Chrome (YouTube, YouTube Music) publishes title, artist, artwork, duration and controls, but updates its timeline only
/// on play, pause, seek and track change; <see cref="NowPlaying.PositionNow"/> interpolates in between.
/// Artwork is read when the track changes, on every properties event, and twice more shortly after a track change.
/// </summary>
public sealed class MediaWatcher : IDisposable
{
    private readonly object _gate = new();
    private readonly SemaphoreSlim _refresh = new(1, 1);
    /// <summary>How long after a track change the cover is read on every refresh, in case it arrives late.</summary>
    private static readonly TimeSpan ArtworkSettle = TimeSpan.FromSeconds(5);
    private readonly Dictionary<string, (string Track, ReadOnlyMemory<byte> Art, int Version, int Generation, DateTime SettleUntil)> _art = [];
    private int _propertiesGeneration;
    private readonly List<GlobalSystemMediaTransportControlsSession> _hooked = [];
    private GlobalSystemMediaTransportControlsSessionManager? _manager;
    private int _pending;
    private bool _disposed;

    /// <summary>Raised after a refresh, with every session and the system's current session id.</summary>
    public event Action<IReadOnlyList<NowPlaying>, string?>? Changed;

    public event Action<Exception>? Failed;

    public async Task StartAsync()
    {
        _manager = await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
        _manager.SessionsChanged += OnSessionsChanged;
        _manager.CurrentSessionChanged += OnCurrentSessionChanged;
        await RefreshAsync().ConfigureAwait(false);
    }

    /// <summary>Asks the session of <paramref name="appId"/> to toggle play/pause. Returns false when it refused.</summary>
    public async Task<bool> TogglePlayPauseAsync(string appId) =>
        Find(appId) is { } s && await s.TryTogglePlayPauseAsync();

    public async Task<bool> NextAsync(string appId) => Find(appId) is { } s && await s.TrySkipNextAsync();

    public async Task<bool> PreviousAsync(string appId) => Find(appId) is { } s && await s.TrySkipPreviousAsync();

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            if (_manager is not null)
            {
                _manager.SessionsChanged -= OnSessionsChanged;
                _manager.CurrentSessionChanged -= OnCurrentSessionChanged;
            }

            Unhook();
        }

        _refresh.Dispose();
    }

    private GlobalSystemMediaTransportControlsSession? Find(string appId) =>
        _manager?.GetSessions().FirstOrDefault(s => s.SourceAppUserModelId == appId);

    private void OnSessionsChanged(GlobalSystemMediaTransportControlsSessionManager sender, SessionsChangedEventArgs args) => Schedule();

    private void OnCurrentSessionChanged(GlobalSystemMediaTransportControlsSessionManager sender, CurrentSessionChangedEventArgs args) => Schedule();

    private void OnSessionEvent(GlobalSystemMediaTransportControlsSession sender, object args) => Schedule();

    /// <summary>Coalesces bursts of events (a track change fires several) into one refresh.</summary>
    private void Schedule()
    {
        if (Interlocked.Exchange(ref _pending, 1) == 1)
        {
            return;
        }

        _ = Task.Run(async () =>
        {
            await Task.Delay(40).ConfigureAwait(false);
            Interlocked.Exchange(ref _pending, 0);
            await RefreshAsync().ConfigureAwait(false);
        });
    }

    private void ScheduleLater(TimeSpan delay) =>
        _ = Task.Run(async () =>
        {
            await Task.Delay(delay).ConfigureAwait(false);
            bool disposed;
            lock (_gate)
            {
                disposed = _disposed;
            }

            if (!disposed)
            {
                Schedule();
            }
        });

    private async Task RefreshAsync()
    {
        GlobalSystemMediaTransportControlsSessionManager? manager = _manager;
        if (manager is null)
        {
            return;
        }

        await _refresh.WaitAsync().ConfigureAwait(false);
        try
        {
            IReadOnlyList<GlobalSystemMediaTransportControlsSession> sessions = manager.GetSessions();
            Rehook(sessions);
            string? current = manager.GetCurrentSession()?.SourceAppUserModelId;
            var list = new List<NowPlaying>(sessions.Count);
            foreach (GlobalSystemMediaTransportControlsSession s in sessions)
            {
                NowPlaying? np = await ReadAsync(s).ConfigureAwait(false);
                if (np is not null)
                {
                    list.Add(np);
                }
            }

            Changed?.Invoke(list, current);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            // WinRT surfaces failures (a player closing mid-read) as COMException and friends.
            Failed?.Invoke(ex);
        }
        finally
        {
            _refresh.Release();
        }
    }

    private async Task<NowPlaying?> ReadAsync(GlobalSystemMediaTransportControlsSession s)
    {
        GlobalSystemMediaTransportControlsSessionMediaProperties props = await s.TryGetMediaPropertiesAsync();
        if (props is null || string.IsNullOrEmpty(props.Title))
        {
            return null;
        }

        GlobalSystemMediaTransportControlsSessionPlaybackInfo pb = s.GetPlaybackInfo();
        GlobalSystemMediaTransportControlsSessionTimelineProperties tl = s.GetTimelineProperties();
        string app = s.SourceAppUserModelId;
        string track = props.Title + "\n" + props.Artist + "\n" + props.AlbumTitle;
        (string Track, ReadOnlyMemory<byte> Art, int Version, int Generation, DateTime SettleUntil) art;
        lock (_gate)
        {
            _art.TryGetValue(app, out art);
        }

        // Chrome publishes a new track's title before its artwork: the first properties event of a track still carries the
        // previous cover, and the real one follows in a later event with the same title. Reading the cover only when the
        // title changed kept the previous track's cover all song long. So read it again on every
        // properties event and, after a track change, on two late checks, and keep the version when the bytes are equal.
        int generation = Volatile.Read(ref _propertiesGeneration);
        bool newTrack = art.Track != track;
        if (newTrack || art.Generation != generation || DateTime.UtcNow < art.SettleUntil)
        {
            ReadOnlyMemory<byte> bytes = props.Thumbnail is null ? ReadOnlyMemory<byte>.Empty : await ReadAllAsync(props.Thumbnail).ConfigureAwait(false);
            bool same = !newTrack && bytes.Span.SequenceEqual(art.Art.Span);
            art = (track, same ? art.Art : bytes, same ? art.Version : art.Version + 1, generation,
                newTrack ? DateTime.UtcNow + ArtworkSettle : art.SettleUntil);
            lock (_gate)
            {
                _art[app] = art;
            }

            if (newTrack)
            {
                ScheduleLater(TimeSpan.FromSeconds(1.5));
                ScheduleLater(TimeSpan.FromSeconds(4));
            }
        }

        return new NowPlaying
        {
            AppId = app,
            Title = props.Title,
            Artist = props.Artist ?? string.Empty,
            Album = props.AlbumTitle ?? string.Empty,
            IsPlaying = pb.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing,
            Position = tl.Position,
            Duration = tl.EndTime - tl.StartTime,
            PositionAt = tl.LastUpdatedTime == default ? DateTimeOffset.Now : tl.LastUpdatedTime,
            Artwork = art.Art,
            ArtworkVersion = art.Version,
            CanPause = pb.Controls.IsPauseEnabled,
            CanNext = pb.Controls.IsNextEnabled,
            CanPrevious = pb.Controls.IsPreviousEnabled,
        };
    }

    private static async Task<ReadOnlyMemory<byte>> ReadAllAsync(IRandomAccessStreamReference reference)
    {
        using IRandomAccessStreamWithContentType stream = await reference.OpenReadAsync();
        if (stream.Size is 0 or > 8 * 1024 * 1024)
        {
            return ReadOnlyMemory<byte>.Empty;
        }

        using var reader = new DataReader(stream);
        uint size = (uint)stream.Size;
        await reader.LoadAsync(size);
        var bytes = new byte[size];
        reader.ReadBytes(bytes);
        return bytes;
    }

    private void Rehook(IReadOnlyList<GlobalSystemMediaTransportControlsSession> sessions)
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            Unhook();
            foreach (GlobalSystemMediaTransportControlsSession s in sessions)
            {
                s.MediaPropertiesChanged += OnMediaPropertiesChanged;
                s.PlaybackInfoChanged += OnPlaybackInfoChanged;
                s.TimelinePropertiesChanged += OnTimelinePropertiesChanged;
                _hooked.Add(s);
            }
        }
    }

    private void Unhook()
    {
        foreach (GlobalSystemMediaTransportControlsSession s in _hooked)
        {
            s.MediaPropertiesChanged -= OnMediaPropertiesChanged;
            s.PlaybackInfoChanged -= OnPlaybackInfoChanged;
            s.TimelinePropertiesChanged -= OnTimelinePropertiesChanged;
        }

        _hooked.Clear();
    }

    private void OnMediaPropertiesChanged(GlobalSystemMediaTransportControlsSession sender, MediaPropertiesChangedEventArgs args)
    {
        Interlocked.Increment(ref _propertiesGeneration);
        OnSessionEvent(sender, args);
    }

    private void OnPlaybackInfoChanged(GlobalSystemMediaTransportControlsSession sender, PlaybackInfoChangedEventArgs args) => OnSessionEvent(sender, args);

    private void OnTimelinePropertiesChanged(GlobalSystemMediaTransportControlsSession sender, TimelinePropertiesChangedEventArgs args) => OnSessionEvent(sender, args);
}
