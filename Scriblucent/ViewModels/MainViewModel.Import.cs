using System.IO;
using Scriblucent.Models;
using Scriblucent.Services;
using Scriblucent.Services.Import;
using Scriblucent.Services.WebEditor;

namespace Scriblucent.ViewModels;

/// <summary>Bringing a vault of Markdown notes into the library, and taking an import back out.</summary>
public partial class MainViewModel
{
    /// <summary>Where this library keeps its notes' pictures.</summary>
    internal string NotesMediaPath => WebEditorHost.MediaDirectoryOverride
        ?? (PersistenceDirectoryOverride is { } store ? Path.Combine(store, "NotesMedia") : NotesMediaDirectory);

    /// <summary>Every note, those in Trash too, for an import to recognise the notes it added before.</summary>
    internal IReadOnlyList<NoteDocument> AllNoteDocuments()
        => Notes.Select(note => note.Document).Concat(TrashedNotes.Select(note => note.Document)).ToList();

    /// <summary>The library's groups by name, so a folder imported again joins its group.</summary>
    internal IReadOnlyDictionary<string, Guid> NoteGroupsByName()
        => _groupMetadata.Values.Where(group => !string.IsNullOrWhiteSpace(group.Name))
            .GroupBy(group => group.Name, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.OrderBy(g => g.SortOrder ?? int.MaxValue).First().GroupId, StringComparer.Ordinal);

    /// <summary>
    /// Adds an import's notes in their folders' groups and updates the notes it changes. A note
    /// open in an editor is closed first (asking to save it); if that is declined the note keeps
    /// its current content. Returns how many notes were updated.
    /// </summary>
    internal int ApplyVaultImport(ObsidianImportResult result)
    {
        foreach (var (name, id) in result.Groups)
        {
            if (!result.NewGroups.Contains(id) || _groupMetadata.ContainsKey(id)) continue;
            _groupMetadata[id] = new NoteGroupData
            {
                GroupId = id, Name = name, NameVersion = DashboardGroupNaming.Version,
                BackgroundColor = DefaultGroupBackground, SortOrder = GetNextGroupSortOrder()
            };
        }

        var updated = 0;
        var cards = result.Updated
            .Select(update => (Update: update, Card: Notes.FirstOrDefault(note => note.Document.Id == update.Document.Id)))
            .Where(pair => pair.Card is not null).ToList();
        var keys = cards.Select(pair => new EditorDocumentKey(EditorDocumentKind.Note, pair.Card!.Document.Id)).ToArray();
        if (keys.Length > 0 && EditorRemovalGuard?.Invoke(keys) != false)
        {
            foreach (var (update, card) in cards)
            {
                var document = card!.Document;
                // Closing its editor may just have saved edits to it: those are kept.
                if (document.ImportOrigin is not { } origin || NoteContentReader.Hash(document.Content ?? string.Empty) != origin.ContentHash)
                {
                    result.KeptEdits.Add(document.Title);
                    continue;
                }
                NoteContentSave.Apply(document, update.Document.Content, ScribDoc.Format);
                document.Images = update.Document.Images;
                document.Attachments = update.Document.Attachments;
                document.Tags = update.Document.Tags;
                document.LastModified = update.Document.LastModified;
                document.SearchablePreview = null;
                document.ImportOrigin = new NoteImportOrigin
                {
                    Source = update.Document.ImportOrigin!.Source, FileHash = update.Document.ImportOrigin.FileHash,
                    ContentHash = update.Document.ImportOrigin.ContentHash,
                    BatchId = document.ImportOrigin?.BatchId ?? update.Document.ImportOrigin.BatchId
                };
                card.NotifyContentChanged();
                updated++;
            }
        }

        var added = result.Added.Select(note => note.Document).ToList();
        foreach (var document in added) EnsureDocumentTypography(document);
        if (added.Count > 0) AddNoteCards(added);
        else if (updated > 0) { SaveNotes(); RebuildGroups(); NotifyNotesChanged(); }
        if (updated > 0) RefreshTagFiltersAfterNoteEdit();
        return updated;
    }

    /// <summary>The notes an import added and that are still in the library.</summary>
    internal int CountImportedNotes(Guid batchId)
        => Notes.Count(note => note.Document.ImportOrigin?.BatchId == batchId);

    /// <summary>Moves the notes an import added to Trash, where they can still be restored. Notes
    /// it updated keep their previous version in their history. Returns how many moved.</summary>
    internal int TrashImportedNotes(Guid batchId)
    {
        var notes = Notes.Where(note => note.Document.ImportOrigin?.BatchId == batchId).ToList();
        if (notes.Count == 0) return 0;
        if (EditorRemovalGuard?.Invoke(notes.Select(note => new EditorDocumentKey(EditorDocumentKind.Note, note.Document.Id)).ToArray()) == false) return 0;
        foreach (var note in notes)
        {
            _massSelectedNoteIds.Remove(note.Document.Id);
            _selectedNotes.Remove(note.Document.Id);
            note.IsSelectedInMassSelect = false;
        }
        CommitRemoveNotesBatch(notes);
        ApplyNotesDeleteReaction(bulkNoteUpdate: notes.Count >= 128);
        return notes.Count;
    }
}
