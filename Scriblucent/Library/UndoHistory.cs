namespace Scriblucent.Library;

/// <summary>What became of a step asked to be undone or redone: done; gone, when what it was about
/// is (it is dropped); or kept for another time, when someone said not now.</summary>
internal enum UndoOutcome { Done, Gone, Kept }

/// <summary>The steps that can be taken back and made again, for this session: the same for pages
/// and for each library. What a step holds is their own matter.</summary>
internal sealed class UndoHistory
{
    private sealed record Step(Func<UndoOutcome> Undo, Func<UndoOutcome> Redo);
    private const int Limit = 50;
    private readonly List<Step> _undo = [], _redo = [];
    private bool _replaying;
    private int _depth;
    private long? _awaited;

    internal bool CanUndo => _undo.Count > 0;
    internal bool CanRedo => _redo.Count > 0;

    /// <summary>The step undo would take back now, to know it by; and told that it may be another.</summary>
    internal object? Latest => _undo.LastOrDefault();
    internal event Action? Changed;

    /// <summary>Inside a step being taken as one, or one being replayed: what is done now is part of
    /// it, and no step of its own.</summary>
    internal bool Within => _replaying || _depth > 0;

    internal T AsOne<T>(Func<T> change)
    {
        _depth++;
        try { return change(); }
        finally { _depth--; }
    }

    /// <summary>A change was asked for that the dashboard makes only once its cards have moved out of
    /// the way. Until it is made, undo waits: it would take back the one before.</summary>
    internal void Await() => _awaited = Environment.TickCount64;
    /// <summary>It was made, and may have changed nothing.</summary>
    internal void Settle() => _awaited = null;

    internal void Record(Func<UndoOutcome> undo, Func<UndoOutcome> redo)
    {
        if (Within) return;
        _awaited = null;
        _undo.Add(new Step(undo, redo));
        if (_undo.Count > Limit) _undo.RemoveAt(0);
        _redo.Clear();
        Changed?.Invoke();
    }

    /// <summary>What puts the steps back as they are now (or were, before the one being replayed): for a
    /// change that turns out not to have been saved.</summary>
    internal Action Keep()
    {
        var (undo, redo) = _before ?? ([.. _undo], [.. _redo]);
        return () => { _undo.Clear(); _undo.AddRange(undo); _redo.Clear(); _redo.AddRange(redo); Changed?.Invoke(); };
    }
    private (Step[] Undo, Step[] Redo)? _before;

    /// <summary>False when there is nothing to take back, or it was not.</summary>
    internal bool Undo() => Replay(_undo, _redo, step => step.Undo());
    internal bool Redo() => Replay(_redo, _undo, step => step.Redo());

    private bool Replay(List<Step> from, List<Step> to, Func<Step, UndoOutcome> run)
    {
        if (from.Count == 0 || _awaited is long since && Environment.TickCount64 - since < 3000) return false;
        _before = ([.. _undo], [.. _redo]);
        var step = from[^1]; from.RemoveAt(from.Count - 1);
        var outcome = UndoOutcome.Kept;
        _replaying = true;
        // Not made (and everything left as it was): the step stays, to be tried again.
        try { outcome = run(step); }
        finally
        {
            _replaying = false; _before = null;
            if (outcome == UndoOutcome.Kept) from.Add(step);
        }
        if (outcome == UndoOutcome.Done) to.Add(step);
        Changed?.Invoke();
        return outcome == UndoOutcome.Done;
    }
}

/// <summary>Documents that just went to the trash: what went, in a line, and the step that brings them
/// back for as long as it is the latest one.</summary>
internal sealed class TrashedStep(string what, UndoHistory history)
{
    private readonly object? _step = history.Latest;
    internal string What { get; } = what;
    internal UndoHistory History { get; } = history;
    internal bool CanUndo => _step is not null && ReferenceEquals(History.Latest, _step);
}
