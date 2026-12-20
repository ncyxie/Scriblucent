using Scriblucent.Models;
using Scriblucent.Services;

namespace Scriblucent.ViewModels;

public partial class MainViewModel
{
    internal string? PersistenceDirectoryOverride { get; set; }
    internal bool NotesEditorLoadFailed => _notesLoadFailed;
    public Func<IReadOnlyList<EditorDocumentKey>, bool>? EditorRemovalGuard { get; set; }

    public bool TrySaveNotes()
    {
        if (_notesLoadFailed) return false;
        // Existing dashboard writes may already be queued. Let them settle before the confirmed
        // editor write so an older snapshot cannot overwrite the newly saved document.
        FlushPendingNotesSaveBeforeExit(TimeSpan.FromSeconds(10), queueLatest: false);
        if (_notesWriteInFlight || _notesWritePending || _saveNotesQueued) return false;
        try
        {
            var signature = BuildNotesStoreSignature();
            if (signature == _lastSavedNotesSignature) return true;
            var store = BuildNotesStoreSnapshot();
            if (WriteNotesStore(GetNotesFilePath(), store, HistoryToMove(store), TimeSpan.FromMilliseconds(100))) MoveMoreHistory();
            _lastSavedNotesSignature = signature;
            NotifyPageTreeChanged();
            return true;
        }
        catch { return false; }
    }

    internal bool CommitEditorNote(NoteCardViewModel note, NoteDocument snapshot)
    {
        // The editor owns a working copy; dashboard-owned structure remains authoritative.
        snapshot.GroupId = note.Document.GroupId;
        snapshot.ParentNoteId = note.Document.ParentNoteId;
        snapshot.IsPinned = note.Document.IsPinned;
        snapshot.Icon = note.Document.Icon;
        snapshot.Schedules = note.Document.Schedules;
        snapshot.ScheduledAt = note.Document.ScheduledAt;
        snapshot.ScheduleNote = note.Document.ScheduleNote;
        snapshot.ImportOrigin = note.Document.ImportOrigin;
        var previous = EditorHosting.Clone(note.Document);
        CopyNote(snapshot, note.Document);
        // Only this page changed: the tree compares it alone rather than every page.
        bool saved;
        _pageTreeCheckHeld = true;
        try { saved = TrySaveNotes(); }
        finally { _pageTreeCheckHeld = false; }
        if (!saved) { CopyNote(previous, note.Document); return false; }
        note.NotifyContentChanged();
        PageSavedFromEditor(previous, note.Document);
        RefreshTagFiltersAfterNoteEdit();
        return true;
    }

    private static void CopyNote(NoteDocument source, NoteDocument target)
    {
        foreach (var property in typeof(NoteDocument).GetProperties())
            if (property.CanRead && property.CanWrite) property.SetValue(target, property.GetValue(source));
    }
}
