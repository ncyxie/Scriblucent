using Scriblucent.Models;
using Scriblucent.ViewModels;

namespace Scriblucent.Services.WebEditor;

/// <summary>
/// How what the editor shows is stored into a note. Opening never converts a note: an old note
/// keeps its stored content until it is edited. What <see cref="DocumentHistory"/> keeps of the
/// states before a change goes to the edit history, and the version from before an old note was
/// converted is never pruned, because it is the only copy of its exact original formatting.
/// </summary>
internal static class NoteContentSave
{
    /// <summary>The content and format to store: the editor's content, or the stored content
    /// when an old note was opened and nothing in it was changed.</summary>
    internal static (string Content, string? Format) Resolve(NoteDocument note, string? editorContent, string? openedContent, bool openedOldNote, bool typographyChanged,
        string? contentBeforeNormalization = null)
    {
        var unchangedOldNote = openedOldNote && note.ContentFormat != ScribDoc.Format && editorContent == openedContent && !typographyChanged;
        var unchangedNormalization = contentBeforeNormalization is not null && note.Content == contentBeforeNormalization
            && editorContent == openedContent && !typographyChanged;
        return editorContent is null || unchangedOldNote || unchangedNormalization ? (note.Content ?? string.Empty, note.ContentFormat) : (editorContent, ScribDoc.Format);
    }

    /// <summary>Stores the content, title and tags, the previous version first if it is one to keep.
    /// Returns whether anything changed.</summary>
    /// <param name="openedAt">See <see cref="DocumentHistory.Keeps"/>.</param>
    internal static bool Apply(NoteDocument note, string content, string? format, string title, List<string> tags, DateTime? openedAt = null)
    {
        var previous = note.Content ?? string.Empty;
        var sameContent = previous == content && note.ContentFormat == format;
        if (sameContent && note.Title == title && (note.Tags ?? []).SequenceEqual(tags)) return false;
        if (DocumentHistory.Keeps(note.EditHistory ??= [], openedAt)) AppendHistory(note, previous, openedAt);
        note.Title = title;
        note.Tags = tags;
        if (sameContent) return true;
        if (note.ContentFormat != ScribDoc.Format && format == ScribDoc.Format)
            note.SourceContentHash ??= NoteContentReader.Hash(previous);
        note.Content = content;
        note.ContentFormat = format;
        return true;
    }

    private static void AppendHistory(NoteDocument note, string content, DateTime? openedAt)
        => DocumentHistory.Add(note.EditHistory, new DocumentVersion
        {
            Content = content,
            Format = note.ContentFormat,
            Title = note.Title,
            Tags = [.. note.Tags ?? []],
            Images = MainViewModel.CloneImageAttachments(note.Images, preserveIds: true),
            Attachments = note.Attachments.Select(a => a.Clone()).ToList()
        }, openedAt, version => version.Format != ScribDoc.Format);
}
