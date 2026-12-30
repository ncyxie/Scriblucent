using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using AngleSharp.Dom;
using AngleSharp.Html.Dom;
using Scriblucent.Services.WebEditor;

namespace Scriblucent.Services.Import;

/// <summary>
/// What Notion exports, read from its .zip as it is: pages as HTML or as Markdown, databases, and
/// the pictures and files in them. Nothing is unpacked beside the zips Notion puts inside one, so
/// names longer than Windows takes do no harm.
/// </summary>
internal sealed partial class NotionExport : ImportSource
{
    private enum Kind { Html, Markdown, Database }

    private sealed class Page : ImportPage
    {
        public required ZipArchiveEntry Entry { get; init; }
        public required Kind Kind { get; init; }
        /// <summary>Where it is in the export, without its extension.</summary>
        public required string Path { get; init; }
        /// <summary>A database's row: the names of its properties that are filled in.</summary>
        public IReadOnlyList<string>? Properties { get; init; }
        /// <summary>It has only properties, and no text or files.</summary>
        public bool IsBare { get; init; }
        public int Tables { get; init; }
        /// <summary>The columns its database shows.</summary>
        public HashSet<string> Columns { get; } = new(StringComparer.Ordinal);
        public bool HasPages { get; set; }
    }

    private readonly List<IDisposable> _open = [];
    private readonly Dictionary<string, ZipArchiveEntry> _entries = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, Page> _byPath = new(StringComparer.OrdinalIgnoreCase), _byId = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>The pages a folder may belong to. It used to have its page's whole name; since 2025 only
    /// the title, which two pages may share.</summary>
    private readonly Dictionary<string, List<Page>> _byFolder = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<Guid> _places = [];
    private readonly HashSet<Page> _leftOut = [];
    private List<Page> _pages = [];

    private NotionExport() { }

    internal override string Origin => "notion:";
    internal override IReadOnlyList<ImportPage> Pages => _pages;
    internal int Databases => _pages.Sum(page => page.Tables);
    /// <summary>Rows of databases with nothing beside what their table shows: they stay rows.</summary>
    internal int RowsOnly => _leftOut.Count;

