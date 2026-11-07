using System.IO;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Markdig;
using Markdig.Extensions.EmphasisExtras;
using Markdig.Extensions.Footnotes;
using Markdig.Extensions.Mathematics;
using Markdig.Extensions.Tables;
using Markdig.Extensions.TaskLists;
using Markdig.Helpers;
using Markdig.Parsers;
using Markdig.Syntax;
using Markdig.Syntax.Inlines;
using Scriblucent.Services.WebEditor;
using MdTable = Markdig.Extensions.Tables.Table;
using MdTableCell = Markdig.Extensions.Tables.TableCell;
using MdTableRow = Markdig.Extensions.Tables.TableRow;

namespace Scriblucent.Services.Import;

/// <summary>What a converted note links to, supplied by the vault it comes from.</summary>
internal interface IMarkdownContext
{
    /// <summary>A single line break is a new line (Obsidian's default), not a space.</summary>
    bool NewLineBreaks { get; }

    /// <summary>The note a link names (a path, name or alias, without its #heading), if any.</summary>
    Guid? ResolveNote(string target);

    /// <summary>The picture a link names, stored for this note: an image node's attributes.
    /// <paramref name="found"/> tells a missing file from one that is not a picture.</summary>
    JsonObject? Picture(string target, double? width, double? height, out bool found);
}

/// <summary>A note converted from Markdown, with what the conversion could not keep as it was.</summary>
internal sealed class MarkdownNote
{
    public required JsonObject Doc { get; init; }
    public List<string> Tags { get; } = [];
    public List<string> Aliases { get; } = [];
    public DateTime? Created { get; set; }
    public DateTime? Modified { get; set; }
    /// <summary>Kinds of content shown in a simpler form (see <see cref="MarkdownScribDoc.Simplification"/>).</summary>
    public SortedSet<string> Simplified { get; } = new(StringComparer.Ordinal);
    public List<string> BrokenLinks { get; } = [];
    public List<string> MissingFiles { get; } = [];
}

/// <summary>
/// Obsidian-flavoured Markdown to the web editor's document (<see cref="ScribDoc"/>): headings,
/// emphasis, highlights, lists and checklists, quotes, code, tables, pictures, links between notes
/// and tags. What the editor has no form for is kept in the nearest one it has, and reported.
/// </summary>
internal static partial class MarkdownScribDoc
{
    /// <summary>The kinds of content <see cref="MarkdownNote.Simplified"/> names.</summary>
    internal static class Simplification
    {
        internal const string EmbeddedNote = "embedded-note", Footnote = "footnote", Html = "html", HeadingLink = "heading-link", Properties = "properties", RemotePicture = "remote-picture",
            Attachment = "attachment", Query = "query", UnsupportedPicture = "unsupported-picture";
    }

    private static readonly MarkdownPipeline Pipeline = Build();

    private static MarkdownPipeline Build()
    {
        var builder = new MarkdownPipelineBuilder()
            .UsePipeTables()
            .UseTaskLists()
            .UseEmphasisExtras(EmphasisExtraOptions.Strikethrough | EmphasisExtraOptions.Marked)
            .UseFootnotes()
            .UseMathematics()
            .UseAutoLinks();
        // Before the standard link parser: [[ and ![[ are Obsidian's own links.
        builder.InlineParsers.Insert(0, new WikiLinkParser());
        return builder.Build();
    }

