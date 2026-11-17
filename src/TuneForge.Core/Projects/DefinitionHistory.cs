using System.Text.Json;
using System.Text.Json.Serialization;
using TuneForge.Core.Binary;
using TuneForge.Core.Maps;

namespace TuneForge.Core.Projects;

/// <summary>
/// Undo/redo for the project's map definitions (add, delete, edit properties, import, map finder).
/// Usage: take a <see cref="Capture"/> before the change, then <see cref="Commit"/> it with a name afterwards;
/// nothing is recorded when the definitions did not actually change (e.g. a cancelled dialog).
/// Undo restores definitions in place, so objects that survive keep their identity.
/// </summary>
public sealed class DefinitionHistory
{
    private static readonly JsonSerializerOptions Json = new() { Converters = { new JsonStringEnumConverter() } };

    private sealed record Step(string Name, string Before, string After, long Seq);

    private readonly Project _project;
    private readonly LinkedList<Step> _undo = new();
    private readonly Stack<Step> _redo = new();
    private readonly Dictionary<Guid, MapDefinition> _known = []; // so a deleted map comes back as the same object

    public DefinitionHistory(Project project, UndoClock? clock = null, int limit = 200)
    {
        _project = project;
        Clock = clock ?? new UndoClock();
        Limit = limit;
    }

    public UndoClock Clock { get; }
    public int Limit { get; }

    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;
    public string? UndoName => _undo.Last?.Value.Name;
    public string? RedoName => _redo.TryPeek(out var s) ? s.Name : null;
    public long? UndoSeq => _undo.Last?.Value.Seq;
    public long? RedoSeq => _redo.TryPeek(out var s) ? s.Seq : null;

    public event Action? Changed;

    /// <summary>Opaque snapshot of the current definitions.</summary>
    public string Capture()
    {
        foreach (var m in _project.Maps) _known[m.Id] = m;
        return JsonSerializer.Serialize(_project.Maps, Json);
    }

    /// <summary>Records the change since <paramref name="before"/> as one step. Returns false if nothing changed.</summary>
    public bool Commit(string name, string before)
    {
        string after = Capture();
        if (after == before) return false;
        _undo.AddLast(new Step(name, before, after, Clock.Next()));
        while (_undo.Count > Limit) _undo.RemoveFirst();
        _redo.Clear();
        Clock.Raise(this);
        Changed?.Invoke();
        return true;
    }

    /// <summary>Convenience: captures, runs <paramref name="change"/>, commits.</summary>
    public bool Record(string name, Action change)
    {
        var before = Capture();
        change();
        return Commit(name, before);
    }

    public bool Undo()
    {
        if (_undo.Last is not { } node) return false;
        _undo.RemoveLast();
        Restore(node.Value.Before);
        _redo.Push(node.Value);
        Changed?.Invoke();
        return true;
    }

    public bool Redo()
    {
        if (!_redo.TryPop(out var step)) return false;
        Restore(step.After);
        _undo.AddLast(step);
        Changed?.Invoke();
        return true;
    }

    public void ClearRedo()
    {
        if (_redo.Count == 0) return;
        _redo.Clear();
        Changed?.Invoke();
    }

    public void Clear()
    {
        _known.Clear();
        _undo.Clear();
        _redo.Clear();
        Changed?.Invoke();
    }

    private void Restore(string snapshot)
    {
        var target = JsonSerializer.Deserialize<List<MapDefinition>>(snapshot, Json) ?? [];
        foreach (var m in _project.Maps) _known[m.Id] = m;
        var result = new List<MapDefinition>(target.Count);
        foreach (var t in target)
        {
            if (_known.TryGetValue(t.Id, out var existing)) { existing.CopyFrom(t); result.Add(existing); }
            else { _known[t.Id] = t; result.Add(t); }
        }
        _project.Maps.Clear();
        _project.Maps.AddRange(result);
    }
}
