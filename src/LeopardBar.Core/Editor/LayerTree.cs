using System.Globalization;
using System.Text.Json;
using LeopardBar.Core.Themes;

namespace LeopardBar.Core.Editor;

/// <summary>Where a layer sits: the list that holds it (the theme's layers or a group's children) and its index there.</summary>
public readonly record struct LayerSlot(ThemeLayer Layer, List<ThemeLayer> Parent, int Index, int Depth, ThemeLayer? Group);

/// <summary>Which way <see cref="LayerTree.Reorder"/> moves layers in paint order.</summary>
public enum OrderMove
{
    /// <summary>One step up (drawn later, on top of the next layer).</summary>
    Forward,

    /// <summary>One step down.</summary>
    Backward,

    /// <summary>To the top of its list.</summary>
    Front,

    /// <summary>To the bottom of its list.</summary>
    Back,
}

/// <summary>
/// Structural edits on a theme's layer tree. Layers are addressed by id; lists are in paint order (first is drawn first,
/// at the bottom). Group children keep absolute theme coordinates, so grouping never moves anything on screen.
/// </summary>
public static class LayerTree
{
    /// <summary>Every layer, depth first, in paint order (a group comes before its children).</summary>
    public static IEnumerable<LayerSlot> Walk(LbTheme theme)
    {
        ArgumentNullException.ThrowIfNull(theme);
        return Walk(theme.Layers, 0, null);
    }

    private static IEnumerable<LayerSlot> Walk(List<ThemeLayer> list, int depth, ThemeLayer? group)
    {
        for (int i = 0; i < list.Count; i++)
        {
            ThemeLayer layer = list[i];
            yield return new LayerSlot(layer, list, i, depth, group);
            if (layer.Type == LayerType.Group && layer.Children is { } children)
            {
                foreach (LayerSlot child in Walk(children, depth + 1, layer))
                {
                    yield return child;
                }
            }
        }
    }

    public static LayerSlot? Find(LbTheme theme, string id)
    {
        foreach (LayerSlot slot in Walk(theme))
        {
            if (slot.Layer.Id == id)
            {
                return slot;
            }
        }

        return null;
    }

    /// <summary>The layers with these ids, skipping any that sit inside a group also in the list (so a group moves once).</summary>
    public static List<ThemeLayer> Roots(LbTheme theme, IEnumerable<string> ids)
    {
        var wanted = new HashSet<string>(ids, StringComparer.Ordinal);
        var roots = new List<ThemeLayer>();
        Collect(theme.Layers, wanted, roots);
        return roots;
    }

    private static void Collect(List<ThemeLayer> list, HashSet<string> wanted, List<ThemeLayer> into)
    {
        foreach (ThemeLayer layer in list)
        {
            if (wanted.Contains(layer.Id))
            {
                into.Add(layer);
            }
            else if (layer.Children is { } children)
            {
                Collect(children, wanted, into);
            }
        }
    }

    /// <summary>Leaf layers under <paramref name="layer"/> (itself when it is not a group).</summary>
    public static IEnumerable<ThemeLayer> Leaves(ThemeLayer layer)
    {
        ArgumentNullException.ThrowIfNull(layer);
        if (layer.Type != LayerType.Group)
        {
            yield return layer;
            yield break;
        }

        foreach (ThemeLayer child in layer.Children ?? [])
        {
            foreach (ThemeLayer leaf in Leaves(child))
            {
                yield return leaf;
            }
        }
    }

    /// <summary>A new id like <c>text-3</c> that no layer in the theme uses yet.</summary>
    public static string NewId(LbTheme theme, string type) => NextFree(UsedIds(theme), type);

    private static HashSet<string> UsedIds(LbTheme theme) => new(Walk(theme).Select(s => s.Layer.Id), StringComparer.Ordinal);

