using System.Globalization;
using LeopardBar.Core.Editor;
using LeopardBar.Core.State;
using LeopardBar.Core.Themes;
using SkiaSharp;

namespace LeopardBar.Render.Themes;

/// <summary>
/// Draws a <see cref="LbTheme"/> with live data. Placement follows the vendor's CSS model (docs/HT-FORMAT.md): box at
/// (x, y), alignment for values, then translate, rotate and scale around the box center.
/// <para>
/// Static runs of layers (text, shapes, images, and the background unless it is a video) are drawn once into cached
/// images; each frame draws the cached runs and only the layers that change.
/// </para>
/// </summary>
public sealed class ThemeRenderer : IDisposable
{
    private const int MaxCachedRuns = 4;
    private static readonly TimeSpan SampleInterval = TimeSpan.FromMilliseconds(500);
    private static readonly SKSamplingOptions Sampling = new(SKFilterMode.Linear, SKMipmapMode.Linear);

    /// <summary>Video frames are new images every frame: mipmaps would be rebuilt each time, so filter without them.</summary>
    private static readonly SKSamplingOptions VideoSampling = new(SKFilterMode.Linear, SKMipmapMode.None);

    private static readonly SKSamplingOptions Nearest = new(SKFilterMode.Nearest, SKMipmapMode.None);

    private readonly string _assets;
    private readonly ThemeText _text = new();
    private readonly SKPaint _fill = new() { IsAntialias = true, Style = SKPaintStyle.Fill };
    private readonly SKPaint _stroke = new() { IsAntialias = true, Style = SKPaintStyle.Stroke };
    private readonly SKPaint _image = new() { IsAntialias = true };
    private readonly Dictionary<string, SKImage?> _images = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, IVideoFrames?> _videos = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _sharedVideos = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<ThemeLayer, Queue<double>> _history = [];
    private readonly List<Segment> _segments = [];
    private readonly Func<string, IVideoFrames?>? _openVideo;
    private readonly List<string> _warnings = [];
    private bool _backgroundCached;
    private bool _cachesBuilt;
    private SKMatrix _cacheMatrix;
    private SKSizeI _cacheSize;
    private readonly Dictionary<(string, ThemeText.Style, float), (string, ThemeText.Style)> _fitCache = [];
    private readonly SKPaint _blit = new();
    private readonly SKPaint _layerPaint = new();
    private DateTimeOffset _lastSample;
    private int _artworkVersion = -1;
    private SKImage? _artwork;

    private sealed class Segment
    {
        public List<ThemeLayer> Layers { get; } = [];

        public bool Static { get; init; }

        public SKImage? Cache { get; set; }

        public bool Opaque { get; set; }

        /// <summary>Device position of the cache's top left.</summary>
        public SKPoint Offset { get; set; }
    }

    /// <param name="theme">The theme to draw.</param>
    /// <param name="assetDirectory">Folder holding the theme's media.</param>
    /// <param name="openVideo">Opens a looping video by absolute path; null draws videos as their first frame never (black).</param>
    public ThemeRenderer(LbTheme theme, string assetDirectory, Func<string, IVideoFrames?>? openVideo = null)
    {
        Theme = theme ?? throw new ArgumentNullException(nameof(theme));
        _assets = assetDirectory ?? throw new ArgumentNullException(nameof(assetDirectory));
        _openVideo = openVideo;
        Build();
    }

    /// <summary>
    /// Starts over with <paramref name="theme"/> (the editor calls this after every change): layer runs, caches and
    /// sparkline history are rebuilt; decoded pictures and open videos are kept, so this is cheap.
    /// </summary>
    public void Reset(LbTheme theme)
    {
        Theme = theme ?? throw new ArgumentNullException(nameof(theme));
        foreach (Segment s in _segments)
        {
            s.Cache?.Dispose();
        }

        _segments.Clear();
        _history.Clear();
        _warnings.Clear();
        _cachesBuilt = false;
        _backgroundCached = false;
        HasClock = false;
        HasVideo = false;
        Build();
    }

    private void Build()
    {
        LbTheme theme = Theme;
        var leaves = new List<ThemeLayer>();
        Flatten(theme.Layers, leaves);
        foreach (ThemeLayer layer in leaves)
        {
            bool isStatic = IsStatic(layer);
            if (_segments.Count == 0 || _segments[^1].Static != isStatic)
            {
                _segments.Add(new Segment { Static = isStatic });
            }

            _segments[^1].Layers.Add(layer);
            if (layer.Type == LayerType.Sparkline)
            {
                _history[layer] = new Queue<double>(Enumerable.Repeat(0.0, 19));
            }

            if (layer.Key is { } key && DataKeys.IsClock(key) && (layer.Format is null || layer.Format.Contains('s')))
            {
                HasClock = true;
            }

            if (layer.Type == LayerType.Video)
            {
                HasVideo = true;
            }
        }

        HasVideo |= theme.Background.Media is { } bg && HtImporter.IsVideo(bg);

        // One player serves every layer that names the same file; when sizes differ it stays at the native size.
        _sharedVideos.Clear();
        foreach (IGrouping<string, string> use in leaves.Where(l => l.Type == LayerType.Video && l.Media is not null).Select(l => l.Media!)
            .Append(theme.Background.Media ?? string.Empty).Where(m => m.Length > 0).GroupBy(m => m, StringComparer.OrdinalIgnoreCase))
        {
            if (use.Count() > 1)
            {
                _sharedVideos.Add(use.Key);
            }
        }
        HasSparkline = _history.Count > 0;
        HasMedia = leaves.Any(l => l.Type is LayerType.NowPlaying or LayerType.Lyric || l.Key?.StartsWith("media.", StringComparison.Ordinal) == true
            || l.ShowWhen == LayerOptions.Music);
        _hasMusicLayers = leaves.Any(l => l.ShowWhen == LayerOptions.Music);
        HasMotion = _hasMusicLayers || leaves.Any(Scrolls);

        foreach (string family in leaves.SelectMany(Families).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (ThemeFonts.Resolve(family, false, false) is { Substituted: true } f)
            {
                _warnings.Add($"Font {family} is not installed; using {f.Used}.");
            }
        }
    }

    public LbTheme Theme { get; private set; }

    /// <summary>
    /// Draw still layers once into cached images (default). The editor turns this off while a drag changes the theme on
    /// every frame, where rebuilding the caches would cost more than drawing every layer.
    /// </summary>
    public bool CacheStatic { get; set; } = true;

    /// <summary>Font substitutions and media that failed to load.</summary>
    public IReadOnlyList<string> Warnings => _warnings;

    /// <summary>Pixel bytes of the decoded pictures, cover art and cached static runs this renderer holds.</summary>
    public long HeldImageBytes =>
        _segments.Sum(s => s.Cache is { } c ? (long)c.Width * c.Height * 4 : 0)
        + _images.Values.Sum(i => i is null ? 0 : (long)i.Width * i.Height * 4)
        + (_artwork is { } a ? (long)a.Width * a.Height * 4 : 0);

