using System.Diagnostics;
using System.Numerics;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using LeopardBar.Core.Editor;
using LeopardBar.Core.State;
using LeopardBar.Core.Themes;
using LeopardBar.Render.Themes;
using SkiaSharp;
using Vector = Avalonia.Vector;

namespace LeopardBar.App.Editor;

/// <summary>
/// The editor's drawing surface: the panel preview (the exact pixels the agent would send, shown turned back to
/// landscape) with selection, handles, snap guides and a selection box drawn on top. Pointer and keyboard input
/// become document edits; drags are gestures, one undo step each.
/// </summary>
public sealed class EditorCanvas : Control, IDisposable
{
    private const double HandleSize = 9;
    private const double RotateOffset = 26;
    private const double SnapPixels = 6;
    private static readonly IBrush GuideBrush = new SolidColorBrush(Color.FromRgb(0xFF, 0x4F, 0xA3));

    // One cursor object per shape, reused: pointer moves happen hundreds of times a second.
    private static readonly Cursor HandCursor = new(StandardCursorType.Hand);
    private static readonly Cursor CornerCursor = new(StandardCursorType.TopLeftCorner);
    private static readonly Cursor OtherCornerCursor = new(StandardCursorType.TopRightCorner);
    private static readonly Cursor WestEastCursor = new(StandardCursorType.SizeWestEast);
    private static readonly Cursor NorthSouthCursor = new(StandardCursorType.SizeNorthSouth);
    private static readonly Cursor MoveCursor = new(StandardCursorType.SizeAll);

    private WriteableBitmap? _bitmap;
    private bool _frameRequested;
    private ThemeDocument? _doc;
    private EditorPreview? _preview;
    private int _renderedVersion = -1;
    private LbTheme? _renderedTheme;

    // Gesture state
    private Gesture _gesture;
    private Vector2 _start;
    private Point _startScreen;
    private Vector2 _applied;
    private Bounds _startBounds;
    private List<Bounds> _others = [];
    private ThemeLayer? _startLayer;
    private LayerBox _startBox;
    private string? _gestureId;
    private Handle _handle;
    private List<Guide> _guides = [];
    private Rect? _marquee;
    private List<string> _marqueeBase = [];
    private string? _hover;

    private enum Gesture
    {
        None,
        Pending,
        Move,
        Resize,
        Rotate,
        Marquee,
    }

    public EditorCanvas()
    {
        Focusable = true;
        ClipToBounds = true;
        AutomationProperties.SetName(this, "Theme canvas. Arrow keys move the selection, Delete removes it.");
    }

    /// <summary>Screen pixels per panel pixel.</summary>
    public double Zoom { get; private set; } = 0.5;

    /// <summary>Live data to draw with.</summary>
    public Func<AppState> State { get; set; } = () => new AppState();

    /// <summary>Snap to the canvas, other layers and a 10 px grid (hold Alt to move freely).</summary>
    public bool Snap { get; set; } = true;

    /// <summary>Raised with a short description of the pointer and the selection, for the status line.</summary>
    public event Action<string>? StatusChanged;

    /// <summary>Raised after every preview frame with its draw time, for the frame rate readout.</summary>
    public event Action<double>? FrameDrawn;

    /// <summary>A layer was double-clicked (the page focuses its first property).</summary>
    public event Action<string>? LayerActivated;

    public bool Dragging => _gesture is Gesture.Move or Gesture.Resize or Gesture.Rotate;

    public void Attach(ThemeDocument? doc, EditorPreview? preview)
    {
        _doc = doc;
        _preview = preview;
        _renderedVersion = -1;
        _renderedTheme = null;
        _gesture = Gesture.None;
        _guides = [];
        _marquee = null;
        _bitmap?.Dispose();
        _bitmap = null;
        InvalidateMeasure();
        RequestFrame();
    }

    public void SetZoom(double zoom)
    {
        Zoom = Math.Clamp(zoom, 0.1, 4);
        InvalidateMeasure();
        InvalidateVisual();
    }

    /// <summary>Redraws the preview on the next animation frame (several requests in one frame draw once).</summary>
    public void RequestFrame()
    {
        if (_frameRequested)
        {
            return;
        }

        if (TopLevel.GetTopLevel(this) is not { } top)
        {
            return;
        }

        _frameRequested = true;
        top.RequestAnimationFrame(_ =>
        {
            _frameRequested = false;
            DrawPreview();
        });
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        RequestFrame();
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        (int w, int h) = DesignSize();
        return new Size(w * Zoom, h * Zoom);
    }

