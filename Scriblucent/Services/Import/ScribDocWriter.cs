using System.IO;
using System.Text.Json.Nodes;
using Scriblucent.Services.WebEditor;

namespace Scriblucent.Services.Import;

/// <summary>What an imported note links to, supplied by the place it comes from.</summary>
internal interface IImportContext
{
    /// <summary>A single line break is a new line (Obsidian's default), not a space.</summary>
    bool NewLineBreaks { get; }

    /// <summary>The text may hold Obsidian's own syntax: [[links]], %%comments%%, ^places and #tags.</summary>
    bool IsObsidian => true;

    /// <summary>The note being written, when it is known: a link to a place in it needs it.</summary>
    Guid? NoteId => null;

    /// <summary>The note a link names (a path, name or alias, without its #place), if any;
    /// <see cref="Guid.Empty"/> for one the import leaves out on purpose.</summary>
    Guid? ResolveNote(string target);

    /// <summary>The note a full address (obsidian://, https://) opens, when it came along too.</summary>
    Guid? ResolveAddress(string address) => null;

    /// <summary>The id of the block a link's #place names in a note.</summary>
    Guid? Place(Guid note, string name) => null;

    /// <summary>The picture a link names, stored for this note: an image node's attributes.
    /// <paramref name="found"/> tells a missing file from one that is not a picture.</summary>
    JsonObject? Picture(string target, double? width, double? height, out bool found);
    /// <summary>A picture on a website, when they are to be saved into the notes.</summary>
    JsonObject? OnlinePicture(string address, double? width, double? height) => null;

    /// <summary>The file a link names, stored for this note: an attachment node's attributes.</summary>
    JsonObject? File(string target) => null;
}

/// <summary>An imported note's text, with what could not be kept as it was.</summary>
internal sealed class ImportedText
{
    public JsonObject Doc { get; set; } = ScribDoc.Empty();
    public List<string> Tags { get; } = [];
    public DateTime? Created { get; set; }
    public DateTime? Modified { get; set; }
    /// <summary>Kinds of content shown in a simpler form (see <see cref="Simplification"/>).</summary>
    public SortedSet<string> Simplified { get; } = new(StringComparer.Ordinal);
    public SortedSet<string> BrokenLinks { get; } = new(StringComparer.OrdinalIgnoreCase);
    public SortedSet<string> MissingFiles { get; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>The sections that were closed where they come from.</summary>
    public List<Guid> Closed { get; } = [];
}

/// <summary>The kinds of content <see cref="ImportedText.Simplified"/> names.</summary>
internal static class Simplification
{
    internal const string Html = "html", Properties = "properties",
        RemotePicture = "remote-picture", Query = "query", UnsupportedPicture = "unsupported-picture";
}

/// <summary>Writes the web editor's blocks and text, for each kind of text an import reads.</summary>
internal abstract class ScribDocWriter(IImportContext context, ImportedText note)
{
    protected readonly IImportContext Context = context;
    protected readonly ImportedText Note = note;
    protected readonly List<JsonObject> Marks = [];
    /// <summary>Files and notes shown in the text being written: they stand after it, as blocks.</summary>
    private readonly List<JsonObject> _standing = [];
    private readonly HashSet<string> _shownFiles = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Text that is only a file's name: alone in a paragraph, the file itself is enough.</summary>
    private readonly HashSet<JsonObject> _fileNames = [];
    private readonly HashSet<Guid> _places = [], _sections = [];

    // ---- blocks ----

    protected static JsonObject Node(string type, IEnumerable<JsonObject>? content = null, JsonObject? attrs = null)
    {
        var node = new JsonObject { ["type"] = type };
        if (attrs is { Count: > 0 }) node["attrs"] = attrs;
        var children = content?.ToArray();
        if (children is { Length: > 0 }) node["content"] = new JsonArray(children.Select(c => (JsonNode?)c).ToArray());
        return node;
    }

    /// <summary>A paragraph or heading, then the files and notes shown in it.</summary>
    protected List<JsonObject> TextBlock(string type, List<JsonObject> text, JsonObject? attrs = null)
    {
        var blocks = new List<JsonObject>();
        if (_standing.Count == 0 || type != "paragraph" || !text.All(node => _fileNames.Contains(node) || IsBlank(node))) blocks.Add(Node(type, text, attrs));
        blocks.AddRange(TakeStanding());
        return blocks;
    }

    private static bool IsBlank(JsonObject node)
        => ScribDoc.Text(node["type"]) == "hardBreak" || ScribDoc.Text(node["type"]) == "text" && string.IsNullOrWhiteSpace(ScribDoc.Text(node["text"]));