    private static string NextFree(HashSet<string> used, string type)
    {
        for (int n = 1; ; n++)
        {
            string id = string.Create(CultureInfo.InvariantCulture, $"{type}-{n}");
            if (!used.Contains(id))
            {
                return id;
            }
        }
    }

    /// <summary>A deep copy (JSON round trip), keeping ids.</summary>
    public static ThemeLayer Copy(ThemeLayer layer)
    {
        ArgumentNullException.ThrowIfNull(layer);
        var holder = new LbTheme { Layers = [layer] };
        string json = JsonSerializer.Serialize(holder, ThemeJsonContext.Default.LbTheme);
        return JsonSerializer.Deserialize(json, ThemeJsonContext.Default.LbTheme)!.Layers[0];
    }

    /// <summary>A deep copy of the whole theme.</summary>
    public static LbTheme Copy(LbTheme theme)
    {
        ArgumentNullException.ThrowIfNull(theme);
        return JsonSerializer.Deserialize(JsonSerializer.Serialize(theme, ThemeJsonContext.Default.LbTheme), ThemeJsonContext.Default.LbTheme)!;
    }

    /// <summary>Adds a layer on top of the theme (or right above <paramref name="above"/>, in its list).</summary>
    public static void Insert(LbTheme theme, ThemeLayer layer, string? above = null)
    {
        ArgumentNullException.ThrowIfNull(theme);
        ArgumentNullException.ThrowIfNull(layer);
        if (above is not null && Find(theme, above) is { } slot)
        {
            slot.Parent.Insert(slot.Index + 1, layer);
            return;
        }

        theme.Layers.Add(layer);
    }

    /// <summary>Removes the layers (and the children of removed groups). Returns how many top-level picks were removed.</summary>
    public static int Delete(LbTheme theme, IEnumerable<string> ids)
    {
        int removed = 0;
        foreach (ThemeLayer layer in Roots(theme, ids))
        {
            if (Find(theme, layer.Id) is { } slot)
            {
                slot.Parent.RemoveAt(slot.Index);
                removed++;
            }
        }

        return removed;
    }

    /// <summary>
    /// Copies the layers right above each original, shifted by (<paramref name="dx"/>, <paramref name="dy"/>), with new
    /// ids for the copies and all their children. Returns the new ids of the copied roots.
    /// </summary>
    public static List<string> Duplicate(LbTheme theme, IEnumerable<string> ids, float dx, float dy)
    {
        var created = new List<string>();
        HashSet<string> used = UsedIds(theme);
        foreach (ThemeLayer layer in Roots(theme, ids))
        {
            if (Find(theme, layer.Id) is not { } slot)
            {
                continue;
            }

            ThemeLayer copy = Copy(layer);
            foreach (ThemeLayer part in Self(copy))
            {
                // Ids stay unique across the whole tree, including the copies made so far.
                part.Id = NextFree(used, part.Type);
                used.Add(part.Id);
            }

            if (copy.Label is { Length: > 0 } label && !label.EndsWith(" copy", StringComparison.Ordinal))
            {
                copy.Label = label + " copy";
            }

            Move(copy, dx, dy);
            slot.Parent.Insert(slot.Index + 1, copy);
            created.Add(copy.Id);
        }

        return created;
    }

    /// <summary>The layer and everything under it.</summary>
    public static IEnumerable<ThemeLayer> Self(ThemeLayer layer)
    {
        yield return layer;
        foreach (ThemeLayer child in layer.Children ?? [])
        {
            foreach (ThemeLayer part in Self(child))
            {
                yield return part;
            }
        }
    }

    /// <summary>Moves a layer by an offset in theme units (a group moves all its children).</summary>
    public static void Move(ThemeLayer layer, float dx, float dy)
    {
        ArgumentNullException.ThrowIfNull(layer);
        foreach (ThemeLayer leaf in Leaves(layer))
        {
            leaf.X += dx;
            leaf.Y += dy;
        }
    }

