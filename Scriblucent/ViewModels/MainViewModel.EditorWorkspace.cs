using Scriblucent.Models;
using Scriblucent.Services;

namespace Scriblucent.ViewModels;

public partial class MainViewModel
{
    internal string? PersistenceDirectoryOverride { get; set; }
    internal bool NotesEditorLoadFailed => _notesLoadFailed;
    public Func<IReadOnlyList<EditorDocumentKey>, bool>? EditorRemovalGuard { get; set; }

    /// <summary>What a note's editor holds, saved; or, when it cannot be, the note as it was.</summary>
    internal void CommitEditorNote(NoteCardViewModel note, NoteDocument snapshot, Action<bool> done)
    {
        KeepPlace(note.Document, snapshot);
        var previous = EditorHosting.Clone(note.Document);
        CopyNote(snapshot, note.Document);
        // Only this page changed: the tree compares it alone rather than every page.
        _pageTreeCheckHeld = true;
        try
        {
            SaveNotes(saved =>
            {
                if (saved)
                {
                    note.NotifyContentChanged();
                    PageSavedFromEditor(previous, note.Document);
                    RefreshTagFiltersAfterNoteEdit();
                }
                else
                {
                    KeepPlace(note.Document, previous);
                    CopyNote(previous, note.Document);
                }
                done(saved);
            });
        }
        finally { _pageTreeCheckHeld = false; }
    }

    /// <summary>The editor owns a note's content; where it stands, its icon and its schedule are the
    /// dashboard's, and stay as they are there.</summary>
    private static void KeepPlace(NoteDocument live, NoteDocument copy)
    {
        copy.GroupId = live.GroupId;
        copy.ParentNoteId = live.ParentNoteId;
        copy.IsPinned = live.IsPinned;
        copy.Icon = live.Icon;
        copy.Schedules = live.Schedules;
        copy.ScheduledAt = live.ScheduledAt;
        copy.ScheduleNote = live.ScheduleNote;
        copy.ImportOrigin = live.ImportOrigin;
    }

    private static void CopyNote(NoteDocument source, NoteDocument target)
    {
        foreach (var property in EditorHosting.ScalarProperties<NoteDocument>.Values) property.SetValue(target, property.GetValue(source));
        target.Text = source.Text;
    }
}
