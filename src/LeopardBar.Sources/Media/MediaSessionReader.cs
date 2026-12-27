using Windows.Media.Control;
using Windows.Storage.Streams;

namespace LeopardBar.Sources.Media;

public sealed record MediaSnapshot(
    string AppId,
    string Title,
    string Artist,
    string AlbumTitle,
    string PlaybackStatus,
    TimeSpan Position,
    TimeSpan Start,
    TimeSpan End,
    DateTimeOffset LastUpdated,
    int ThumbnailBytes,
    bool CanPause,
    bool CanNext,
    bool CanPrevious,
    bool IsCurrent);

/// <summary>Reads Windows media sessions (SMTC), the source of now-playing data for any app, Chrome included.</summary>
public static class MediaSessionReader
{
    public static async Task<List<MediaSnapshot>> ReadAllAsync()
    {
        GlobalSystemMediaTransportControlsSessionManager manager =
            await GlobalSystemMediaTransportControlsSessionManager.RequestAsync();
        GlobalSystemMediaTransportControlsSession? current = manager.GetCurrentSession();
        var list = new List<MediaSnapshot>();
        foreach (GlobalSystemMediaTransportControlsSession s in manager.GetSessions())
        {
            GlobalSystemMediaTransportControlsSessionMediaProperties props = await s.TryGetMediaPropertiesAsync();
            GlobalSystemMediaTransportControlsSessionTimelineProperties tl = s.GetTimelineProperties();
            GlobalSystemMediaTransportControlsSessionPlaybackInfo pb = s.GetPlaybackInfo();
            int thumb = 0;
            if (props.Thumbnail is not null)
            {
                using IRandomAccessStreamWithContentType stream = await props.Thumbnail.OpenReadAsync();
                thumb = (int)stream.Size;
            }

            list.Add(new MediaSnapshot(
                s.SourceAppUserModelId,
                props.Title ?? string.Empty,
                props.Artist ?? string.Empty,
                props.AlbumTitle ?? string.Empty,
                pb.PlaybackStatus.ToString(),
                tl.Position,
                tl.StartTime,
                tl.EndTime,
                tl.LastUpdatedTime,
                thumb,
                pb.Controls.IsPauseEnabled,
                pb.Controls.IsNextEnabled,
                pb.Controls.IsPreviousEnabled,
                current is not null && current.SourceAppUserModelId == s.SourceAppUserModelId));
        }

        return list;
    }
}
