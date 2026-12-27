using System.Numerics;
using LeopardBar.Core.Themes;

namespace LeopardBar.Core.Editor;

/// <summary>A layer's box before its transform: left edge after alignment, top, and size (text is measured by the renderer).</summary>
public readonly record struct LayerBox(float Left, float Top, float Width, float Height);

/// <summary>An axis aligned rectangle in theme units.</summary>
public readonly record struct Bounds(float Left, float Top, float Right, float Bottom)
{
    public float Width => Right - Left;

    public float Height => Bottom - Top;

    public float CenterX => (Left + Right) / 2;

    public float CenterY => (Top + Bottom) / 2;

    public bool IsEmpty => Width <= 0 && Height <= 0;

    public Bounds Offset(float dx, float dy) => new(Left + dx, Top + dy, Right + dx, Bottom + dy);

    public Bounds Union(Bounds other) => IsEmpty ? other : other.IsEmpty ? this
        : new(MathF.Min(Left, other.Left), MathF.Min(Top, other.Top), MathF.Max(Right, other.Right), MathF.Max(Bottom, other.Bottom));

    public bool Intersects(Bounds other) => Left < other.Right && other.Left < Right && Top < other.Bottom && other.Top < Bottom;

    public static Bounds Of(IEnumerable<Vector2> points)
    {
        ArgumentNullException.ThrowIfNull(points);
        float l = float.MaxValue, t = float.MaxValue, r = float.MinValue, b = float.MinValue;
        foreach (Vector2 p in points)
        {
            l = MathF.Min(l, p.X);
            t = MathF.Min(t, p.Y);
            r = MathF.Max(r, p.X);
            b = MathF.Max(b, p.Y);
        }

        return l > r ? default : new Bounds(l, t, r, b);
    }
}

/// <summary>The eight resize handles. Signs say which edges move: -1 left/top, +1 right/bottom, 0 none.</summary>
public enum Handle
{
    None,
    TopLeft,
    Top,
    TopRight,
    Right,
    BottomRight,
    Bottom,
    BottomLeft,
    Left,
    Rotate,
}

/// <summary>A snap line to draw while dragging: vertical when <see cref="Vertical"/>, at <see cref="At"/>, from <see cref="From"/> to <see cref="To"/>.</summary>
public readonly record struct Guide(bool Vertical, float At, float From, float To);

public enum AlignMode
{
    Left,
    CenterX,
    Right,
    Top,
    CenterY,
    Bottom,
}

/// <summary>
/// Editor math in theme coordinates, matching how <c>ThemeRenderer</c> places layers: box at (left, top), then
/// translate (tx, ty), rotate and scale around the box center (CSS order). Uses row vectors (System.Numerics).
/// </summary>
public static class EditorGeometry
{
    /// <summary>Smallest size a resize can make, in theme units.</summary>
    public const float MinSize = 4;

    /// <summary>Box to theme space: v_theme = v_local × M, where local (0,0) is the box's top left.</summary>
    public static Matrix3x2 Transform(ThemeLayer layer, LayerBox box)
    {
        ArgumentNullException.ThrowIfNull(layer);
        Matrix3x2 m = Matrix3x2.CreateTranslation(-box.Width / 2, -box.Height / 2);
        if (layer.ScaleX != 1 || layer.ScaleY != 1)
        {
            m *= Matrix3x2.CreateScale(layer.ScaleX, layer.ScaleY);
        }

        if (layer.Rotate != 0)
        {
            m *= Matrix3x2.CreateRotation(layer.Rotate * MathF.PI / 180);
        }

        return m * Matrix3x2.CreateTranslation(box.Left + (box.Width / 2) + layer.Tx, box.Top + (box.Height / 2) + layer.Ty);
    }

    /// <summary>The box corners in theme space: top left, top right, bottom right, bottom left.</summary>
    public static Vector2[] Corners(ThemeLayer layer, LayerBox box)
    {
        Matrix3x2 m = Transform(layer, box);
        return
        [
            Vector2.Transform(Vector2.Zero, m),
            Vector2.Transform(new Vector2(box.Width, 0), m),
            Vector2.Transform(new Vector2(box.Width, box.Height), m),
            Vector2.Transform(new Vector2(0, box.Height), m),
        ];
    }

    public static Vector2 Center(ThemeLayer layer, LayerBox box)
    {
        ArgumentNullException.ThrowIfNull(layer);
        return new Vector2(box.Left + (box.Width / 2) + layer.Tx, box.Top + (box.Height / 2) + layer.Ty);
    }

    public static Bounds Aabb(ThemeLayer layer, LayerBox box) => Bounds.Of(Corners(layer, box));

