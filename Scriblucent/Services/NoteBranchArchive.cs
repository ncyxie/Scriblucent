using System.IO;
using System.IO.Compression;
using System.Text.Json;
using Scriblucent.Models;

namespace Scriblucent.Services;

internal static class NoteBranchArchive
{
    private const string ManifestName = "scriblucent-pages.json";
    private sealed record Manifest(int FormatVersion, List<Guid> OrderedNoteIds);
    internal static async Task ExportAsync(IReadOnlyList<NoteDocument> pages, string path, string media, CancellationToken token)
    {
        var copies = pages.Select(EditorHosting.Clone).ToList(); var ids = copies.Select(n => n.Id).ToHashSet();
        foreach (var page in copies) if (page.ParentNoteId is Guid parent && !ids.Contains(parent)) page.ParentNoteId = null;
        var stage = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await SelectionExportService.ExportArchiveAsync(copies.Select(n => DocumentExportSnapshot.Capture(n) with { NoteMediaDirectory = media }).ToList(), stage, token);
            using (var zip = ZipFile.Open(stage, ZipArchiveMode.Update))
            using (var stream = zip.CreateEntry(ManifestName).Open())
                JsonSerializer.Serialize(stream, new Manifest(1, copies.Select(n => n.Id).ToList()));
            token.ThrowIfCancellationRequested(); File.Move(stage, path, true);
        }
        finally { if (File.Exists(stage)) File.Delete(stage); }
    }
    internal static List<NoteDocument> Read(string path, CancellationToken token)
    {
        using var zip = ZipFile.OpenRead(path);
        if (zip.Entries.Count > 100_001 || zip.Entries.Sum(e => e.Length) > 2L * 1024 * 1024 * 1024) throw new InvalidDataException("Archive is too large.");
        if (zip.Entries.Count(e => e.FullName == ManifestName) != 1) throw new InvalidDataException("Invalid page archive manifest.");
        var marker = zip.GetEntry(ManifestName) ?? throw new InvalidDataException("Not a Scriblucent page archive.");
        using var manifestStream = marker.Open();
        var manifest = JsonSerializer.Deserialize<Manifest>(manifestStream);
        if (manifest is not { FormatVersion: 1 } || manifest.OrderedNoteIds.Count != manifest.OrderedNoteIds.Distinct().Count()) throw new InvalidDataException("Invalid page archive manifest.");
        var pages = new Dictionary<Guid, NoteDocument>();
        var scratch = Path.Combine(Path.GetTempPath(), "Scriblucent-pages-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(scratch);
        try
        {
            foreach (var entry in zip.Entries)
            {
                token.ThrowIfCancellationRequested();
                if (entry.FullName.Contains('/') || entry.FullName.Contains('\\') || entry.FullName.Contains(':') || entry.FullName is "." or "..") throw new InvalidDataException("Invalid archive path.");
                if (entry.FullName == ManifestName) continue;
                if (!entry.FullName.EndsWith(".scribnote", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Unexpected archive entry.");
                var temp = Path.Combine(scratch, Guid.NewGuid() + ".scribnote"); entry.ExtractToFile(temp);
                var note = NoteFileService.ReadNotePackage(temp); if (!pages.TryAdd(note.Id, note)) throw new InvalidDataException("Duplicate page identity.");
            }
            if (pages.Count != manifest.OrderedNoteIds.Count || manifest.OrderedNoteIds.Any(id => !pages.ContainsKey(id))) throw new InvalidDataException("Missing page package.");
            foreach (var note in pages.Values) if (note.ParentNoteId is Guid parent && !pages.ContainsKey(parent)) throw new InvalidDataException("Missing parent page.");
            var validation = pages.Values.Select(EditorHosting.Clone).ToList();
            if (NoteHierarchy.Repair(validation)) throw new InvalidDataException("Invalid page hierarchy.");
            return manifest.OrderedNoteIds.Select(id => pages[id]).ToList();
        }
        finally { Directory.Delete(scratch, true); }
    }
}
