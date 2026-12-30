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

/// <summary>
/// Markdown, as Obsidian and Notion write it, to the web editor's document (<see cref="ScribDoc"/>): headings,
/// emphasis, highlights, lists and checklists, quotes, code, tables, pictures, links between notes
/// and tags. What the editor has no form for is kept in the nearest one it has, and reported.
/// </summary>
internal static partial class MarkdownScribDoc
{
    private static readonly MarkdownPipeline Obsidian = Build(wikiLinks: true), Notion = Build(wikiLinks: false);

    private static MarkdownPipeline Build(bool wikiLinks)
    {
        var builder = new MarkdownPipelineBuilder()
            // Cells first, then their words: read whole, a long table of bold words is past Markdig's limit.
            .UsePipeTables(new PipeTableOptions { UseGfmRules = true })
            .UseTaskLists()
            .UseEmphasisExtras(EmphasisExtraOptions.Strikethrough | EmphasisExtraOptions.Marked)
            .UseFootnotes()
            .UseMathematics()
            .UseAutoLinks();
        // Before the standard link parser: [[ and ![[ are Obsidian's own links.
        if (wikiLinks) builder.InlineParsers.Insert(0, new WikiLinkParser());
        return builder.Build();
    }

    /// <param name="properties">The note's properties, when they are not at the top of its text.</param>
    internal static ImportedText Convert(string markdown, IImportContext context, IReadOnlyList<MarkdownFrontMatter.Property>? properties = null)
    {
        var body = markdown ?? string.Empty;
        var note = new ImportedText();
        var isInNote = MarkdownFrontMatter.IsReadIntoNote;
        if (properties is null) (properties, body) = MarkdownFrontMatter.Split(body);
        else isInNote = key => key.Equals("tags", StringComparison.OrdinalIgnoreCase);
        var writer = new Writer(context, note);
        var blocks = new List<JsonObject>();
        var shown = properties.Where(p => !isInNote(p.Key)).ToList();
        if (shown.Count > 0) { note.Simplified.Add(Simplification.Properties); blocks.AddRange(writer.PropertiesTable(shown)); }
        try
        {
            blocks.AddRange(writer.Blocks(Markdown.Parse(Prepare(body, context.IsObsidian), context.IsObsidian ? Obsidian : Notion), 0));
            blocks.AddRange(writer.Footnotes());
        }
        // Markdig refuses text nested past any sense: it comes as it is written.
        catch (ArgumentException)
        {
            note.Simplified.Add(Simplification.Html);
            blocks.AddRange(body.Split('\n').Select(line => ScribDoc.Paragraph(line.TrimEnd('\r'))));
        }
        if (blocks.Count == 0) blocks.Add(ScribDoc.Paragraph(null));
        note.Doc = ScribDoc.Doc(blocks.ToArray());
        note.Created = MarkdownFrontMatter.Created(properties);
        note.Modified = MarkdownFrontMatter.Modified(properties);
        note.Tags.AddRange((context.IsObsidian ? MarkdownFrontMatter.Tags(properties).Concat(InlineTags(note.Doc)) : MarkdownFrontMatter.TagNames(properties))
            .Distinct(StringComparer.OrdinalIgnoreCase));
        return note;
    }

    // ---- Obsidian syntax Markdig does not know, rewritten line by line outside code ----

    [GeneratedRegex(@"^(?<prefix>[ \t]*(?:>[ \t]?)+)\[!(?<kind>[A-Za-z][\w-]*)\](?<fold>[+-]?)[ \t]*(?<title>.*)$")]
    private static partial Regex CalloutLine();
    [GeneratedRegex(@"(?<=\S)[ \t]+\^(?<place>[A-Za-z0-9-]+)[ \t]*$")]
    private static partial Regex BlockReference();
    [GeneratedRegex(@"^[ \t]*\^(?<place>[A-Za-z0-9-]+)[ \t]*$")]
    private static partial Regex BlockReferenceLine();
    [GeneratedRegex(@"^[ \t]{0,3}(?:>[ \t]?)*[ \t]*(?<fence>`{3,}|~{3,})")]
    private static partial Regex Fence();
    // Any mark in the brackets is a checked task in Obsidian: - [-], - [?].
    [GeneratedRegex(@"^(?<item>[ \t]*(?:>[ \t]?)*(?:[-*+]|\d+[.)])[ \t]+)\[[^\s\]]\](?=[ \t])")]
    private static partial Regex MarkedTask();

