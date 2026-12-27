using LeopardBar.Core.State;
using LeopardBar.Core.Themes;
using SkiaSharp;

namespace LeopardBar.Render.Themes;

/// <summary>
/// The editor's preview: the theme drawn into a panel-oriented bitmap through <see cref="PanelSurface.DrawTheme"/>, the
/// same call the agent makes before compressing a frame, so the preview is the panel's pixels. While a drag changes
/// the theme on every frame, still layers are drawn directly instead of being cached (see
/// <see cref="ThemeRenderer.CacheStatic"/>); when the drag ends the cached drawing, which the agent uses, comes back.
/// </summary>
public sealed class EditorPreview : IDisposable
{
    private readonly PanelSurface _surface;
    private ThemeRenderer? _renderer;
    private string? _assets;
    private Func<string, IVideoFrames?>? _openVideo;

    /// <param name="width">Landscape panel width (1920).</param>
    /// <param name="height">Landscape panel height (462).</param>
    /// <param name="angle">Panel angle from getInfo (usually 270).</param>
    public EditorPreview(int width, int height, int angle)
    {
        _surface = new PanelSurface(width, height, angle);
    }

    public int Width => _surface.Width;

    public int Height => _surface.Height;

    public int Angle => _surface.Angle;

    /// <summary>Panel-oriented pixels (BGRA, opaque) of the last <see cref="Draw"/>.</summary>
    public SKBitmap Bitmap => _surface.Bitmap;

    public ThemeRenderer? Renderer => _renderer;

    /// <summary>Opens a theme. Videos play when <paramref name="openVideo"/> is given.</summary>
    public void Load(LbTheme theme, string assetDirectory, Func<string, IVideoFrames?>? openVideo)
    {
        _renderer?.Dispose();
        _assets = assetDirectory;
        _openVideo = openVideo;
        _renderer = new ThemeRenderer(theme, assetDirectory, openVideo);
    }

    /// <summary>Starts over with the edited theme, keeping decoded pictures and open videos.</summary>
    public void Reset(LbTheme theme)
    {
        if (_renderer is null)
        {
            throw new InvalidOperationException("Load a theme first.");
        }

        _renderer.Reset(theme);
    }

    /// <summary>Forgets decoded media (after a picture file was replaced) by opening the theme again.</summary>
    public void ReloadMedia(LbTheme theme)
    {
        if (_assets is not null)
        {
            Load(theme, _assets, _openVideo);
        }
    }

    /// <summary>Draws one frame. <paramref name="interactive"/>: a drag is changing the theme; skip the still-layer caches.</summary>
    public void Draw(AppState state, DateTimeOffset now, bool interactive)
    {
        if (_renderer is null)
        {
            return;
        }

        _renderer.CacheStatic = !interactive;
        _renderer.ShowMusicLayers = ShowMusicLayers;
        _surface.DrawTheme(_renderer, state, now);
    }

    /// <summary>Show layers that appear only while music plays even without music, so they can be edited.</summary>
    public bool ShowMusicLayers { get; set; }

    /// <summary>
    /// Draws the theme in its own orientation (theme width by height) for the library card picture, encoded as JPEG.
    /// </summary>
    public static byte[] RenderPicture(LbTheme theme, string assetDirectory, AppState state, DateTimeOffset now, int quality = 88)
    {
        ArgumentNullException.ThrowIfNull(theme);
        using var bitmap = new SKBitmap(theme.Width, theme.Height, SKColorType.Bgra8888, SKAlphaType.Opaque);
        using (var canvas = new SKCanvas(bitmap))
        using (var renderer = new ThemeRenderer(theme, assetDirectory))
        {
            canvas.Clear(SKColors.Black);
            renderer.Draw(canvas, state, now);
        }

        using SKData jpeg = bitmap.Encode(SKEncodedImageFormat.Jpeg, quality);
        return jpeg.ToArray();
    }

    public void Dispose()
    {
        _renderer?.Dispose();
        _surface.Dispose();
    }
}
