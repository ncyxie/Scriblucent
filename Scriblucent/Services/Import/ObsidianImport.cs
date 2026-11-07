using System.IO;
using System.Text.Json.Nodes;
using Scriblucent.Models;
using Scriblucent.Services.WebEditor;

namespace Scriblucent.Services.Import;

/// <summary>A vault note the import would add or update, converted.</summary>
internal sealed record ImportedNote(VaultNote Source, NoteDocument Document, NoteDocument? Existing, MarkdownNote Converted);

/// <summary>
/// What importing a vault does: the notes it adds and updates, the groups its folders become, and
/// what it could not keep as it was. A preview computes the same without storing any picture.
/// </summary>
internal sealed class ObsidianImportResult
{
    public required Guid BatchId { get; init; }
    public required string VaultPath { get; init; }
    public List<ImportedNote> Added { get; } = [];
    public List<ImportedNote> Updated { get; } = [];
    public int Unchanged { get; set; }
    /// <summary>Notes edited in Scriblucent since they were imported: kept as they are.</summary>
    public List<string> KeptEdits { get; } = [];
    /// <summary>Imported notes now in Trash: left there.</summary>
    public int InTrash { get; set; }
    /// <summary>Each folder's group, by name; <see cref="NewGroups"/> are the ones to create.</summary>
    public Dictionary<string, Guid> Groups { get; } = new(StringComparer.Ordinal);
    public HashSet<Guid> NewGroups { get; } = [];
    public int Pictures { get; set; }
    /// <summary>For each kind of simplified content, the notes that have it.</summary>
    public SortedDictionary<string, int> Simplified { get; } = new(StringComparer.Ordinal);
    public List<(string Note, string Target)> BrokenLinks { get; } = [];
    public List<(string Note, string File)> MissingFiles { get; } = [];
    /// <summary>Pictures this import stored, to remove if it is cancelled.</summary>
    public List<string> StoredFiles { get; } = [];
}

internal static class ObsidianImport
{
    /// <summary>Pictures arrive at the size a picture inserted into a note has.</summary>
    private const double PictureWidth = NoteImageLoader.DefaultInsertMaxWidthDip, PictureHeight = NoteImageLoader.DefaultInsertMaxHeightDip;

    internal static string SourceOf(ObsidianVault vault, VaultNote note) => "obsidian:" + vault.Root + "|" + note.RelativePath;

    internal static string GroupName(string folder) => string.Join(" / ", folder.Split('/', StringSplitOptions.RemoveEmptyEntries));

    /// <param name="existing">The library's notes, including those in Trash.</param>
    /// <param name="groups">The library's groups, by name.</param>
    /// <param name="mediaDirectory">Where pictures are stored; null for a preview, which stores none.</param>
    internal static ObsidianImportResult Run(ObsidianVault vault, IEnumerable<NoteDocument> existing, IReadOnlyDictionary<string, Guid> groups,
        string? mediaDirectory, IProgress<double>? progress = null, CancellationToken cancellation = default)
    {
        var result = new ObsidianImportResult { BatchId = Guid.NewGuid(), VaultPath = vault.Root };
        var bySource = existing.Where(n => n.ImportOrigin is { Source.Length: > 0 })
            .GroupBy(n => n.ImportOrigin!.Source, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.OrderBy(n => n.IsDeleted).First(), StringComparer.OrdinalIgnoreCase);
        // Every vault note has its id first, so a link can name a note converted after it.
        var ids = new Dictionary<VaultNote, Guid>();
        foreach (var note in vault.Notes)
            ids[note] = bySource.TryGetValue(SourceOf(vault, note), out var known) ? known.Id : Guid.NewGuid();
        try
        {
            for (var i = 0; i < vault.Notes.Count; i++)
            {
                cancellation.ThrowIfCancellationRequested();
                var note = vault.Notes[i];
                progress?.Report((double)i / vault.Notes.Count);
                bySource.TryGetValue(SourceOf(vault, note), out var current);
                if (current is not null)
                {
                    if (current.IsDeleted) { result.InTrash++; continue; }
                    if (current.ImportOrigin!.FileHash == note.FileHash) { result.Unchanged++; continue; }
                    if (NoteContentReader.Hash(current.Content ?? string.Empty) != current.ImportOrigin.ContentHash)
                    { result.KeptEdits.Add(current.Title); continue; }
                }
                var converted = MarkdownScribDoc.Convert(note.Text, new Context(vault, note, ids, mediaDirectory, result));
                var document = Document(vault, note, ids[note], converted, mediaDirectory, result);
                foreach (var kind in converted.Simplified) result.Simplified[kind] = result.Simplified.GetValueOrDefault(kind) + 1;
                result.BrokenLinks.AddRange(converted.BrokenLinks.Select(target => (note.Name, target)));
                result.MissingFiles.AddRange(converted.MissingFiles.Select(file => (note.Name, file)));
                (current is null ? result.Added : result.Updated).Add(new ImportedNote(note, document, current, converted));
            }
            progress?.Report(1);
        }
        catch (OperationCanceledException)
        {
            Discard(result, mediaDirectory);
            throw;
        }
        foreach (var added in result.Added.Where(a => a.Source.Folder.Length > 0))
        {
            var name = GroupName(added.Source.Folder);
            if (!result.Groups.TryGetValue(name, out var id))
            {
                id = groups.TryGetValue(name, out var known) ? known : Guid.NewGuid();
                if (!groups.ContainsKey(name)) result.NewGroups.Add(id);
                result.Groups[name] = id;
            }
            added.Document.GroupId = id;
        }
        return result;
    }