    internal static MarkdownNote Convert(string markdown, IMarkdownContext context)
    {
        var (properties, body) = MarkdownFrontMatter.Split(markdown ?? string.Empty);
        var writer = new Writer(context);
        var prepared = Prepare(body, writer.Simplified);
        var document = Markdown.Parse(prepared, Pipeline);
        var blocks = new List<JsonObject>();
        var shown = properties.Where(p => !MarkdownFrontMatter.IsReadIntoNote(p.Key)).ToList();
        if (shown.Count > 0) { writer.Simplified.Add(Simplification.Properties); blocks.Add(writer.PropertiesTable(shown)); }
        blocks.AddRange(writer.Blocks(document, 0));
        blocks.AddRange(writer.Footnotes());
        if (blocks.Count == 0) blocks.Add(ScribDoc.Paragraph(null));
        var doc = ScribDoc.Doc(blocks.ToArray());
        var note = new MarkdownNote
        {
            Doc = doc,
            Created = MarkdownFrontMatter.Created(properties),
            Modified = MarkdownFrontMatter.Modified(properties)
        };
        note.Tags.AddRange(MarkdownFrontMatter.Tags(properties).Concat(InlineTags(doc)).Distinct(StringComparer.OrdinalIgnoreCase));
        note.Aliases.AddRange(MarkdownFrontMatter.Aliases(properties));
        foreach (var kind in writer.Simplified) note.Simplified.Add(kind);
        note.BrokenLinks.AddRange(writer.BrokenLinks.Distinct(StringComparer.OrdinalIgnoreCase));
        note.MissingFiles.AddRange(writer.MissingFiles.Distinct(StringComparer.OrdinalIgnoreCase));
        return note;
    }

    // ---- Obsidian syntax Markdig does not know, rewritten line by line outside code ----

    [GeneratedRegex(@"^(?<prefix>[ \t]*(?:>[ \t]?)+)\[!(?<kind>[A-Za-z][\w-]*)\][+-]?[ \t]*(?<title>.*)$")]
    private static partial Regex CalloutLine();
    [GeneratedRegex(@"(?<=\S)[ \t]+\^[A-Za-z0-9-]+[ \t]*$")]
    private static partial Regex BlockReference();
    [GeneratedRegex(@"^[ \t]*\^[A-Za-z0-9-]+[ \t]*$")]
    private static partial Regex BlockReferenceLine();
    [GeneratedRegex(@"^[ \t]{0,3}(?:>[ \t]?)*[ \t]*(?<fence>`{3,}|~{3,})")]
    private static partial Regex Fence();

    // Private-use characters no note contains: a callout's kind and title, through Markdig.
    private const char CalloutMark = '\uE000', CalloutSeparator = '\uE001';