    // Private-use characters no note contains: a callout's kind and title, and a place links
    // open, through Markdig.
    private const char CalloutMark = '\uE000', Separator = '\uE001', PlaceMark = '\uE002';

    /// <summary>Callouts and places are marked for Blocks; comments go, and a footnote written where
    /// it stands goes to the end.</summary>
    private static string Prepare(string body, bool isObsidian)
    {
        var output = new StringBuilder(body.Length);
        var footnotes = new List<string>();
        string? fence = null;
        var comment = false;
        var lines = body.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var lastComment = Array.FindLastIndex(lines, line => line.Contains("%%", StringComparison.Ordinal));
        for (var at = 0; at < lines.Length; at++)
        {
            var line = lines[at];
            var fenceMatch = Fence().Match(line);
            if (fence is not null)
            {
                if (fenceMatch.Success && fenceMatch.Groups["fence"].Value.StartsWith(fence, StringComparison.Ordinal)) fence = null;
                output.Append(line).Append('\n');
                continue;
            }
            if (!comment && fenceMatch.Success) { fence = fenceMatch.Groups["fence"].Value[..3]; output.Append(line).Append('\n'); continue; }
            if (isObsidian)
            {
                line = StripComments(line, ref comment, closesLater: lastComment > at);
                // On a line of its own it names the block above.
                if (BlockReferenceLine().Match(line) is { Success: true } alone)
                { output.Append('\n').Append(PlaceMark).Append(alone.Groups["place"].Value).Append(PlaceMark).Append("\n\n"); continue; }
                line = BlockReference().Replace(line, match => PlaceMark + match.Groups["place"].Value + PlaceMark);
                line = MarkedTask().Replace(line, "${item}[x]");
                line = InlineFootnotes(line, footnotes);
            }
            var callout = CalloutLine().Match(line);
            if (callout.Success)
            {
                // A line of its own that marks the quote as a callout (read back in Blocks).
                var prefix = callout.Groups["prefix"].Value;
                output.Append(prefix).Append(CalloutMark).Append(callout.Groups["kind"].Value).Append(Separator).Append(callout.Groups["fold"].Value).Append(CalloutMark)
                    .Append(callout.Groups["title"].Value.Trim()).Append('\n').Append(prefix.TrimEnd()).Append('\n');
                continue;
            }
            output.Append(line).Append('\n');
        }
        for (var i = 0; i < footnotes.Count; i++) output.Append("\n[^inline-").Append(i + 1).Append("]: ").Append(footnotes[i]).Append('\n');
        return output.ToString();
    }

    // "Text^[a note]" holds its footnote where it stands; not inside `code` or $formulas$.
    private static string InlineFootnotes(string line, List<string> footnotes)
    {
        if (!line.Contains("^[", StringComparison.Ordinal)) return line;
        var result = new StringBuilder();
        for (var i = 0; i < line.Length; i++)
        {
            if (line[i] is '`' or '$' && line.IndexOf(line[i], i + 1) is > 0 and var close) { result.Append(line, i, close - i + 1); i = close; continue; }
            if (line[i] == '^' && i + 1 < line.Length && line[i + 1] == '[')
            {
                var (end, open) = (i + 1, 0);
                for (; end < line.Length; end++) if (line[end] == '[') open++; else if (line[end] == ']' && --open == 0) break;
                if (end < line.Length && end > i + 2)
                {
                    footnotes.Add(line[(i + 2)..end]);
                    result.Append("[^inline-").Append(footnotes.Count).Append(']');
                    i = end;
                    continue;
                }
            }
            result.Append(line[i]);
        }
        return result.ToString();
    }