    private (int W, int H) DesignSize() => _preview is null ? (1920, 462) : (_preview.Width, _preview.Height);

    /// <summary>Draws the preview right now (the page's video loop calls this on its own animation frames).</summary>
    public void DrawNow() => DrawPreview();

    private void DrawPreview()
    {
        if (_doc is null || _preview?.Renderer is null)
        {
            return;
        }

        long start = Stopwatch.GetTimestamp();
        if (_doc.Version != _renderedVersion || !ReferenceEquals(_doc.Theme, _renderedTheme))
        {
            _preview.Reset(_doc.Theme);
            _renderedVersion = _doc.Version;
            _renderedTheme = _doc.Theme;
        }

        _preview.Draw(State(), DateTimeOffset.Now, interactive: Dragging);
        SKBitmap src = _preview.Bitmap;
        if (_bitmap is null || _bitmap.PixelSize.Width != src.Width || _bitmap.PixelSize.Height != src.Height)
        {
            _bitmap?.Dispose();
            _bitmap = new WriteableBitmap(new PixelSize(src.Width, src.Height), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
        }

        using (ILockedFramebuffer fb = _bitmap.Lock())
        {
            int rowBytes = src.RowBytes;
            unsafe
            {
                byte* from = (byte*)src.GetPixels();
                byte* to = (byte*)fb.Address;
                if (fb.RowBytes == rowBytes)
                {
                    Buffer.MemoryCopy(from, to, (long)rowBytes * src.Height, (long)rowBytes * src.Height);
                }
                else
                {
                    for (int y = 0; y < src.Height; y++)
                    {
                        Buffer.MemoryCopy(from + ((long)y * rowBytes), to + ((long)y * fb.RowBytes), fb.RowBytes, Math.Min(rowBytes, fb.RowBytes));
                    }
                }
            }
        }

        InvalidateVisual();
        FrameDrawn?.Invoke(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
    }

    // ---------------------------------------------------------------- coordinates

    private Matrix BitmapToScreen()
    {
        if (_preview is null)
        {
            return Matrix.CreateScale(Zoom, Zoom);
        }

        // The preview bitmap is in panel orientation; invert the panel transform to show it in landscape.
        SKMatrix designToBitmap = SKMatrixFor(_preview.Angle, _preview.Bitmap.Width, _preview.Bitmap.Height);
        designToBitmap.TryInvert(out SKMatrix bitmapToDesign);
        return ToAvalonia(bitmapToDesign) * Matrix.CreateScale(Zoom, Zoom);
    }

    private static SKMatrix SKMatrixFor(int angle, int bw, int bh) => angle switch
    {
        90 => SKMatrix.CreateTranslation(bw, 0).PreConcat(SKMatrix.CreateRotationDegrees(90)),
        180 => SKMatrix.CreateTranslation(bw, bh).PreConcat(SKMatrix.CreateRotationDegrees(180)),
        270 => SKMatrix.CreateTranslation(0, bh).PreConcat(SKMatrix.CreateRotationDegrees(270)),
        _ => SKMatrix.Identity,
    };

    private static Matrix ToAvalonia(SKMatrix m) => new(m.ScaleX, m.SkewY, m.SkewX, m.ScaleY, m.TransX, m.TransY);

    /// <summary>Theme units to screen pixels of this control.</summary>
    private Matrix ThemeToScreen()
    {
        if (_doc is null)
        {
            return Matrix.Identity;
        }

        (int w, int h) = DesignSize();
        return ToAvalonia(ThemeRenderer.OrientationMatrix(_doc.Theme, w, h)) * Matrix.CreateScale(Zoom, Zoom);
    }

    private Point ToScreen(Vector2 p) => new Point(p.X, p.Y).Transform(ThemeToScreen());

    private Vector2 ToTheme(Point p)
    {
        Matrix inv = ThemeToScreen().Invert();
        Point t = p.Transform(inv);
        return new Vector2((float)t.X, (float)t.Y);
    }

    /// <summary>Theme units per screen pixel (for hit slack and snap distance).</summary>
    private float ThemeUnitsPerPixel()
    {
        Vector2 a = ToTheme(new Point(0, 0));
        Vector2 b = ToTheme(new Point(1, 0));
        return Vector2.Distance(a, b);
    }

    // ---------------------------------------------------------------- layer geometry

    private static DateTimeOffset Now => DateTimeOffset.Now;

    private LayerBox Box(ThemeLayer layer) => _preview!.Renderer!.Measure(layer, State(), Now);

    /// <summary>Axis aligned bounds of a layer or group in theme units.</summary>
    private Bounds BoundsOf(ThemeLayer layer)
    {
        var b = default(Bounds);
        foreach (ThemeLayer leaf in LayerTree.Leaves(layer))
        {
            b = b.Union(EditorGeometry.Aabb(leaf, Box(leaf)));
        }

        return b;
    }

    private bool IsSingleLeaf(out ThemeLayer layer)
    {
        layer = null!;
        if (_doc is null || _doc.Selection.Count != 1 || LayerTree.Find(_doc.Theme, _doc.Selection[0]) is not { } slot
            || slot.Layer.Type == LayerType.Group)
        {
            return false;
        }

        layer = slot.Layer;
        return true;
    }

    /// <summary>The topmost visible leaf under the point, as (leaf id, outermost group id or the leaf).</summary>
    private (string Leaf, string Root)? HitLayer(Vector2 p)
    {
        if (_doc is null || _preview?.Renderer is null)
        {
            return null;
        }

        float slack = ThemeUnitsPerPixel() * 3;
        List<(ThemeLayer Layer, string Root)> leaves = [];
        Collect(_doc.Theme.Layers, null, leaves);
        for (int i = leaves.Count - 1; i >= 0; i--)
        {
            (ThemeLayer layer, string root) = leaves[i];
            if (EditorGeometry.Hit(layer, Box(layer), p, slack))
            {
                return (layer.Id, root);
            }
        }

        return null;

        static void Collect(List<ThemeLayer> list, string? root, List<(ThemeLayer, string)> into)
        {
            foreach (ThemeLayer l in list)
            {
                if (!l.Visible)
                {
                    continue;
                }

                if (l.Type == LayerType.Group)
                {
                    Collect(l.Children ?? [], root ?? l.Id, into);
                }
                else
                {
                    into.Add((l, root ?? l.Id));
                }
            }
        }
    }

    private Handle HitHandle(Point screen)
    {
        if (!IsSingleLeaf(out ThemeLayer layer))
        {
            return Handle.None;
        }

        LayerBox box = Box(layer);
        if (Distance(screen, RotateHandle(layer, box)) <= HandleSize)
        {
            return Handle.Rotate;
        }

        foreach (Handle h in ResizeHandles(layer))
        {
            if (Distance(screen, ToScreen(EditorGeometry.HandlePoint(layer, box, h))) <= HandleSize * 0.8)
            {
                return h;
            }
        }

        return Handle.None;
    }

    private static IEnumerable<Handle> ResizeHandles(ThemeLayer layer) => EditorGeometry.IsTextLike(layer)
        ? [Handle.TopLeft, Handle.TopRight, Handle.BottomRight, Handle.BottomLeft]
        : [Handle.TopLeft, Handle.Top, Handle.TopRight, Handle.Right, Handle.BottomRight, Handle.Bottom, Handle.BottomLeft, Handle.Left];

    private Point RotateHandle(ThemeLayer layer, LayerBox box)
    {
        Point top = ToScreen(EditorGeometry.HandlePoint(layer, box, Handle.Top));
        Point center = ToScreen(EditorGeometry.Center(layer, box));
        Vector d = top - center;
        double len = Math.Sqrt((d.X * d.X) + (d.Y * d.Y));
        return len < 0.001 ? top - new Vector(0, RotateOffset) : top + (d / len * RotateOffset);
    }

    private static double Distance(Point a, Point b) => Math.Sqrt(((a.X - b.X) * (a.X - b.X)) + ((a.Y - b.Y) * (a.Y - b.Y)));

    // ---------------------------------------------------------------- input

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (_doc is null || _preview?.Renderer is null || !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
        {
            return;
        }

        Focus(NavigationMethod.Pointer);
        Point screen = e.GetPosition(this);
        Vector2 p = ToTheme(screen);
        _start = p;
        _startScreen = screen;
        _applied = Vector2.Zero;
        bool additive = e.KeyModifiers.HasFlag(KeyModifiers.Shift) || e.KeyModifiers.HasFlag(KeyModifiers.Control);

        Handle handle = HitHandle(screen);
        if (handle != Handle.None && IsSingleLeaf(out ThemeLayer target))
        {
            _handle = handle;
            _gestureId = target.Id;
            _startLayer = LayerTree.Copy(target);
            _startBox = Box(target);
            _gesture = handle == Handle.Rotate ? Gesture.Rotate : Gesture.Resize;
            _doc.BeginGesture(handle == Handle.Rotate ? "Rotate" : "Resize");
            e.Pointer.Capture(this);
            e.Handled = true;
            return;
        }

        (string Leaf, string Root)? hit = HitLayer(p);
        if (hit is { } h)
        {
            string id = e.ClickCount >= 2 ? h.Leaf : h.Root;
            if (e.ClickCount >= 2)
            {
                _doc.Select([id]);
                LayerActivated?.Invoke(id);
                e.Handled = true;
                return;
            }

            if (additive)
            {
                List<string> next = [.. _doc.Selection];
                if (!next.Remove(id))
                {
                    next.Add(id);
                }

                _doc.Select(next);
                e.Handled = true;
                return;
            }

            // Pressing inside the current selection (a leaf of a picked group too) moves all of it.
            bool inSelection = _doc.Selection.Contains(h.Leaf) || _doc.Selection.Contains(h.Root);
            if (!inSelection)
            {
                _doc.Select([id]);
            }

            _gesture = Gesture.Pending;
            e.Pointer.Capture(this);
            e.Handled = true;
            return;
        }

        _marqueeBase = additive ? [.. _doc.Selection] : [];
        if (!additive)
        {
            _doc.Select([]);
        }

        _gesture = Gesture.Marquee;
        _marquee = new Rect(screen, screen);
        e.Pointer.Capture(this);
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (_doc is null || _preview?.Renderer is null)
        {
            return;
        }

        Point screen = e.GetPosition(this);
        Vector2 p = ToTheme(screen);
        switch (_gesture)
        {
            case Gesture.Pending:
                // A few pixels of travel before a click turns into a drag, so clicks never nudge layers.
                if (Distance(screen, _startScreen) >= 3)
                {
                    BeginMove();
                    UpdateMove(p, e.KeyModifiers.HasFlag(KeyModifiers.Alt));
                }

                break;
            case Gesture.Move:
                UpdateMove(p, e.KeyModifiers.HasFlag(KeyModifiers.Alt));
                break;
            case Gesture.Resize:
                _doc.UpdateGesture(t =>
                {
                    if (LayerTree.Find(t, _gestureId!) is { } slot)
                    {
                        EditorGeometry.Resize(slot.Layer, _startLayer!, _startBox, _handle, p, e.KeyModifiers.HasFlag(KeyModifiers.Shift));
                    }
                });
                RequestFrame();
                break;
            case Gesture.Rotate:
                Vector2 center = EditorGeometry.Center(_startLayer!, _startBox);
                float deg = EditorGeometry.Rotation(_startLayer!.Rotate, center, _start, p, e.KeyModifiers.HasFlag(KeyModifiers.Shift));
                _doc.UpdateGesture(t =>
                {
                    if (LayerTree.Find(t, _gestureId!) is { } slot)
                    {
                        slot.Layer.Rotate = deg;
                    }
                });
                RequestFrame();
                break;
            case Gesture.Marquee:
                _marquee = new Rect(_startScreen, screen).Normalize();
                SelectInMarquee();
                InvalidateVisual();
                break;
            default:
                UpdateHover(screen, p);
                break;
        }

        Report(p);
    }

    private void UpdateHover(Point screen, Vector2 p)
    {
        Handle handle = HitHandle(screen);
        string? hover = handle == Handle.None ? HitLayer(p)?.Root : null;
        Cursor next = handle switch
        {
            Handle.Rotate => HandCursor,
            Handle.TopLeft or Handle.BottomRight => CornerCursor,
            Handle.TopRight or Handle.BottomLeft => OtherCornerCursor,
            Handle.Left or Handle.Right => WestEastCursor,
            Handle.Top or Handle.Bottom => NorthSouthCursor,
            _ => hover is not null ? MoveCursor : Cursor.Default,
        };
        if (!ReferenceEquals(Cursor, next))
        {
            Cursor = next;
        }

        if (hover != _hover)
        {
            _hover = hover;
            InvalidateVisual();
        }
    }

    private void BeginMove()
    {
        _gesture = Gesture.Move;
        _doc!.BeginGesture("Move");
        List<ThemeLayer> roots = LayerTree.Roots(_doc.Theme, _doc.Selection);
        _startBounds = default;
        foreach (ThemeLayer r in roots)
        {
            _startBounds = _startBounds.Union(BoundsOf(r));
        }

        // Snap targets: every visible leaf that is not being moved.
        var moving = new HashSet<string>(roots.SelectMany(LayerTree.Self).Select(l => l.Id), StringComparer.Ordinal);
        _others =
        [
            .. LayerTree.Walk(_doc.Theme)
                .Where(s => s.Layer.Type != LayerType.Group && s.Layer.Visible && !moving.Contains(s.Layer.Id))
                .Select(s => EditorGeometry.Aabb(s.Layer, Box(s.Layer)))
                .Where(b => b.Width < 1900 || b.Height < 450),
        ];
    }

    private void UpdateMove(Vector2 p, bool free)
    {
        Vector2 delta = p - _start;
        (int w, int h) = (_doc!.Theme.Width, _doc.Theme.Height);
        if (Snap && !free)
        {
            (delta, _guides) = EditorGeometry.SnapMove(_startBounds, delta, _others, w, h, ThemeUnitsPerPixel() * (float)SnapPixels, 10);
        }
        else
        {
            delta = new Vector2(MathF.Round(delta.X), MathF.Round(delta.Y));
            _guides = [];
        }

        Vector2 step = delta - _applied;
        if (step == Vector2.Zero)
        {
            return;
        }

        _applied = delta;
        _doc.UpdateGesture(t =>
        {
            foreach (ThemeLayer r in LayerTree.Roots(t, _doc.Selection))
            {
                LayerTree.Move(r, step.X, step.Y);
            }
        });
        RequestFrame();
    }

    private void SelectInMarquee()
    {
        if (_doc is null || _marquee is not { } m)
        {
            return;
        }

        Bounds area = LeopardBar.Core.Editor.Bounds.Of([ToTheme(m.TopLeft), ToTheme(m.TopRight), ToTheme(m.BottomRight), ToTheme(m.BottomLeft)]);
        List<string> picked = [.. _marqueeBase];
        foreach (ThemeLayer layer in _doc.Theme.Layers.Where(l => l.Visible))
        {
            if (BoundsOf(layer).Intersects(area) && !picked.Contains(layer.Id))
            {
                picked.Add(layer.Id);
            }
        }

        _doc.Select(picked);
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        EndGesture();
        e.Pointer.Capture(null);
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        EndGesture();
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        if (_hover is not null)
        {
            _hover = null;
            InvalidateVisual();
        }
    }

    private void EndGesture()
    {
        Gesture was = _gesture;
        _gesture = Gesture.None;
        _guides = [];
        _marquee = null;
        if (was is Gesture.Move or Gesture.Resize or Gesture.Rotate)
        {
            _doc?.EndGesture();
        }

        RequestFrame();
        InvalidateVisual();
    }

    /// <summary>Escape during a drag puts things back; otherwise it clears the selection.</summary>
    public bool CancelOrDeselect()
    {
        if (_doc is null)
        {
            return false;
        }

        if (Dragging)
        {
            _gesture = Gesture.None;
            _guides = [];
            _doc.CancelGesture();
            RequestFrame();
            return true;
        }

        if (_doc.Selection.Count > 0)
        {
            _doc.Select([]);
            return true;
        }

        return false;
    }

    private void Report(Vector2 p)
    {
        if (_doc is null)
        {
            return;
        }

        string where = $"{p.X:0}, {p.Y:0}";
        if (_doc.Selection.Count > 0)
        {
            Bounds b = default;
            foreach (ThemeLayer r in LayerTree.Roots(_doc.Theme, _doc.Selection))
            {
                b = b.Union(BoundsOf(r));
            }

            where += $"   Selection {b.Width:0} by {b.Height:0} at {b.Left:0}, {b.Top:0}";
        }

        StatusChanged?.Invoke(where);
    }

    // ---------------------------------------------------------------- drawing

    public override void Render(DrawingContext context)
    {
        Paints++;
        (int w, int h) = DesignSize();
        var area = new Rect(0, 0, w * Zoom, h * Zoom);
        context.FillRectangle(Brushes.Black, area);
        if (_bitmap is not null)
        {
            using (context.PushRenderOptions(new RenderOptions { BitmapInterpolationMode = Zoom >= 1 ? BitmapInterpolationMode.None : BitmapInterpolationMode.HighQuality }))
            using (context.PushTransform(BitmapToScreen()))
            {
                context.DrawImage(_bitmap, new Rect(0, 0, _bitmap.PixelSize.Width, _bitmap.PixelSize.Height));
            }
        }

        if (_doc is null || _preview?.Renderer is null)
        {
            return;
        }

        IBrush accent = Ui.Brush(this, "LbAccent");
        var selectionPen = new Pen(accent, 1.5);
        var thinPen = new Pen(accent, 1, new DashStyle([4, 3], 0));

        if (_hover is not null && !_doc.Selection.Contains(_hover) && _gesture == Gesture.None
            && LayerTree.Find(_doc.Theme, _hover) is { } hovered)
        {
            DrawOutline(context, hovered.Layer, new Pen(accent, 1) { Brush = accent });
        }

        List<ThemeLayer> roots = LayerTree.Roots(_doc.Theme, _doc.Selection);
        foreach (ThemeLayer r in roots)
        {
            DrawOutline(context, r, r.Type == LayerType.Group ? thinPen : selectionPen);
        }

        if (roots.Count == 1 && roots[0].Type != LayerType.Group && _gesture is not Gesture.Move)
        {
            DrawHandles(context, roots[0], accent);
        }

        foreach (Guide g in _guides)
        {
            Point a = ToScreen(g.Vertical ? new Vector2(g.At, g.From) : new Vector2(g.From, g.At));
            Point b = ToScreen(g.Vertical ? new Vector2(g.At, g.To) : new Vector2(g.To, g.At));
            context.DrawLine(new Pen(GuideBrush, 1), a, b);
        }

        if (_marquee is { } m)
        {
            context.DrawRectangle(new SolidColorBrush(Colors.White, 0.08), new Pen(accent, 1), m);
        }
    }

    private void DrawOutline(DrawingContext context, ThemeLayer layer, IPen pen)
    {
        if (layer.Type == LayerType.Group)
        {
            Bounds b = BoundsOf(layer);
            Point a = ToScreen(new Vector2(b.Left, b.Top));
            Point c = ToScreen(new Vector2(b.Right, b.Bottom));
            context.DrawRectangle(null, pen, new Rect(a, c).Normalize());
            return;
        }

        Vector2[] corners = EditorGeometry.Corners(layer, Box(layer));
        var geometry = new StreamGeometry();
        using (StreamGeometryContext g = geometry.Open())
        {
            g.BeginFigure(ToScreen(corners[0]), false);
            g.LineTo(ToScreen(corners[1]));
            g.LineTo(ToScreen(corners[2]));
            g.LineTo(ToScreen(corners[3]));
            g.EndFigure(true);
        }

        context.DrawGeometry(null, pen, geometry);
    }

    private void DrawHandles(DrawingContext context, ThemeLayer layer, IBrush accent)
    {
        LayerBox box = Box(layer);
        var pen = new Pen(accent, 1.5);
        Point topMid = ToScreen(EditorGeometry.HandlePoint(layer, box, Handle.Top));
        Point rot = RotateHandle(layer, box);
        context.DrawLine(pen, topMid, rot);
        context.DrawEllipse(Brushes.White, pen, rot, HandleSize / 2, HandleSize / 2);
        foreach (Handle h in ResizeHandles(layer))
        {
            Point c = ToScreen(EditorGeometry.HandlePoint(layer, box, h));
            double s = HandleSize - 2;
            context.DrawRectangle(Brushes.White, pen, new Rect(c.X - (s / 2), c.Y - (s / 2), s, s), 1.5, 1.5);
        }
    }

    /// <summary>Times Render ran (frames Avalonia composed), for the drag benchmark.</summary>
    public long Paints { get; private set; }

    /// <summary>Benchmark: starts a move drag of the selection, as if the pointer went down at <paramref name="from"/> (theme units).</summary>
    public void BenchBegin(Vector2 from)
    {
        _start = from;
        _applied = Vector2.Zero;
        BeginMove();
    }

    /// <summary>Benchmark: the pointer moved to <paramref name="to"/> (theme units), with snapping as a real drag.</summary>
    public void BenchMove(Vector2 to) => UpdateMove(to, free: false);

    public void BenchEnd() => EndGesture();

    public void Dispose()
    {
        _bitmap?.Dispose();
        _bitmap = null;
    }

}