    /// <summary>Callouts are marked for Blocks; comments and block ids go.</summary>
    private static string Prepare(string body, ISet<string> simplified)
    {
        var output = new StringBuilder(body.Length);
        string? fence = null;
        var comment = false;
        foreach (var raw in body.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n'))
        {
            var line = raw;
            var fenceMatch = Fence().Match(line);
            if (fence is not null)
            {
                if (fenceMatch.Success && fenceMatch.Groups["fence"].Value.StartsWith(fence, StringComparison.Ordinal)) fence = null;
                output.Append(line).Append('\n');
                continue;
            }
            if (!comment && fenceMatch.Success) { fence = fenceMatch.Groups["fence"].Value[..3]; output.Append(line).Append('\n'); continue; }
            line = StripComments(line, ref comment);
            if (BlockReferenceLine().IsMatch(line)) continue;
            line = BlockReference().Replace(line, string.Empty);
            var callout = CalloutLine().Match(line);
            if (callout.Success)
            {
                // A line of its own that marks the quote as a callout (read back in Blocks).
                var prefix = callout.Groups["prefix"].Value;
                output.Append(prefix).Append(CalloutMark).Append(callout.Groups["kind"].Value).Append(CalloutSeparator)
                    .Append(callout.Groups["title"].Value.Trim()).Append(CalloutMark).Append('\n').Append(prefix.TrimEnd()).Append('\n');
                continue;
            }
            output.Append(line).Append('\n');
        }
        return output.ToString();
    }

    // %% comments %% are hidden in Obsidian; they may run over several lines.
    private static string StripComments(string line, ref bool comment)
    {
        if (!comment && !line.Contains("%%", StringComparison.Ordinal)) return line;
        var result = new StringBuilder();
        var i = 0;
        while (i < line.Length)
        {
            var mark = line.IndexOf("%%", i, StringComparison.Ordinal);
            if (mark < 0) { if (!comment) result.Append(line, i, line.Length - i); break; }
            if (!comment) result.Append(line, i, mark - i);
            comment = !comment;
            i = mark + 2;
        }
        return result.ToString();
    }

    // ---- tags ----

    [GeneratedRegex(@"(?<![\p{L}\p{N}_/#&\\])#(?<tag>[\p{L}\p{N}_/-]+)")]
    private static partial Regex TagPattern();

    /// <summary>#tags in the text, outside code and links (Obsidian's tag rules: not only digits).</summary>
    private static IEnumerable<string> InlineTags(JsonObject doc)
    {
        var text = new StringBuilder();
        void Visit(JsonNode? node)
        {
            if (node is not JsonObject obj) return;
            var type = ScribDoc.Text(obj["type"]);
            if (type == "codeBlock") return;
            if (type == "text")
            {
                var marks = obj["marks"] as JsonArray;
                if (marks?.Any(m => ScribDoc.Text(m?["type"]) is "code" or "link") != true) text.Append(ScribDoc.Text(obj["text"]));
                return;
            }
            foreach (var child in obj["content"] as JsonArray ?? []) Visit(child);
            text.Append(' ');
        }
        Visit(doc);
        foreach (Match match in TagPattern().Matches(text.ToString()))
        {
            var tag = match.Groups["tag"].Value.Trim('/');
            if (tag.Length > 0 && tag.Any(c => !char.IsDigit(c))) yield return tag;
        }
    }

    internal static bool IsPictureFile(string path)
        => Path.GetExtension(path).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg" or ".gif" or ".bmp" or ".webp" or ".svg" or ".tif" or ".tiff" or ".ico" or ".avif" or ".heic";

    // ---- the document ----

    private sealed class Writer(IMarkdownContext context)
    {
        internal readonly HashSet<string> Simplified = new(StringComparer.Ordinal);
        internal readonly List<string> BrokenLinks = [];
        internal readonly List<string> MissingFiles = [];
        private readonly List<JsonObject> _marks = [];
        private readonly List<Footnote> _footnotes = [];

        internal List<JsonObject> Blocks(ContainerBlock container, int listDepth)
        {
            var blocks = new List<JsonObject>();
            foreach (var block in container)
            {
                switch (block)
                {
                    case ParagraphBlock paragraph:
                        blocks.Add(Node("paragraph", Inlines(paragraph.Inline)));
                        break;
                    case HeadingBlock heading:
                        blocks.Add(Node("heading", Inlines(heading.Inline), new JsonObject { ["level"] = Math.Clamp(heading.Level, 1, 6) }));
                        break;
                    case ThematicBreakBlock:
                        blocks.Add(Node("horizontalRule"));
                        break;
                    case QuoteBlock quote when Callout(quote) is { } callout:
                        var content = Blocks(quote, listDepth);
                        content.RemoveAt(0);
                        var calloutAttrs = new JsonObject { ["kind"] = ScribDocCallouts.Kind(callout.Kind) };
                        if (callout.Title.Length > 0) calloutAttrs["title"] = callout.Title;
                        blocks.Add(Node("callout", NonEmpty(content), calloutAttrs));
                        break;
                    case QuoteBlock quote:
                        blocks.Add(Node("blockquote", NonEmpty(Blocks(quote, listDepth))));
                        break;
                    case MathBlock math:
                        blocks.Add(Node("mathBlock", null, new JsonObject { ["latex"] = math.Lines.ToString().Trim() }));
                        break;
                    case FencedCodeBlock fenced:
                        var language = fenced.Info?.Trim();
                        if (language?.ToLowerInvariant() is "dataview" or "dataviewjs" or "query" or "tasks" or "mermaid") Simplified.Add(Simplification.Query);
                        blocks.Add(Code(fenced.Lines.ToString(), string.IsNullOrEmpty(language) ? null : language));
                        break;
                    case CodeBlock code:
                        blocks.Add(Code(code.Lines.ToString(), null));
                        break;
                    case ListBlock list:
                        blocks.AddRange(Lists(list, listDepth));
                        break;
                    case MdTable table:
                        blocks.Add(Table(table, listDepth));
                        break;
                    case HtmlBlock html:
                        Simplified.Add(Simplification.Html);
                        blocks.AddRange(HtmlText(html.Lines.ToString()).Select(line => Node("paragraph", Plain(line))));
                        break;
                    case FootnoteGroup group:
                        _footnotes.AddRange(group.OfType<Footnote>());
                        break;
                    case LinkReferenceDefinitionGroup or BlankLineBlock:
                        break;
                    case ContainerBlock other:
                        blocks.AddRange(Blocks(other, listDepth));
                        break;
                    case LeafBlock leaf when leaf.Lines.Count > 0:
                        blocks.Add(Node("paragraph", Plain(leaf.Lines.ToString())));
                        break;
                }
            }
            return blocks;
        }

        /// <summary>The kind and title of a quote Prepare marked as a callout.</summary>
        private static (string Kind, string Title)? Callout(QuoteBlock quote)
        {
            if (quote.FirstOrDefault() is not ParagraphBlock { Inline: { } inline }) return null;
            var text = new StringBuilder();
            foreach (var literal in inline.FindDescendants<LiteralInline>()) text.Append(literal.Content.ToString());
            var marked = text.ToString();
            if (marked.Length < 2 || marked[0] != CalloutMark || marked[^1] != CalloutMark) return null;
            var parts = marked[1..^1].Split(CalloutSeparator, 2);
            return (parts[0], parts.Length > 1 ? parts[1].Trim() : string.Empty);
        }

        private static JsonObject Code(string text, string? language)
        {
            text = text.TrimEnd('\n');
            return Node("codeBlock", text.Length > 0 ? [Text(text, [])] : null, language is null ? null : new JsonObject { ["language"] = language });
        }

        private static List<JsonObject> NonEmpty(List<JsonObject> blocks)
        {
            if (blocks.Count == 0) blocks.Add(ScribDoc.Paragraph(null));
            return blocks;
        }

        /// <summary>A list, split where it changes between checklist items and plain ones.</summary>
        private IEnumerable<JsonObject> Lists(ListBlock list, int depth)
        {
            var items = list.OfType<ListItemBlock>().Select(item => (Item: item, Task: TaskOf(item))).ToList();
            var start = list.IsOrdered && int.TryParse(list.OrderedStart, out var first) ? first : 1;
            for (var i = 0; i < items.Count;)
            {
                var task = items[i].Task is not null;
                var run = items.Skip(i).TakeWhile(entry => entry.Task is not null == task).ToList();
                var type = task ? "taskList" : list.IsOrdered ? "orderedList" : "bulletList";
                var attrs = new JsonObject();
                if (!task) attrs["listStyle"] = list.IsOrdered ? new[] { "decimal", "lowerAlpha", "lowerRoman" }[depth % 3] : new[] { "disc", "circle", "square" }[depth % 3];
                if (list.IsOrdered && !task) attrs["start"] = start + i;
                var converted = run.Select(entry =>
                {
                    var children = Blocks(entry.Item, depth + 1);
                    if (children.Count == 0 || ScribDoc.Text(children[0]["type"]) != "paragraph") children.Insert(0, ScribDoc.Paragraph(null));
                    return Node(task ? "taskItem" : "listItem", children, task ? new JsonObject { ["checked"] = entry.Task == true } : null);
                }).ToList();
                yield return Node(type, converted, attrs);
                i += run.Count;
            }
        }

        private static bool? TaskOf(ListItemBlock item)
            => item.FirstOrDefault() is ParagraphBlock { Inline.FirstChild: TaskList task } ? task.Checked : null;

        private const double ColumnWidth = 160;

        private JsonObject Table(MdTable table, int depth)
        {
            var columns = Math.Max(1, table.OfType<MdTableRow>().Select(row => row.Count).DefaultIfEmpty(1).Max());
            var rows = new List<JsonObject>();
            foreach (var row in table.OfType<MdTableRow>())
            {
                var cells = new List<JsonObject>();
                for (var c = 0; c < columns; c++)
                {
                    var blocks = c < row.Count && row[c] is MdTableCell cell ? Blocks(cell, depth) : [];
                    var align = c < table.ColumnDefinitions.Count ? table.ColumnDefinitions[c].Alignment : null;
                    if (align is { } aligned)
                        foreach (var block in blocks.Where(b => ScribDoc.Text(b["type"]) == "paragraph"))
                            (block["attrs"] ??= new JsonObject())["textAlign"] = aligned switch { TableColumnAlign.Center => "center", TableColumnAlign.Right => "right", _ => "left" };
                    cells.Add(Node(row.IsHeader ? "tableHeader" : "tableCell", NonEmpty(blocks),
                        new JsonObject { ["colspan"] = 1, ["rowspan"] = 1, ["colwidth"] = new JsonArray(ColumnWidth) }));
                }
                rows.Add(Node("tableRow", cells));
            }
            return Node("table", rows, new JsonObject { ["cellSpacing"] = 2 });
        }

        /// <summary>Properties the note has no place for, as a two-column table at its top.</summary>
        internal JsonObject PropertiesTable(IEnumerable<MarkdownFrontMatter.Property> properties)
        {
            var rows = properties.Select(property =>
            {
                var value = Markdown.Parse(string.Join(", ", property.Values), Pipeline).OfType<ParagraphBlock>().FirstOrDefault();
                var cells = new[]
                {
                    Node("tableCell", [Node("paragraph", Plain(property.Key))], CellAttrs()),
                    Node("tableCell", [Node("paragraph", value is null ? [] : Inlines(value.Inline))], CellAttrs())
                };
                return Node("tableRow", cells);
            }).ToList();
            return Node("table", rows, new JsonObject { ["cellSpacing"] = 2 });
            static JsonObject CellAttrs() => new() { ["colspan"] = 1, ["rowspan"] = 1, ["colwidth"] = new JsonArray(ColumnWidth) };
        }

        /// <summary>Footnotes, numbered under a divider at the end of the note.</summary>
        internal IEnumerable<JsonObject> Footnotes()
        {
            if (_footnotes.Count == 0) yield break;
            Simplified.Add(Simplification.Footnote);
            yield return Node("horizontalRule");
            var items = _footnotes.OrderBy(f => f.Order).Select(footnote =>
            {
                var children = Blocks(footnote, 1);
                if (children.Count == 0 || ScribDoc.Text(children[0]["type"]) != "paragraph") children.Insert(0, ScribDoc.Paragraph(null));
                return Node("listItem", children);
            }).ToList();
            yield return Node("orderedList", items, new JsonObject { ["listStyle"] = "decimal", ["start"] = 1 });
        }

        // ---- inline content ----

        private List<JsonObject> Inlines(ContainerInline? container)
        {
            var output = new List<JsonObject>();
            for (var inline = container?.FirstChild; inline is not null; inline = inline.NextSibling) Inline(inline, output);
            while (output.Count > 0 && ScribDoc.Text(output[^1]["type"]) == "hardBreak") output.RemoveAt(output.Count - 1);
            while (output.Count > 0 && ScribDoc.Text(output[0]["type"]) == "hardBreak") output.RemoveAt(0);
            return Merge(output);
        }

        private void Inline(Inline inline, List<JsonObject> output)
        {
            switch (inline)
            {
                case TaskList:
                    break;
                case WikiLinkInline wiki:
                    WikiLink(wiki, output);
                    break;
                case LiteralInline literal:
                    AddText(literal.Content.ToString(), output);
                    break;
                case CodeInline code:
                    AddText(code.Content, output, code: true);
                    break;
                case MathInline math:
                    if (math.Content.ToString().Trim() is { Length: > 0 } latex) output.Add(Node("mathInline", null, new JsonObject { ["latex"] = latex }));
                    break;
                case LineBreakInline lineBreak:
                    if (lineBreak.IsHard || context.NewLineBreaks) output.Add(Node("hardBreak"));
                    else AddText(" ", output);
                    break;
                case AutolinkInline auto:
                    WithMark(LinkMark(auto.IsEmail ? "mailto:" + auto.Url : auto.Url), () => AddText(auto.Url, output));
                    break;
                case LinkInline link:
                    Link(link, output);
                    break;
                case EmphasisInline emphasis:
                    Emphasis(emphasis, output);
                    break;
                case HtmlEntityInline entity:
                    AddText(entity.Transcoded.ToString(), output);
                    break;
                case HtmlInline html:
                    Html(html.Tag, output);
                    break;
                case FootnoteLink footnote when !footnote.IsBackLink:
                    WithMark(Mark("superscript"), () => AddText(footnote.Footnote.Order.ToString(System.Globalization.CultureInfo.InvariantCulture), output));
                    break;
                case ContainerInline container:
                    for (var child = container.FirstChild; child is not null; child = child.NextSibling) Inline(child, output);
                    break;
            }
        }

        private void Children(ContainerInline container, List<JsonObject> output)
        {
            for (var child = container.FirstChild; child is not null; child = child.NextSibling) Inline(child, output);
        }

        private void Emphasis(EmphasisInline emphasis, List<JsonObject> output)
        {
            var mark = (emphasis.DelimiterChar, emphasis.DelimiterCount) switch
            {
                ('*' or '_', 1) => "italic",
                ('*' or '_', 2) => "bold",
                ('~', 2) => "strike",
                ('=', 2) => "highlight",
                _ => null
            };
            if (mark is null) Children(emphasis, output);
            else WithMark(Mark(mark), () => Children(emphasis, output));
        }

        private void Link(LinkInline link, List<JsonObject> output)
        {
            var url = link.Url ?? string.Empty;
            if (link.IsImage) { Image(link, url, output); return; }
            var label = new List<JsonObject>();
            if (Web(url) is { } web)
            {
                WithMark(LinkMark(web), () => Children(link, label));
                if (label.Count == 0) WithMark(LinkMark(web), () => AddText(url, label));
            }
            else if (Scheme(url) is null && url.Length > 0)
            {
                var (target, heading) = SplitHeading(Decode(url));
                var note = target.Length > 0 ? context.ResolveNote(target) : null;
                if (heading is not null) Simplified.Add(Simplification.HeadingLink);
                if (note is { } id) WithMark(LinkMark(NoteHref(id)), () => Children(link, label));
                else
                {
                    if (target.Length > 0 && !IsFileTarget(target)) BrokenLinks.Add(target);
                    else if (target.Length > 0) Simplified.Add(Simplification.Attachment);
                    Children(link, label);
                }
            }
            else Children(link, label);
            output.AddRange(label);
        }

        private void Image(LinkInline link, string url, List<JsonObject> output)
        {
            var alt = new StringBuilder();
            foreach (var child in link.FindDescendants<LiteralInline>()) alt.Append(child.Content.ToString());
            var (caption, width, height) = SizeSuffix(alt.ToString());
            if (Web(url) is { } web)
            {
                Simplified.Add(Simplification.RemotePicture);
                WithMark(LinkMark(web), () => AddText(caption.Length > 0 ? caption : url, output));
                return;
            }
            if (Scheme(url) is not null || url.Length == 0) { AddText(caption, output); return; }
            Picture(Decode(url), width, height, caption.Length > 0 ? caption : Path.GetFileName(Decode(url)), output);
        }

        private void Picture(string target, double? width, double? height, string fallback, List<JsonObject> output)
        {
            var attrs = context.Picture(target, width, height, out var found);
            if (attrs is not null)
            {
                var image = Node("image", null, attrs);
                if (_marks.FirstOrDefault(m => ScribDoc.Text(m["type"]) == "link") is { } link) image["marks"] = new JsonArray(link.DeepClone());
                output.Add(image);
                return;
            }
            if (found) Simplified.Add(Simplification.UnsupportedPicture);
            else MissingFiles.Add(target);
            AddText(fallback, output);
        }

        private void WikiLink(WikiLinkInline wiki, List<JsonObject> output)
        {
            var (target, heading) = SplitHeading(wiki.Target);
            if (wiki.Embed && IsFileTarget(target))
            {
                if (IsPictureFile(target))
                {
                    var (_, width, height) = SizeSuffix("|" + (wiki.Display ?? string.Empty));
                    Picture(target, width, height, wiki.Display is { Length: > 0 } d && width is null ? d : Path.GetFileName(target), output);
                }
                else { Simplified.Add(Simplification.Attachment); AddText(wiki.Display ?? Path.GetFileName(target), output); }
                return;
            }
            if (wiki.Embed) Simplified.Add(Simplification.EmbeddedNote);
            if (heading is not null) Simplified.Add(Simplification.HeadingLink);
            var text = wiki.Display ?? (heading is null ? target : target.Length == 0 ? heading : target + " > " + heading);
            if (target.Length == 0) { AddText(text, output); return; }
            if (context.ResolveNote(target) is { } id) WithMark(LinkMark(NoteHref(id)), () => AddText(text, output));
            else { BrokenLinks.Add(target); AddText(text, output); }
        }

        private static bool IsFileTarget(string target)
        {
            var extension = Path.GetExtension(target);
            return extension.Length > 1 && !extension.Equals(".md", StringComparison.OrdinalIgnoreCase) && !extension.Contains(' ');
        }

        // ![alt|300](x.png), ![[x.png|300]] and |300x200 set a picture's width (and height).
        private static (string Caption, double? Width, double? Height) SizeSuffix(string alt)
        {
            var bar = alt.LastIndexOf('|');
            if (bar < 0) return (alt, null, null);
            var size = alt[(bar + 1)..].Trim();
            var parts = size.Split('x');
            if (parts.Length is 1 or 2 && double.TryParse(parts[0], System.Globalization.CultureInfo.InvariantCulture, out var width) && width > 0)
            {
                double? height = parts.Length == 2 && double.TryParse(parts[1], System.Globalization.CultureInfo.InvariantCulture, out var h) && h > 0 ? h : null;
                return (alt[..bar].Trim(), width, height);
            }
            return (alt, null, null);
        }

        private static (string Target, string? Heading) SplitHeading(string target)
        {
            var hash = target.IndexOf('#');
            if (hash < 0) return (target.Trim(), null);
            var heading = target[(hash + 1)..].TrimStart('^').Trim();
            return (target[..hash].Trim(), heading.Length > 0 ? heading : null);
        }

        private static string Decode(string url)
        {
            try { return Uri.UnescapeDataString(url.Replace('+', ' ')).Replace('\\', '/'); }
            catch (UriFormatException) { return url; }
        }

        private static string? Scheme(string url)
        {
            var colon = url.IndexOf(':');
            if (colon <= 1) return null;
            var scheme = url[..colon];
            return scheme.All(c => char.IsAsciiLetterOrDigit(c) || c is '+' or '.' or '-') && char.IsAsciiLetter(scheme[0]) ? scheme.ToLowerInvariant() : null;
        }

        private static string? Web(string url)
            => Scheme(url) is "http" or "https" or "mailto" ? url : url.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? "https://" + url : null;

        private static string NoteHref(Guid id) => $"scriblucent-note://{id:D}";

        // Inline HTML: the formatting tags Obsidian notes use; other tags are dropped, their text kept.
        private void Html(string tag, List<JsonObject> output)
        {
            var match = Regex.Match(tag, @"^<(?<close>/)?(?<name>[A-Za-z][A-Za-z0-9]*)(?<attrs>[^>]*)>$");
            if (!match.Success) { Simplified.Add(Simplification.Html); return; }
            var name = match.Groups["name"].Value.ToLowerInvariant();
            var closing = match.Groups["close"].Success;
            if (name == "br") { output.Add(Node("hardBreak")); return; }
            if (name == "img" && !closing)
            {
                var src = Regex.Match(match.Groups["attrs"].Value, "src\\s*=\\s*[\"'](?<src>[^\"']+)[\"']").Groups["src"].Value;
                if (Web(src) is { } web) { Simplified.Add(Simplification.RemotePicture); WithMark(LinkMark(web), () => AddText(web, output)); }
                else if (src.Length > 0) Picture(Decode(src), null, null, Path.GetFileName(src), output);
                return;
            }
            var mark = name switch
            {
                "u" or "ins" => "underline", "mark" => "highlight", "sub" => "subscript", "sup" => "superscript",
                "s" or "del" or "strike" => "strike", "b" or "strong" => "bold", "i" or "em" => "italic", _ => null
            };
            if (mark is null) { if (name is not ("span" or "font" or "div" or "p" or "center")) Simplified.Add(Simplification.Html); return; }
            if (closing)
            {
                var open = _marks.FindLastIndex(m => ScribDoc.Text(m["type"]) == mark);
                if (open >= 0) _marks.RemoveAt(open);
            }
            else _marks.Add(Mark(mark));
        }

        private static IEnumerable<string> HtmlText(string html)
        {
            var text = Regex.Replace(html, "<br\\s*/?>", "\n", RegexOptions.IgnoreCase);
            text = Regex.Replace(text, "</(p|div|li|h[1-6]|tr)>", "\n", RegexOptions.IgnoreCase);
            text = Regex.Replace(text, "<[^>]+>", string.Empty);
            return WebUtility.HtmlDecode(text).Split('\n').Select(line => line.Trim()).Where(line => line.Length > 0);
        }

        private static List<JsonObject> Plain(string text) => text.Length == 0 ? [] : [Text(text, [])];

        // ---- marks and text ----

        private static JsonObject Mark(string type) => new() { ["type"] = type };
        private static JsonObject LinkMark(string href) => new() { ["type"] = "link", ["attrs"] = new JsonObject { ["href"] = href } };

        private void WithMark(JsonObject mark, Action body)
        {
            _marks.Add(mark);
            try { body(); }
            finally { _marks.Remove(mark); }
        }

        /// <summary>Text with the marks around it. Inline code takes no other mark (the editor's
        /// code excludes them), except a link, which keeps the text a link instead.</summary>
        private void AddText(string text, List<JsonObject> output, bool code = false)
        {
            if (text.Length == 0) return;
            List<JsonObject> marks;
            if (code)
            {
                var link = _marks.LastOrDefault(m => ScribDoc.Text(m["type"]) == "link");
                marks = link is not null ? [link] : [Mark("code")];
            }
            else marks = _marks.GroupBy(m => ScribDoc.Text(m["type"])).Select(g => g.Last()).ToList();
            output.Add(Text(text, marks));
        }

        private static JsonObject Text(string text, IReadOnlyList<JsonObject> marks)
        {
            var node = new JsonObject { ["type"] = "text", ["text"] = text };
            if (marks.Count > 0) node["marks"] = new JsonArray(marks.Select(m => (JsonNode?)m.DeepClone()).ToArray());
            return node;
        }

        /// <summary>Neighbouring text with the same marks becomes one text node.</summary>
        private static List<JsonObject> Merge(List<JsonObject> nodes)
        {
            var merged = new List<JsonObject>();
            foreach (var node in nodes)
            {
                if (merged.Count > 0 && ScribDoc.Text(node["type"]) == "text" && ScribDoc.Text(merged[^1]["type"]) == "text"
                    && (node["marks"]?.ToJsonString() ?? "") == (merged[^1]["marks"]?.ToJsonString() ?? ""))
                {
                    merged[^1]["text"] = ScribDoc.Text(merged[^1]["text"]) + ScribDoc.Text(node["text"]);
                    continue;
                }
                merged.Add(node);
            }
            return merged;
        }

        private static JsonObject Node(string type, IEnumerable<JsonObject>? content = null, JsonObject? attrs = null)
        {
            var node = new JsonObject { ["type"] = type };
            if (attrs is { Count: > 0 }) node["attrs"] = attrs;
            var children = content?.ToArray();
            if (children is { Length: > 0 }) node["content"] = new JsonArray(children.Select(c => (JsonNode?)c).ToArray());
            return node;
        }
    }

    // ---- [[wiki links]] and ![[embeds]] ----

    private sealed class WikiLinkInline : LeafInline
    {
        public string Target { get; init; } = string.Empty;
        public string? Display { get; init; }
        public bool Embed { get; init; }
    }

    private sealed class WikiLinkParser : InlineParser
    {
        public WikiLinkParser() => OpeningCharacters = ['[', '!'];

        public override bool Match(InlineProcessor processor, ref StringSlice slice)
        {
            var embed = slice.CurrentChar == '!';
            var open = slice.Start + (embed ? 1 : 0);
            var text = slice.Text;
            if (open + 1 > slice.End || text[open] != '[' || text[open + 1] != '[') return false;
            var start = open + 2;
            var end = text.IndexOf("]]", start, slice.End - start + 1, StringComparison.Ordinal);
            if (end <= start) return false;
            var inner = text[start..end];
            if (inner.Contains('\n') || inner.Contains('[')) return false;
            // In a table the separator is written \| so the table keeps the cell.
            var bar = inner.IndexOf('|');
            var target = (bar < 0 ? inner : inner[..bar]).TrimEnd('\\').Trim();
            var display = bar < 0 ? null : inner[(bar + 1)..].Trim();
            processor.Inline = new WikiLinkInline { Target = target, Display = string.IsNullOrEmpty(display) ? null : display, Embed = embed };
            slice.Start = end + 2;
            return true;
        }
    }
}
