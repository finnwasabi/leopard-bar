using System.Numerics;
using LeopardBar.Core.Editor;
using LeopardBar.Core.State;
using LeopardBar.Core.Themes;

namespace LeopardBar.Core.Tests;

public class ThemeDocumentTests
{
    private static LbTheme Sample() => new()
    {
        Name = "Sample",
        Layers =
        [
            new ThemeLayer { Id = "bg", Type = LayerType.Shape, X = 0, Y = 0, Width = 1920, Height = 462 },
            new ThemeLayer { Id = "a", Type = LayerType.Text, Text = "A", X = 10, Y = 20 },
            new ThemeLayer { Id = "b", Type = LayerType.Bar, Key = "cpu.usage", X = 100, Y = 200, Width = 300, Height = 20 },
        ],
    };

    private static float X(ThemeDocument doc, string id) => LayerTree.Find(doc.Theme, id)!.Value.Layer.X;

    [Fact]
    public void Edit_UndoRedo_RestoresEachStep()
    {
        var doc = new ThemeDocument(Sample());

        doc.Edit("Move", t => LayerTree.Find(t, "a")!.Value.Layer.X = 50);
        doc.Edit("Move", t => LayerTree.Find(t, "a")!.Value.Layer.X = 70);

        Assert.Equal(70, X(doc, "a"));
        Assert.True(doc.Undo());
        Assert.Equal(50, X(doc, "a"));
        Assert.True(doc.Undo());
        Assert.Equal(10, X(doc, "a"));
        Assert.False(doc.Undo());
        Assert.True(doc.Redo());
        Assert.True(doc.Redo());
        Assert.Equal(70, X(doc, "a"));
        Assert.False(doc.Redo());
    }

    [Fact]
    public void Edit_NoChange_RecordsNothing()
    {
        var doc = new ThemeDocument(Sample());

        Assert.False(doc.Edit("Nothing", _ => { }));
        Assert.False(doc.CanUndo);
        Assert.False(doc.IsDirty);
    }

    [Fact]
    public void Edit_NewEditAfterUndo_ClearsRedo()
    {
        var doc = new ThemeDocument(Sample());
        doc.Edit("Move", t => LayerTree.Find(t, "a")!.Value.Layer.X = 50);
        doc.Undo();

        doc.Edit("Move", t => LayerTree.Find(t, "a")!.Value.Layer.X = 90);

        Assert.False(doc.CanRedo);
    }

    [Fact]
    public void Edit_SameMergeKeyWithinWindow_IsOneStep()
    {
        var now = DateTimeOffset.UnixEpoch;
        var doc = new ThemeDocument(Sample(), () => now);

        doc.Edit("Nudge", t => LayerTree.Find(t, "a")!.Value.Layer.X += 1, "nudge");
        now += TimeSpan.FromMilliseconds(400);
        doc.Edit("Nudge", t => LayerTree.Find(t, "a")!.Value.Layer.X += 1, "nudge");
        now += TimeSpan.FromSeconds(3);
        doc.Edit("Nudge", t => LayerTree.Find(t, "a")!.Value.Layer.X += 1, "nudge");

        Assert.Equal(13, X(doc, "a"));
        doc.Undo();
        Assert.Equal(12, X(doc, "a"));
        doc.Undo();
        Assert.Equal(10, X(doc, "a"));
    }

    [Fact]
    public void Gesture_IsOneUndoStep_AndCancelRestores()
    {
        var doc = new ThemeDocument(Sample());

        doc.BeginGesture("Move");
        for (int i = 0; i < 30; i++)
        {
            doc.UpdateGesture(t => LayerTree.Find(t, "b")!.Value.Layer.X += 2);
        }

        doc.EndGesture();
        Assert.Equal(160, X(doc, "b"));
        Assert.Equal("Move", doc.UndoLabel);
        doc.Undo();
        Assert.Equal(100, X(doc, "b"));
        Assert.False(doc.CanUndo);

        doc.BeginGesture("Move");
        doc.UpdateGesture(t => LayerTree.Find(t, "b")!.Value.Layer.X = 999);
        doc.CancelGesture();
        Assert.Equal(100, X(doc, "b"));
        Assert.False(doc.CanUndo);
    }

