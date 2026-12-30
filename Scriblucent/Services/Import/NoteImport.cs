using System.IO;
using System.Text.Json.Nodes;
using Scriblucent.Models;
using Scriblucent.Services.WebEditor;

namespace Scriblucent.Services.Import;

/// <summary>A page the import would add or update, converted.</summary>
internal sealed record ImportedNote(ImportPage Source, NoteDocument Document, NoteDocument? Existing);

/// <summary>
/// What an import does: the notes it adds and updates, their groups, and what it could not keep as
/// it was. A preview computes the same without storing any file.
/// </summary>
internal sealed class NoteImportResult
{
    public required Guid BatchId { get; init; }
    public List<ImportedNote> Added { get; } = [];
    public List<ImportedNote> Updated { get; } = [];
    /// <summary>The added notes that are pages of the source, not made for its folders.</summary>
    public int AddedPages => Added.Count(note => !note.Source.IsFolder);
    public int Unchanged { get; set; }
    /// <summary>Notes edited in Scriblucent since they were imported: kept as they are.</summary>
    public List<string> KeptEdits { get; } = [];
    /// <summary>Imported notes now in Trash: left there.</summary>
    public int InTrash { get; set; }
    /// <summary>The groups the added notes are in, by name; <see cref="NewGroups"/> are the ones to create.</summary>
    public Dictionary<string, Guid> Groups { get; } = new(StringComparer.Ordinal);
    public HashSet<Guid> NewGroups { get; } = [];
    /// <summary>For each kind of simplified content, the notes that have it.</summary>
    public SortedDictionary<string, int> Simplified { get; } = new(StringComparer.Ordinal);
    public List<(string Note, string Target)> BrokenLinks { get; } = [];
    public List<(string Note, string File)> MissingFiles { get; } = [];
    /// <summary>Pages that could not be read, with the reason.</summary>
    public List<(string Note, string Reason)> Failed { get; } = [];
    public required ImportMedia Media { get; init; }
}

/// <summary>Pictures and files kept for the notes of an import. Without a directory nothing is stored,
/// only counted.</summary>
/// <param name="online">Pictures on websites, downloaded by their address.</param>
/// <param name="reading">Held while a file is taken in, as notes come from several threads.</param>
internal sealed class ImportMedia(string? directory, IReadOnlyDictionary<string, byte[]>? online = null, Lock? reading = null)
{
    private readonly Lock _reading = reading ?? new();
    /// <summary>Pictures arrive at the size a picture inserted into a note has.</summary>
    private const double PictureWidth = NoteImageLoader.DefaultInsertMaxWidthDip, PictureHeight = NoteImageLoader.DefaultInsertMaxHeightDip;

    private readonly List<string> _stored = [];
    /// <summary>SVGs already drawn, by their content: the same one is often in many notes.</summary>
    private readonly Dictionary<string, (string File, double Width, double Height)> _drawn = [];
    internal string? Directory => directory;
    internal int Pictures { get; private set; }
    internal int Files { get; private set; }
    internal long FileBytes { get; private set; }
    /// <summary>The addresses of the pictures the notes only point at.</summary>
    internal HashSet<string> Online { get; } = new(StringComparer.Ordinal);

    internal JsonObject? OnlinePicture(string address, double? width, double? height)
    {
        lock (_reading) Online.Add(address);
        return online?.GetValueOrDefault(address) is { } bytes ? Picture(new ImportFile(address, bytes.Length, () => new MemoryStream(bytes)), width, height) : null;
    }

    /// <summary>An image node's attributes, or null for a picture the editor cannot show.</summary>
    internal JsonObject? Picture(ImportFile picture, double? width, double? height)
    {
        lock (_reading) return Take(picture, width, height);
    }

