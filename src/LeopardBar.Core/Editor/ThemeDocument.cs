using System.Text.Json;
using LeopardBar.Core.Themes;

namespace LeopardBar.Core.Editor;

/// <summary>
/// A theme open in the editor, with undo and redo. Every edit records the whole theme as JSON before it changes
/// (themes are tens of KB), so any change, structural or not, undoes exactly. Drags are gestures: the theme changes
/// live while the pointer moves and becomes one undo step when it is released.
/// </summary>
public sealed class ThemeDocument
{
    /// <summary>Undo history length. At 50 KB a theme, 200 steps stay under 10 MB.</summary>
    public const int MaxUndo = 200;

    private static readonly TimeSpan MergeWindow = TimeSpan.FromSeconds(1.5);
    private readonly List<Step> _undo = [];
    private readonly List<Step> _redo = [];
    private readonly Func<DateTimeOffset> _clock;
    private string _savedJson;
    private string? _mergeKey;
    private DateTimeOffset _mergeAt;
    private Step? _gesture;

    private sealed record Step(string Json, string Label, IReadOnlyList<string> Selection);

    public ThemeDocument(LbTheme theme, Func<DateTimeOffset>? clock = null)
    {
        Theme = theme ?? throw new ArgumentNullException(nameof(theme));
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        _savedJson = Serialize(theme);
    }

    /// <summary>The live theme. Change it only through <see cref="Edit"/> or a gesture.</summary>
    public LbTheme Theme { get; private set; }

    /// <summary>Selected layer ids, in the order they were picked.</summary>
    public List<string> Selection { get; } = [];

    /// <summary>Increments with every change, including each step of a gesture, so views know to redraw.</summary>
    public int Version { get; private set; }

    public bool CanUndo => _undo.Count > 0 && _gesture is null;

    public bool CanRedo => _redo.Count > 0 && _gesture is null;

    public string? UndoLabel => _undo.Count > 0 ? _undo[^1].Label : null;

    public string? RedoLabel => _redo.Count > 0 ? _redo[^1].Label : null;

    public bool InGesture => _gesture is not null;

    /// <summary>True when the theme differs from the last <see cref="MarkSaved"/> (or from how it was opened).</summary>
    public bool IsDirty => Serialize(Theme) != _savedJson;

    /// <summary>Raised after every change, undo, redo and selection change.</summary>
    public event Action? Changed;

    /// <summary>
    /// Applies <paramref name="change"/> as one undo step. Consecutive edits with the same <paramref name="mergeKey"/>
    /// within 1.5 s (typing in a number box, nudging with arrow keys) merge into one step.
    /// Returns false, recording nothing, when <paramref name="change"/> left the theme as it was.
    /// </summary>
    public bool Edit(string label, Action<LbTheme> change, string? mergeKey = null)
    {
        ArgumentNullException.ThrowIfNull(change);
        if (_gesture is not null)
        {
            throw new InvalidOperationException("Finish the drag before editing.");
        }

        string before = Serialize(Theme);
        change(Theme);
        if (Serialize(Theme) == before)
        {
            return false;
        }

        DateTimeOffset now = _clock();
        bool merge = mergeKey is not null && mergeKey == _mergeKey && now - _mergeAt <= MergeWindow && _undo.Count > 0;
        if (!merge)
        {
            Push(new Step(before, label, [.. Selection]));
        }

        _mergeKey = mergeKey;
        _mergeAt = now;
        _redo.Clear();
        Bump();
        return true;
    }

    /// <summary>Starts a drag: remembers the theme as it is now.</summary>
    public void BeginGesture(string label)
    {
        if (_gesture is not null)
        {
            CancelGesture();
        }

        _gesture = new Step(Serialize(Theme), label, [.. Selection]);
        _mergeKey = null;
    }

    /// <summary>Applies one step of the drag (not recorded on its own).</summary>
    public void UpdateGesture(Action<LbTheme> change)
    {
        ArgumentNullException.ThrowIfNull(change);
        if (_gesture is null)
        {
            throw new InvalidOperationException("No drag in progress.");
        }

        change(Theme);
        Bump();
    }

    /// <summary>Ends the drag as one undo step (nothing is recorded when it ended where it began).</summary>
    public void EndGesture()
    {
        if (_gesture is not { } start)
        {
            return;
        }

        _gesture = null;
        if (Serialize(Theme) != start.Json)
        {
            Push(start);
            _redo.Clear();
        }

        Bump();
    }

    /// <summary>Puts everything back as it was when the drag began (Escape).</summary>
    public void CancelGesture()
    {
        if (_gesture is not { } start)
        {
            return;
        }

        _gesture = null;
        Theme = Deserialize(start.Json);
        Bump();
    }

    public bool Undo() => Swap(_undo, _redo);

    public bool Redo() => Swap(_redo, _undo);

    private bool Swap(List<Step> from, List<Step> to)
    {
        if (from.Count == 0 || _gesture is not null)
        {
            return false;
        }

        Step step = from[^1];
        from.RemoveAt(from.Count - 1);
        to.Add(new Step(Serialize(Theme), step.Label, [.. Selection]));
        Theme = Deserialize(step.Json);
        Selection.Clear();
        Selection.AddRange(step.Selection.Where(id => LayerTree.Find(Theme, id) is not null));
        _mergeKey = null;
        Bump();
        return true;
    }

    /// <summary>Replaces the selection (unknown ids are dropped).</summary>
    public void Select(IEnumerable<string> ids)
    {
        ArgumentNullException.ThrowIfNull(ids);
        List<string> next = [.. ids.Distinct(StringComparer.Ordinal).Where(id => LayerTree.Find(Theme, id) is not null)];
        if (next.SequenceEqual(Selection))
        {
            return;
        }

        Selection.Clear();
        Selection.AddRange(next);

        // A new selection starts a new undo step for the next nudge or typed value.
        _mergeKey = null;
        Changed?.Invoke();
    }

    /// <summary>The theme as it is now became the saved state.</summary>
    public void MarkSaved()
    {
        _savedJson = Serialize(Theme);
        Changed?.Invoke();
    }

    private void Push(Step step)
    {
        _undo.Add(step);
        if (_undo.Count > MaxUndo)
        {
            _undo.RemoveAt(0);
        }
    }

    private void Bump()
    {
        Version++;
        Changed?.Invoke();
    }

    private static string Serialize(LbTheme theme) => JsonSerializer.Serialize(theme, ThemeJsonContext.Default.LbTheme);

    private static LbTheme Deserialize(string json) => JsonSerializer.Deserialize(json, ThemeJsonContext.Default.LbTheme)!;
}