    [Fact]
    public void Gesture_EndedWhereItBegan_RecordsNothing()
    {
        var doc = new ThemeDocument(Sample());

        doc.BeginGesture("Move");
        doc.UpdateGesture(t => LayerTree.Find(t, "b")!.Value.Layer.X += 5);
        doc.UpdateGesture(t => LayerTree.Find(t, "b")!.Value.Layer.X -= 5);
        doc.EndGesture();

        Assert.False(doc.CanUndo);
    }

    [Fact]
    public void Undo_RestoresSelectionThatStillExists()
    {
        var doc = new ThemeDocument(Sample());
        doc.Select(["b"]);
        List<string> copies = [];
        doc.Edit("Duplicate", t => copies = LayerTree.Duplicate(t, ["b"], 10, 10));
        doc.Select(copies);

        doc.Undo();

        Assert.Equal(["b"], doc.Selection);
        Assert.Null(LayerTree.Find(doc.Theme, copies[0]));
    }

    [Fact]
    public void IsDirty_FollowsSaveAndUndo()
    {
        var doc = new ThemeDocument(Sample());
        doc.Edit("Rename", t => t.Name = "Other");
        Assert.True(doc.IsDirty);
        doc.MarkSaved();
        Assert.False(doc.IsDirty);
        doc.Undo();
        Assert.True(doc.IsDirty);
    }

    [Fact]
    public void Undo_HistoryIsBounded()
    {
        var doc = new ThemeDocument(Sample());
        for (int i = 0; i < ThemeDocument.MaxUndo + 20; i++)
        {
            doc.Edit("Move", t => LayerTree.Find(t, "a")!.Value.Layer.X += 1);
        }

        int undone = 0;
        while (doc.Undo())
        {
            undone++;
        }

        Assert.Equal(ThemeDocument.MaxUndo, undone);
    }
}

public class LayerTreeTests
{
    private static LbTheme Sample() => new()
    {
        Layers =
        [
            new ThemeLayer { Id = "a", Type = LayerType.Text, X = 0, Y = 0 },
            new ThemeLayer { Id = "b", Type = LayerType.Shape, X = 10, Y = 10, Width = 20, Height = 20 },
            new ThemeLayer { Id = "c", Type = LayerType.Shape, X = 40, Y = 10, Width = 20, Height = 20 },
            new ThemeLayer { Id = "d", Type = LayerType.Text, X = 0, Y = 100 },
        ],
    };

    private static string[] Ids(List<ThemeLayer> list) => [.. list.Select(l => l.Id)];

    [Fact]
    public void Group_Siblings_GoesWhereTheTopmostWas_AndUngroupRestores()
    {
        LbTheme t = Sample();

        string? group = LayerTree.Group(t, ["b", "c"]);

        Assert.NotNull(group);
        Assert.Equal(["a", group, "d"], Ids(t.Layers));
        Assert.Equal(["b", "c"], Ids(t.Layers[1].Children!));

        List<string> freed = LayerTree.Ungroup(t, [group]);
        Assert.Equal(["b", "c"], freed);
        Assert.Equal(["a", "b", "c", "d"], Ids(t.Layers));
    }

    [Fact]
    public void Group_NonAdjacent_KeepsPaintOrderOfOthers()
    {
        LbTheme t = Sample();

        string group = LayerTree.Group(t, ["a", "c"])!;

        Assert.Equal(["b", group, "d"], Ids(t.Layers));
        Assert.Equal(["a", "c"], Ids(t.Layers[1].Children!));
    }

    [Fact]
    public void Group_LayersInDifferentLists_Refused()
    {
        LbTheme t = Sample();
        LayerTree.Group(t, ["b", "c"]);

        Assert.Null(LayerTree.Group(t, ["a", "b"]));
    }