    /// <summary>A video plays: draw at 30 fps.</summary>
    public bool HasVideo { get; private set; }

    /// <summary>A clock with seconds: draw every second.</summary>
    public bool HasClock { get; private set; }

    /// <summary>Sparklines sample every 500 ms.</summary>
    public bool HasSparkline { get; private set; }

    public bool HasMedia { get; private set; }

    /// <summary>
    /// The last frame moved something on its own (text sliding, music layers fading): draw the next frame soon even if
    /// no data changed.
    /// </summary>
    public bool Animating { get; private set; }

    /// <summary>The theme has sliding text or music layers, so frames can move without new data.</summary>
    public bool HasMotion { get; private set; }

    /// <summary>Battery level at or below which battery values use their <see cref="ThemeLayer.LowColor"/>.</summary>
    public int LowBatteryPercent { get; set; } = 15;

    /// <summary>The layer's text color for this data: <see cref="ThemeLayer.LowColor"/> when a battery it shows is low.</summary>
    private SKColor TextColor(ThemeLayer layer, AppState state)
    {
        if (layer.LowColor is { } low && layer.Key is { } key && key.EndsWith(".battery", StringComparison.Ordinal)
            && DataKeys.DevicesFor(key, state) is { Count: 1 } one && one.Any(d => d.Percent is { } p && p <= LowBatteryPercent && !d.Charging))
        {
            return ParseColor(low, SKColors.Red);
        }

        return ParseColor(layer.Color, SKColors.White);
    }

    /// <summary>Draw layers shown only while music plays even without music (the editor, so they can be edited).</summary>
    public bool ShowMusicLayers { get; set; }

    /// <summary>How long music layers stay after playback stops (track changes report "nothing" for a moment).</summary>
    public static readonly TimeSpan MusicHold = TimeSpan.FromSeconds(4);

    private static readonly TimeSpan MusicFade = TimeSpan.FromMilliseconds(350);

    /// <summary>Slide speed of text too long for its box, theme units per second, and the pause at each end.</summary>
    private const double ScrollSpeed = 32;

    private const double ScrollPause = 2.5;

    private bool _hasMusicLayers;
    private float _musicAlpha = -1;
    private DateTimeOffset _musicTick;
    private DateTimeOffset _lastPlaying = DateTimeOffset.MinValue;

    /// <summary>Opacity of music layers for this frame: fades toward shown while music plays (and for the hold after).</summary>
    private void UpdateMusic(AppState state, DateTimeOffset now)
    {
        if (!_hasMusicLayers)
        {
            return;
        }

        if (state.Media is { IsPlaying: true })
        {
            _lastPlaying = now;
        }

        float target = ShowMusicLayers || now - _lastPlaying < MusicHold ? 1 : 0;
        if (_musicAlpha < 0)
        {
            _musicAlpha = target;
        }
        else
        {
            double dt = Math.Clamp((now - _musicTick).TotalSeconds, 0, 0.1);
            float step = (float)(dt / MusicFade.TotalSeconds);
            _musicAlpha = target > _musicAlpha ? Math.Min(target, _musicAlpha + step) : Math.Max(target, _musicAlpha - step);
        }

        _musicTick = now;
        if (_musicAlpha != target)
        {
            Animating = true;
        }
    }

    /// <summary>Left shift of text sliding in a box <paramref name="room"/> wide: pause, slide, pause, slide back.</summary>
    private static float ScrollOffset(float full, float room, DateTimeOffset now)
    {
        double travel = full - room;
        double move = travel / ScrollSpeed;
        double period = 2 * (ScrollPause + move);
        double t = (now.ToUnixTimeMilliseconds() / 1000.0) % period;
        double x = t < ScrollPause ? 0
            : t < ScrollPause + move ? (t - ScrollPause) * ScrollSpeed
            : t < (2 * ScrollPause) + move ? travel
            : travel - ((t - (2 * ScrollPause) - move) * ScrollSpeed);
        return (float)Math.Clamp(x, 0, travel);
    }

    /// <summary>
    /// Sets the canvas transform so theme coordinates land on a <paramref name="width"/> × <paramref name="height"/>
    /// landscape canvas. A portrait theme is turned 90 degrees clockwise (its top at the right edge), which on the panel
    /// is the same as sending it unrotated in the panel's native portrait frame.
    /// </summary>
    public static void ApplyOrientation(SKCanvas canvas, LbTheme theme, int width, int height)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        ArgumentNullException.ThrowIfNull(theme);

        // Canvas calls, not OrientationMatrix: Skia snaps the 90 degree rotation to exact 0 and 1, which the frames the
        // agent has sent so far were drawn with.
        bool canvasPortrait = height > width;
        if (theme.IsPortrait != canvasPortrait)
        {
            canvas.Translate(width, 0);
            canvas.RotateDegrees(90);
            (width, height) = (height, width);
        }