    /// <summary>Whether a .zip looks like one Notion made, by its names alone.</summary>
    internal static bool Is(string path)
    {
        try
        {
            using var zip = ZipFile.OpenRead(path);
            return zip.Entries.Any(entry => InnerZip().IsMatch(entry.FullName) || IdAtEnd().IsMatch(System.IO.Path.GetFileNameWithoutExtension(entry.Name)));
        }
        catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException) { return false; }
    }

    /// <exception cref="InvalidDataException">The file is not a Notion export of pages.</exception>
    internal static NotionExport Open(string path, CancellationToken cancellation = default)
    {
        var export = new NotionExport();
        try
        {
            export.Add(File.OpenRead(path), inner: false, cancellation);
            export.ReadPages(cancellation);
            return export;
        }
        catch { export.Dispose(); throw; }
    }

    public override void Dispose()
    {
        for (var i = _open.Count - 1; i >= 0; i--) _open[i].Dispose();
        _open.Clear();
    }

    [GeneratedRegex(@"^(?:Export-[^/]*|[^/]*-Part-\d+)\.zip$", RegexOptions.IgnoreCase)]
    private static partial Regex InnerZip();
    [GeneratedRegex(@"^Export-[0-9a-f-]{36}/", RegexOptions.IgnoreCase)]
    private static partial Regex ExportFolder();
    [GeneratedRegex(@"[ -]?([0-9a-f]{32})$", RegexOptions.IgnoreCase)]
    private static partial Regex IdAtEnd();

    private void Add(Stream stream, bool inner, CancellationToken cancellation)
    {
        _open.Add(stream);
        ZipArchive zip;
        try { zip = new ZipArchive(stream, ZipArchiveMode.Read); }
        catch (InvalidDataException error) { throw new InvalidDataException(Localization.LocalizationService.GetString("NotionDamaged"), error); }
        _open.Add(zip);
        foreach (var entry in zip.Entries)
        {
            cancellation.ThrowIfCancellationRequested();
            var name = entry.FullName.Replace('\\', '/');
            if (name.EndsWith('/') || name.StartsWith("__MACOSX/", StringComparison.Ordinal)) continue;
            if (!inner && InnerZip().IsMatch(name))
            {
                // A zip can only be read from a file: this one goes when the import is over.
                var part = new FileStream(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "Scriblucent-notion-" + Guid.NewGuid().ToString("N") + ".zip"),
                    FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 1 << 20, FileOptions.DeleteOnClose);
                using (var packed = entry.Open()) packed.CopyTo(part);
                part.Position = 0;
                Add(part, inner: true, cancellation);
            }
            else _entries.TryAdd(ExportFolder().Replace(name, ""), entry);
        }
    }

    private static string FolderOf(string path) => path.Contains('/') ? path[..path.LastIndexOf('/')] : string.Empty;
    private static string NameOf(string path) => IdAtEnd().Replace(path[(path.LastIndexOf('/') + 1)..], "").Trim();
    private static string? IdOf(string path) => IdAtEnd().Match(path) is { Success: true } id ? id.Groups[1].Value.ToLowerInvariant() : null;

    private string Text(ZipArchiveEntry entry)
    {
        lock (Reading)
        {
            using var reader = new StreamReader(entry.Open(), Encoding.UTF8);
            return reader.ReadToEnd();
        }
    }

    // ---- the pages ----

    private void ReadPages(CancellationToken cancellation)
    {
        var html = _entries.Where(entry => entry.Key.EndsWith(".html", StringComparison.OrdinalIgnoreCase) && entry.Key != "index.html").ToList();
        // An HTML export may have its databases as .csv too: its own pages show them.
        var written = html.Count > 0 ? html : [.. _entries.Where(entry => entry.Key.EndsWith(".md", StringComparison.OrdinalIgnoreCase) && IdOf(entry.Key[..^3]) is not null)];
        var tables = html.Count > 0 ? [] : _entries.Where(entry => entry.Key.EndsWith(".csv", StringComparison.OrdinalIgnoreCase) && IdOf(CsvPath(entry.Key)) is not null)
            .GroupBy(entry => CsvPath(entry.Key), StringComparer.OrdinalIgnoreCase)
            // "_all" has every row and column; the other only what its view showed.
            .Select(files => (Path: files.Key, files.OrderByDescending(file => file.Key.Length).First().Value)).ToList();
        var links = new List<(string Folder, string Href, HashSet<string> Columns)>();
        foreach (var (path, entry) in tables)
        {
            var text = Text(entry);
            Add(new Page { Key = IdOf(path)!, Path = path, Entry = entry, Kind = Kind.Database, Tables = 1, Title = NameOf(path), FileHash = Hash(text), CreatedUtc = Written(entry), ModifiedUtc = Written(entry) });
            _byPath[path].Columns.UnionWith(FlashcardDelimitedFormat.ParseRows(text, ',').FirstOrDefault() ?? []);
        }
        foreach (var (name, entry) in written)
        {
            cancellation.ThrowIfCancellationRequested();
            var path = name[..name.LastIndexOf('.')];
            var text = Text(entry);
            if ((html.Count > 0 ? HtmlPage(path, entry, text, links) : MarkdownPage(path, entry, text)) is { } page) Add(page);
        }
        if (_byPath.Count == 0) throw new InvalidDataException(Localization.LocalizationService.GetString("NotionNotAnExport"));

        foreach (var (folder, href, columns) in links) if (Find(href, folder) is { } row) row.Columns.UnionWith(columns);
        foreach (var page in _byPath.Values)
        {
            for (var folder = FolderOf(page.Path); folder.Length > 0; folder = FolderOf(folder))
                if (PageOf(folder, page) is { } parent) { page.Parent = parent; parent.HasPages = true; break; }
            if (page.Parent is not Page above) page.Group = page.Path.Contains('/') ? NameOf(page.Path[..page.Path.IndexOf('/')]) : "Notion";
            else if (above.Kind == Kind.Database) page.Columns.UnionWith(above.Columns);
        }
        // A row that says nothing its table does not is not a note.
        _leftOut.UnionWith(_byPath.Values.Where(page => page is { IsBare: true, HasPages: false, Columns.Count: > 0 } && page.Properties!.All(page.Columns.Contains)));
        _pages = [.. _byPath.Values.Where(page => !_leftOut.Contains(page))];
    }

    private void Add(Page page)
    {
        if (!_byPath.TryAdd(page.Path, page)) return;
        _byId.TryAdd(page.Key, page);
        var folder = Combine(FolderOf(page.Path), NameOf(page.Path));
        if (!_byFolder.TryGetValue(folder, out var pages)) _byFolder[folder] = pages = [];
        pages.Add(page);
    }

    /// <summary>The page whose folder this is. Of several with its title, the one that names the page inside.</summary>
    private Page? PageOf(string folder, Page inside)
    {
        if (_byPath.TryGetValue(folder, out var page)) return page;
        if (!_byFolder.TryGetValue(folder, out var pages)) return null;
        var others = pages.Where(one => one != inside).ToList();
        return others.Count < 2 ? others.FirstOrDefault()
            : others.Find(one => Text(one.Entry).Replace("-", "").Contains(inside.Key, StringComparison.OrdinalIgnoreCase)) ?? others[0];
    }

    private static string CsvPath(string path) => path[..^4] is var name && name.EndsWith("_all", StringComparison.OrdinalIgnoreCase) ? name[..^4] : name;
    private static string Hash(string text) => System.Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    private static DateTime Written(ZipArchiveEntry entry) => entry.LastWriteTime.Year > 1980 ? entry.LastWriteTime.UtcDateTime : DateTime.UtcNow;

    private static DateTime? Date(string? text)
        => DateTime.TryParse(text?.Trim().TrimStart('@'), CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal | DateTimeStyles.AdjustToUniversal | DateTimeStyles.AllowWhiteSpaces, out var date) ? date : null;

    private static string Title(string? title, string path)
        => title?.Trim() is { Length: > 0 } own ? own : NameOf(path) is { Length: > 0 } name ? name : Localization.LocalizationService.GetString("NewNoteTitle");

    // ---- HTML ----

    [GeneratedRegex("#([0-9a-f]{8}-?[0-9a-f]{4}-?[0-9a-f]{4}-?[0-9a-f]{4}-?[0-9a-f]{12})\\b", RegexOptions.IgnoreCase)]
    private static partial Regex PlaceInLink();

    private Page? HtmlPage(string path, ZipArchiveEntry entry, string text, List<(string, string, HashSet<string>)> links)
    {
        var document = HtmlScribDoc.Read(text);
        // A web page someone attached is a file, not one of the export's pages.
        if (document.QuerySelector("article.page, .page-body") is null) return null;
        foreach (Match link in PlaceInLink().Matches(text)) _places.Add(Guid.Parse(link.Groups[1].Value));
        foreach (var table in document.QuerySelectorAll("table.collection-content").OfType<IHtmlTableElement>())
        {
            var columns = table.QuerySelectorAll("thead th").Select(cell => cell.TextContent.Trim()).ToHashSet(StringComparer.Ordinal);
            foreach (var link in table.QuerySelectorAll("tbody a[href]")) links.Add((FolderOf(path), link.GetAttribute("href")!, columns));
        }
        var body = document.QuerySelector(".page-body");
        var properties = document.QuerySelectorAll("table.properties tr").ToList();
        string? Property(string kind) => properties.FirstOrDefault(row => row.ClassList.Contains("property-row-" + kind))?.QuerySelector("time") is { } time ? time.GetAttribute("datetime") ?? time.TextContent : null;
        var (created, modified) = (Date(Property("created_time")), Date(Property("last_edited_time")));
        return new Page
        {
            Key = IdOf(path) ?? document.QuerySelector("article[id]")?.Id?.Replace("-", "") ?? path, Path = path, Entry = entry, Kind = Kind.Html,
            Title = Title(document.QuerySelector(".page-title")?.TextContent ?? document.Title, path), FileHash = Hash(text),
            CreatedUtc = created ?? Written(entry), ModifiedUtc = modified ?? created ?? Written(entry), Tables = document.QuerySelectorAll("table.collection-content").Length,
            Properties = properties.Count == 0 ? null : [.. properties.Where(HasValue).Select(row => row.Children[0].TextContent.Trim())],
            IsBare = properties.Count > 0 && (body is null || body.TextContent.Trim().Length == 0 && body.QuerySelector("img, a, figure, hr, .checkbox, video, audio, iframe") is null)
        };
    }

    private static bool HasValue(IElement row)
        => row.Children.Length > 1 && (row.Children[1].TextContent.Trim().Length > 0 || row.Children[1].QuerySelector("img, .checkbox-on") is not null);

    private ImportedText HtmlNote(Page page, IImportContext context)
    {
        var note = new ImportedText();
        var writer = new HtmlScribDoc(context, note, _places.Contains);
        var document = HtmlScribDoc.Read(Text(page.Entry));
        var blocks = new List<System.Text.Json.Nodes.JsonObject>();
        if (document.QuerySelector("table.properties") is { } properties)
        {
            foreach (var row in properties.QuerySelectorAll("tr").ToList())
            {
                var isTags = row.ClassList.Contains("property-row-multi_select") && row.Children[0].TextContent.Trim().Equals("Tags", StringComparison.OrdinalIgnoreCase);
                if (isTags) note.Tags.AddRange(row.QuerySelectorAll(".selected-value").Select(tag => tag.TextContent.Trim()).Where(tag => tag.Length > 0));
                if (isTags || !HasValue(row)) row.Remove();
            }
            if (properties.QuerySelector("tr") is not null) { note.Simplified.Add(Simplification.Properties); blocks.AddRange(writer.Blocks([properties])); }
        }
        foreach (var table in document.QuerySelectorAll("table.collection-content").OfType<IHtmlTableElement>()) AddHiddenRows(table, page);
        if (document.QuerySelector(".page-description") is { } description && description.TextContent.Trim().Length > 0) blocks.AddRange(writer.Blocks([description]));
        if (document.QuerySelector(".page-body") is { } body) blocks.AddRange(writer.Blocks(body.ChildNodes));
        if (blocks.Count > 0) note.Doc = ScribDoc.Doc([.. blocks]);
        return note;
    }

    /// <summary>A database's table has only the rows its view shows. Those that are on no page either are
    /// only in the .csv beside it.</summary>
    private void AddHiddenRows(IHtmlTableElement table, Page page)
    {
        var id = (table.Closest("div.collection-content[id]")?.Id ?? page.Key).Replace("-", "");
        var beside = Combine(FolderOf(page.Path), NameOf(page.Path));
        if (table.Bodies.FirstOrDefault() is not { } body || table.Head?.Rows.FirstOrDefault() is not { } head
            || _entries.Keys.Where(name => name.EndsWith(".csv", StringComparison.OrdinalIgnoreCase) && id.Equals(IdOf(CsvPath(name)), StringComparison.OrdinalIgnoreCase)
                && (FolderOf(name) is var folder && (folder == FolderOf(page.Path) && id == page.Key || folder == page.Path || folder == beside))).MaxBy(name => name.Length) is not { } file) return;
        var rows = FlashcardDelimitedFormat.ParseRows(Text(_entries[file]), ',');
        if (rows.Count < 2) return;
        var inside = Combine(FolderOf(file), NameOf(CsvPath(file)));
        var known = body.Rows.Select(row => (row.QuerySelector(".cell-title") ?? row.Cells.FirstOrDefault())?.TextContent.Trim())
            .Concat(_byPath.Values.Where(one => FolderOf(one.Path) is var folder && (folder == inside || folder == CsvPath(file))).Select(one => one.Title.Trim())).ToHashSet();
        var places = head.Cells.Select(cell => rows[0].ToList().IndexOf(cell.TextContent.Trim())).ToList();
        foreach (var row in rows.Skip(1).Where(row => row.Any(value => value.Trim().Length > 0) && !known.Contains(row[0].Trim())))
        {
            var added = body.InsertRowAt();
            foreach (var place in places) added.InsertCellAt().TextContent = place >= 0 && place < row.Count ? row[place] : "";
        }
    }

    // ---- Markdown ----

    private Page MarkdownPage(string path, ZipArchiveEntry entry, string text)
    {
        var (title, properties, body) = Split(text, DatabaseOf(path));
        DateTime? Property(string name) => Date(properties.FirstOrDefault(property => property.Key.StartsWith(name, StringComparison.OrdinalIgnoreCase))?.Values.FirstOrDefault());
        var (created, modified) = (Property("Created"), Property("Last edited"));
        return new Page
        {
            Key = IdOf(path)!, Path = path, Entry = entry, Kind = Kind.Markdown, Title = Title(title, path), FileHash = Hash(text),
            CreatedUtc = created ?? Written(entry), ModifiedUtc = modified ?? created ?? Written(entry),
            Properties = [.. properties.Where(property => property.Values.Count > 0).Select(property => property.Key)],
            IsBare = body.Trim().Length == 0
        };
    }

    private Page? DatabaseOf(string path)
        => _byPath.GetValueOrDefault(FolderOf(path)) ?? _byFolder.GetValueOrDefault(FolderOf(path))?.Find(page => page.Kind == Kind.Database);

    /// <summary>A page's title, then a row's properties as "Name: value" lines, then its text.</summary>
    private static (string? Title, List<MarkdownFrontMatter.Property> Properties, string Body) Split(string text, Page? database)
    {
        var lines = text.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var at = 0;
        void SkipEmpty() { while (at < lines.Length && string.IsNullOrWhiteSpace(lines[at])) at++; }
        SkipEmpty();
        string? title = null;
        if (at < lines.Length && lines[at].StartsWith("# ", StringComparison.Ordinal)) title = lines[at++][2..].Trim();
        SkipEmpty();
        var properties = new List<MarkdownFrontMatter.Property>();
        for (; database is not null && at < lines.Length; at++)
        {
            var name = database.Columns.Where(column => lines[at].StartsWith(column + ":", StringComparison.Ordinal)).MaxBy(column => column.Length);
            if (name is null) break;
            var value = lines[at][(name.Length + 1)..].Trim();
            properties.Add(new(name, value.Length > 0 ? [value] : []));
        }
        return (title, properties, string.Join('\n', lines.Skip(at)));
    }

    private ImportedText MarkdownNote(Page page, IImportContext context)
    {
        var (_, properties, body) = Split(Text(page.Entry), page.Parent is Page { Kind: Kind.Database } database ? database : null);
        return MarkdownScribDoc.Convert(Callouts(body), context, [.. properties.Where(property => property.Values.Count > 0)]);
    }

    // Notion writes a callout as <aside> around its Markdown: here it is the quote it would be.
    private static string Callouts(string body)
    {
        if (!body.Contains("<aside>", StringComparison.Ordinal)) return body;
        var output = new StringBuilder();
        var indents = new Stack<string>();
        foreach (var line in body.Split('\n'))
        {
            var quote = string.Concat(Enumerable.Repeat("> ", indents.Count));
            var inside = indents.Count > 0 && line.StartsWith(indents.Last(), StringComparison.Ordinal) ? line[indents.Last().Length..] : line;
            var margin = indents.Count > 0 ? indents.Last() : "";
            if (line.Trim() == "<aside>")
            {
                if (indents.Count == 0) margin = line[..line.IndexOf('<')];
                indents.Push(margin);
                output.Append('\n').Append(margin).Append(quote).Append("> [!").Append(MarkdownScribDoc.NotionKind).Append("]\n");
            }
            else if (line.Trim() == "</aside>" && indents.Count > 0)
            {
                indents.Pop();
                output.Append(margin).Append(string.Concat(Enumerable.Repeat("> ", indents.Count))).Append('\n');
            }
            else output.Append(margin).Append(quote).Append(inside).Append('\n');
        }
        return output.ToString();
    }

    // ---- as a source of an import ----

    internal override ImportedText Convert(ImportPage page, IImportContext context)
    {
        var own = (Page)page;
        switch (own.Kind)
        {
            case Kind.Html: return HtmlNote(own, context);
            case Kind.Markdown: return MarkdownNote(own, context);
            default:
                var rows = _pages.Where(row => row.Parent == own).GroupBy(row => row.Title.Trim(), StringComparer.Ordinal).ToDictionary(group => group.Key, group => new Queue<Page>(group), StringComparer.Ordinal);
                return MarkdownScribDoc.Table(FlashcardDelimitedFormat.ParseRows(Text(own.Entry), ','), context,
                    // Rows of one name are linked in turn.
                    name => rows.TryGetValue(name.Trim(), out var named) && named.TryDequeue(out var row) ? context.ResolveNote(row.Path) : null);
        }
    }

    internal override bool IsLeftOut(ImportPage page) => page is Page own && _leftOut.Contains(own);

    internal override ImportPage? FindPage(string target, ImportPage from) => Find(target, FolderOf(((Page)from).Path));

    private Page? Find(string target, string folder)
    {
        var path = WithoutExtension(target);
        return _byPath.GetValueOrDefault(Combine(folder, path)) ?? _byPath.GetValueOrDefault(Combine(folder, WithoutExtension(Uri.UnescapeDataString(target))))
            ?? _byPath.GetValueOrDefault(path) ?? (IdOf(path) is { } id ? _byId.GetValueOrDefault(id) : null);
    }

    private static string WithoutExtension(string target)
        => target.EndsWith(".html", StringComparison.OrdinalIgnoreCase) ? target[..^5] : target.EndsWith(".md", StringComparison.OrdinalIgnoreCase) ? target[..^3]
            : target.EndsWith(".csv", StringComparison.OrdinalIgnoreCase) ? CsvPath(target) : target;

    /// <summary>A page's address on notion.so ends in its id.</summary>
    internal override ImportPage? FindAddress(string address, ImportPage from)
        => Uri.TryCreate(address, UriKind.Absolute, out var uri) && (uri.Host.EndsWith("notion.so", StringComparison.OrdinalIgnoreCase) || uri.Host.EndsWith("notion.site", StringComparison.OrdinalIgnoreCase)
            || uri.Host.EndsWith("notion.com", StringComparison.OrdinalIgnoreCase)) && IdOf(uri.AbsolutePath) is { } id ? _byId.GetValueOrDefault(id) : null;

    internal override Guid? Place(Guid note, string name) => Guid.TryParse(name, out var id) && _places.Contains(id) ? id : null;

    internal override ImportFile? FindFile(string target, ImportPage from)
    {
        var folder = FolderOf(((Page)from).Path);
        foreach (var name in new[] { target, Uri.EscapeDataString(target).Replace("%2F", "/", StringComparison.Ordinal) })
            if (_entries.TryGetValue(Combine(folder, name), out var entry) || _entries.TryGetValue(name, out entry))
                return new(Uri.UnescapeDataString(entry.Name), entry.Length, entry.Open);
        return null;
    }

    private static string Combine(string folder, string path)
    {
        var parts = new List<string>(folder.Split('/', StringSplitOptions.RemoveEmptyEntries));
        foreach (var part in path.Split('/'))
            if (part == "..") { if (parts.Count > 0) parts.RemoveAt(parts.Count - 1); }
            else if (part is not ("" or ".")) parts.Add(part);
        return string.Join('/', parts);
    }
}
