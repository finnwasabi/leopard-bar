using SkiaSharp;

namespace LeopardBar.Render;

/// <summary>
/// The bitmap sent to the panel, with a canvas already rotated so callers draw in landscape design coordinates.
/// A 1920×462 landscape image rotated 270 degrees clockwise (to 462×1920) shows upright on the
/// panel, which reports <c>angle 270</c>. Drawing through the rotated canvas avoids a separate rotation pass.
/// </summary>
public sealed class PanelSurface : IDisposable
{
    private readonly SKCanvas _canvas;
    private readonly SKMatrix _transform;

    public PanelSurface(int width, int height, int angle)
    {
        Width = width;
        Height = height;
        Angle = ((angle % 360) + 360) % 360;
        bool swap = Angle is 90 or 270;
        Bitmap = new SKBitmap(swap ? height : width, swap ? width : height, SKColorType.Bgra8888, SKAlphaType.Opaque);
        _canvas = new SKCanvas(Bitmap);
        _transform = Angle switch
        {
            90 => SKMatrix.CreateTranslation(Bitmap.Width, 0).PreConcat(SKMatrix.CreateRotationDegrees(90)),
            180 => SKMatrix.CreateTranslation(Bitmap.Width, Bitmap.Height).PreConcat(SKMatrix.CreateRotationDegrees(180)),
            270 => SKMatrix.CreateTranslation(0, Bitmap.Height).PreConcat(SKMatrix.CreateRotationDegrees(270)),
            _ => SKMatrix.Identity,
        };
    }

    /// <summary>Landscape design width.</summary>
    public int Width { get; }

    /// <summary>Landscape design height.</summary>
    public int Height { get; }

    public int Angle { get; }

    /// <summary>Landscape design coordinates to <see cref="Bitmap"/> pixels.</summary>
    public SKMatrix Transform => _transform;

    /// <summary>The panel-oriented pixels to encode.</summary>
    public SKBitmap Bitmap { get; }

    /// <summary>Returns the canvas reset to the landscape transform. Draw the whole frame, then encode <see cref="Bitmap"/>.</summary>
    public SKCanvas BeginFrame()
    {
        _canvas.ResetMatrix();
        _canvas.SetMatrix(_transform);
        return _canvas;
    }

    /// <summary>
    /// Draws one frame of a theme the way the agent sends it: landscape canvas, theme orientation applied, then the
    /// theme. The editor preview calls this too, so its pixels are the panel's pixels.
    /// </summary>
    public void DrawTheme(Themes.ThemeRenderer theme, Core.State.AppState state, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(theme);
        SKCanvas canvas = BeginFrame();
        Themes.ThemeRenderer.ApplyOrientation(canvas, theme.Theme, Width, Height);
        theme.Draw(canvas, state, now);
    }

    public void Dispose()
    {
        _canvas.Dispose();
        Bitmap.Dispose();
    }
}
