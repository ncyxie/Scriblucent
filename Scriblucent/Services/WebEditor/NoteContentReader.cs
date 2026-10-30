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
        if (string.IsNullOrEmpty(note.ContentFormat)) return LegacyNoteConverter.Convert(note);
        if (note.ContentFormat != ScribDoc.Format) return new(NoteContentStatus.NeedsLegacyEditor, null, "content-format");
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

    internal static string Hash(string content) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(content)));

    internal static bool MatchesImport(NoteDocument note, string content, string? sourceHash = null)
        => string.Equals(note.Content, content, StringComparison.Ordinal)
            || note.SourceContentHash is not null && string.Equals(note.SourceContentHash, sourceHash ?? Hash(content), StringComparison.OrdinalIgnoreCase);
}