    [Fact]
    public void Move_Group_MovesItsChildren()
    {
        LbTheme t = Sample();
        string group = LayerTree.Group(t, ["b", "c"])!;

        LayerTree.Move(LayerTree.Find(t, group)!.Value.Layer, 5, -5);

        Assert.Equal(15, LayerTree.Find(t, "b")!.Value.Layer.X);
        Assert.Equal(45, LayerTree.Find(t, "c")!.Value.Layer.X);
        Assert.Equal(5, LayerTree.Find(t, "c")!.Value.Layer.Y);
    }

    [Theory]
    [InlineData(OrderMove.Forward, new[] { "a", "c", "b", "d" })]
    [InlineData(OrderMove.Backward, new[] { "b", "a", "c", "d" })]
    [InlineData(OrderMove.Front, new[] { "a", "c", "d", "b" })]
    [InlineData(OrderMove.Back, new[] { "b", "a", "c", "d" })]
    public void Reorder_OneLayer(OrderMove move, string[] expected)
    {
        LbTheme t = Sample();

        Assert.True(LayerTree.Reorder(t, ["b"], move));

        Assert.Equal(expected, Ids(t.Layers));
    }

    [Fact]
    public void Reorder_BlockForward_MovesTogether()
    {
        LbTheme t = Sample();

        LayerTree.Reorder(t, ["b", "c"], OrderMove.Forward);

        Assert.Equal(["a", "d", "b", "c"], Ids(t.Layers));
        Assert.False(LayerTree.Reorder(t, ["b", "c"], OrderMove.Front));
    }

    [Fact]
    public void Duplicate_GroupGetsUniqueIdsEverywhere()
    {
        LbTheme t = Sample();
        string group = LayerTree.Group(t, ["b", "c"])!;

        List<string> copies = LayerTree.Duplicate(t, [group, "b"], 10, 0);

        Assert.Single(copies);
        List<string> all = [.. LayerTree.Walk(t).Select(s => s.Layer.Id)];
        Assert.Equal(all.Count, all.Distinct().Count());
        Assert.Equal(8, all.Count);
        ThemeLayer copy = LayerTree.Find(t, copies[0])!.Value.Layer;
        Assert.Equal(20, copy.Children![0].X);
        Assert.Equal(10, LayerTree.Find(t, "b")!.Value.Layer.X);
    }

    [Fact]
    public void Delete_GroupAndItsChildSelected_RemovesOnce()
    {
        LbTheme t = Sample();
        string group = LayerTree.Group(t, ["b", "c"])!;

        Assert.Equal(1, LayerTree.Delete(t, [group, "b"]));
        Assert.Equal(["a", "d"], Ids(t.Layers));
    }

    [Fact]
    public void Ungroup_HiddenGroup_KeepsChildrenHidden()
    {
        LbTheme t = Sample();
        string group = LayerTree.Group(t, ["b", "c"])!;
        LayerTree.Find(t, group)!.Value.Layer.Visible = false;

        LayerTree.Ungroup(t, [group]);

        Assert.False(LayerTree.Find(t, "b")!.Value.Layer.Visible);
    }
}

public class EditorGeometryTests
{
    private const float Eps = 0.01f;

    private static void Near(Vector2 expected, Vector2 actual)
    {
        Assert.InRange(actual.X, expected.X - Eps, expected.X + Eps);
        Assert.InRange(actual.Y, expected.Y - Eps, expected.Y + Eps);
    }

    [Fact]
    public void Corners_MatchCssTransform()
    {
        // 100 by 40 box at (10, 20), moved by (5, 0), turned 90 degrees clockwise around its center (65, 40).
        var layer = new ThemeLayer { Type = LayerType.Shape, Tx = 5, Rotate = 90 };
        Vector2[] c = EditorGeometry.Corners(layer, new LayerBox(10, 20, 100, 40));

        Near(new Vector2(85, -10), c[0]);
        Near(new Vector2(85, 90), c[1]);
        Near(new Vector2(45, 90), c[2]);
        Near(new Vector2(45, -10), c[3]);
    }