        if (theme.Width != width || theme.Height != height)
        {
            canvas.Scale((float)width / theme.Width, (float)height / theme.Height);
        }
    }

    /// <summary>The transform <see cref="ApplyOrientation"/> applies (theme to landscape canvas), for mapping editor pointer positions.</summary>
    public static SKMatrix OrientationMatrix(LbTheme theme, int width, int height)
    {
        ArgumentNullException.ThrowIfNull(theme);
        SKMatrix m = SKMatrix.Identity;
        bool canvasPortrait = height > width;
        if (theme.IsPortrait != canvasPortrait)
        {
            m = SKMatrix.CreateTranslation(width, 0).PreConcat(SKMatrix.CreateRotationDegrees(90));
            (width, height) = (height, width);
        }

        if (theme.Width != width || theme.Height != height)
        {
            m = m.PreConcat(SKMatrix.CreateScale((float)width / theme.Width, (float)height / theme.Height));
        }

        return m;
    }

    /// <summary>Draws one frame in theme coordinates.</summary>
    public void Draw(SKCanvas canvas, AppState state, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(canvas);
        ArgumentNullException.ThrowIfNull(state);
        Animating = false;
        UpdateMusic(state, now);
        Sample(state, now);
        if (!CacheStatic)
        {
            DrawUncached(canvas, state, now);
            return;
        }

        EnsureCaches(canvas);
        if (!_backgroundCached)
        {
            DrawBackground(canvas);
        }

        foreach (Segment segment in _segments)
        {
            if (segment.Cache is { } cache)
            {
                // Caches are in device pixels (already rotated for the panel): an axis aligned 1:1 blit.
                canvas.Save();
                canvas.ResetMatrix();
                _blit.BlendMode = segment.Opaque ? SKBlendMode.Src : SKBlendMode.SrcOver;
                canvas.DrawImage(cache, segment.Offset.X, segment.Offset.Y, Nearest, _blit);
                canvas.Restore();
                continue;
            }

            foreach (ThemeLayer layer in segment.Layers)
            {
                DrawLayer(canvas, layer, state, now);
            }
        }
    }

    private void DrawUncached(SKCanvas canvas, AppState state, DateTimeOffset now)
    {
        if (_cachesBuilt)
        {
            // Back from cached drawing: drop the caches so they are rebuilt for the theme as it is then.
            foreach (Segment s in _segments)
            {
                s.Cache?.Dispose();
                s.Cache = null;
            }

            _cachesBuilt = false;
            _backgroundCached = false;
        }

        DrawBackground(canvas);
        foreach (Segment segment in _segments)
        {
            foreach (ThemeLayer layer in segment.Layers)
            {
                DrawLayer(canvas, layer, state, now);
            }
        }
    }

    /// <summary>
    /// The layer's box as drawn with this data: left edge after alignment, top, and size (text is measured). Groups
    /// have no box of their own; measure their children.
    /// </summary>
    public LayerBox Measure(ThemeLayer layer, AppState state, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(layer);
        ArgumentNullException.ThrowIfNull(state);
        (float left, float w, float h) = Box(layer, state, now, out _, out _);
        return new LayerBox(left, layer.Y, w, h);
    }

    private void Sample(AppState state, DateTimeOffset now)
    {
        if (_history.Count == 0 || now - _lastSample < SampleInterval)
        {
            return;
        }

        _lastSample = now;
        foreach ((ThemeLayer layer, Queue<double> values) in _history)
        {
            double v = layer.Key is { } key ? DataKeys.Resolve(key, state, now).Number ?? 0 : 0;
            values.Enqueue(v);
            while (values.Count > 19)
            {
                values.Dequeue();
            }
        }
    }

    /// <summary>
    /// Builds the static run caches in the destination's device space (its total matrix and pixel size), so drawing them
    /// is a plain 1:1 copy even on the rotated panel canvas. Rebuilt when the destination matrix or size changes.
    /// </summary>
    private void EnsureCaches(SKCanvas target)
    {
        SKMatrix matrix = target.TotalMatrix;
        SKRectI device = target.DeviceClipBounds;
        if (_cachesBuilt && matrix == _cacheMatrix && device.Size == _cacheSize)
        {
            return;
        }

        foreach (Segment old in _segments)
        {
            old.Cache?.Dispose();
            old.Cache = null;
        }

        _segments.RemoveAll(seg => seg.Static && seg.Layers.Count == 0);
        _backgroundCached = false;
        _cachesBuilt = true;
        _cacheMatrix = matrix;
        _cacheSize = device.Size;
        bool backgroundStatic = !(Theme.Background.Media is { } bg && HtImporter.IsVideo(bg));
        if (backgroundStatic && (_segments.Count == 0 || !_segments[0].Static))
        {
            // The first run is dynamic (or there are no layers): the still background gets a cached run of its own.
            _segments.Insert(0, new Segment { Static = true });
        }

        int cached = 0;
        for (int i = 0; i < _segments.Count && cached < MaxCachedRuns; i++)
        {
            Segment s = _segments[i];
            if (!s.Static)
            {
                continue;
            }

            bool withBackground = i == 0 && backgroundStatic;

            // A run over the background covers the whole frame; other runs (often a few labels) only their bounds.
            SKRectI area = device;
            if (!withBackground)
            {
                SKRect bounds = SKRect.Empty;
                foreach (ThemeLayer layer in s.Layers.Where(l => l.Visible && l.Opacity > 0))
                {
                    SKRect b = matrix.MapRect(PaintBounds(layer));
                    bounds = bounds.IsEmpty ? b : SKRect.Union(bounds, b);
                }

                area = SKRectI.Intersect(SKRectI.Ceiling(bounds), device);
                if (area.IsEmpty)
                {
                    // Nothing visible: an empty cache keeps the run from being drawn every frame.
                    area = new SKRectI(0, 0, 1, 1);
                }
            }

            var info = new SKImageInfo(area.Width, area.Height, SKColorType.Bgra8888,
                withBackground ? SKAlphaType.Opaque : SKAlphaType.Premul);
            using SKSurface surface = SKSurface.Create(info);
            SKCanvas c = surface.Canvas;
            c.Clear(SKColors.Transparent);
            c.SetMatrix(SKMatrix.CreateTranslation(-area.Left, -area.Top).PreConcat(matrix));
            s.Offset = new SKPoint(area.Left, area.Top);
            if (withBackground)
            {
                DrawBackground(c);
                _backgroundCached = true;
                s.Opaque = true;
            }

            foreach (ThemeLayer layer in s.Layers)
            {
                DrawLayer(c, layer, new AppState(), default);
            }

            s.Cache = surface.Snapshot();
            cached++;
        }

        // Decoded images that only feed cached runs are not needed until the caches are rebuilt (they decode again
        // then). Theme 1747035694000_QYbk held about 10 MB of them for nothing.
        var stillUsed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!_backgroundCached && Theme.Background.Media is { } bgMedia)
        {
            stillUsed.Add(bgMedia);
        }

        foreach (Segment seg in _segments.Where(seg => seg.Cache is null))
        {
            foreach (ThemeLayer layer in seg.Layers)
            {
                if (layer.Media is { } m)
                {
                    stillUsed.Add(m);
                }
            }
        }

        foreach (string name in _images.Keys.Where(k => !stillUsed.Contains(k)).ToList())
        {
            _images[name]?.Dispose();
            _images.Remove(name);
        }
    }

    private void DrawBackground(SKCanvas canvas)
    {
        canvas.Clear(ParseColor(Theme.Background.Color, SKColors.Black));
        if (Theme.Background.Media is not { } media)
        {
            return;
        }

        ThemeCrop crop = Theme.Background.Crop;
        if (HtImporter.IsVideo(media))
        {
            if (Video(media) is not { NativeWidth: > 0 } video)
            {
                return;
            }

            // Placement follows the video's own size; the decoder is asked for the size it is drawn at, so the frame
            // arrives (nearly) 1:1 instead of at full size to be shrunk here.
            SKRect dest = CroppedRect(video.NativeWidth, video.NativeHeight, crop);
            RequestCoverSize(media, video, dest.Width, dest.Height);
            video.UseLatest((ptr, w, h, stride) =>
            {
                using SKImage frame = SKImage.FromPixels(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Opaque), ptr, stride);
                DrawCropped(canvas, frame, dest, VideoSampling, 1.5f);
            });
            return;
        }

        if (Image(media) is { } image)
        {
            DrawCropped(canvas, image, CroppedRect(image.Width, image.Height, crop), Sampling, 0.5f);
        }
    }

    /// <summary>
    /// Asks <paramref name="video"/> for frames that just cover <paramref name="width"/> by <paramref name="height"/> theme
    /// units (one unit is one panel pixel), keeping the video's aspect ratio.
    /// </summary>
    private void RequestCoverSize(string name, IVideoFrames video, float width, float height)
    {
        if (_sharedVideos.Contains(name))
        {
            video.RequestSize(0, 0);
            return;
        }

        float scale = Math.Max(width / video.NativeWidth, height / video.NativeHeight);
        video.RequestSize((int)MathF.Round(video.NativeWidth * scale), (int)MathF.Round(video.NativeHeight * scale));
    }

    /// <summary>Vendor background placement: scale by 100 / max(w, h) of the crop, shift by -x%, -y% of the drawn size.</summary>
    private SKRect CroppedRect(float sourceWidth, float sourceHeight, ThemeCrop crop)
    {
        float w = Theme.Width;
        float h = Theme.Height;
        float k = 100f / Math.Max(1e-3f, Math.Max(crop.Width, crop.Height));
        float dw, dh;
        if (Theme.Background.Fill)
        {
            dw = w * k;
            dh = h * k;
        }
        else if (crop.Width >= crop.Height)
        {
            dw = w * k;
            dh = dw * sourceHeight / sourceWidth;
        }
        else
        {
            dh = h * k;
            dw = dh * sourceWidth / sourceHeight;
        }

        float dx = -crop.X / 100f * dw;
        float dy = -crop.Y / 100f * dh;
        return SKRect.Create(dx, dy, dw, dh);
    }

    /// <summary>Draws <paramref name="image"/> into <paramref name="dest"/>, clipped to the canvas.</summary>
    /// <param name="snap">
    /// When the image is within this many pixels of the destination size, it is drawn 1:1 at whole pixels without
    /// filtering, which is exact under the panel's 90 degree rotation and several times cheaper. Decoded video frames are
    /// rounded to even sizes, so they get 1.5 pixels.
    /// </param>
    private void DrawCropped(SKCanvas canvas, SKImage image, SKRect dest, SKSamplingOptions sampling, float snap)
    {
        float w = Theme.Width;
        float h = Theme.Height;
        float dx = dest.Left, dy = dest.Top, dw = dest.Width, dh = dest.Height;
        if (MathF.Abs(dw - image.Width) <= snap && MathF.Abs(dh - image.Height) <= snap)
        {
            dw = image.Width;
            dh = image.Height;
            dx = MathF.Round(dx);
            dy = MathF.Round(dy);
            sampling = Nearest;
        }
        canvas.Save();
        canvas.ClipRect(new SKRect(0, 0, w, h));
        canvas.DrawImage(image, new SKRect(dx, dy, dx + dw, dy + dh), sampling, _image);
        canvas.Restore();
    }

    private void DrawLayer(SKCanvas canvas, ThemeLayer layer, AppState state, DateTimeOffset now)
    {
        float opacity = layer.Opacity;
        if (layer.ShowWhen == LayerOptions.Music)
        {
            opacity *= _musicAlpha < 0 ? (ShowMusicLayers ? 1 : 0) : _musicAlpha;
        }

        if (!layer.Visible || opacity <= 0)
        {
            return;
        }

        (float left, float w, float h) = Box(layer, state, now, out string? text, out ThemeText.Style style);
        int save;
        if (opacity < 1)
        {
            _layerPaint.Color = SKColors.White.WithAlpha((byte)(opacity * 255));
            save = canvas.SaveLayer(_layerPaint);
        }
        else
        {
            save = canvas.Save();
        }
        canvas.Concat(LayerMatrix(layer, left, w, h));
        switch (layer.Type)
        {
            case LayerType.Text:
            case LayerType.Value:
            case LayerType.Lyric:
                SKColor textColor = TextColor(layer, state);
                if (Scrolls(layer) && _text.Measure(text!, style).Width is var full && full > w + 0.5f)
                {
                    // Too long: clip to the box and slide slowly, so the text keeps its size.
                    canvas.ClipRect(new SKRect(0, -h, w, h * 2));
                    _text.Draw(canvas, text!, -ScrollOffset(full, w, now), 0, style, textColor);
                    Animating = true;
                }
                else if (layer.LowColor is not null && layer.Key is { } listKey && DataKeys.IsListKey(listKey)
                    && DataKeys.LevelPieces(listKey, state) is { Count: > 1 } pieces && text == string.Join(DataKeys.ListSeparator, pieces.Select(p => p.Text)))
                {
                    // Several devices: only the low one turns red. Each piece starts where the joined text has it.
                    SKColor normal = ParseColor(layer.Color, SKColors.White);
                    SKColor low = ParseColor(layer.LowColor, SKColors.Red);
                    string before = string.Empty;
                    foreach ((string piece, DeviceBattery device) in pieces)
                    {
                        float x = before.Length == 0 ? 0 : _text.Measure(before, style).Width;
                        bool isLow = device.Percent is { } p && p <= LowBatteryPercent && !device.Charging;
                        _text.Draw(canvas, piece, x, 0, style, isLow ? low : normal);
                        before += piece + DataKeys.ListSeparator;
                    }
                }
                else
                {
                    _text.Draw(canvas, text!, 0, 0, style, textColor);
                }

                break;
            case LayerType.Bar:
                DrawBar(canvas, layer, Percent(layer, state, now), w, h);
                break;
            case LayerType.Ring:
                DrawRing(canvas, layer, Percent(layer, state, now), w, h);
                break;
            case LayerType.Sparkline:
                DrawSparkline(canvas, layer, w, h);
                break;
            case LayerType.Shape:
                DrawShape(canvas, layer, w, h);
                break;
            case LayerType.Image:
                if (Image(layer.Media) is { } image)
                {
                    ClipCorners(canvas, layer, w, h);
                    DrawCover(canvas, image, new SKRect(0, 0, w, h));
                }

                break;
            case LayerType.Video:
                ClipCorners(canvas, layer, w, h);
                if (Video(layer.Media) is { NativeWidth: > 0 } layerVideo)
                {
                    RequestCoverSize(layer.Media!, layerVideo, w * MathF.Abs(layer.ScaleX), h * MathF.Abs(layer.ScaleY));
                }

                Video(layer.Media)?.UseLatest((ptr, fw, fh, stride) =>
                {
                    using SKImage frame = SKImage.FromPixels(new SKImageInfo(fw, fh, SKColorType.Bgra8888, SKAlphaType.Opaque), ptr, stride);
                    DrawCover(canvas, frame, new SKRect(0, 0, w, h), VideoSampling);
                });
                break;
            case LayerType.NowPlaying:
                DrawNowPlaying(canvas, layer, state, w, h);
                break;
        }

        canvas.RestoreToCount(save);
    }

    /// <summary>Rounded corners for pictures and videos (Radius in theme units, at most half the shorter side).</summary>
    private static void ClipCorners(SKCanvas canvas, ThemeLayer layer, float w, float h)
    {
        if (layer.Radius > 0)
        {
            using var clip = new SKRoundRect(new SKRect(0, 0, w, h), Math.Min(layer.Radius, Math.Min(w, h) / 2));
            canvas.ClipRoundRect(clip, antialias: true);
        }
    }

    /// <summary>The layer's box before its transform: left edge after alignment, width and height.</summary>
    private (float Left, float Width, float Height) Box(ThemeLayer layer, AppState state, DateTimeOffset now, out string? text, out ThemeText.Style style)
    {
        text = null;
        style = default;
        float w, h;
        switch (layer.Type)
        {
            case LayerType.Text:
            case LayerType.Value:
            case LayerType.Lyric:
                ThemeFont f = layer.Font ?? new ThemeFont();
                style = ThemeText.StyleFor(f.Family, f.Size, f.Bold, f.Italic, f.Underline);
                text = LayerText(layer, state, now);
                if (layer.MaxWidth is { } maxWidth && !Scrolls(layer))
                {
                    (text, style) = Fit(text, style, maxWidth);
                }

                (w, h) = _text.Measure(text, style);
                if (Scrolls(layer))
                {
                    // The box is the room; DrawLayer slides the full text inside it.
                    w = Math.Min(w, layer.MaxWidth!.Value);
                }
                break;
            case LayerType.Image:
                w = layer.Width ?? 100;
                h = layer.Height ?? (Image(layer.Media) is { } img ? w * img.Height / img.Width : w);
                break;
            case LayerType.Video:
                w = layer.Width ?? 100;
                IVideoFrames? v = Video(layer.Media);
                h = layer.Height ?? (v is { NativeWidth: > 0 } ? w * v.NativeHeight / v.NativeWidth : w * 9 / 16);
                break;
            default:
                w = layer.Width ?? 100;
                h = layer.Height ?? 100;
                break;
        }

        float left = layer.X;
        if (layer.Type is LayerType.Value or LayerType.Lyric)
        {
            left -= layer.Align switch
            {
                "right" => w,
                "center" => w / 2,
                _ => 0,
            };
        }

        return (left, w, h);
    }

    /// <summary>CSS transform of the box: translate(tx, ty) rotate(r) scale(sx, sy) around the box center.</summary>
    private static SKMatrix LayerMatrix(ThemeLayer layer, float left, float w, float h)
    {
        SKMatrix m = SKMatrix.CreateTranslation(left + (w / 2) + layer.Tx, layer.Y + (h / 2) + layer.Ty);
        if (layer.Rotate != 0)
        {
            m = m.PreConcat(SKMatrix.CreateRotationDegrees(layer.Rotate));
        }

        if (layer.ScaleX != 1 || layer.ScaleY != 1)
        {
            m = m.PreConcat(SKMatrix.CreateScale(layer.ScaleX, layer.ScaleY));
        }

        return m.PreConcat(SKMatrix.CreateTranslation(-w / 2, -h / 2));
    }

    /// <summary>Theme space bounds of what a static layer paints, with room for glyph overhang, borders and anti-aliasing.</summary>
    private SKRect PaintBounds(ThemeLayer layer)
    {
        (float left, float w, float h) = Box(layer, new AppState(), default, out _, out _);
        float pad = 2 + layer.BorderWidth + ((layer.Font?.Size ?? 0) * 0.5f);
        return LayerMatrix(layer, left, w, h).MapRect(new SKRect(-pad, -pad, w + pad, h + pad));
    }

    private static string LayerText(ThemeLayer layer, AppState state, DateTimeOffset now)
    {
        if (layer.Type == LayerType.Text)
        {
            return layer.Text ?? string.Empty;
        }

        if (layer.Key is null)
        {
            return string.Empty;
        }

        DataValue value = DataKeys.Resolve(layer.Key, state, now, layer.Format);
        if (layer.Type == LayerType.Lyric)
        {
            return value.Text ?? string.Empty;
        }

        string unit = layer.HideUnit ? string.Empty : layer.Unit ?? DataKeys.DefaultUnit(layer.Key);
        return value switch
        {
            // A single device's level: mark it while it charges (plural keys mark each level themselves).
            { Number: { } n } when layer.Key.EndsWith(".battery", StringComparison.Ordinal)
                && DataKeys.DevicesFor(layer.Key, state) is [{ Charging: true }] => DataKeys.FormatNumber(n, layer.Decimals) + unit + DataKeys.ChargingMark,
            { Number: { } n } => DataKeys.FormatNumber(n, layer.Decimals) + unit,
            { Text: { } t } => t,
            _ => "--" + unit,
        };
    }

    private static float Percent(ThemeLayer layer, AppState state, DateTimeOffset now)
    {
        if (layer.Key is null || DataKeys.Resolve(layer.Key, state, now).Number is not { } n)
        {
            return 0;
        }

        float range = layer.Max - layer.Min;
        return range <= 0 ? 0 : Math.Clamp((float)(n - layer.Min) / range * 100, 0, 100);
    }

    private void DrawBar(SKCanvas canvas, ThemeLayer layer, float pct, float w, float h)
    {
        SKColor c1 = Color(layer, 0, SKColors.White);
        SKColor c2 = Color(layer, 1, c1);
        var rect = new SKRect(0, 0, w, h);
        using var clip = new SKRoundRect(rect, Math.Min(layer.Radius, Math.Min(w, h) / 2));
        canvas.Save();
        canvas.ClipRoundRect(clip, antialias: true);
        if (layer.Fill == FillKind.Steps)
        {
            // Vendor "cut": ten blocks, first five c1 fading 1.0 to 0.6, last five c2 rising 0.5 to 0.9.
            float bw = (w - 20) / 10;
            int lit = (int)Math.Floor(pct / 10);
            for (int i = 0; i < 10; i++)
            {
                SKColor c = i < lit
                    ? (i < 5 ? c1.WithAlpha((byte)(c1.Alpha * (1 - (i * 0.1f)))) : c2.WithAlpha((byte)(c2.Alpha * i * 0.1f)))
                    : ParseColor(layer.TrackColor, SKColors.Transparent);
                _fill.Color = c;
                canvas.DrawRect(i * (bw + 2), 0, bw, h, _fill);
            }
        }
        else
        {
            _fill.Color = ParseColor(layer.TrackColor, SKColors.Transparent);
            canvas.DrawRect(rect, _fill);
            float fw = w * pct / 100;
            if (fw > 0)
            {
                if (layer.Fill == FillKind.Gradient)
                {
                    using var shader = SKShader.CreateLinearGradient(new SKPoint(0, 0), new SKPoint(w, 0), [c1, c2], SKShaderTileMode.Clamp);
                    // The paint alpha multiplies the shader: reset it, or the last track color (often 20% white) dims the fill.
                    _fill.Color = SKColors.White;
                    _fill.Shader = shader;
                    canvas.DrawRect(0, 0, fw, h, _fill);
                    _fill.Shader = null;
                }
                else
                {
                    _fill.Color = c1;
                    canvas.DrawRect(0, 0, fw, h, _fill);
                }
            }
        }

        canvas.Restore();
        DrawBorder(canvas, layer, rect);
    }

    private void DrawRing(SKCanvas canvas, ThemeLayer layer, float pct, float w, float h)
    {
        // Ant Design dashboard: 100 unit view box, radius 50 - stroke / 2, round caps, gap centered at the bottom.
        float unit = Math.Min(w, h) / 100;
        float stroke = Math.Clamp(layer.StrokeWidth, 0.1f, 100);
        float radius = (50 - (stroke / 2)) * unit;
        var oval = new SKRect((w / 2) - radius, (h / 2) - radius, (w / 2) + radius, (h / 2) + radius);
        float gap = Math.Clamp(layer.GapDegree, 0, 359);
        float start = 90 + (gap / 2);
        float total = 360 - gap;
        _stroke.StrokeWidth = stroke * unit;
        _stroke.StrokeCap = SKStrokeCap.Round;
        _stroke.Color = ParseColor(layer.TrackColor, SKColors.Transparent);
        if (_stroke.Color.Alpha > 0)
        {
            DrawArc(canvas, oval, start, total);
        }

        float sweep = total * pct / 100;
        if (sweep <= 0)
        {
            return;
        }

        SKColor c1 = Color(layer, 0, SKColors.White);
        if (layer.Fill == FillKind.Gradient)
        {
            SKColor c2 = Color(layer, 1, c1);
            // Start the sweep a cap width early so the round start cap is c1, not the wrapped end color.
            float cap = Math.Min(30, (_stroke.StrokeWidth / 2) / Math.Max(1, radius) * 180 / MathF.PI);
            using SKShader shader = SKShader.CreateSweepGradient(new SKPoint(w / 2, h / 2), [c1, c1, c2], [0, cap / 360f, (cap + total) / 360f],
                SKShaderTileMode.Clamp, 0, 360, SKMatrix.CreateRotationDegrees(start - cap, w / 2, h / 2));
            // The paint alpha multiplies the shader: reset it, or the last track color (often 20% white) dims the fill.
            _stroke.Color = SKColors.White;
            _stroke.Shader = shader;
            DrawArc(canvas, oval, start, sweep);
            _stroke.Shader = null;
        }
        else
        {
            _stroke.Color = c1;
            DrawArc(canvas, oval, start, sweep);
        }
    }

    private void DrawArc(SKCanvas canvas, SKRect oval, float start, float sweep)
    {
        if (sweep >= 360)
        {
            canvas.DrawOval(oval, _stroke);
            return;
        }

        using var builder = new SKPathBuilder();
        builder.ArcTo(oval, start, sweep, true);
        using SKPath path = builder.Detach();
        canvas.DrawPath(path, _stroke);
    }

    private void DrawSparkline(SKCanvas canvas, ThemeLayer layer, float w, float h)
    {
        var rect = new SKRect(0, 0, w, h);
        using var clip = new SKRoundRect(rect, layer.Radius);
        canvas.Save();
        canvas.ClipRoundRect(clip, antialias: true);
        if (ParseColor(layer.BackgroundColor, SKColors.Transparent) is { Alpha: > 0 } bg)
        {
            _fill.Color = bg;
            canvas.DrawRect(rect, _fill);
        }

        SKColor color = ParseColor(layer.Color, SKColors.White);
        if (layer.Axes || layer.Grid)
        {
            _stroke.StrokeWidth = 1;
            _stroke.StrokeCap = SKStrokeCap.Butt;
            _stroke.Color = color.WithAlpha(80);
            canvas.DrawLine(1, h - 1, w - 1, h - 1, _stroke);
            canvas.DrawLine(1, 1, 1, h - 1, _stroke);
        }

        if (_history.TryGetValue(layer, out Queue<double>? values) && values.Count > 1)
        {
            float range = Math.Max(1e-3f, layer.Max - layer.Min);
            var pts = new SKPoint[values.Count];
            int i = 0;
            foreach (double v in values)
            {
                float x = 1 + ((w - 2) * i / (values.Count - 1));
                float y = (h - 1) - ((h - 2) * Math.Clamp((float)(v - layer.Min) / range, 0, 1));
                pts[i++] = new SKPoint(x, y);
            }

            using var line = new SKPathBuilder();
            line.MoveTo(pts[0]);
            for (int k = 0; k < pts.Length - 1; k++)
            {
                // Catmull-Rom to Bezier, close to ECharts' smooth line.
                SKPoint p0 = pts[Math.Max(0, k - 1)], p1 = pts[k], p2 = pts[k + 1], p3 = pts[Math.Min(pts.Length - 1, k + 2)];
                var c1 = new SKPoint(p1.X + ((p2.X - p0.X) / 6), p1.Y + ((p2.Y - p0.Y) / 6));
                var c2 = new SKPoint(p2.X - ((p3.X - p1.X) / 6), p2.Y - ((p3.Y - p1.Y) / 6));
                line.CubicTo(c1, c2, p2);
            }

            using SKPath stroke = line.Detach();
            if (layer.Area)
            {
                using var area = new SKPathBuilder();
                area.AddPath(stroke);
                area.LineTo(pts[^1].X, h);
                area.LineTo(pts[0].X, h);
                area.Close();
                using SKPath fill = area.Detach();
                _fill.Color = color;
                canvas.DrawPath(fill, _fill);
            }

            _stroke.StrokeWidth = 2;
            _stroke.StrokeCap = SKStrokeCap.Round;
            _stroke.Color = color;
            canvas.DrawPath(stroke, _stroke);
        }

        canvas.Restore();
        DrawBorder(canvas, layer, rect);
    }

    private void DrawShape(SKCanvas canvas, ThemeLayer layer, float w, float h)
    {
        var rect = new SKRect(0, 0, w, h);
        using var rr = new SKRoundRect(rect, Math.Min(layer.Radius, Math.Min(w, h) / 2));
        List<string>? colors = layer.Colors;
        if (colors is { Count: > 0 })
        {
            if (layer.Fill == FillKind.Gradient && colors.Count > 1)
            {
                SKColor[] stops = colors.Select(c => ParseColor(c, SKColors.Transparent)).ToArray();
                using SKShader shader = Gradient(layer.GradientDirection, w, h, stops);
                // The paint alpha multiplies the shader: reset it, or the last track color (often 20% white) dims the fill.
                _fill.Color = SKColors.White;
                _fill.Shader = shader;
                canvas.DrawRoundRect(rr, _fill);
                _fill.Shader = null;
            }
            else
            {
                _fill.Color = ParseColor(colors[0], SKColors.Transparent);
                canvas.DrawRoundRect(rr, _fill);
            }
        }

        DrawBorder(canvas, layer, rect);
    }

    /// <summary>CSS gradient direction: "to right", "to bottom", "45deg" (0deg points up), or "circle" (radial).</summary>
    private static SKShader Gradient(string? direction, float w, float h, SKColor[] colors)
    {
        string d = (direction ?? "to bottom").Trim().ToLowerInvariant();
        if (d.StartsWith("circle", StringComparison.Ordinal))
        {
            float r = MathF.Sqrt((w * w) + (h * h)) / 2;
            return SKShader.CreateRadialGradient(new SKPoint(w / 2, h / 2), r, colors, SKShaderTileMode.Clamp);
        }

        float angle = d switch
        {
            "to top" => 0,
            "to right" => 90,
            "to bottom" => 180,
            "to left" => 270,
            "to top right" or "to right top" => 45,
            "to bottom right" or "to right bottom" => 135,
            "to bottom left" or "to left bottom" => 225,
            "to top left" or "to left top" => 315,
            _ when d.EndsWith("deg", StringComparison.Ordinal) && float.TryParse(d[..^3], NumberStyles.Float, CultureInfo.InvariantCulture, out float a) => a,
            _ => 180,
        };

        // CSS gradient line: through the center, long enough that the corners get the end colors.
        float rad = angle * MathF.PI / 180;
        float dx = MathF.Sin(rad), dy = -MathF.Cos(rad);
        float half = (MathF.Abs(w * dx) + MathF.Abs(h * dy)) / 2;
        var c = new SKPoint(w / 2, h / 2);
        return SKShader.CreateLinearGradient(new SKPoint(c.X - (dx * half), c.Y - (dy * half)), new SKPoint(c.X + (dx * half), c.Y + (dy * half)),
            colors, SKShaderTileMode.Clamp);
    }

    private void DrawBorder(SKCanvas canvas, ThemeLayer layer, SKRect rect)
    {
        if (layer.BorderWidth <= 0 || ParseColor(layer.BorderColor, SKColors.Transparent) is not { Alpha: > 0 } color)
        {
            return;
        }

        // CSS border sits outside the content box.
        float b = layer.BorderWidth;
        SKRect outer = SKRect.Inflate(rect, b / 2, b / 2);
        _stroke.StrokeWidth = b;
        _stroke.StrokeCap = SKStrokeCap.Butt;
        _stroke.Color = color;
        canvas.DrawRoundRect(outer, layer.Radius + (b / 2), layer.Radius + (b / 2), _stroke);
    }

    private void DrawNowPlaying(SKCanvas canvas, ThemeLayer layer, AppState state, float w, float h)
    {
        NowPlayingStyle s = layer.NowPlaying ?? new NowPlayingStyle();
        NowPlaying? media = state.Media;
        SKImage? cover = Artwork(media);
        var box = new SKRect(0, 0, w, h);
        if (s.ShowBackground || s.BackgroundColor is not null)
        {
            canvas.Save();
            canvas.ClipRoundRect(new SKRoundRect(box, s.BackgroundRadius), antialias: true);
            _layerPaint.Color = SKColors.White.WithAlpha((byte)(Math.Clamp(s.BackgroundOpacity, 0, 1) * 255));
            int layerSave = canvas.SaveLayer(_layerPaint);
            _fill.Color = ParseColor(s.BackgroundColor, SKColors.Transparent);
            canvas.DrawRect(box, _fill);
            if (s.ShowBackground && cover is not null)
            {
                DrawCover(canvas, cover, box);
            }

            canvas.RestoreToCount(layerSave);
            canvas.Restore();
        }

        if (media is null)
        {
            if (s.ShowEmptyHint)
            {
                ThemeText.Style hint = ThemeText.StyleFor(s.ArtistFont.Family, s.ArtistFont.Size, false, false, false);
                (float hw, float hh) = _text.Measure("Nothing playing", hint);
                _text.Draw(canvas, "Nothing playing", (w - hw) / 2, (h - hh) / 2, hint, ParseColor(s.ArtistColor, SKColors.White));
            }

            return;
        }

        const float pad = 16;
        float textLeft = pad;
        float textTop = pad;
        bool horizontal = s.Mode is "hFixed" or "hCenter";
        if (s.ShowCover && cover is not null)
        {
            SKRect dest = s.Mode switch
            {
                "coverOnly" => box,
                "hFixed" or "hCenter" => new SKRect(0, 0, Math.Min(h, w / 2), h),
                _ => new SKRect(0, 0, w, Math.Min(w, h / 2)),
            };
            if (s.Mode is "hCenter" or "vCenter")
            {
                float side = Math.Min(dest.Width, dest.Height) * 0.8f;
                dest = SKRect.Create(dest.MidX - (side / 2), dest.MidY - (side / 2), side, side);
            }

            DrawCover(canvas, cover, dest);
            if (s.Mode == "coverOnly")
            {
                return;
            }

            if (horizontal)
            {
                textLeft = dest.Right + pad;
            }
            else
            {
                textTop = dest.Bottom + pad;
            }
        }

        float maxWidth = w - textLeft - pad;
        canvas.Save();
        canvas.ClipRect(new SKRect(textLeft, 0, w, h));
        if (s.ShowTitle)
        {
            // Long titles shrink a little, then end with an ellipsis instead of being cut mid letter.
            ThemeText.Style title = ThemeText.StyleFor(s.TitleFont.Family, s.TitleFont.Size, s.TitleFont.Bold, s.TitleFont.Italic, false);
            (string text, ThemeText.Style fitted) = Fit(media.Title, title, maxWidth);
            float th = _text.Measure(text, title).Height;
            float x = s.Mode == "lyricOnly" ? Math.Max(textLeft, (w - _text.Measure(text, fitted).Width) / 2) : textLeft;
            float y = s.Mode == "lyricOnly" ? (h - th) / 2 : textTop + ((th - _text.Measure(text, fitted).Height) / 2);
            _text.Draw(canvas, text, x, y, fitted, ParseColor(s.TitleColor, SKColors.White));
            textTop += th + 4;
        }

        if (s.ShowArtist && s.Mode != "lyricOnly" && media.Artist.Length > 0)
        {
            ThemeText.Style artist = ThemeText.StyleFor(s.ArtistFont.Family, s.ArtistFont.Size, s.ArtistFont.Bold, false, false);
            (string text, ThemeText.Style fitted) = Fit(media.Artist, artist, maxWidth);
            _text.Draw(canvas, text, textLeft, textTop, fitted, ParseColor(s.ArtistColor, SKColors.White));
        }

        canvas.Restore();
    }

    /// <summary>Smallest font scale <see cref="Fit"/> uses before it cuts the text.</summary>
    private const float MinFitScale = 0.7f;

    /// <summary>
    /// Fits <paramref name="text"/> into <paramref name="maxWidth"/>: shrinks the font down to <see cref="MinFitScale"/>,
    /// then cuts the end and adds an ellipsis. Results are cached (titles repeat every frame while music plays).
    /// </summary>
    private (string Text, ThemeText.Style Style) Fit(string text, ThemeText.Style style, float maxWidth)
    {
        if (maxWidth <= 0 || text.Length == 0)
        {
            return (text, style);
        }

        var cacheKey = (text, style, maxWidth);
        if (_fitCache.TryGetValue(cacheKey, out (string, ThemeText.Style) cached))
        {
            return cached;
        }

        (string, ThemeText.Style) result = (text, style);
        float width = _text.Measure(text, style).Width;
        if (width > maxWidth)
        {
            float k = Math.Max(MinFitScale, maxWidth / width);
            ThemeText.Style small = style with { Size = style.Size * k };
            result = (text, small);
            if (_text.Measure(text, small).Width > maxWidth)
            {
                // Longest prefix that fits with the ellipsis, never splitting a surrogate pair.
                int lo = 0, hi = text.Length;
                while (lo < hi)
                {
                    int mid = (lo + hi + 1) / 2;
                    if (_text.Measure(text[..mid].TrimEnd() + "…", small).Width <= maxWidth)
                    {
                        lo = mid;
                    }
                    else
                    {
                        hi = mid - 1;
                    }
                }

                if (lo > 0 && char.IsHighSurrogate(text[lo - 1]))
                {
                    lo--;
                }

                result = (text[..lo].TrimEnd() + "…", small);
            }
        }

        if (_fitCache.Count > 64)
        {
            _fitCache.Clear();
        }

        _fitCache[cacheKey] = result;
        return result;
    }

    private void DrawCover(SKCanvas canvas, SKImage image, SKRect dest) => DrawCover(canvas, image, dest, Sampling);

    private void DrawCover(SKCanvas canvas, SKImage image, SKRect dest, SKSamplingOptions sampling)
    {
        // object-fit: cover
        float scale = Math.Max(dest.Width / image.Width, dest.Height / image.Height);
        float sw = dest.Width / scale, sh = dest.Height / scale;
        var src = SKRect.Create((image.Width - sw) / 2, (image.Height - sh) / 2, sw, sh);
        canvas.Save();
        canvas.ClipRect(dest);
        canvas.DrawImage(image, src, dest, sampling, _image);
        canvas.Restore();
    }

    private SKImage? Artwork(NowPlaying? media)
    {
        if (media is null || media.Artwork.IsEmpty)
        {
            return null;
        }

        if (media.ArtworkVersion != _artworkVersion)
        {
            _artwork?.Dispose();
            using SKData data = SKData.CreateCopy(media.Artwork.Span);
            _artwork = DecodeRaster(data);
            _artworkVersion = media.ArtworkVersion;
        }

        return _artwork;
    }

    private string? AssetPath(string name) =>
        LbTheme.SafeMediaName(name) is { } safe ? Path.Combine(_assets, safe) : null;

    /// <summary>Decodes to a raster image and frees the lazy encoded image right away instead of leaving it to a finalizer.</summary>
    private static SKImage? DecodeRaster(SKData data)
    {
        SKImage? encoded = SKImage.FromEncodedData(data);
        SKImage? raster = encoded?.ToRasterImage(ensurePixelData: true);
        if (!ReferenceEquals(encoded, raster))
        {
            // Skia hands back the same image when it is already raster; only a separate lazy image is freed.
            encoded?.Dispose();
        }

        return raster;
    }

    private SKImage? Image(string? name)
    {
        if (name is null)
        {
            return null;
        }

        if (!_images.TryGetValue(name, out SKImage? image))
        {
            // Only plain file names inside assets/: a rooted or UNC name from a shared theme must never open a file
            // elsewhere or a network share.
            string? path = AssetPath(name);
            try
            {
                using SKData? data = path is not null && File.Exists(path) ? SKData.Create(path) : null;
                image = data is null ? null : DecodeRaster(data);
            }
            catch (IOException)
            {
                image = null;
            }

            if (image is null)
            {
                _warnings.Add($"Image {name} could not be loaded.");
            }

            _images[name] = image;
        }

        return image;
    }

    private IVideoFrames? Video(string? name)
    {
        if (name is null || _openVideo is null)
        {
            return null;
        }

        if (!_videos.TryGetValue(name, out IVideoFrames? video))
        {
            video = AssetPath(name) is { } path ? _openVideo(path) : null;
            if (video is null)
            {
                _warnings.Add($"Video {name} could not be opened.");
            }

            _videos[name] = video;
        }

        return video;
    }

    private static SKColor Color(ThemeLayer layer, int index, SKColor fallback) =>
        layer.Colors is { } list && list.Count > index ? ParseColor(list[index], fallback) : fallback;

    /// <summary>Parses <c>#RRGGBB</c> or <c>#RRGGBBAA</c>.</summary>
    public static SKColor ParseColor(string? hex, SKColor fallback)
    {
        if (hex is null || hex.Length is not (7 or 9) || hex[0] != '#'
            || !uint.TryParse(hex.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint v))
        {
            return fallback;
        }

        return hex.Length == 7
            ? new SKColor((byte)(v >> 16), (byte)(v >> 8), (byte)v)
            : new SKColor((byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v);
    }

    private static void Flatten(List<ThemeLayer> layers, List<ThemeLayer> into)
    {
        foreach (ThemeLayer layer in layers)
        {
            if (layer.Type == LayerType.Group)
            {
                if (layer.Visible && layer.Children is { } children)
                {
                    Flatten(children, into);
                }

                continue;
            }

            into.Add(layer);
        }
    }

    private static bool IsStatic(ThemeLayer layer) =>
        layer.Type is LayerType.Text or LayerType.Shape or LayerType.Image && layer.ShowWhen is null && !Scrolls(layer);

    private static bool Scrolls(ThemeLayer layer) => layer.MaxWidth is > 0 && layer.Overflow == LayerOptions.Scroll;

    private static IEnumerable<string> Families(ThemeLayer layer)
    {
        if (layer.Font is { } f)
        {
            yield return f.Family;
        }

        if (layer.NowPlaying is { } s)
        {
            yield return s.TitleFont.Family;
            yield return s.ArtistFont.Family;
        }
    }

    public void Dispose()
    {
        foreach (Segment s in _segments)
        {
            s.Cache?.Dispose();
        }

        foreach (SKImage? image in _images.Values)
        {
            image?.Dispose();
        }

        foreach (IVideoFrames? video in _videos.Values)
        {
            video?.Dispose();
        }

        _artwork?.Dispose();
        _text.Dispose();
        _fill.Dispose();
        _stroke.Dispose();
        _image.Dispose();
        _blit.Dispose();
        _layerPaint.Dispose();
    }
}
