using Scriblucent.Models;

namespace Scriblucent.Services;

/// <summary>
/// Which earlier states of a document its History keeps. A document saves itself a moment after each
/// change, so not every save is a version: the state it was opened in always is, and after that one at
/// most every ten minutes.
/// </summary>
internal static class DocumentHistory
{
    internal const int MaxVersions = 100;
    internal static readonly TimeSpan Apart = TimeSpan.FromMinutes(10);

    /// <summary>Whether the state about to be replaced is one to keep.</summary>
    /// <param name="openedAt">When the editing it belongs to began (UTC); null for a change made in one
    /// step (an import, a version brought back), whose previous state is always kept.</param>
    internal static bool Keeps(List<DocumentVersion> history, DateTime? openedAt)
        => openedAt is not { } opened || history.Count == 0 || history[^1].Timestamp < opened || DateTime.UtcNow - history[^1].Timestamp >= Apart;

    /// <summary>Adds a version, and lets the oldest go beyond the limit; never the state the document was
    /// opened in, nor <paramref name="original"/>.</summary>
    internal static void Add(List<DocumentVersion> history, DocumentVersion version, DateTime? openedAt, Predicate<DocumentVersion>? original = null)
    {
        // After the one before it and within its session, whatever the computer's clock did meanwhile.
        var time = DateTime.UtcNow;
        if (openedAt > time) time = openedAt.Value;
        if (history.Count > 0 && history[^1].Timestamp >= time) time = history[^1].Timestamp.AddTicks(1);
        version.Timestamp = time;
        history.Add(version);
        while (history.Count > MaxVersions)
        {
            var keep = original is null ? -1 : history.FindLastIndex(original);
            var opened = OpenedIndex(history, openedAt);
            var oldest = 0;
            while (oldest == keep || oldest == opened) oldest++;
            history.RemoveAt(oldest);
        }
    }

    /// <summary>The state the document was in when the editing that began then changed it first, or -1.</summary>
    internal static int OpenedIndex(IReadOnlyList<DocumentVersion> history, DateTime? openedAt)
    {
        if (openedAt is { } opened)
            for (var i = 0; i < history.Count; i++) if (history[i].Timestamp >= opened) return i;
        return -1;
    }
}
