using System.IO;
using Scriblucent.Models;
using Scriblucent.Services.WebEditor;

namespace Scriblucent.Services;

/// <summary>One portable media projection for single-note and bulk exports.</summary>
internal static class NotePackageMedia
{
    internal static int Missing(NoteDocument note, string? directory)
        => note.Images.Concat(note.EditHistory.SelectMany(h => h.Images ?? [])).Count(i => string.IsNullOrEmpty(i.Data)
            && (NoteMediaStore.Resolve(directory, i.DataFilePath) is not { } path || !File.Exists(path)));
    internal static ScribNoteFile Capture(NoteDocument source, string? directory)
    {
        var note = EditorHosting.Clone(source);
        var modern = note.ContentFormat == ScribDoc.Format || note.EditHistory.Any(h => h.Format == ScribDoc.Format);
        var media = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        note.Images = Collect(note.Content, note.ContentFormat, note.Images);
        foreach (var history in note.EditHistory)
            history.Images = Collect(history.Content, history.Format, history.Images ?? []);
        return new ScribNoteFile { FormatVersion = modern ? 2 : 1, Document = note, Media = modern ? media : null };

        List<NoteImageAttachment> Collect(string content, string? format, List<NoteImageAttachment> images)
        {
            if (format == ScribDoc.Format)
            {
                var refs = ScribDocImages.Attachments(ScribDoc.Parse(content), directory ?? "");
                foreach (var image in refs)
                {
                    var existing = images.FirstOrDefault(i => i.Id == image.Id);
                    if (existing is not null) image.Data = existing.Data;
                }
                images = refs;
            }
            foreach (var image in images)
            {
                var bytes = !string.IsNullOrEmpty(image.Data) ? Convert.FromBase64String(image.Data)
                    : directory is not null ? NoteMediaStore.Read(image, directory) : null;
                var file = string.IsNullOrEmpty(image.DataFilePath) ? bytes is { Length: > 0 }
                    ? NoteMediaStore.FileName(image.Id, bytes) : image.Id.ToString("N") + "-missing.png" : image.DataFilePath;
                if (NoteMediaStore.Resolve("media", file) is null) throw new InvalidDataException("Invalid picture filename.");
                if (modern)
                {
                    var data = bytes is { Length: > 0 } ? Convert.ToBase64String(bytes) : null;
                    if (data is not null && media.TryGetValue(file, out var previous) && previous is not null && previous != data)
                        throw new InvalidDataException("Conflicting picture bytes in the note package.");
                    if (!media.ContainsKey(file) || data is not null) media[file] = data;
                    image.DataFilePath = file; image.Data = "";
                }
                else { image.Data = bytes is { Length: > 0 } ? Convert.ToBase64String(bytes) : ""; image.DataFilePath = ""; }
            }
            return images;
        }
    }

    internal static void Restore(ScribNoteFile package)
    {
        var source = package.Media ?? throw new InvalidDataException("The note has no media manifest.");
        var media = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in source)
            if (!media.TryAdd(pair.Key, pair.Value)) throw new InvalidDataException("Duplicate picture filename.");
        foreach (var key in media.Keys)
            if (NoteMediaStore.Resolve("media", key) is null) throw new InvalidDataException("Invalid picture filename.");
        RestoreReferences(package.Document.Content, package.Document.ContentFormat, package.Document.Images);
        foreach (var history in package.Document.EditHistory)
        {
            history.Images ??= [];
            RestoreReferences(history.Content, history.Format, history.Images);
        }
        foreach (var image in package.Document.Images.Concat(package.Document.EditHistory.SelectMany(h => h.Images ?? [])))
        {
            if (!media.TryGetValue(image.DataFilePath, out var data)) throw new InvalidDataException("A picture is absent from the media manifest.");
            if (data is not null) _ = Convert.FromBase64String(data);
            image.Data = data ?? "";
        }

        void RestoreReferences(string content, string? format, List<NoteImageAttachment> images)
        {
            if (format != ScribDoc.Format) return;
            if (!ScribDoc.TryParse(content, out var doc)) throw new InvalidDataException("Invalid note document.");
            foreach (var reference in ScribDocImages.Attachments(doc!, "media"))
            {
                var image = images.FirstOrDefault(i => i.Id == reference.Id);
                if (image is null) images.Add(reference);
                else image.DataFilePath = reference.DataFilePath;
            }
        }
    }

    internal static int Materialize(NoteDocument note, string directory)
    {
        var missing = Write(note.Content, note.ContentFormat, note.Images, content => note.Content = content);
        foreach (var history in note.EditHistory)
            missing += Write(history.Content, history.Format, history.Images ?? [], content => history.Content = content);
        return missing;

        int Write(string content, string? format, List<NoteImageAttachment> images, Action<string> update)
        {
            foreach (var image in images.Where(i => !string.IsNullOrEmpty(i.Data)))
            {
                image.DataFilePath = NoteMediaStore.Put(directory, image.Id, Convert.FromBase64String(image.Data));
                image.Data = "";
            }
            if (format == ScribDoc.Format)
            {
                var doc = ScribDoc.Parse(content);
                foreach (var node in ScribDocImages.Nodes(doc))
                    if (images.FirstOrDefault(i => Guid.TryParse(ScribDoc.Text(node["attrs"]?["mediaId"]), out var id) && i.Id == id) is { } image)
                        node["attrs"]!["src"] = image.DataFilePath;
                update(ScribDoc.Serialize(doc));
            }
            return images.Count(i => NoteMediaStore.Resolve(directory, i.DataFilePath) is not { } path || !File.Exists(path));
        }
    }
}