    protected bool HasStanding => _standing.Count > 0;
    protected void OnItsOwn(JsonObject block) => _standing.Add(block);
    protected List<JsonObject> TakeStanding()
    {
        List<JsonObject> blocks = [.. _standing];
        _standing.Clear();
        return blocks;
    }

    /// <summary>Lets links open this block; a block id is used once in a note.</summary>
    protected void Place(JsonObject block, Guid? place)
    {
        if (place is not { } id) return;
        var known = Guid.TryParse(ScribDoc.Text(block["attrs"]?["blockId"]), out var current);
        // The first place a block has stays; a section's own id gives way to it.
        if (known && !_sections.Remove(current) || !_places.Add(id)) return;
        (block["attrs"] ??= new JsonObject())["blockId"] = id.ToString();
        if (known && Note.Closed.Remove(current)) Note.Closed.Add(id);
    }

    protected static List<JsonObject> NonEmpty(List<JsonObject> blocks)
    {
        if (blocks.Count == 0) blocks.Add(ScribDoc.Paragraph(null));
        return blocks;
    }

    /// <summary>A list item's blocks: the first is always a paragraph.</summary>
    protected static List<JsonObject> ItemBlocks(List<JsonObject> blocks)
    {
        if (blocks.Count == 0 || ScribDoc.Text(blocks[0]["type"]) != "paragraph") blocks.Insert(0, ScribDoc.Paragraph(null));
        return blocks;
    }

    protected static JsonObject ListAttributes(bool ordered, int depth, int start = 1)
    {
        var attrs = new JsonObject { ["listStyle"] = (ordered ? new[] { "decimal", "lowerAlpha", "lowerRoman" } : ["disc", "circle", "square"])[depth % 3] };
        if (ordered) attrs["start"] = start;
        return attrs;
    }

    protected static JsonObject Code(string text, string? language)
    {
        text = text.TrimEnd('\n');
        return Node("codeBlock", text.Length > 0 ? [Text(text, [])] : null, string.IsNullOrEmpty(language) ? null : new JsonObject { ["language"] = language });
    }

    protected JsonObject Toggle(List<JsonObject> title, List<JsonObject> body, int level, bool closed)
    {
        body.InsertRange(0, TakeStanding());
        var toggle = Node("toggle", [Node("toggleTitle", title), Node("toggleBody", NonEmpty(body))], new JsonObject { ["level"] = level });
        // How a section is folded is remembered by its id.
        var id = Guid.NewGuid();
        Place(toggle, id);
        _sections.Add(id);
        if (closed) Note.Closed.Add(id);
        return toggle;
    }

    protected static JsonObject Cell(List<JsonObject> blocks, bool header = false)
        => Node(header ? "tableHeader" : "tableCell", NonEmpty(blocks), new JsonObject { ["colspan"] = 1, ["rowspan"] = 1, ["colwidth"] = new JsonArray(160d) });

    private const int LongestTable = 5000;

    /// <summary>A table of rows of any length; one longer than the editor takes goes on in another.</summary>
    protected static IEnumerable<JsonObject> Tables(List<List<JsonObject>> rows)
    {
        var columns = rows.Select(row => row.Count).DefaultIfEmpty(0).Max();
        if (columns == 0) return [];
        foreach (var row in rows) while (row.Count < columns) row.Add(Cell([]));
        return rows.Chunk(LongestTable).Select(part => Node("table", part.Select(row => Node("tableRow", row)), new JsonObject { ["cellSpacing"] = 2 }));
    }

    // ---- Notion's callouts: an icon and a colour, and no title or kind ----

    private static readonly (string Icon, string Kind)[] IconKinds =
        [("💡", "tip"), ("⚠", "warning"), ("❗", "danger"), ("🚨", "danger"), ("✅", "success"), ("❓", "question"), ("ℹ", "info")];

    protected static JsonObject NotionCallout(string? icon, string? tint, List<JsonObject> blocks)
    {
        var attrs = new JsonObject { ["kind"] = IconKinds.FirstOrDefault(known => icon?.StartsWith(known.Icon, StringComparison.Ordinal) == true).Kind ?? "note" };
        if (icon is { Length: > 0 and <= 32 }) attrs["icon"] = icon;
        if (tint is not null) (attrs["tint"], attrs["titleColor"]) = (tint, tint);
        // A short plain first line above more text is what a title is.
        if (blocks.Count > 1 && ScribDoc.Text(blocks[0]["type"]) == "paragraph" && blocks[0]["content"] is JsonArray { Count: 1 } line
            && ScribDoc.Text(line[0]!["text"]) is { Length: <= 120 } title && (line[0]!["marks"] as JsonArray ?? []).All(mark => ScribDoc.Text(mark!["type"]) == "bold"))
        {
            attrs["title"] = title.Trim();
            blocks.RemoveAt(0);
        }
        // Since 2025 its lines are one block: a bold one above the others.
        else if (blocks.Count > 0 && ScribDoc.Text(blocks[0]["type"]) == "paragraph" && blocks[0]["content"] is JsonArray { Count: > 2 } lines
            && ScribDoc.Text(lines[0]!["text"]) is { Length: <= 120 } bold && lines[0]!["marks"] is JsonArray { Count: 1 } marks && ScribDoc.Text(marks[0]!["type"]) == "bold"
            && ScribDoc.Text(lines[1]!["type"]) == "hardBreak")
        {
            attrs["title"] = bold.Trim();
            lines.RemoveRange(0, 2);
        }
        return Node("callout", NonEmpty(blocks), attrs);
    }