    /// <summary>Removes the pictures an import stored, when it is not applied.</summary>
    internal static void Discard(ObsidianImportResult result, string? mediaDirectory)
    {
        if (mediaDirectory is null) return;
        foreach (var file in result.StoredFiles)
            try { if (NoteMediaStore.Resolve(mediaDirectory, file) is { } path) File.Delete(path); }
            catch (IOException) { }
        result.StoredFiles.Clear();
    }

    private static NoteDocument Document(ObsidianVault vault, VaultNote note, Guid id, MarkdownNote converted, string? mediaDirectory, ObsidianImportResult result)
    {
        var content = ScribDoc.Canonicalize(converted.Doc)!.ToJsonString();
        return new NoteDocument
        {
            Id = id,
            Title = note.Name,
            Content = content,
            ContentFormat = ScribDoc.Format,
            Images = mediaDirectory is null ? [] : ScribDocImages.Attachments(converted.Doc, mediaDirectory),
            Tags = converted.Tags,
            // Empty typography takes the app's preferred note font when the note is added.
            FontFamily = string.Empty,
            FontSize = 0,
            CreatedAt = (converted.Created?.ToUniversalTime() ?? note.CreatedUtc),
            LastModified = (converted.Modified ?? note.ModifiedUtc.ToLocalTime()),
            ImportOrigin = new NoteImportOrigin
            {
                Source = SourceOf(vault, note), FileHash = note.FileHash,
                ContentHash = NoteContentReader.Hash(content), BatchId = result.BatchId
            }
        };
    }

    /// <summary>One Markdown file on its own: its pictures are read beside it and its links to
    /// other notes stay as text, since there is no vault to find them in.</summary>
    internal static NoteDocument ConvertFile(string path, string mediaDirectory)
    {
        var context = new FileContext(Path.GetDirectoryName(Path.GetFullPath(path))!, mediaDirectory);
        var converted = MarkdownScribDoc.Convert(NoteFileService.ReadTextFileWithFallback(path), context);
        var content = ScribDoc.Canonicalize(converted.Doc)!.ToJsonString();
        return new NoteDocument
        {
            Title = Path.GetFileNameWithoutExtension(path),
            Content = content, ContentFormat = ScribDoc.Format,
            Images = ScribDocImages.Attachments(converted.Doc, mediaDirectory),
            Tags = converted.Tags,
            FontFamily = string.Empty, FontSize = 0
        };
    }

    private sealed class FileContext(string folder, string mediaDirectory) : IMarkdownContext
    {
        public bool NewLineBreaks => true;
        public Guid? ResolveNote(string target) => null;
        public JsonObject? Picture(string target, double? width, double? height, out bool found)
        {
            var path = Path.GetFullPath(Path.Combine(folder, target.Replace('/', Path.DirectorySeparatorChar)));
            found = File.Exists(path);
            if (!found || !MarkdownScribDoc.IsPictureFile(path)) return null;
            var bytes = File.ReadAllBytes(path);
            if (!NoteImageLoader.TryGetNaturalSize(bytes, out var naturalWidth, out var naturalHeight)) return null;
            var id = Guid.NewGuid();
            var file = NoteMediaStore.Put(mediaDirectory, id, bytes);
            var (w, h) = width is { } wanted
                ? (wanted, height ?? wanted * naturalHeight / naturalWidth)
                : NoteImageLoader.FitWithinBox(naturalWidth, naturalHeight, PictureWidth, PictureHeight);
            return ScribDocImages.Attributes(new NoteImageAttachment { Id = id, Width = w, Height = h, WrapMode = NoteImageWrapMode.Inline }, file);
        }
    }

    /// <summary>Links and pictures for one note of the vault.</summary>
    private sealed class Context(ObsidianVault vault, VaultNote note, IReadOnlyDictionary<VaultNote, Guid> ids, string? mediaDirectory, ObsidianImportResult result) : IMarkdownContext
    {
        public bool NewLineBreaks => vault.NewLineBreaks;

        public Guid? ResolveNote(string target) => vault.ResolveNote(target, note) is { } linked ? ids[linked] : null;

        public JsonObject? Picture(string target, double? width, double? height, out bool found)
        {
            var path = vault.ResolveFile(target, note);
            found = path is not null;
            if (path is null || !MarkdownScribDoc.IsPictureFile(path)) return null;
            var id = Guid.NewGuid();
            string file;
            double naturalWidth, naturalHeight;
            if (mediaDirectory is null)
            {
                // A preview reads no picture: those the editor cannot show are told by their type.
                if (Path.GetExtension(path).ToLowerInvariant() is ".svg" or ".avif" or ".heic") return null;
                file = id.ToString("N") + ".png";
                naturalWidth = PictureWidth; naturalHeight = PictureHeight;
            }
            else
            {
                byte[] bytes;
                try { bytes = File.ReadAllBytes(path); }
                catch (IOException) { found = false; return null; }
                if (!NoteImageLoader.TryGetNaturalSize(bytes, out naturalWidth, out naturalHeight)) return null;
                file = NoteMediaStore.Put(mediaDirectory, id, bytes);
                result.StoredFiles.Add(file);
            }
            result.Pictures++;
            var (w, h) = width is { } wanted
                ? (wanted, height ?? wanted * naturalHeight / naturalWidth)
                : NoteImageLoader.FitWithinBox(naturalWidth, naturalHeight, PictureWidth, PictureHeight);
            return ScribDocImages.Attributes(new NoteImageAttachment { Id = id, Width = w, Height = h, WrapMode = NoteImageWrapMode.Inline }, file);
        }
    }
}
