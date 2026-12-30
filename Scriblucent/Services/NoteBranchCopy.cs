using System.IO;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Documents;
using Scriblucent.Models;
using Scriblucent.Services.WebEditor;

namespace Scriblucent.Services;

internal static class NoteBranchCopy
{
    /// <summary>Copies pages; links between them, and those shown inside them, are the copies. A copy keeps its block ids:
    /// they are unique within a note, and a link names its note too. So only a page that holds a
    /// page link or shows a note is read and written again; any other copy shares its original's text.</summary>
    internal static List<NoteDocument> Copy(IReadOnlyList<NoteDocument> source, bool importing = false)
    {
        const string LinkScheme = "scriblucent-note";
        var notes = source.ToDictionary(n => n.Id, _ => Guid.NewGuid());
        foreach (var note in source)
            if (!string.IsNullOrEmpty(note.ContentFormat) && note.ContentFormat != ScribDoc.Format) throw new InvalidDataException(note.Title);
        string Remap(string href)
        {
            if (!Uri.TryCreate(href, UriKind.Absolute, out var uri) || uri.Scheme != LinkScheme
                || !Guid.TryParse(uri.Host, out var id) || !notes.TryGetValue(id, out var fresh)) return href;
            return $"{LinkScheme}://{fresh}{uri.Fragment}";
        }
        var result = new List<NoteDocument>();
        foreach (var original in source)
        {
            var copy = EditorHosting.Clone(original); copy.Id = notes[original.Id];
            copy.ParentNoteId = original.ParentNoteId is Guid p && notes.TryGetValue(p, out var parent) ? parent : importing ? null : original.ParentNoteId;
            copy.CreatedAt = DateTime.UtcNow; copy.LastModified = DateTime.Now;
            copy.ImportOrigin = null; copy.EditHistory = []; copy.IsDeleted = false; copy.DeletedAt = null;
            copy.Schedules = []; copy.ScheduledAt = null; copy.ScheduleNote = "";
            if (importing) { copy.GroupId = null; copy.IsPinned = false; }
            if (copy.ContentFormat == ScribDoc.Format)
            {
                if (copy.Content.Contains(LinkScheme + "://", StringComparison.Ordinal) || copy.Content.Contains($"\"{ScribDocEmbeds.Type}\"", StringComparison.Ordinal))
                {
                    if (!ScribDoc.TryParse(copy.Content, out var doc)) throw new InvalidDataException(original.Title);
                    foreach (var mark in ScribDoc.Descendants(doc!).SelectMany(node => (node["marks"] as JsonArray)?.OfType<JsonObject>() ?? []))
                        if (ScribDoc.Text(mark["type"]) == "link" && ScribDoc.Text(mark["attrs"]?["href"]) is { } href)
                            mark["attrs"]!["href"] = Remap(href);
                    foreach (var shown in ScribDoc.Descendants(doc!).Where(node => ScribDoc.Text(node["type"]) == ScribDocEmbeds.Type))
                        if (notes.TryGetValue(ScribDocEmbeds.Note(shown), out var fresh)) shown["attrs"]!["note"] = fresh.ToString();
                    Rewritten(copy, ScribDoc.Serialize(doc!));
                }
            }
            else if (LegacyNoteConverter.TryDecode(copy.Content, out var bytes, out var format))
            {
                var flow = LegacyNoteConverter.Load(bytes, format);
                for (var pos = flow.ContentStart; pos is not null && pos.CompareTo(flow.ContentEnd) < 0; pos = pos.GetNextContextPosition(LogicalDirection.Forward))
                    if (pos.GetAdjacentElement(LogicalDirection.Forward) is Hyperlink { NavigateUri: { } uri } link)
                        link.NavigateUri = new Uri(Remap(uri.AbsoluteUri));
                using var stream = new MemoryStream(); new TextRange(flow.ContentStart, flow.ContentEnd).Save(stream, format);
                Rewritten(copy, Convert.ToBase64String(stream.ToArray()));
            }
            result.Add(copy);
        }
        return result;
    }

    /// <summary>A copy's text changed: what was derived from its original's text no longer holds.</summary>
    private static void Rewritten(NoteDocument copy, string content)
    {
        if (content == copy.Content) return;
        copy.Content = content; copy.SourceContentHash = null; copy.CardPreview = null; copy.SearchablePreview = null;
    }
}