    // ---- links, pictures and files ----

    protected static JsonObject Mark(string type, JsonObject? attrs = null)
    {
        var mark = new JsonObject { ["type"] = type };
        if (attrs is not null) mark["attrs"] = attrs;
        return mark;
    }
    protected static JsonObject LinkMark(string href) => Mark("link", new JsonObject { ["href"] = href });
    protected static JsonObject ColorMark(string type, string color) => Mark(type, new JsonObject { ["color"] = color });

    /// <summary>A link as it is written, around what it shows.</summary>
    protected void Link(string url, List<JsonObject> output, Action<List<JsonObject>> shown)
    {
        var (address, place) = SplitPlace(url);
        if (Scheme(url) is not null && Context.ResolveAddress(address) is { } page) LinkToNote(page, place, output, shown);
        else if (Web(url) is { } web)
        {
            var before = output.Count;
            WithMark(LinkMark(web), () => shown(output));
            if (output.Count == before) WithMark(LinkMark(web), () => AddText(url, output));
        }
        else if (url.Length > 0 && Scheme(url) is null) LinkInside(Decode(url), output, shown);
        else
        {
            if (url.Length > 0) Note.BrokenLinks.Add(url);
            shown(output);
        }
    }

    /// <summary>A link to a note, a place in one, or a file, by its path or name.</summary>
    protected void LinkInside(string path, List<JsonObject> output, Action<List<JsonObject>> shown)
    {
        var (target, place) = SplitPlace(path);
        if ((target.Length > 0 ? Context.ResolveNote(target) : Context.NoteId) is { } note) LinkToNote(note, place, output, shown);
        else if (IsFile(target)) File(target, output, shown);
        else
        {
            if (target.Length > 0) Note.BrokenLinks.Add(target);
            shown(output);
        }
    }

    private void LinkToNote(Guid note, string? place, List<JsonObject> output, Action<List<JsonObject>> shown)
    {
        if (note == Guid.Empty) { shown(output); return; }
        var href = NoteHref(note);
        if (place is not null && Context.Place(note, place) is { } block) href += $"#{block:D}";
        WithMark(LinkMark(href), () => shown(output));
    }

    protected static string NoteHref(Guid note) => $"scriblucent-note://{note:D}";

    /// <summary>A file from beside the note, kept in it; without <paramref name="shown"/>, embedded.</summary>
    protected void File(string target, List<JsonObject> output, Action<List<JsonObject>>? shown = null)
    {
        var attrs = Context.File(target);
        if (attrs is null) Note.MissingFiles.Add(target);
        else if (_shownFiles.Add(target) || shown is null) OnItsOwn(Node("attachment", null, attrs));
        var name = new List<JsonObject>();
        if (shown is not null) shown(name);
        else if (attrs is null) AddText(Path.GetFileName(target), name);
        // Words other than a file's name stay (an export may have named the file anew).
        if (attrs is not null && TextOf(name).TrimEnd().EndsWith(Path.GetExtension(target), StringComparison.OrdinalIgnoreCase)) _fileNames.UnionWith(name);
        output.AddRange(name);
    }

    protected void Picture(string url, double? width, double? height, string caption, List<JsonObject> output)
    {
        if (Web(url) is { } web)
        {
            if (Context.OnlinePicture(web, width, height) is { } saved) { output.Add(Node("image", null, saved)); return; }
            Note.Simplified.Add(Simplification.RemotePicture);
            WithMark(LinkMark(web), () => AddText(caption.Length > 0 ? caption : url, output));
            return;
        }
        if (Scheme(url) is not null || url.Length == 0) { AddText(caption, output); return; }
        PictureInside(Decode(SplitPlace(url).Target), width, height, caption, output);
    }

