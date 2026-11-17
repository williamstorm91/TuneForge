namespace TuneForge.Core.Binary;

/// <summary>
/// Undo/redo for one <see cref="BinaryImage"/>. Writes made inside <see cref="Begin"/> … Dispose form one step
/// (e.g. "+5 % on 25 cells"); writes outside a transaction are one step each.
/// </summary>
public sealed class EditHistory
{
    private sealed record Change(int Offset, byte[] Old, byte[] New);

    private sealed class Step(string name)
    {
        public string Name { get; } = name;
        public List<Change> Changes { get; } = [];
        public long Seq { get; set; }
    }

    private readonly BinaryImage _image;
    private readonly LinkedList<Step> _undo = new();
    private readonly Stack<Step> _redo = new();
    private Step? _open;
    private int _depth;

    public EditHistory(BinaryImage image, int limit = 1000, UndoClock? clock = null)
    {
        _image = image;
        Limit = limit;
        Clock = clock ?? new UndoClock();
        image.History = this;
    }

    /// <summary>Orders steps against other histories that share the clock (e.g. map-definition edits).</summary>
    public UndoClock Clock { get; }

    /// <summary>Sequence number of the step <see cref="Undo"/> would revert, or null.</summary>
    public long? UndoSeq => _undo.Last?.Value.Seq;

    /// <summary>Sequence number of the step <see cref="Redo"/> would reapply, or null.</summary>
    public long? RedoSeq => _redo.TryPeek(out var s) ? s.Seq : null;

    public void ClearRedo()
    {
        if (_redo.Count == 0) return;
        _redo.Clear();
        Changed?.Invoke();
    }

    public int Limit { get; }

    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;
    public string? UndoName => _undo.Last?.Value.Name;
    public string? RedoName => _redo.TryPeek(out var s) ? s.Name : null;

    /// <summary>Raised after undo, redo or a new recorded step.</summary>
    public event Action? Changed;

    /// <summary>Groups all writes until the returned handle is disposed into one undo step. Nestable.</summary>
    public IDisposable Begin(string name)
    {
        if (_depth++ == 0) _open = new Step(name);
        return new Scope(this);
    }

    private void End()
    {
        if (--_depth > 0) return;
        var step = _open;
        _open = null;
        if (step is { Changes.Count: > 0 }) Push(step);
    }

    internal void Record(int offset, byte[] old, byte[] @new)
    {
        if (old.AsSpan().SequenceEqual(@new)) return;
        if (_open != null)
        {
            _open.Changes.Add(new Change(offset, old, @new));
            return;
        }
        var step = new Step("Edit");
        step.Changes.Add(new Change(offset, old, @new));
        Push(step);
    }

    private void Push(Step step)
    {
        step.Seq = Clock.Next();
        _undo.AddLast(step);
        while (_undo.Count > Limit) _undo.RemoveFirst();
        _redo.Clear();
        Clock.Raise(this);
        Changed?.Invoke();
    }

    public bool Undo()
    {
        if (_open != null || _undo.Last is not { } node) return false;
        _undo.RemoveLast();
        var step = node.Value;
        for (int i = step.Changes.Count - 1; i >= 0; i--)
            _image.WriteUnrecorded(step.Changes[i].Offset, step.Changes[i].Old);
        _redo.Push(step);
        Changed?.Invoke();
        return true;
    }

    public bool Redo()
    {
        if (_open != null || !_redo.TryPop(out var step)) return false;
        foreach (var c in step.Changes)
            _image.WriteUnrecorded(c.Offset, c.New);
        _undo.AddLast(step);
        Changed?.Invoke();
        return true;
    }

    public void Clear()
    {
        _undo.Clear();
        _redo.Clear();
        Changed?.Invoke();
    }

    private sealed class Scope(EditHistory h) : IDisposable
    {
        private bool _done;

        public void Dispose()
        {
            if (_done) return;
            _done = true;
            h.End();
        }
    }
}
