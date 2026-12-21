namespace PDFinium.Core;

/// <summary>One step that can be undone and redone.</summary>
public sealed record UndoStep(string Description, Action Undo, Action Redo, object? MergeKey = null);

/// <summary>
/// Unlimited undo and redo. Steps made between <see cref="BeginGroup"/> and the matching
/// <see cref="EndGroup"/> (a drag, a paste of several fields) undo as one. Consecutive steps
/// with the same <see cref="UndoStep.MergeKey"/> within <see cref="MergeWindow"/> also merge, so
/// typing a field name undoes as one step, not one per letter.
/// </summary>
public sealed class UndoStack
{
    private readonly List<UndoStep> _undo = [];
    private readonly List<UndoStep> _redo = [];
    private List<UndoStep>? _group;
    private string _groupName = "";
    private int _groupDepth;
    private DateTime _lastAt;
    private int _savedAt;
    private int _version;

    public static readonly TimeSpan MergeWindow = TimeSpan.FromSeconds(1.5);

    /// <summary>True while undo or redo is running; changes made then are not recorded.</summary>
    public bool IsReplaying { get; private set; }

    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;
    public string? UndoName => _undo.Count > 0 ? _undo[^1].Description : null;
    public string? RedoName => _redo.Count > 0 ? _redo[^1].Description : null;

    /// <summary>True when the document differs from what was last saved.</summary>
    public bool IsDirty => _version != _savedAt;

    public event EventHandler? Changed;

    public void Push(UndoStep step)
    {
        if (IsReplaying)
        {
            return;
        }

        if (_group != null)
        {
            _group.Add(step);
            return;
        }

        foreach (var dropped in _redo)
        {
            _ids.Remove(dropped);
        }

        _redo.Clear();
        var now = DateTime.UtcNow;
        if (step.MergeKey != null && _undo.Count > 0 && Equals(_undo[^1].MergeKey, step.MergeKey) && now - _lastAt < MergeWindow)
        {
            var first = _undo[^1];
            _undo[^1] = new UndoStep(first.Description, first.Undo, step.Redo, step.MergeKey);
        }
        else
        {
            _undo.Add(step);
        }

        _version = NextVersion();

        _lastAt = now;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public IDisposable Group(string description)
    {
        BeginGroup(description);
        return new GroupScope(this);
    }

    public void BeginGroup(string description)
    {
        if (_groupDepth++ == 0)
        {
            _group = [];
            _groupName = description;
        }
    }

    public void EndGroup()
    {
        if (--_groupDepth > 0 || _group == null)
        {
            return;
        }

        var steps = _group;
        _group = null;
        if (steps.Count == 0)
        {
            return;
        }

        // A group with no name of its own takes its first step's (the colour picker's, say).
        Push(new UndoStep(
            _groupName.Length > 0 ? _groupName : steps[0].Description,
            () => { for (var i = steps.Count - 1; i >= 0; i--) steps[i].Undo(); },
            () => { foreach (var s in steps) s.Redo(); }));
    }

    public void Undo() => Replay(_undo, _redo, s => s.Undo());

    public void Redo() => Replay(_redo, _undo, s => s.Redo());

    /// <summary>Forgets every step, for when the file has changed in a way the steps can't undo.</summary>
    public void Clear()
    {
        _undo.Clear();
        _redo.Clear();
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public void MarkSaved()
    {
        _savedAt = _version;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void Replay(List<UndoStep> from, List<UndoStep> to, Action<UndoStep> run)
    {
        if (from.Count == 0)
        {
            return;
        }

        var step = from[^1];
        from.RemoveAt(from.Count - 1);
        IsReplaying = true;
        try
        {
            run(step);
        }
        finally
        {
            IsReplaying = false;
        }

        to.Add(step);
        // Undoing back to the saved state reads as clean again.
        _version = VersionFor(_undo);
        _lastAt = default;
        Changed?.Invoke(this, EventArgs.Empty);
    }

    // Each step gets a unique id; the version is the id of the top undo step, so returning to
    // the saved step returns to the saved version.
    private readonly Dictionary<UndoStep, int> _ids = new(ReferenceEqualityComparer.Instance);
    private int _nextId;

    private int NextVersion()
    {
        var id = ++_nextId;
        _ids[_undo[^1]] = id;
        return id;
    }

    private int VersionFor(List<UndoStep> undo) => undo.Count == 0 ? 0 : _ids.GetValueOrDefault(undo[^1]);

    private sealed class GroupScope(UndoStack stack) : IDisposable
    {
        public void Dispose() => stack.EndGroup();
    }
}
