namespace TuneForge.Core.Binary;

/// <summary>
/// Shared sequence for several undo histories (binary edits per version, map-definition edits per project),
/// so a single Undo command can revert whichever step happened last.
/// </summary>
public sealed class UndoClock
{
    private long _next;

    public long Next() => ++_next;

    /// <summary>Raised when any history sharing this clock records a new step. The argument is that history.</summary>
    public event Action<object>? StepRecorded;

    internal void Raise(object source) => StepRecorded?.Invoke(source);
}
