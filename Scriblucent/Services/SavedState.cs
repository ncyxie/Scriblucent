namespace Scriblucent.Services;

/// <summary>What an editor holds, told as text, against what of it is saved.</summary>
internal sealed class SavedState(Func<string> now)
{
    private string _saved = string.Empty;

    internal bool Differs => now() != _saved;

    /// <summary>Takes note of what the editor holds now, and returns what marks just that as saved: a
    /// write takes a while, and what is typed meanwhile is not in it.</summary>
    internal Action Capture()
    {
        var state = now();
        return () => _saved = state;
    }
}