    /// <summary>Whether <paramref name="point"/> (theme units) falls on the box, with <paramref name="tolerance"/> theme units of slack.</summary>
    public static bool Hit(ThemeLayer layer, LayerBox box, Vector2 point, float tolerance = 0)
    {
        if (!Matrix3x2.Invert(Transform(layer, box), out Matrix3x2 inverse))
        {
            return false;
        }

        Vector2 local = Vector2.Transform(point, inverse);

        // Slack is in theme units; divide by the scale so a shrunken layer is not harder to hit.
        float tx = tolerance / MathF.Max(0.01f, MathF.Abs(layer.ScaleX));
        float ty = tolerance / MathF.Max(0.01f, MathF.Abs(layer.ScaleY));
        return local.X >= -tx && local.X <= box.Width + tx && local.Y >= -ty && local.Y <= box.Height + ty;
    }

    /// <summary>Unit signs of a handle: which edge of the box it drags.</summary>
    public static (int X, int Y) Signs(Handle handle) => handle switch
    {
        Handle.TopLeft => (-1, -1),
        Handle.Top => (0, -1),
        Handle.TopRight => (1, -1),
        Handle.Right => (1, 0),
        Handle.BottomRight => (1, 1),
        Handle.Bottom => (0, 1),
        Handle.BottomLeft => (-1, 1),
        Handle.Left => (-1, 0),
        _ => (0, 0),
    };

    /// <summary>Where a handle sits in theme space.</summary>
    public static Vector2 HandlePoint(ThemeLayer layer, LayerBox box, Handle handle)
    {
        (int sx, int sy) = Signs(handle);
        var local = new Vector2((sx + 1) / 2f * box.Width, (sy + 1) / 2f * box.Height);
        return Vector2.Transform(local, Transform(layer, box));
    }

    /// <summary>True for layers sized by their font (dragging a handle changes the font size).</summary>
    public static bool IsTextLike(ThemeLayer layer)
    {
        ArgumentNullException.ThrowIfNull(layer);
        return layer.Type is LayerType.Text or LayerType.Value or LayerType.Lyric;
    }

    /// <summary>
    /// Resizes <paramref name="layer"/> by dragging <paramref name="handle"/> to <paramref name="to"/>, keeping the
    /// opposite edge or corner fixed on screen, also when the layer is rotated or scaled. <paramref name="start"/> is the
    /// layer as it was when the drag began and <paramref name="startBox"/> its box. Text-like layers keep their aspect and
    /// change font size; with <paramref name="keepAspect"/> other layers do too.
    /// </summary>
    public static void Resize(ThemeLayer layer, ThemeLayer start, LayerBox startBox, Handle handle, Vector2 to, bool keepAspect)
    {
        ArgumentNullException.ThrowIfNull(layer);
        ArgumentNullException.ThrowIfNull(start);
        (int hx, int hy) = Signs(handle);
        if (hx == 0 && hy == 0)
        {
            return;
        }

        float sx = MathF.Max(0.01f, MathF.Abs(start.ScaleX));
        float sy = MathF.Max(0.01f, MathF.Abs(start.ScaleY));
        float dw = startBox.Width * sx;
        float dh = startBox.Height * sy;
        Matrix3x2 rot = Matrix3x2.CreateRotation(start.Rotate * MathF.PI / 180);
        Matrix3x2.Invert(rot, out Matrix3x2 unrot);
        Vector2 center = Center(start, startBox);

        // The fixed point: the opposite handle (or the opposite edge's middle).
        Vector2 anchor = center + Vector2.Transform(new Vector2(-hx * dw / 2, -hy * dh / 2), rot);
        Vector2 q = Vector2.Transform(to - anchor, unrot);
        float newW = hx != 0 ? MathF.Max(MinSize * sx, hx * q.X) : dw;
        float newH = hy != 0 ? MathF.Max(MinSize * sy, hy * q.Y) : dh;

        bool uniform = keepAspect || IsTextLike(layer);
        if (uniform && dw > 0 && dh > 0)
        {
            float k = hx != 0 && hy != 0 ? MathF.Max(newW / dw, newH / dh) : hx != 0 ? newW / dw : newH / dh;
            k = MathF.Max(k, MinSize / MathF.Min(startBox.Width, startBox.Height));
            newW = dw * k;
            newH = dh * k;
        }

        // The new center: from the anchor, half the new size along the handle's directions (unchanged axes stay centered).
        Vector2 newCenter = anchor + Vector2.Transform(new Vector2(hx * newW / 2, hy * newH / 2), rot);
        float w = newW / sx;
        float h = newH / sy;
        if (IsTextLike(layer))
        {
            float k = startBox.Height > 0 ? h / startBox.Height : 1;
            ThemeFont font = layer.Font ??= new ThemeFont();
            font.Size = MathF.Max(1, (start.Font?.Size ?? 24) * k);
        }
        else
        {
            layer.Width = w;
            layer.Height = h;
        }

        float left = newCenter.X - (w / 2) - start.Tx;
        layer.Y = newCenter.Y - (h / 2) - start.Ty;
        layer.X = left + AlignOffset(layer, w);
    }

    /// <summary>Distance from the box's left edge to <see cref="ThemeLayer.X"/> (values and lyrics anchor by alignment).</summary>
    public static float AlignOffset(ThemeLayer layer, float width)
    {
        ArgumentNullException.ThrowIfNull(layer);
        if (layer.Type is not (LayerType.Value or LayerType.Lyric))
        {
            return 0;
        }

        return layer.Align switch
        {
            "right" => width,
            "center" => width / 2,
            _ => 0,
        };
    }

