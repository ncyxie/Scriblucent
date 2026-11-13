using System.IO;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Documents;
using Scriblucent.Models;
using Scriblucent.Services.WebEditor;

namespace Scriblucent.Services;

internal static class NoteBranchCopy
{
    internal static List<NoteDocument> Copy(IReadOnlyList<NoteDocument> source, bool importing = false)
    {
        var notes = source.ToDictionary(n => n.Id, _ => Guid.NewGuid());
        var blocks = new Dictionary<Guid, Dictionary<string, string>>();
        foreach (var note in source)
        {
            var ids = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (note.ContentFormat == ScribDoc.Format)
            {
                if (!ScribDoc.TryParse(note.Content, out var doc)) throw new InvalidDataException(note.Title);
                foreach (var node in ScribDoc.Descendants(doc!))
                    if (ScribDoc.Text(node["attrs"]?["blockId"]) is { } id) ids.TryAdd(id, Guid.NewGuid().ToString());
            }
            else if (!string.IsNullOrEmpty(note.ContentFormat)) throw new InvalidDataException(note.Title);
            blocks[note.Id] = ids;
        }
        string Remap(string href)
        {
            if (!Uri.TryCreate(href, UriKind.Absolute, out var uri) || uri.Scheme != "scriblucent-note"
                || !Guid.TryParse(uri.Host, out var id) || !notes.TryGetValue(id, out var fresh)) return href;
            var fragment = uri.Fragment.TrimStart('#');
            return $"scriblucent-note://{fresh}" + (fragment.Length == 0 ? "" : "#" + blocks[id].GetValueOrDefault(fragment, fragment));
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
                var doc = ScribDoc.Parse(copy.Content);
                foreach (var node in ScribDoc.Descendants(doc))
                {
                    if (ScribDoc.Text(node["attrs"]?["blockId"]) is { } id) node["attrs"]!["blockId"] = blocks[original.Id][id];
                    foreach (var mark in (node["marks"] as JsonArray)?.OfType<JsonObject>() ?? [])
                        if (ScribDoc.Text(mark["type"]) == "link" && ScribDoc.Text(mark["attrs"]?["href"]) is { } href)
                            mark["attrs"]!["href"] = Remap(href);
                }
                copy.Content = ScribDoc.Serialize(doc);
            }
            else if (LegacyNoteConverter.TryDecode(copy.Content, out var bytes, out var format))
            {
                var flow = LegacyNoteConverter.Load(bytes, format);
                for (var pos = flow.ContentStart; pos is not null && pos.CompareTo(flow.ContentEnd) < 0; pos = pos.GetNextContextPosition(LogicalDirection.Forward))
                    if (pos.GetAdjacentElement(LogicalDirection.Forward) is Hyperlink { NavigateUri: { } uri } link)
                        link.NavigateUri = new Uri(Remap(uri.AbsoluteUri));
                using var stream = new MemoryStream(); new TextRange(flow.ContentStart, flow.ContentEnd).Save(stream, format);
                copy.Content = Convert.ToBase64String(stream.ToArray());
            }
            copy.SourceContentHash = null; copy.CardPreview = null; copy.SearchablePreview = null;
            result.Add(copy);
        }
        return result;
    }
}
