using System.IO;
using Scriblucent.Localization;
using Scriblucent.Models;
using Scriblucent.Services;
using Scriblucent.Services.Import;
using Scriblucent.Services.WebEditor;

namespace Scriblucent.Library;

/// <summary>Notes from files, from an archive of pages and from a vault of Markdown notes.</summary>
public sealed partial class NotesLibrary
{
    /// <summary>A note opened from its file, into the library.</summary>
    internal ViewModels.NoteCardViewModel AddFromFile(NoteDocument document)
    {
        Prepare(document);
        return AddOrUpdate(document);
    }

    private void Prepare(NoteDocument document)
    {
        _notes.Complete(document);
        if (document.ContentFormat != ScribDoc.Format && !document.EditHistory.Any(version => version.Format == ScribDoc.Format)) return;
        if (document.Images.Concat(document.EditHistory.SelectMany(version => version.Images ?? [])).Any(image => !string.IsNullOrEmpty(image.Data))
            || ScribDocFiles.All(document).Any(file => file.Data is not null)) NotePackageMedia.Materialize(document, MediaPath);
    }

    public override void AddImported(IReadOnlyList<NoteDocument> documents)
    {
        foreach (var document in documents)
        {
            NoteFileService.NormalizeImportedDocument(document,
                string.IsNullOrWhiteSpace(document.Title) ? LocalizationService.GetString("NewNoteTitle") : document.Title);
            Prepare(document);
        }
        base.AddImported(documents);
    }

    /// <summary>Pages from an archive, under the same parents, after all others.</summary>
    internal void AddArchive(IReadOnlyList<NoteDocument> pages)
    {
        List<NoteDocument> copies;
        try { copies = NoteBranchCopy.Copy(pages, importing: true); }
        catch (InvalidDataException error) { throw new IOException(string.Format(LocalizationService.GetString("PageCopyFailed"), error.Message), error); }
        foreach (var page in copies) Prepare(page);
        if (_order.HasOrder) _order.Set(_order.Ids.Concat(copies.Select(page => page.Id)));
        base.AddImported(copies);
    }

    /// <summary>The library's groups by name, so a folder imported again joins its group.</summary>
    internal IReadOnlyDictionary<string, Guid> GroupsByName()
        => _groupData.Values.Where(group => !string.IsNullOrWhiteSpace(group.Name)).GroupBy(group => group.Name, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.OrderBy(one => one.SortOrder ?? int.MaxValue).First().GroupId, StringComparer.Ordinal);

    /// <summary>
    /// Adds an import's notes in their groups and under their pages, and updates the notes it changes. A note
    /// open in an editor is closed first (asking to save it); if that is declined the note keeps
    /// its current content. Returns how many notes were updated.
    /// </summary>
    internal int ApplyImport(NoteImportResult result)
    {
        foreach (var (name, id) in result.Groups)
            if (result.NewGroups.Contains(id) && !_groupData.ContainsKey(id)) EnsureGroup(id).Name = name;

        var updated = 0;
        var cards = result.Updated.Select(update => (Update: update, Card: Find(update.Document.Id))).Where(pair => pair.Card is not null).ToList();
        if (cards.Count > 0 && MayRemove(cards.Select(pair => pair.Card!)))
            foreach (var (update, card) in cards)
            {
                var document = card!.Document;
                // Closing its editor may just have saved edits to it: those are kept.
                if (document.ImportOrigin is not { } origin || NoteContentReader.Hash(document.Content ?? string.Empty) != origin.ContentHash)
                {
                    result.KeptEdits.Add(document.Title);
                    continue;
                }
                NoteContentSave.Apply(document, update.Document.Content, ScribDoc.Format, document.Title, update.Document.Tags);
                document.Images = update.Document.Images;
                document.Attachments = update.Document.Attachments;
                document.LastModified = update.Document.LastModified;
                document.SearchablePreview = null;
                document.ImportOrigin = new NoteImportOrigin
                {
                    Source = update.Document.ImportOrigin!.Source, FileHash = update.Document.ImportOrigin.FileHash,
                    ContentHash = update.Document.ImportOrigin.ContentHash, BatchId = origin.BatchId, Closed = update.Document.ImportOrigin.Closed
                };
                card.NotifyTextChanged();
                updated++;
            }

        List<NoteDocument> added = [.. result.Added.Select(note => note.Document)];
        foreach (var document in added) _notes.Complete(document);
        base.AddImported(added);
        if (updated == 0) return 0;
        Save();
        RefreshTags();
        ApplyFilters();
        return updated;
    }

    /// <summary>Moves the notes an import added to the trash, where they can still be restored. Notes
    /// it updated keep their previous version in their history. Returns how many moved.</summary>
    internal int TrashImported(Guid batch)
    {
        Guid[] notes = [.. _items.Where(card => card.Document.ImportOrigin?.BatchId == batch).Select(card => card.Document.Id)];
        return notes.Length > 0 && TrashItems(notes) ? notes.Length : 0;
    }
}