    [Fact]
    public void Hit_UsesTheRotatedBox()
    {
        var layer = new ThemeLayer { Type = LayerType.Shape, Rotate = 90 };
        var box = new LayerBox(0, 0, 100, 10);

        // After a quarter turn around (50, 5) the box spans x 45..55 and y -45..55.
        Assert.True(EditorGeometry.Hit(layer, box, new Vector2(50, -40)));
        Assert.False(EditorGeometry.Hit(layer, box, new Vector2(90, 5)));
        Assert.True(EditorGeometry.Hit(layer, box, new Vector2(57, 0), tolerance: 3));
    }

    [Fact]
    public void Resize_RightHandle_KeepsLeftEdge()
    {
        var start = new ThemeLayer { Type = LayerType.Shape, X = 10, Y = 10, Width = 100, Height = 50 };
        ThemeLayer layer = LayerTree.Copy(start);

        EditorGeometry.Resize(layer, start, new LayerBox(10, 10, 100, 50), Handle.Right, new Vector2(160, 999), keepAspect: false);

        Assert.Equal(10, layer.X, 3);
        Assert.Equal(10, layer.Y, 3);
        Assert.Equal(150, layer.Width!.Value, 3);
        Assert.Equal(50, layer.Height!.Value, 3);
    }

    [Fact]
    public void Resize_Rotated_KeepsOppositeCornerFixedOnScreen()
    {
        var start = new ThemeLayer { Type = LayerType.Shape, X = 100, Y = 100, Width = 200, Height = 80, Rotate = 30, ScaleX = 1.5f };
        var box = new LayerBox(100, 100, 200, 80);
        Vector2 fixedBefore = EditorGeometry.HandlePoint(start, box, Handle.TopLeft);
        ThemeLayer layer = LayerTree.Copy(start);

        EditorGeometry.Resize(layer, start, box, Handle.BottomRight, new Vector2(520, 380), keepAspect: false);

        var after = new LayerBox(layer.X, layer.Y, layer.Width!.Value, layer.Height!.Value);
        Near(fixedBefore, EditorGeometry.HandlePoint(layer, after, Handle.TopLeft));
        Near(new Vector2(520, 380), EditorGeometry.HandlePoint(layer, after, Handle.BottomRight));
    }

    [Fact]
    public void Resize_KeepAspect_ScalesBothSides()
    {
        var start = new ThemeLayer { Type = LayerType.Image, X = 0, Y = 0, Width = 200, Height = 100 };
        ThemeLayer layer = LayerTree.Copy(start);

        EditorGeometry.Resize(layer, start, new LayerBox(0, 0, 200, 100), Handle.BottomRight, new Vector2(400, 120), keepAspect: true);

        Assert.Equal(400, layer.Width!.Value, 3);
        Assert.Equal(200, layer.Height!.Value, 3);
    }

    [Fact]
    public void Resize_Text_ChangesFontSize_AndKeepsAnchor()
    {
        // A right aligned value: X is its right edge. Dragging the left handle out doubles the size.
        var start = new ThemeLayer { Type = LayerType.Value, Align = "right", X = 500, Y = 100, Font = new ThemeFont { Size = 30 } };
        var box = new LayerBox(400, 100, 100, 40);
        ThemeLayer layer = LayerTree.Copy(start);

        EditorGeometry.Resize(layer, start, box, Handle.Left, new Vector2(300, 0), keepAspect: false);

        Assert.Equal(60, layer.Font!.Size, 3);
        Assert.Equal(500, layer.X, 3);
        Assert.Null(layer.Width);
    }

    [Fact]
    public void Resize_NeverBelowMinimum()
    {
        var start = new ThemeLayer { Type = LayerType.Shape, Width = 100, Height = 100 };
        ThemeLayer layer = LayerTree.Copy(start);

        EditorGeometry.Resize(layer, start, new LayerBox(0, 0, 100, 100), Handle.BottomRight, new Vector2(-50, -50), keepAspect: false);

        Assert.Equal(EditorGeometry.MinSize, layer.Width!.Value, 3);
        Assert.Equal(EditorGeometry.MinSize, layer.Height!.Value, 3);
    }