    // %% comments %% are hidden in Obsidian. They run over several lines only when they begin one, and
    // `%%` in code is code. One that never closes stays as text: nothing written may go missing.
    private static string StripComments(string line, ref bool comment, bool closesLater)
    {
        if (!comment && !line.Contains("%%", StringComparison.Ordinal)) return line;
        var result = new StringBuilder();
        var i = 0;
        while (i < line.Length)
        {
            var mark = line.IndexOf("%%", i, StringComparison.Ordinal);
            if (comment)
            {
                if (mark < 0) break;
                comment = false;
                i = mark + 2;
                continue;
            }
            var code = line.IndexOf('`', i);
            if (code >= 0 && code < mark)
            {
                var ticks = code;
                while (ticks < line.Length && line[ticks] == '`') ticks++;
                var close = line.IndexOf(line[code..ticks], ticks, StringComparison.Ordinal);
                var end = close < 0 ? ticks : close + ticks - code;
                result.Append(line, i, end - i);
                i = end;
                continue;
            }
            var opens = mark >= 0 && (line.IndexOf("%%", mark + 2, StringComparison.Ordinal) >= 0 || closesLater && line.AsSpan(0, mark).Trim(" \t>").IsEmpty);
            result.Append(line, i, (opens ? mark : line.Length) - i);
            if (!opens) break;
            comment = true;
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

    [GeneratedRegex(@"</?details\b", RegexOptions.IgnoreCase)]
    private static partial Regex SectionTags();
    [GeneratedRegex("\uE002(?<place>[A-Za-z0-9-]+)\uE002")]
    private static partial Regex PlaceName();

    /// <summary>The kind <see cref="NotionExport"/> writes for a callout: Notion's have none.</summary>
    internal const string NotionKind = "notion";

    /// <summary>A database's rows, the first of them its header, as a table. A row's own page is
    /// linked from its first column.</summary>
    internal static ImportedText Table(IReadOnlyList<List<string>> rows, IImportContext context, Func<string, Guid?> pageOf)
    {
        var note = new ImportedText();
        var writer = new Writer(context, note);
        note.Doc = ScribDoc.Doc([.. writer.Rows(rows, pageOf)]);
        return note;
    }

    // ---- the document ----

    private sealed class Writer(IImportContext context, ImportedText note) : ScribDocWriter(context, note)
    {
        /// <summary>In the order their numbers were met.</summary>
        private readonly OrderedDictionary<Footnote, Guid> _footnoteIds = [];
        private bool _inFootnotes;
        /// <summary>The ^place written in the text being read.</summary>
        private string? _place;

        internal List<JsonObject> Blocks(IList<Block> source, int listDepth)
        {
            var blocks = new List<JsonObject>();
            for (var i = 0; i < source.Count; i++)
            {
                var block = source[i];
                switch (block)
                {
                    case ParagraphBlock paragraph:
                        var text = Inlines(paragraph.Inline);
                        // A ^place alone names the block above it.
                        if (text.Count > 0 || _place is null || HasStanding) blocks.AddRange(Placed(TextBlock("paragraph", text)));
                        else if (blocks.Count > 0) Placed([blocks[^1]]);
                        break;
                    case HeadingBlock heading:
                        var title = Inlines(heading.Inline);
                        _place = TextOf(title);
                        blocks.AddRange(Placed(TextBlock("heading", title, new JsonObject { ["level"] = Math.Clamp(heading.Level, 1, 6) })));
                        break;
                    case ThematicBreakBlock:
                        blocks.Add(Node("horizontalRule"));
                        break;
                    case QuoteBlock quote when IsCallout(quote):
                        var callout = Callout(quote);
                        var shownInTitle = TakeStanding();
                        var content = Blocks([.. quote.Skip(1)], listDepth);
                        content.InsertRange(0, shownInTitle);
                        if (callout.Kind == NotionKind) { blocks.Add(NotionCallout(TakeIcon(content), null, content)); break; }
                        var kind = new JsonObject { ["kind"] = ScribDocCallouts.Kind(callout.Kind) };
                        if (callout.Fold.Length == 0 && TextOf(callout.Title).Trim() is { Length: > 0 } words) kind["title"] = words;
                        // A box's title is only words.
                        if (callout.Fold.Length == 0 && callout.Title.Where(node => ScribDoc.Text(node["type"]) is "image" or "mathInline" or "footnoteRef").ToList() is { Count: > 0 } others)
                            content.Insert(0, Node("paragraph", others));
                        var box = Node("callout", NonEmpty(content), kind);
                        // One that folds is a section that opens on it.
                        blocks.Add(callout.Fold.Length == 0 ? box
                            : Toggle(callout.Title.Count > 0 ? callout.Title : Plain(ScribDocCallouts.Title(null, callout.Kind)), [box], 0, closed: callout.Fold == "-"));
                        break;
                    case QuoteBlock quote:
                        blocks.Add(Node("blockquote", NonEmpty(Blocks(quote, listDepth))));
                        break;
                    case MathBlock math:
                        blocks.Add(Node("mathBlock", null, new JsonObject { ["latex"] = math.Lines.ToString().Trim() }));
                        break;
                    case FencedCodeBlock fenced:
                        var language = fenced.Info?.Trim();
                        if (language?.ToLowerInvariant() is "dataview" or "dataviewjs" or "query" or "tasks" or "mermaid") Note.Simplified.Add(Simplification.Query);
                        blocks.Add(Code(fenced.Lines.ToString(), string.IsNullOrEmpty(language) ? null : language));
                        break;
                    case CodeBlock code:
                        blocks.Add(Code(code.Lines.ToString(), null));
                        break;
                    case ListBlock list:
                        blocks.AddRange(Lists(list, listDepth));
                        break;
                    case MdTable table:
                        blocks.AddRange(Table(table, listDepth));
                        break;
                    case HtmlBlock html when SectionEnd(source, i) is { } end:
                        blocks.Add(Section(html.Lines.ToString(), [.. source.Skip(i + 1).Take(end - i - 1)], listDepth));
                        i = end;
                        break;
                    case HtmlBlock html:
                        blocks.AddRange(new HtmlScribDoc(Context, Note).Blocks(html.Lines.ToString()));
                        break;
                    // Its words are written once the text's numbers are known.
                    case FootnoteGroup or LinkReferenceDefinitionGroup or BlankLineBlock:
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

        private List<JsonObject> Placed(List<JsonObject> blocks)
        {
            if (_place is { } place && Context.NoteId is { } own) Place(blocks[0], Context.Place(own, place));
            _place = null;
            return blocks;
        }

        /// <summary>Where a section written as HTML with Markdown inside ends: at its own closing tag.</summary>
        private static int? SectionEnd(IList<Block> list, int start)
        {
            var open = 0;
            for (var i = start; i < list.Count; i++)
            {
                if (list[i] is not HtmlBlock html) continue;
                var text = html.Lines.ToString();
                if (i == start && !text.TrimStart().StartsWith("<details", StringComparison.OrdinalIgnoreCase)) return null;
                open += SectionTags().Matches(text).Sum(tag => tag.Value[1] == '/' ? -1 : 1);
                if (open <= 0) return i > start ? i : null;
            }
            return null;
        }

        private JsonObject Section(string opening, IList<Block> inside, int listDepth)
        {
            var html = new HtmlScribDoc(Context, Note);
            var details = HtmlScribDoc.Read(opening).QuerySelector("details")!;
            var (title, level) = html.SectionTitle(details);
            var body = html.Blocks(details.ChildNodes.Where(child => child is not AngleSharp.Dom.IElement { LocalName: "summary" }));
            body.AddRange(Blocks(inside, listDepth));
            return Toggle(title, body, level, closed: !details.HasAttribute("open"));
        }

        /// <summary>The kind and title of a quote Prepare marked as a callout, and how it folds.</summary>
        private (string Kind, string Fold, List<JsonObject> Title) Callout(QuoteBlock quote)
        {
            var title = Inlines(((ParagraphBlock)quote[0]).Inline);
            var marked = ScribDoc.Text(title[0]["text"])!;
            var end = marked.IndexOf(CalloutMark, 1);
            var parts = marked[1..end].Split(Separator);
            if (marked[(end + 1)..].TrimStart() is { Length: > 0 } rest) title[0]["text"] = rest; else title.RemoveAt(0);
            return (parts[0], parts[1], title);
        }

        private static bool IsCallout(QuoteBlock quote)
            => quote.FirstOrDefault() is ParagraphBlock { Inline.FirstChild: LiteralInline first } && first.Content.ToString().StartsWith(CalloutMark);

        /// <summary>The emoji a callout from Notion begins with, taken from its text.</summary>
        private static string? TakeIcon(List<JsonObject> blocks)
        {
            if (blocks.Count == 0 || blocks[0]["content"] is not JsonArray { Count: > 0 } line || ScribDoc.Text(line[0]!["text"]) is not { Length: > 0 } text) return null;
            var icon = System.Globalization.StringInfo.GetNextTextElement(text);
            if (!icon.EnumerateRunes().Any(rune => Rune.GetUnicodeCategory(rune) == System.Globalization.UnicodeCategory.OtherSymbol)) return null;
            if (text[icon.Length..].TrimStart() is { Length: > 0 } rest) line[0]!["text"] = rest; else line.RemoveAt(0);
            while (line.Count > 0 && (ScribDoc.Text(line[0]!["type"]) == "hardBreak" || string.IsNullOrWhiteSpace(ScribDoc.Text(line[0]!["text"]) ?? "x"))) line.RemoveAt(0);
            if (line.Count == 0) blocks.RemoveAt(0);
            return icon;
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
                var converted = run.Select(entry =>
                    Node(task ? "taskItem" : "listItem", ItemBlocks(Blocks(entry.Item, depth + 1)), task ? new JsonObject { ["checked"] = entry.Task == true } : null)).ToList();
                yield return Node(type, converted, task ? null : ListAttributes(list.IsOrdered, depth, start + i));
                i += run.Count;
            }
        }

        private static bool? TaskOf(ListItemBlock item)
            => item.FirstOrDefault() is ParagraphBlock { Inline.FirstChild: TaskList task } ? task.Checked : null;

        private IEnumerable<JsonObject> Table(MdTable table, int depth)
        {
            var rows = new List<List<JsonObject>>();
            foreach (var row in table.OfType<MdTableRow>())
            {
                var cells = new List<JsonObject>();
                for (var c = 0; c < row.Count; c++)
                {
                    var blocks = row[c] is MdTableCell cell ? Blocks(cell, depth) : [];
                    if ((c < table.ColumnDefinitions.Count ? table.ColumnDefinitions[c].Alignment : null) is { } aligned)
                        foreach (var block in blocks.Where(b => ScribDoc.Text(b["type"]) == "paragraph"))
                            (block["attrs"] ??= new JsonObject())["textAlign"] = aligned switch { TableColumnAlign.Center => "center", TableColumnAlign.Right => "right", _ => "left" };
                    cells.Add(Cell(blocks, row.IsHeader));
                }
                rows.Add(cells);
            }
            return Tables(rows);
        }

        /// <summary>Properties the note has no place for, as a two-column table at its top.</summary>
        internal IEnumerable<JsonObject> PropertiesTable(IEnumerable<MarkdownFrontMatter.Property> properties)
            => Tables([.. properties.Select(property => new List<JsonObject> { Cell(TextBlock("paragraph", Plain(property.Key))), TextCell(string.Join(", ", property.Values)) })]);

        /// <summary>A cell of one line of Markdown.</summary>
        internal JsonObject TextCell(string markdown, bool header = false)
        {
            try { return Cell(TextBlock("paragraph", Inlines(Markdown.Parse(markdown, Context.IsObsidian ? Obsidian : Notion).OfType<ParagraphBlock>().FirstOrDefault()?.Inline)), header); }
            // Nested past any sense, as in Convert.
            catch (ArgumentException) { return Cell(TextBlock("paragraph", Plain(markdown)), header); }
        }

        /// <summary>The words of the footnotes the text has numbers for, in the numbers' order.</summary>
        internal IEnumerable<JsonObject> Footnotes()
        {
            // Words can hold numbers of their own, and a note's have none.
            var numbers = _footnoteIds.ToList();
            if (numbers.Count == 0) yield break;
            _inFootnotes = true;
            yield return Node("footnotes", numbers.Select(number => Node("footnote", Blocks(number.Key, 1) is { Count: > 0 } words ? words : [ScribDoc.Paragraph(null)],
                new JsonObject { ["id"] = number.Value.ToString() })).ToList());
        }

        internal IEnumerable<JsonObject> Rows(IReadOnlyList<List<string>> rows, Func<string, Guid?> pageOf)
        {
            var tables = Tables([.. rows.Select((row, r) => row.Select((value, c) =>
            {
                var text = new List<JsonObject>();
                WithMark(r > 0 && c == 0 && pageOf(value) is { } page ? LinkMark(NoteHref(page)) : null, () => AddText(value.Trim(), text));
                return Cell(TextBlock("paragraph", text), r == 0);
            }).ToList())]).ToList();
            return NonEmpty(tables);
        }

        // ---- inline content ----

        private List<JsonObject> Inlines(ContainerInline? container)
        {
            var output = new List<JsonObject>();
            for (var inline = container?.FirstChild; inline is not null; inline = inline.NextSibling) Inline(inline, output);
            // The space between a checkbox and its text belongs to neither.
            if (container?.FirstChild is TaskList && output.Count > 0 && ScribDoc.Text(output[0]["text"]) is { } first)
                if (first.TrimStart() is { Length: > 0 } rest) output[0]["text"] = rest; else output.RemoveAt(0);
            return Tidy(output);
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
                    var written = literal.Content.ToString();
                    if (written.Contains(PlaceMark))
                        written = PlaceName().Replace(written, match => { _place = "^" + match.Groups["place"].Value; return string.Empty; });
                    AddText(written, output);
                    break;
                case CodeInline code:
                    AddText(code.Content, output, code: true);
                    break;
                case MathInline math:
                    if (math.Content.ToString().Trim() is { Length: > 0 } latex) output.Add(Node("mathInline", null, new JsonObject { ["latex"] = latex }));
                    break;
                case LineBreakInline lineBreak:
                    if (lineBreak.IsHard || Context.NewLineBreaks) output.Add(Node("hardBreak"));
                    else AddText(" ", output);
                    break;
                case AutolinkInline auto:
                    WithMark(LinkMark(auto.IsEmail ? "mailto:" + auto.Url : auto.Url), () => AddText(auto.Url, output));
                    break;
                case LinkInline link:
                    if (link.IsImage) Image(link, output);
                    else Link(link.Url ?? string.Empty, output, into => Children(link, into));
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
                    if (_inFootnotes) break;
                    if (!_footnoteIds.TryGetValue(footnote.Footnote, out var id)) _footnoteIds.Add(footnote.Footnote, id = Guid.NewGuid());
                    output.Add(Node("footnoteRef", null, new JsonObject { ["id"] = id.ToString() }));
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
            var color = mark == "highlight" ? HighlightColor(emphasis) : null;
            WithMark(mark is null ? null : color is null ? Mark(mark) : ColorMark(mark, color), () => Children(emphasis, output));
        }

        private static readonly (string Mark, string Color)[] HighlightColors =
            [("🔴", "239, 68, 68"), ("🟠", "249, 115, 22"), ("🟡", "250, 204, 21"), ("🟢", "34, 197, 94"), ("🔵", "59, 130, 246"), ("🟣", "168, 85, 247")];

        // ==🔴text== names the highlight's colour; the mark itself is not shown.
        private static string? HighlightColor(EmphasisInline highlight)
        {
            if (highlight.FirstChild is not LiteralInline literal) return null;
            var text = literal.Content.ToString();
            foreach (var (mark, color) in HighlightColors)
                if (text.StartsWith(mark, StringComparison.Ordinal))
                {
                    literal.Content = new StringSlice(text[mark.Length..].TrimStart('\uFE0F'));
                    return $"rgba({color}, 0.3)";
                }
            return null;
        }

        private void Image(LinkInline link, List<JsonObject> output)
        {
            var alt = new StringBuilder();
            foreach (var child in link.FindDescendants<LiteralInline>()) alt.Append(child.Content.ToString());
            var (caption, width, height) = SizeSuffix(alt.ToString());
            var url = link.Url ?? string.Empty;
            if (Scheme(url) is null && IsFile(SplitPlace(url).Target) && !IsPicture(Decode(SplitPlace(url).Target))) File(Decode(SplitPlace(url).Target), output);
            else Picture(url, width, height, caption, output);
        }

        private void WikiLink(WikiLinkInline wiki, List<JsonObject> output)
        {
            var (target, place) = SplitPlace(wiki.Target);
            if (wiki.Embed && IsPicture(target))
            {
                var (_, width, height) = SizeSuffix("|" + (wiki.Display ?? string.Empty));
                PictureInside(target, width, height, wiki.Display is { Length: > 0 } d && width is null ? d : string.Empty, output);
                return;
            }
            if (wiki.Embed && IsFile(target) && Context.ResolveNote(target) is null) { File(target, output); return; }
            if (wiki.Embed && (target.Length > 0 ? Context.ResolveNote(target) : Context.NoteId) is { } shown && shown != Guid.Empty)
            {
                var block = place is null ? null : Context.Place(shown, place);
                OnItsOwn(Node(ScribDocEmbeds.Type, null, new JsonObject
                {
                    ["note"] = shown.ToString(), ["title"] = target[(target.LastIndexOf('/') + 1)..], ["block"] = block?.ToString(),
                    // A place not found is said to be missing, by its name.
                    ["heading"] = block is null ? place : null
                }));
                return;
            }
            var text = wiki.Display ?? (place is null || place.StartsWith('^') && target.Length > 0 ? target : target.Length == 0 ? place : target + " > " + place);
            LinkInside(wiki.Target, output, into => AddText(text, into));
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

        // Inline HTML: the formatting tags Obsidian notes use; other tags are dropped, their text kept.
        private void Html(string tag, List<JsonObject> output)
        {
            var match = Regex.Match(tag, @"^<(?<close>/)?(?<name>[A-Za-z][A-Za-z0-9]*)(?<attrs>[^>]*)>$");
            if (!match.Success) { Note.Simplified.Add(Simplification.Html); return; }
            var name = match.Groups["name"].Value.ToLowerInvariant();
            var closing = match.Groups["close"].Success;
            if (name == "br") { output.Add(Node("hardBreak")); return; }
            if (name == "img" && !closing)
            {
                var src = Regex.Match(match.Groups["attrs"].Value, "src\\s*=\\s*[\"'](?<src>[^\"']+)[\"']").Groups["src"].Value;
                if (src.Length > 0) Picture(src, null, null, string.Empty, output);
                return;
            }
            var mark = name switch
            {
                "u" or "ins" => "underline", "mark" => "highlight", "sub" => "subscript", "sup" => "superscript",
                "s" or "del" or "strike" => "strike", "b" or "strong" => "bold", "i" or "em" => "italic", _ => null
            };
            if (mark is null) { if (name is not ("span" or "font" or "div" or "p" or "center")) Note.Simplified.Add(Simplification.Html); return; }
            if (closing)
            {
                var open = Marks.FindLastIndex(m => ScribDoc.Text(m["type"]) == mark);
                if (open >= 0) Marks.RemoveAt(open);
            }
            else Marks.Add(Mark(mark));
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
