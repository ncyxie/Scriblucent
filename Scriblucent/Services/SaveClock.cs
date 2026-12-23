namespace Scriblucent.Services;

/// <summary>
/// When an open document is to be saved: shortly after the last change, at the latest a while after the
/// first one not saved yet, and at once when its tab or window is left. One that could not be saved is
/// tried again by itself. Times are milliseconds of <see cref="Environment.TickCount64"/>.
/// </summary>
internal sealed class SaveClock
{
    internal static readonly TimeSpan Pause = TimeSpan.FromSeconds(2), Longest = TimeSpan.FromSeconds(30), Again = TimeSpan.FromSeconds(10);
    private long? _first, _last, _failed;
    private bool _hurry;

    internal void Changed(long now) { _first ??= now; _last = now; }

    /// <summary>What is not saved yet is to be saved without waiting for a pause.</summary>
    internal void Hurry() => _hurry = _last is not null;

    /// <summary>It cannot be saved this moment (still opening, being written): asked again after a pause.</summary>
    internal void Wait(long now) { _last = now; _first = now; _hurry = false; }

    /// <summary>What it holds now was handed over to be written.</summary>
    internal void Taken() { _first = _last = null; _hurry = false; }

    internal void Ended(bool saved, long now)
    {
        _failed = saved ? null : now;
        if (!saved) Changed(now);
    }

    /// <summary>The time to save at, or null when nothing waits.</summary>
    internal long? Due
    {
        get
        {
            if (_last is not { } last || _first is not { } first) return null;
            var due = _hurry ? last : Math.Min(last + (long)Pause.TotalMilliseconds, first + (long)Longest.TotalMilliseconds);
            return _failed is { } failed ? Math.Max(due, failed + (long)Again.TotalMilliseconds) : due;
        }
    }
}