    /// <summary>
    /// The rotation for a rotate drag: the start rotation plus the angle the pointer swept around the center. With
    /// <paramref name="snap"/> the result rounds to 15 degrees. Always in (-180, 180].
    /// </summary>
    public static float Rotation(float startRotation, Vector2 center, Vector2 from, Vector2 to, bool snap)
    {
        float a0 = MathF.Atan2(from.Y - center.Y, from.X - center.X);
        float a1 = MathF.Atan2(to.Y - center.Y, to.X - center.X);
        float deg = startRotation + ((a1 - a0) * 180 / MathF.PI);
        if (snap)
        {
            deg = MathF.Round(deg / 15) * 15;
        }

        deg %= 360;
        if (deg > 180)
        {
            deg -= 360;
        }
        else if (deg <= -180)
        {
            deg += 360;
        }

        return MathF.Abs(deg) < 0.0005f ? 0 : deg;
    }

    /// <summary>
    /// Snaps a move: the moved bounds' edges and center lock onto the canvas edges and center and onto other layers'
    /// edges and centers when within <paramref name="threshold"/>; otherwise the left and top edges snap to the
    /// <paramref name="grid"/> (0: off). Returns the adjusted offset and the guides to draw.
    /// </summary>
    public static (Vector2 Delta, List<Guide> Guides) SnapMove(Bounds moving, Vector2 delta, IReadOnlyList<Bounds> others,
        float canvasWidth, float canvasHeight, float threshold, float grid)
    {
        ArgumentNullException.ThrowIfNull(others);
        Bounds r = moving.Offset(delta.X, delta.Y);
        var guides = new List<Guide>();
        var xs = new List<(float At, Bounds Source)> { (0, default), (canvasWidth / 2, default), (canvasWidth, default) };
        var ys = new List<(float At, Bounds Source)> { (0, default), (canvasHeight / 2, default), (canvasHeight, default) };
        foreach (Bounds o in others)
        {
            xs.Add((o.Left, o));
            xs.Add((o.CenterX, o));
            xs.Add((o.Right, o));
            ys.Add((o.Top, o));
            ys.Add((o.CenterY, o));
            ys.Add((o.Bottom, o));
        }

        float dx = Best([r.Left, r.CenterX, r.Right], xs, threshold, out float? gx, out Bounds sx);
        float dy = Best([r.Top, r.CenterY, r.Bottom], ys, threshold, out float? gy, out Bounds sy);
        if (gx is null && grid > 0)
        {
            dx = (MathF.Round(r.Left / grid) * grid) - r.Left;
        }

        if (gy is null && grid > 0)
        {
            dy = (MathF.Round(r.Top / grid) * grid) - r.Top;
        }

        Bounds snapped = r.Offset(dx, dy);
        if (gx is { } x)
        {
            Bounds span = sx.IsEmpty ? new Bounds(x, 0, x, canvasHeight) : snapped.Union(sx);
            guides.Add(new Guide(true, x, sx.IsEmpty ? 0 : span.Top, sx.IsEmpty ? canvasHeight : span.Bottom));
        }

        if (gy is { } y)
        {
            Bounds span = sy.IsEmpty ? new Bounds(0, y, canvasWidth, y) : snapped.Union(sy);
            guides.Add(new Guide(false, y, sy.IsEmpty ? 0 : span.Left, sy.IsEmpty ? canvasWidth : span.Right));
        }

        return (new Vector2(delta.X + dx, delta.Y + dy), guides);
    }

    private static float Best(float[] own, List<(float At, Bounds Source)> targets, float threshold, out float? at, out Bounds source)
    {
        float best = float.MaxValue;
        float shift = 0;
        at = null;
        source = default;
        foreach (float v in own)
        {
            foreach ((float t, Bounds s) in targets)
            {
                float d = MathF.Abs(t - v);
                if (d <= threshold && d < best)
                {
                    best = d;
                    shift = t - v;
                    at = t;
                    source = s;
                }
            }
        }

        return shift;
    }

    /// <summary>
    /// Offsets that align each of <paramref name="items"/> to <paramref name="reference"/> (the selection's bounds, or the
    /// canvas for a single layer).
    /// </summary>
    public static List<Vector2> Align(IReadOnlyList<Bounds> items, AlignMode mode, Bounds reference)
    {
        ArgumentNullException.ThrowIfNull(items);
        return
        [
            .. items.Select(b => mode switch
            {
                AlignMode.Left => new Vector2(reference.Left - b.Left, 0),
                AlignMode.CenterX => new Vector2(reference.CenterX - b.CenterX, 0),
                AlignMode.Right => new Vector2(reference.Right - b.Right, 0),
                AlignMode.Top => new Vector2(0, reference.Top - b.Top),
                AlignMode.CenterY => new Vector2(0, reference.CenterY - b.CenterY),
                _ => new Vector2(0, reference.Bottom - b.Bottom),
            }),
        ];
    }
}