    protected void PictureInside(string target, double? width, double? height, string caption, List<JsonObject> output)
    {
        var attrs = Context.Picture(target, width, height, out var found);
        if (attrs is not null)
        {
            var image = Node("image", null, attrs);
            if (Marks.FirstOrDefault(m => ScribDoc.Text(m["type"]) == "link") is { } link) image["marks"] = new JsonArray(link.DeepClone());
            output.Add(image);
            return;
        }
        if (found) Note.Simplified.Add(Simplification.UnsupportedPicture);
        else Note.MissingFiles.Add(target);
        AddText(caption.Length > 0 ? caption : Path.GetFileName(target), output);
    }

    internal static bool IsPicture(string path)
        => Path.GetExtension(path).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg" or ".gif" or ".bmp" or ".webp" or ".svg" or ".tif" or ".tiff" or ".ico" or ".avif" or ".heic";

    protected static bool IsFile(string target)
    {
        var extension = Path.GetExtension(target);
        return extension.Length > 1 && !extension.Equals(".md", StringComparison.OrdinalIgnoreCase) && !extension.Contains(' ');
    }

    protected static (string Target, string? Place) SplitPlace(string target)
    {
        var hash = target.IndexOf('#');
        if (hash < 0) return (target.Trim(), null);
        var place = target[(target.LastIndexOf('#') + 1)..].Trim();
        return (target[..hash].Trim(), place.Length > 0 ? place : null);
    }

    protected static string Decode(string url)
    {
        try { return Uri.UnescapeDataString(url).Replace('\\', '/'); }
        catch (UriFormatException) { return url; }
    }

    protected static string? Scheme(string url)
    {
        var colon = url.IndexOf(':');
        if (colon <= 1) return null;
        var scheme = url[..colon];
        return scheme.All(c => char.IsAsciiLetterOrDigit(c) || c is '+' or '.' or '-') && char.IsAsciiLetter(scheme[0]) ? scheme.ToLowerInvariant() : null;
    }

    protected static string? Web(string url)
        => Scheme(url) is "http" or "https" or "mailto" ? url : url.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? "https://" + url : null;

    // ---- marks and text ----

    protected void WithMark(JsonObject? mark, Action body)
    {
        if (mark is null) { body(); return; }
        Marks.Add(mark);
        try { body(); }
        finally { Marks.Remove(mark); }
    }

    /// <summary>Text with the marks around it. Inline code takes no other mark (the editor's
    /// code excludes them), except a link, which keeps the text a link instead.</summary>
    protected void AddText(string text, List<JsonObject> output, bool code = false)
    {
        if (text.Length == 0) return;
        List<JsonObject> marks;
        if (code)
        {
            var link = Marks.LastOrDefault(m => ScribDoc.Text(m["type"]) == "link");
            marks = link is not null ? [link] : [Mark("code")];
        }
        else marks = Marks.GroupBy(m => ScribDoc.Text(m["type"])).Select(g => g.Last()).ToList();
        output.Add(Text(text, marks));
    }

    private static JsonObject Text(string text, IReadOnlyList<JsonObject> marks)
    {
        var node = new JsonObject { ["type"] = "text", ["text"] = text };
        if (marks.Count > 0) node["marks"] = new JsonArray(marks.Select(m => (JsonNode?)m.DeepClone()).ToArray());
        return node;
    }

    protected static List<JsonObject> Plain(string text) => text.Length == 0 ? [] : [Text(text, [])];

    protected static string TextOf(IEnumerable<JsonObject> text) => string.Concat(text.Select(node => ScribDoc.Text(node["text"])));

    /// <summary>A block's text without line breaks at its ends, neighbours with the same marks joined.</summary>
    protected List<JsonObject> Tidy(List<JsonObject> nodes)
    {
        while (nodes.Count > 0 && ScribDoc.Text(nodes[^1]["type"]) == "hardBreak") nodes.RemoveAt(nodes.Count - 1);
        while (nodes.Count > 0 && ScribDoc.Text(nodes[0]["type"]) == "hardBreak") nodes.RemoveAt(0);
        var merged = new List<JsonObject>();
        foreach (var node in nodes)
        {
            if (merged.Count > 0 && ScribDoc.Text(node["type"]) == "text" && ScribDoc.Text(merged[^1]["type"]) == "text"
                && (node["marks"]?.ToJsonString() ?? "") == (merged[^1]["marks"]?.ToJsonString() ?? ""))
            {
                if (!_fileNames.Contains(node) && !IsBlank(node)) _fileNames.Remove(merged[^1]);
                merged[^1]["text"] = ScribDoc.Text(merged[^1]["text"]) + ScribDoc.Text(node["text"]);
                continue;
            }
            merged.Add(node);
        }
        return merged;
    }
}
