using System.IO;
using Scriblucent.Models;
using Scriblucent.Services.WebEditor;

namespace Scriblucent.Services;

/// <summary>One portable media projection for single-note and bulk exports.</summary>
internal static class NotePackageMedia
{
    internal static int Missing(NoteDocument note, string? directory)
        => note.Images.Concat(note.EditHistory.SelectMany(h => h.Images ?? [])).Count(i => string.IsNullOrEmpty(i.Data)
            && (NoteMediaStore.Resolve(directory, i.DataFilePath) is not { } path || !File.Exists(path)))
            + ScribDocFiles.All(note).Count(f => f.Data is null && (NoteMediaStore.Resolve(directory, f.DataFilePath) is not { } path || !File.Exists(path)));
    internal static ScribNoteFile Capture(NoteDocument source, string? directory)
    {
        var note = EditorHosting.Clone(source);
        // A package carries its texts itself. A version whose file is lost has nothing to carry.
        note.Content = note.Content;
        foreach (var history in note.EditHistory) history.Content = history.Content;
        note.EditHistory.RemoveAll(h => h.Content is null);
        var modern = note.ContentFormat == ScribDoc.Format || note.EditHistory.Any(h => h.Format == ScribDoc.Format);
        var media = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        note.Images = Collect(note.Content, note.ContentFormat, note.Images);
        foreach (var history in note.EditHistory)
            history.Images = Collect(history.Content!, history.Format, history.Images ?? []);
        note.Attachments = CollectFiles(note.Content, note.ContentFormat, note.Attachments);
        foreach (var history in note.EditHistory) history.Attachments = CollectFiles(history.Content!, history.Format, history.Attachments ?? []);
        return new ScribNoteFile { FormatVersion = modern ? 2 : 1, Document = note, Media = modern ? media : null };

        List<NoteFileAttachment> CollectFiles(string content, string? format, List<NoteFileAttachment> saved)
        {
            var files = format == ScribDoc.Format ? ScribDocFiles.Attachments(ScribDoc.Parse(content)) : saved;
            foreach (var file in files)
            {
                var inline = saved.FirstOrDefault(f => f.Id == file.Id)?.Data;
                var path = NoteMediaStore.Resolve(directory, file.DataFilePath);
                var data = inline ?? (path is not null && File.Exists(path) ? Convert.ToBase64String(File.ReadAllBytes(path)) : null);
                if (media.TryGetValue(file.DataFilePath, out var previous) && previous is not null && data is not null && previous != data) throw new InvalidDataException("Conflicting attachment bytes.");
                media[file.DataFilePath] = data; file.Data = null;
            }
            return files;
        }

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
            RestoreReferences(history.Content ?? "", history.Format, history.Images);
        }
        foreach (var image in package.Document.Images.Concat(package.Document.EditHistory.SelectMany(h => h.Images ?? [])))
        {
            if (!media.TryGetValue(image.DataFilePath, out var data)) throw new InvalidDataException("A picture is absent from the media manifest.");
            if (data is not null) _ = Convert.FromBase64String(data);
            image.Data = data ?? "";
        }
        package.Document.Attachments = RestoreFiles(package.Document.Content, package.Document.ContentFormat);
        foreach (var history in package.Document.EditHistory) history.Attachments = RestoreFiles(history.Content ?? "", history.Format);

        List<NoteFileAttachment> RestoreFiles(string content, string? format)
        {
            var files = format == ScribDoc.Format ? ScribDocFiles.Attachments(ScribDoc.Parse(content)) : [];
            foreach (var file in files)
            {
                if (!media.TryGetValue(file.DataFilePath, out var data)) throw new InvalidDataException("An attachment is absent from the media manifest.");
                if (data is not null) _ = Convert.FromBase64String(data);
                file.Data = data;
            }
            return files;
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
            missing += Write(history.Content ?? "", history.Format, history.Images ?? [], content => history.Content = content);
        foreach (var file in ScribDocFiles.All(note))
        {
            if (file.Data is not null) { NoteMediaStore.RestoreFile(directory, file.DataFilePath, Convert.FromBase64String(file.Data)); file.Data = null; }
            if (NoteMediaStore.Resolve(directory, file.DataFilePath) is not { } path || !File.Exists(path)) missing++;
        }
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
