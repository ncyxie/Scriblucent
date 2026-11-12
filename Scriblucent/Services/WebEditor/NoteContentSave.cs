using Scriblucent.Models;
using Scriblucent.ViewModels;

namespace Scriblucent.Services.WebEditor;

/// <summary>
/// How what the editor shows is stored into a note. Opening never converts a note: an old note
/// keeps its stored content until it is edited. Each content change records the previous version
/// in the edit history, and the version from before an old note was converted is never pruned,
/// because it is the only copy of its exact original formatting.
/// </summary>
internal static class NoteContentSave
{
    internal const int MaxHistoryEntries = 100;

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

    /// <summary>Stores the content, recording the previous version first. Returns whether it changed.</summary>
    internal static bool Apply(NoteDocument note, string content, string? format)
    {
        var previous = note.Content ?? string.Empty;
        if (previous == content && note.ContentFormat == format) return false;
        AppendHistory(note, previous, note.ContentFormat);
        if (note.ContentFormat != ScribDoc.Format && format == ScribDoc.Format)
            note.SourceContentHash ??= NoteContentReader.Hash(previous);
        note.Content = content;
        note.ContentFormat = format;
        return true;
    }

    private static void AppendHistory(NoteDocument note, string content, string? format)
    {
        var history = note.EditHistory ??= [];
        history.Add(new NoteEditHistoryEntry
        {
            Timestamp = DateTime.UtcNow,
            Content = content,
            Format = format,
            Images = MainViewModel.CloneImageAttachments(note.Images, preserveIds: true),
            Attachments = note.Attachments.Select(a => a.Clone()).ToList()
        });
        var original = history.FindLastIndex(entry => entry.Format != ScribDoc.Format);
        while (history.Count > MaxHistoryEntries)
        {
            var oldest = original == 0 ? 1 : 0;
            history.RemoveAt(oldest);
            if (oldest < original) original--;
        }
    }
}
