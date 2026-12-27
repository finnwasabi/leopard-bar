namespace LeopardBar.Core.Themes;

/// <summary>Called with the newest decoded frame: 32-bit BGRX pixels, top row first.</summary>
public delegate void VideoFrameAction(IntPtr pixels, int width, int height, int stride);

/// <summary>A looping video that keeps its newest decoded frame ready for the renderer.</summary>
public interface IVideoFrames : IDisposable
{
    /// <summary>Size of the newest decoded frame (the requested size once applied), or 0 before the first frame.</summary>
    int Width { get; }

    int Height { get; }

    /// <summary>Size of the video in the file, or 0 until it is open. Placement math uses this, not the decoded size.</summary>
    int NativeWidth { get; }

    int NativeHeight { get; }

    /// <summary>Counts decoded frames; changes when a new frame is ready.</summary>
    long Version { get; }

    /// <summary>
    /// Asks for frames decoded at about <paramref name="width"/> by <paramref name="height"/> pixels: the size the video
    /// covers where it is drawn. The decoder only shrinks; it may round the size and may ignore the request. Cheap to call
    /// on every frame (nothing happens when the size is unchanged).
    /// </summary>
    void RequestSize(int width, int height);

    /// <summary>
    /// Runs <paramref name="draw"/> with the newest frame while the decoder cannot overwrite it. Returns false when no frame
    /// has been decoded yet (or the video failed).
    /// </summary>
    bool UseLatest(VideoFrameAction draw);
}
