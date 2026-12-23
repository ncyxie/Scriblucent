using Scriblucent.Models;
using Scriblucent.Services.WebEditor;

namespace Scriblucent.Tests;

internal static class SavedNotes
{
    /// <summary>Stores a content into a note as its editor does; each previous one is kept unless told when it was opened.</summary>
    internal static bool Store(this NoteDocument note, string content, string? format, DateTime? openedAt = null)
        => NoteContentSave.Apply(note, content, format, note.Title, note.Tags, openedAt);
}