    private JsonObject? Take(ImportFile picture, double? width, double? height)
    {
        var id = Guid.NewGuid();
        string file;
        double naturalWidth = PictureWidth, naturalHeight = PictureHeight;
        if (directory is null)
        {
            // A preview reads no picture: those the editor cannot show are told by their type.
            if (Path.GetExtension(picture.Name).ToLowerInvariant() is ".avif" or ".heic") return null;
            file = id.ToString("N") + ".png";
        }
        else
        {
            using var copied = new MemoryStream();
            using (var source = picture.Open()) source.CopyTo(copied);
            var bytes = copied.ToArray();
            var content = NotePictures.Svg(bytes) is null ? null : Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes));
            var read = content is not null && _drawn.TryGetValue(content, out var before) && NoteMediaStore.Resolve(directory, before.File) is { } drawing
                ? new NotePicture(System.IO.File.ReadAllBytes(drawing), before.Width, before.Height) : NotePictures.Read(bytes);
            if (read is null) return null;
            (naturalWidth, naturalHeight) = (read.Width, read.Height);
            file = NoteMediaStore.Put(directory, id, read.Bytes);
            _stored.Add(file);
            if (content is not null) _drawn.TryAdd(content, (file, read.Width, read.Height));
        }
        Pictures++;
        var (w, h) = width is { } wanted
            ? (wanted, height ?? wanted * naturalHeight / naturalWidth)
            : NoteImageLoader.FitWithinBox(naturalWidth, naturalHeight, PictureWidth, PictureHeight);
        return ScribDocImages.Attributes(new NoteImageAttachment { Id = id, Width = w, Height = h, WrapMode = NoteImageWrapMode.Inline }, file);
    }

    /// <summary>An attachment node's attributes.</summary>
    internal JsonObject File(ImportFile file)
    {
        var id = Guid.NewGuid();
        var stored = id.ToString("N") + ".bin";
        lock (_reading)
        {
            if (directory is not null)
            {
                using var source = file.Open();
                _stored.Add(stored = NoteMediaStore.PutFile(directory, id, file.Name, source));
            }
            Files++;
            FileBytes += file.Length;
        }
        return new JsonObject
        {
            ["mediaId"] = id.ToString(), ["src"] = stored, ["name"] = file.Name.Length > 512 ? file.Name[^512..] : file.Name,
            ["size"] = file.Length, ["mime"] = ScribDocFiles.Mime(file.Name)
        };
    }

    /// <summary>Removes what an import stored, when it is not applied.</summary>
    internal void Discard()
    {
        foreach (var file in _stored)
            try { if (NoteMediaStore.Resolve(directory, file) is { } path) System.IO.File.Delete(path); }
            catch (IOException) { }
        _stored.Clear();
    }
}

internal static class NoteImport
{
    /// <summary>Never on the window's thread, which draws the SVGs the import waits for.</summary>
    /// <param name="existing">The library's notes, including those in Trash.</param>
    /// <param name="groups">The library's groups, by name.</param>
    /// <param name="mediaDirectory">Where pictures and files are stored; null for a preview, which stores none.</param>
    /// <param name="online">The pictures on websites to save into the notes, downloaded.</param>
    internal static NoteImportResult Run(ImportSource source, IEnumerable<NoteDocument> existing, IReadOnlyDictionary<string, Guid> groups,
        string? mediaDirectory, IProgress<double>? progress = null, CancellationToken cancellation = default, IReadOnlyDictionary<string, byte[]>? online = null)
    {
        var result = new NoteImportResult { BatchId = Guid.NewGuid(), Media = new ImportMedia(mediaDirectory, online, source.Reading) };
        var bySource = existing.Where(n => n.ImportOrigin is { Source.Length: > 0 })
            .GroupBy(n => n.ImportOrigin!.Source, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.OrderBy(n => n.IsDeleted).First(), StringComparer.OrdinalIgnoreCase);
        NoteDocument? Known(ImportPage page) => bySource.GetValueOrDefault(source.Origin + page.Key);
        // Every page has its id first, so a link can name a note converted after it.
        var ids = source.Pages.ToDictionary(page => page, page => Known(page)?.Id ?? Guid.NewGuid());
        try
        {
            var coming = new List<ImportPage>();
            foreach (var page in source.Pages)
            {
                if (Known(page) is { } current)
                {
                    if (current.IsDeleted) { result.InTrash++; continue; }
                    if (current.ImportOrigin!.FileHash == page.FileHash) { result.Unchanged++; continue; }
                    if (NoteContentReader.Hash(current.Content ?? string.Empty) != current.ImportOrigin.ContentHash)
                    { result.KeptEdits.Add(current.Title); continue; }
                }
                coming.Add(page);
            }
            var made = new (ImportedText? Text, NoteDocument? Document, string? Error)[coming.Count];
            var done = 0;
            SideBySide(coming.Count, cancellation, i =>
            {
                var page = coming[i];
                try
                {
                    var converted = source.Convert(page, new Context(source, page, ids, result.Media));
                    made[i] = (converted, Document(source, page, ids[page], converted, result), null);
                    // Its text is made: the blocks of thousands of notes, kept, cost more time than converting them.
                    converted.Doc = ScribDoc.Empty();
                }
                // One page that cannot be read is named among the results; the others still come. A full or
                // unreadable disk stops them all.
                catch (Exception error) when (error is not (OperationCanceledException or IOException or UnauthorizedAccessException)) { made[i].Error = error.Message; }
                progress?.Report((double)Interlocked.Increment(ref done) / coming.Count);
            });
            foreach (var (page, (converted, document, error)) in coming.Zip(made))
            {
                if (converted is null || document is null) { result.Failed.Add((page.Title, error!)); continue; }
                foreach (var kind in converted.Simplified) result.Simplified[kind] = result.Simplified.GetValueOrDefault(kind) + 1;
                result.BrokenLinks.AddRange(converted.BrokenLinks.Select(target => (page.Title, target)));
                result.MissingFiles.AddRange(converted.MissingFiles.Select(file => (page.Title, file)));
                var current = Known(page);
                (current is null ? result.Added : result.Updated).Add(new ImportedNote(page, document, current));
            }
            progress?.Report(1);
        }
        catch
        {
            result.Media.Discard();
            throw;
        }
        PutInPlace(source, result, Known, groups);
        return result;
    }