    /// <summary>
    /// Puts sibling layers into a new group, placed where the topmost of them was. Layers from different lists cannot
    /// be grouped (returns null). Returns the group id.
    /// </summary>
    public static string? Group(LbTheme theme, IEnumerable<string> ids)
    {
        List<LayerSlot> slots = [.. Roots(theme, ids).Select(l => Find(theme, l.Id)!.Value)];
        if (slots.Count == 0 || slots.Any(s => !ReferenceEquals(s.Parent, slots[0].Parent)))
        {
            return null;
        }

        List<ThemeLayer> parent = slots[0].Parent;
        slots.Sort((a, b) => a.Index.CompareTo(b.Index));
        int at = slots[^1].Index;
        var group = new ThemeLayer { Id = NewId(theme, LayerType.Group), Type = LayerType.Group, Label = "Group", Children = [] };
        foreach (LayerSlot s in slots)
        {
            group.Children.Add(s.Layer);
        }

        // Remove from the end so earlier indexes stay valid, then insert where the topmost picked layer was.
        foreach (LayerSlot s in Enumerable.Reverse(slots))
        {
            parent.RemoveAt(s.Index);
        }

        at -= slots.Count - 1;
        parent.Insert(at, group);
        return group.Id;
    }

    /// <summary>Replaces each group with its children, in place. Returns the ids of the freed children.</summary>
    public static List<string> Ungroup(LbTheme theme, IEnumerable<string> ids)
    {
        var freed = new List<string>();
        foreach (ThemeLayer layer in Roots(theme, ids))
        {
            if (layer.Type != LayerType.Group || Find(theme, layer.Id) is not { } slot)
            {
                continue;
            }

            List<ThemeLayer> children = layer.Children ?? [];
            if (!layer.Visible)
            {
                // A hidden group hid its children: keep them hidden once they stand alone.
                children.ForEach(c => c.Visible = false);
            }

            slot.Parent.RemoveAt(slot.Index);
            slot.Parent.InsertRange(slot.Index, children);
            freed.AddRange(children.Select(c => c.Id));
        }

        return freed;
    }

    /// <summary>Moves layers in paint order within their own lists. Returns true when anything moved.</summary>
    public static bool Reorder(LbTheme theme, IEnumerable<string> ids, OrderMove move)
    {
        bool moved = false;
        List<ThemeLayer> roots = Roots(theme, ids);
        IEnumerable<IGrouping<List<ThemeLayer>, LayerSlot>> byList = roots
            .Select(l => Find(theme, l.Id)!.Value)
            .GroupBy(s => s.Parent, ReferenceEqualityComparer.Instance as IEqualityComparer<List<ThemeLayer>>);
        foreach (IGrouping<List<ThemeLayer>, LayerSlot> group in byList)
        {
            List<ThemeLayer> list = group.Key;
            var picked = group.Select(s => s.Layer).ToHashSet();
            List<ThemeLayer> before = [.. list];
            switch (move)
            {
                case OrderMove.Front:
                    list.RemoveAll(picked.Contains);
                    list.AddRange(before.Where(picked.Contains));
                    break;
                case OrderMove.Back:
                    list.RemoveAll(picked.Contains);
                    list.InsertRange(0, before.Where(picked.Contains));
                    break;
                case OrderMove.Forward:
                    // From the top down, so a block of picked layers moves up together.
                    for (int i = list.Count - 2; i >= 0; i--)
                    {
                        if (picked.Contains(list[i]) && !picked.Contains(list[i + 1]))
                        {
                            (list[i], list[i + 1]) = (list[i + 1], list[i]);
                        }
                    }

                    break;
                case OrderMove.Backward:
                    for (int i = 1; i < list.Count; i++)
                    {
                        if (picked.Contains(list[i]) && !picked.Contains(list[i - 1]))
                        {
                            (list[i], list[i - 1]) = (list[i - 1], list[i]);
                        }
                    }

                    break;
            }

            moved |= !before.SequenceEqual(list);
        }

        return moved;
    }
}