    [Theory]
    [InlineData(0, 0, 10, false, 90)]
    [InlineData(170, 0, 10, false, -100)]
    [InlineData(0, 10, 7, true, 30)]
    [InlineData(0, 10, 7, false, 34.99)]
    public void Rotation_AddsSweptAngle(float startDeg, float toX, float toY, bool snap, float expected)
    {
        // Center at the origin, the drag starts on the positive x axis.
        float r = EditorGeometry.Rotation(startDeg, Vector2.Zero, new Vector2(10, 0), new Vector2(toX, toY), snap);

        Assert.Equal(expected, r, 1);
    }

    [Fact]
    public void SnapMove_LocksOnCanvasCenterAndOtherEdges()
    {
        var moving = new Bounds(0, 0, 100, 50);
        Bounds other = new(300, 200, 400, 260);

        // Proposed left edge 907 is 3 from the canvas center line minus half width (910): center snaps to 960.
        (Vector2 d, List<Guide> guides) = EditorGeometry.SnapMove(moving, new Vector2(907, 202), [other], 1920, 462, 6, 0);

        Assert.Equal(910, d.X, 3);
        Assert.Equal(200, d.Y, 3);
        Assert.Contains(guides, g => g.Vertical && g.At == 960);
        Assert.Contains(guides, g => !g.Vertical && g.At == 200);
    }

    [Fact]
    public void SnapMove_FarFromLines_UsesGrid()
    {
        (Vector2 d, List<Guide> guides) = EditorGeometry.SnapMove(new Bounds(0, 0, 10, 10), new Vector2(523, 117), [], 1920, 462, 2, 10);

        Assert.Equal(520, d.X, 3);
        Assert.Equal(120, d.Y, 3);
        Assert.Empty(guides);
    }

    [Fact]
    public void Align_RightAndMiddle()
    {
        List<Bounds> items = [new(0, 0, 10, 10), new(50, 30, 70, 60)];
        var reference = new Bounds(0, 0, 70, 60);

        List<Vector2> right = EditorGeometry.Align(items, AlignMode.Right, reference);
        List<Vector2> middle = EditorGeometry.Align(items, AlignMode.CenterY, reference);

        Assert.Equal(new Vector2(60, 0), right[0]);
        Assert.Equal(Vector2.Zero, right[1]);
        Assert.Equal(new Vector2(0, 25), middle[0]);
        Assert.Equal(new Vector2(0, -15), middle[1]);
    }
}

public class DataKeyCatalogTests
{
    [Fact]
    public void Catalog_ListsFixedKindAndDeviceKeys()
    {
        var state = new AppState
        {
            System = new SystemSnapshot { Source = "aida", CpuPercent = 23.4 },
            Devices = new ValueList<DeviceBattery>([new DeviceBattery { Key = "incott:522C", Name = "Mouse", Kind = PeripheralKind.Mouse, Percent = 70 }]),
        };

        List<DataKeys.KeyInfo> keys = DataKeys.Catalog(state);

        Assert.Contains(keys, k => k.Key == "cpu.usage");
        Assert.Contains(keys, k => k.Key == "device.mouse.battery");
        Assert.Contains(keys, k => k.Key == "device.incott:522C.battery" && k.Label == "Mouse: battery");
        Assert.Equal(keys.Count, keys.Select(k => k.Key).Distinct().Count());
        Assert.Equal("23%", DataKeys.Preview("cpu.usage", state, default));
        Assert.Equal("70%", DataKeys.Preview("device.incott:522C.battery", state, default));
        Assert.Equal("--°C", DataKeys.Preview("cpu.temp", state, default));
        Assert.Equal("CPU usage", DataKeys.Label("cpu.usage"));
        Assert.Equal("Memory temperature", DataKeys.Label("mem.temp"));
        Assert.Equal("incott:522C: battery", DataKeys.Label("device.incott:522C.battery"));
        Assert.Equal("First mouse: battery", DataKeys.Label("device.mouse.battery"));
    }
}
