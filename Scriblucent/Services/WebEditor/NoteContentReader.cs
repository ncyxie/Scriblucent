using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Windows.Documents;
using Scriblucent.Models;

namespace Scriblucent.Services.WebEditor;

/// <summary>Format-aware editing and text reads. A failed read never supplies an empty replacement.</summary>
internal static class NoteContentReader
{
    internal static NoteContentResult Read(NoteDocument note)
    {
        // A text whose file is lost or damaged is never shown as an empty note to be saved over.
        if (note.Text.Read(kept: true) is null) return new(NoteContentStatus.Unreadable, null, "content-file");
        if (string.IsNullOrEmpty(note.ContentFormat)) return LegacyNoteConverter.Convert(note);
        if (note.ContentFormat != ScribDoc.Format) return new(NoteContentStatus.Unsupported, null, "content-format");
        if (!ScribDoc.TryParse(note.Content, out var doc)) return new(NoteContentStatus.Unreadable, null, "scribdoc-content");
        return NoteContentResult.Ready(doc!);
    }

    internal static string? Plain(string? content, string? format)
    {
        if (format == ScribDoc.Format)
            return ScribDoc.TryParse(content, out var doc) ? ScribDocText.Plain(doc!) : null;
        if (!string.IsNullOrEmpty(format)) return null;
        if (!LegacyNoteConverter.TryDecode(content ?? "", out var bytes, out var encoding)) return content ?? "";
        try
        {
            var flow = LegacyNoteConverter.Load(bytes, encoding);
            return new TextRange(flow.ContentStart, flow.ContentEnd).Text;
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        { return null; }
    }

    /// <summary>A note as AI reads it; null when it can not be read.</summary>
    internal static string? Markdown(NoteDocument note)
        => Read(note) is { Status: NoteContentStatus.Ready, Document: { } doc } ? ScribDocMarkdown.Write(doc, GivenTitle(note.Title)) : null;

    /// <summary>The same away from the window's thread; a note of the old kind can only be read on it.</summary>
    internal static Task<string?> MarkdownAsync(NoteDocument note)
        => note.ContentFormat == ScribDoc.Format ? Task.Run(() => Markdown(note)) : Task.FromResult(Markdown(note));

    /// <summary>The title the person gave; empty for the one a new note has by itself.</summary>
    internal static string GivenTitle(string? title)
        => title?.Trim() is { } own && !Localization.LocalizationService.IsIn("NewNoteTitle", own) ? own : "";

    internal static string Hash(string content) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(content)));

    internal static bool MatchesImport(NoteDocument note, string content, string? sourceHash = null)
        => string.Equals(note.Content, content, StringComparison.Ordinal)
            || note.SourceContentHash is not null && string.Equals(note.SourceContentHash, sourceHash ?? Hash(content), StringComparison.OrdinalIgnoreCase);
}