    /// <summary>On half of the processor's cores, so that the app stays quick meanwhile. What went wrong
    /// comes out as it was, not wrapped.</summary>
    internal static void SideBySide(int count, CancellationToken cancellation, Action<int> work)
    {
        try { Parallel.For(0, count, new ParallelOptions { CancellationToken = cancellation, MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount / 2) }, work); }
        catch (AggregateException error) { System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(error.InnerExceptions[0]); }
    }

    /// <summary>The added notes under their pages and in their groups, with a page for each folder they need.</summary>
    private static void PutInPlace(ImportSource source, NoteImportResult result, Func<ImportPage, NoteDocument?> known, IReadOnlyDictionary<string, Guid> groups)
    {
        var added = result.Added.ToDictionary(note => note.Source, note => note.Document);
        var placed = new HashSet<ImportPage>();
        Guid Group(string name)
        {
            if (result.Groups.TryGetValue(name, out var id)) return id;
            if (!groups.TryGetValue(name, out id)) result.NewGroups.Add(id = Guid.NewGuid());
            return result.Groups[name] = id;
        }
        NoteDocument PutPage(ImportPage page)
        {
            if (!added.TryGetValue(page, out var document))
            {
                document = added[page] = Document(source, page, Guid.NewGuid(), new ImportedText(), result);
                result.Added.Add(new ImportedNote(page, document, null));
            }
            if (!placed.Add(page)) return document;
            if (page.FormerGroup is { } former && groups.ContainsKey(former)) { document.GroupId = Group(former); return document; }
            for (var above = page.Parent; above is not null; above = above.Parent)
            {
                // A page in Trash or one that could not be read holds nothing: the one above it does.
                var parent = known(above);
                if (parent is null && (above.IsFolder || added.ContainsKey(above))) parent = PutPage(above);
                if (parent is null or { IsDeleted: true }) continue;
                (document.ParentNoteId, document.GroupId) = (parent.Id, parent.GroupId);
                return document;
            }
            if (page.Group is { } name) document.GroupId = Group(name);
            return document;
        }
        foreach (var note in result.Added.ToList()) PutPage(note.Source);
    }

    private static NoteDocument Document(ImportSource source, ImportPage page, Guid id, ImportedText converted, NoteImportResult result)
    {
        var content = Content(converted);
        return new NoteDocument
        {
            Id = id,
            Title = page.Title,
            Content = content,
            ContentFormat = ScribDoc.Format,
            Images = result.Media.Directory is { } directory ? ScribDocImages.Attachments(converted.Doc, directory) : [],
            Attachments = result.Media.Directory is null ? [] : ScribDocFiles.Attachments(converted.Doc),
            Tags = converted.Tags,
            // Empty typography takes the app's preferred note font when the note is added.
            FontFamily = string.Empty,
            FontSize = 0,
            CreatedAt = converted.Created?.ToUniversalTime() ?? page.CreatedUtc,
            LastModified = converted.Modified ?? page.ModifiedUtc.ToLocalTime(),
            ImportOrigin = new NoteImportOrigin
            {
                Source = source.Origin + page.Key, FileHash = page.FileHash,
                ContentHash = NoteContentReader.Hash(content), BatchId = result.BatchId,
                Closed = converted.Closed.Count > 0 ? converted.Closed : null
            }
        };
    }

    /// <summary>The note as it is stored. What the editor would refuse to open (nested past its limit)
    /// comes as its lines of text.</summary>
    private static string Content(ImportedText converted)
    {
        try
        {
            var content = ScribDoc.Serialize(converted.Doc);
            if (ScribDoc.TryParse(content, out _)) return content;
        }
        catch (Exception error) when (error is System.Text.Json.JsonException or InvalidOperationException) { }
        converted.Simplified.Add(Simplification.Html);
        converted.Doc = ScribDoc.Doc([.. ScribDoc.Descendants(converted.Doc)
            .Where(node => ScribDoc.Text(node["type"]) is "paragraph" or "heading" or "toggleTitle" or "codeBlock")
            .Select(node => ScribDoc.Paragraph(string.Concat((node["content"] as JsonArray ?? []).Select(child => ScribDoc.Text(child?["text"])))))]);
        return ScribDoc.Serialize(converted.Doc);
    }

    /// <summary>One Markdown file on its own: its pictures and files are read beside it and its links
    /// to other notes stay as text, since there is no vault to find them in.</summary>
    internal static NoteDocument ConvertFile(string path, string mediaDirectory)
    {
        var converted = MarkdownScribDoc.Convert(NoteFileService.ReadTextFileWithFallback(path),
            new FileContext(Path.GetDirectoryName(Path.GetFullPath(path))!, new ImportMedia(mediaDirectory)));
        return new NoteDocument
        {
            Title = Path.GetFileNameWithoutExtension(path),
            Content = Content(converted), ContentFormat = ScribDoc.Format,
            Images = ScribDocImages.Attachments(converted.Doc, mediaDirectory),
            Attachments = ScribDocFiles.Attachments(converted.Doc),
            Tags = converted.Tags,
            FontFamily = string.Empty, FontSize = 0
        };
    }

    private static JsonObject? Picture(ImportFile? file, ImportMedia media, double? width, double? height, out bool found)
    {
        found = file is not null;
        return file is not null && ScribDocWriter.IsPicture(file.Name) ? media.Picture(file, width, height) : null;
    }

    private sealed class FileContext(string folder, ImportMedia media) : IImportContext
    {
        public bool NewLineBreaks => true;
        public Guid? ResolveNote(string target) => null;
        public JsonObject? Picture(string target, double? width, double? height, out bool found) => NoteImport.Picture(Find(target), media, width, height, out found);
        public JsonObject? File(string target) => Find(target) is { } file ? media.File(file) : null;

        private ImportFile? Find(string target)
        {
            var path = Path.GetFullPath(Path.Combine(folder, target.Replace('/', Path.DirectorySeparatorChar)));
            return System.IO.File.Exists(path) ? new(Path.GetFileName(path), new FileInfo(path).Length, () => System.IO.File.OpenRead(path)) : null;
        }
    }

    /// <summary>Links, pictures and files for one page of a source.</summary>
    private sealed class Context(ImportSource source, ImportPage page, IReadOnlyDictionary<ImportPage, Guid> ids, ImportMedia media) : IImportContext
    {
        private readonly Dictionary<string, JsonObject> _files = new(StringComparer.OrdinalIgnoreCase);

        public bool NewLineBreaks => source.NewLineBreaks;
        public bool IsObsidian => source.IsObsidian;
        public Guid? NoteId => ids[page];
        public Guid? ResolveNote(string target) => Id(source.FindPage(target, page));
        public Guid? ResolveAddress(string address) => Id(source.FindAddress(address, page));
        public Guid? Place(Guid note, string name) => source.Place(note, name);
        private Guid? Id(ImportPage? linked) => linked is null ? null : source.IsLeftOut(linked) ? Guid.Empty : ids[linked];

        public JsonObject? Picture(string target, double? width, double? height, out bool found)
            => NoteImport.Picture(source.FindFile(target, page), media, width, height, out found);
        public JsonObject? OnlinePicture(string address, double? width, double? height) => media.OnlinePicture(address, width, height);

        public JsonObject? File(string target)
        {
            if (!_files.TryGetValue(target, out var attributes))
            {
                if (source.FindFile(target, page) is not { } file) return null;
                _files[target] = attributes = media.File(file);
            }
            return attributes.DeepClone().AsObject();
        }
    }
}
