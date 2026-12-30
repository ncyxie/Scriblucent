using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using AngleSharp.Dom;
using AngleSharp.Html.Dom;
using AngleSharp.Html.Parser;
using Scriblucent.Services.WebEditor;

namespace Scriblucent.Services.Import;

/// <summary>
/// HTML to the web editor's blocks: the pages Notion exports, and the HTML a Markdown note holds.
/// </summary>
internal sealed partial class HtmlScribDoc(IImportContext context, ImportedText note, Func<Guid, bool>? isPlace = null) : ScribDocWriter(context, note)
{
    internal static IHtmlDocument Read(string html) => new HtmlParser().ParseDocument(html);

    internal List<JsonObject> Blocks(string html) => Blocks(Read(html).Body!.ChildNodes, 0);

    internal List<JsonObject> Blocks(IEnumerable<INode> nodes, int depth = 0)
    {
        var blocks = new List<JsonObject>();
        var line = new List<JsonObject>();
        void EndLine()
        {
            var text = Trimmed(line);
            line = [];
            if (text.Count > 0 || HasStanding) blocks.AddRange(TextBlock("paragraph", text));
        }
        foreach (var node in nodes)
        {
            if (node is IElement element && IsBlock(element)) { EndLine(); Join(blocks, Block(element, depth)); }
            else Inline(node, line);
        }
        EndLine();
        return blocks;
    }

    // Notion writes each item as a list of its own: neighbours go on as one list.
    private static void Join(List<JsonObject> blocks, IEnumerable<JsonObject> more)
    {
        foreach (var block in more)
        {
            var type = ScribDoc.Text(block["type"]);
            if (blocks.Count > 0 && type is "bulletList" or "orderedList" or "taskList" && ScribDoc.Text(blocks[^1]["type"]) == type
                && blocks[^1]["content"] is JsonArray items
                && (type != "orderedList" || ScribDoc.Integer(block["attrs"]?["start"]) == ScribDoc.Integer(blocks[^1]["attrs"]?["start"]) + items.Count))
                foreach (var item in ((JsonArray)block["content"]!).ToList()) { item!.Parent!.AsArray().Remove(item); items.Add(item); }
            else blocks.Add(block);
        }
    }

    private static bool IsBlock(IElement element) => element.LocalName switch
    {
        "address" or "article" or "aside" or "blockquote" or "center" or "dd" or "details" or "dl" or "dt" or "fieldset" or "figcaption" or "figure" or "footer"
            or "form" or "h1" or "h2" or "h3" or "h4" or "h5" or "h6" or "header" or "hr" or "li" or "main" or "nav" or "ol" or "p" or "pre" or "section"
            or "table" or "ul" => true,
        "div" => !element.ClassList.Contains("checkbox"),
        _ => false
    };

    private IEnumerable<JsonObject> Block(IElement element, int depth)
    {
        List<JsonObject> blocks = [];
        WithMark(ColorOf(element), () => blocks = Uncolored(element, depth));
        if (blocks.Count > 0 && isPlace is not null && Guid.TryParse(element.Id, out var id) && isPlace(id)) Place(blocks[0], id);
        return blocks;
    }

    private List<JsonObject> Uncolored(IElement element, int depth)
    {
        switch (element.LocalName)
        {
            case "p": return TextBlock("paragraph", Text(element));
            case "h1" or "h2" or "h3" or "h4" or "h5" or "h6":
                return TextBlock("heading", Text(element), new JsonObject { ["level"] = element.LocalName[1] - '0' });
            case "hr": return [Node("horizontalRule")];
            case "ul" or "ol": return List(element, depth);
            case "table": return [.. Table((IHtmlTableElement)element, depth)];
            case "blockquote": return [Node("blockquote", NonEmpty(Blocks(element.ChildNodes, depth)))];
            case "details": return [Section(element, depth)];
            case "pre":
                var code = element.QuerySelector("code") ?? element;
                var language = code.ClassList.FirstOrDefault(name => name.StartsWith("language-", StringComparison.Ordinal))?["language-".Length..].ToLowerInvariant();
                return [Code(code.TextContent, language == "plain" ? null : language)];
            case "nav" when element.ClassList.Contains("table_of_contents"): return [];
            // Since 2025 an <aside>.
            case "figure" or "aside" when element.ClassList.Contains("callout"):
                var icon = element.QuerySelector(".icon");
                return [NotionCallout(icon?.GetAttribute("data-emoji") ?? icon?.TextContent.Trim(), CalloutTint(element), Blocks(element.LastElementChild?.ChildNodes ?? element.ChildNodes, depth))];
            case "figure" when element.ClassList.Contains("equation") && Formula(element) is { } formula:
                return [Node("mathBlock", null, new JsonObject { ["latex"] = formula })];
            case "figure" when element.QuerySelector("a.bookmark") is { } bookmark:
                var line = new List<JsonObject>();
                Link(bookmark.GetAttribute("href") ?? "", line, output => AddText(bookmark.QuerySelector(".bookmark-title")?.TextContent.Trim() ?? "", output));
                return TextBlock("paragraph", line);
            case "div" when element.ClassList.Contains("column-list") && element.Children.Length is >= 2 and <= 6:
                return [Node("columns", element.Children.Select(column => Node("column", NonEmpty(Blocks(column.ChildNodes, depth)))),
                    new JsonObject { ["weights"] = new JsonArray([.. element.Children.Select(column => (JsonNode)(Style(column, "width") ?? 100d / element.Children.Length))]) })];
            default: return Blocks(element.ChildNodes, depth);
        }
    }

    internal List<JsonObject> Text(IElement element)
    {
        var text = new List<JsonObject>();
        foreach (var child in element.ChildNodes) Inline(child, text);
        return Trimmed(text);
    }

    private List<JsonObject> Trimmed(List<JsonObject> text)
    {
        text = Tidy(text);
        Trim(0, value => value.TrimStart(' '));
        Trim(text.Count - 1, value => value.TrimEnd(' '));
        return text;
        void Trim(int at, Func<string, string> trim)
        {
            if (at < 0 || at >= text.Count || ScribDoc.Text(text[at]["text"]) is not { } value) return;
            if (trim(value) is { Length: > 0 } rest) text[at]["text"] = rest; else text.RemoveAt(at);
        }
    }

    // ---- lists, sections and tables ----

    private List<JsonObject> List(IElement list, int depth)
    {
        var items = list.Children.Where(child => child.LocalName == "li").ToList();
        // Notion's toggles are a list's items; ours stand on their own.
        if (list.ClassList.Contains("toggle")) return [.. items.SelectMany(item => Blocks(item.ChildNodes, depth))];
        var ordered = list.LocalName == "ol";
        var start = ordered && int.TryParse(list.GetAttribute("start"), out var first) ? first : 1;
        var lists = new List<JsonObject>();
        for (var i = 0; i < items.Count;)
        {
            var task = IsTask(items[i]);
            var run = items.Skip(i).TakeWhile(item => IsTask(item) == task).ToList();
            lists.Add(Node(task ? "taskList" : ordered ? "orderedList" : "bulletList", run.Select(item =>
            {
                var box = Checkbox(item);
                var blocks = ItemBlocks(Blocks(item.ChildNodes.Where(child => child != box), depth + 1));
                return Node(task ? "taskItem" : "listItem", blocks, task ? new JsonObject { ["checked"] = box is not null && IsChecked(box) } : null);
            }).ToList(), task ? null : ListAttributes(ordered, depth, start + i)));
            i += run.Count;
        }
        return lists;
    }

    private static bool IsTask(IElement item) => Checkbox(item) is not null || item.ParentElement?.ClassList.Contains("to-do-list") == true;
    private static IElement? Checkbox(IElement item) => item.Children.FirstOrDefault(IsCheckbox);
    private static bool IsCheckbox(IElement element) => element.LocalName == "div" && element.ClassList.Contains("checkbox") || element is IHtmlInputElement { Type: "checkbox" };
    private static bool IsChecked(IElement box) => box.ClassList.Contains("checkbox-on") || box.HasAttribute("checked");

    private JsonObject Section(IElement details, int depth)
    {
        var (title, level) = SectionTitle(details);
        return Toggle(title, Blocks(details.ChildNodes.Where(child => child is not IElement { LocalName: "summary" }), depth), level, closed: !details.HasAttribute("open"));
    }

    /// <summary>A section's title, and the heading level Notion gives by its size.</summary>
    internal (List<JsonObject> Title, int Level) SectionTitle(IElement details)
        => details.Children.FirstOrDefault(child => child.LocalName == "summary") is not { } summary ? ([], 0)
            : (Text(summary), Style(summary, "font-size") switch { 1.875 => 1, 1.5 => 2, 1.25 => 3, _ => 0 });

    private IEnumerable<JsonObject> Table(IHtmlTableElement table, int depth)
    {
        var rows = new List<List<JsonObject>>();
        // Joined cells keep their place: the first holds the text, the others are empty.
        var below = new Dictionary<int, int>();
        foreach (var row in table.Rows)
        {
            var cells = new List<JsonObject>();
            void SkipTaken() { while (below.GetValueOrDefault(cells.Count) > 0) { below[cells.Count]--; cells.Add(Cell([])); } }
            foreach (var cell in row.Cells)
            {
                SkipTaken();
                var (across, down) = (Math.Clamp(cell.ColumnSpan, 1, 100), Math.Clamp(cell.RowSpan, 1, 1000));
                for (var i = 0; i < across; i++)
                {
                    below[cells.Count] = down - 1;
                    cells.Add(Cell(i == 0 ? Blocks(cell.ChildNodes, depth) : [], cell.LocalName == "th"));
                }
            }
            SkipTaken();
            rows.Add(cells);
        }
        return Tables(rows);
    }

    // ---- text ----

    private void Inline(INode node, List<JsonObject> output)
    {
        if (node is IText text) { AddText(Spaces().Replace(text.Data, " "), output); return; }
        if (node is not IElement element) return;
        void Inside(List<JsonObject> into) { foreach (var child in element.ChildNodes) Inline(child, into); }
        switch (element.LocalName)
        {
            case "script" or "style" or "svg" or "template" or "link" or "meta" or "title": return;
            case "br": output.Add(Node("hardBreak")); return;
            case "code": AddText(element.TextContent, output, code: true); return;
            case "img":
                if (element.ClassList.Contains("icon") || element.ClassList.Contains("user-icon")) return;
                var source = element.GetAttribute("src") ?? "";
                Picture(source, Style(element, "width") ?? (double.TryParse(element.GetAttribute("width"), CultureInfo.InvariantCulture, out var wide) && wide > 0 ? wide : null),
                    null, element.GetAttribute("alt") ?? "", output);
                return;
            // A picture that opens itself is only the picture.
            case "a" when element.QuerySelector("img") is { } picture && Web(element.GetAttribute("href") ?? "") is null: Inline(picture, output); return;
            // Notion links a number or an address to itself, as it is written.
            case "a" when Phone().IsMatch(element.GetAttribute("href") ?? ""): Inside(output); return;
            case "a" when Email().IsMatch(element.GetAttribute("href") ?? ""): Link("mailto:" + element.GetAttribute("href"), output, Inside); return;
            case "a" when element.HasAttribute("href"): Link(element.GetAttribute("href")!, output, Inside); return;
            // What a column holds is told by a picture; a page's own icon stands before its name.
            case "span" when element.ClassList.Contains("property-icon"): return;
            case "span" when element.GetAttribute("data-emoji") is { Length: > 0 } emoji: AddText(emoji + " ", output); return;
            case "video" or "audio" or "iframe" or "embed" or "object":
                if ((element.GetAttribute("src") ?? element.GetAttribute("data") ?? element.QuerySelector("source")?.GetAttribute("src")) is not { Length: > 0 } media) return;
                if (Web(media) is not null) Link(media, output, _ => { }); else File(Decode(media), output);
                return;
            case "time": AddText(element.TextContent.Trim().TrimStart('@'), output); return;
            case "div" or "input" when IsCheckbox(element): AddText(IsChecked(element) ? "☑" : "☐", output); return;
            case "span" when (element.HasAttribute("data-notion-inline-equation") || element.ClassList.Contains("notion-text-equation-token") || element.ClassList.Contains("katex")) && Formula(element) is { } formula:
                output.Add(Node("mathInline", null, new JsonObject { ["latex"] = formula }));
                return;
            // Several chosen values of a database stand side by side as coloured tags.
            case "span" when element.ClassList.Contains("selected-value") && element.PreviousElementSibling?.ClassList.Contains("selected-value") == true:
                AddText(", ", output);
                break;
        }
        var mark = element.LocalName switch
        {
            "u" or "ins" => "underline", "sub" => "subscript", "sup" => "superscript", "s" or "del" or "strike" => "strike", "b" or "strong" => "bold", "i" or "em" => "italic",
            "span" when element.GetAttribute("style")?.Contains("border-bottom", StringComparison.Ordinal) == true => "underline",
            "mark" when ColorOf(element) is null => "highlight",
            _ => null
        };
        WithMark(mark is null ? null : Mark(mark), () => WithMark(ColorOf(element), () => Inside(output)));
    }

    [GeneratedRegex(@"^\+?[\d\s().-]{5,}$")]
    private static partial Regex Phone();
    [GeneratedRegex(@"^[^\s/@:]+@[^\s/@:]+\.[^\s/@:]+$")]
    private static partial Regex Email();

    [GeneratedRegex(@"[ \t\r\n\f]+")]
    private static partial Regex Spaces();

    private static string? Formula(IElement element)
        => (element.GetAttribute("data-notion-equation") ?? element.GetAttribute("data-notion-inline-equation") ?? element.QuerySelector("annotation")?.TextContent)?.Trim()
            is { Length: > 0 } formula ? formula : null;

    /// <summary>A number in an element's own style, such as its width.</summary>
    private static double? Style(IElement element, string name)
        => Regex.Match(element.GetAttribute("style") ?? "", $@"(?:^|;)\s*{name}\s*:\s*([\d.]+)(?:px|%|em)") is { Success: true } match
            && double.TryParse(match.Groups[1].Value, CultureInfo.InvariantCulture, out var value) && value > 0 ? value : null;

    // ---- Notion's colours ----

    private static readonly Dictionary<string, (string Text, string Behind)> Colors = new()
    {
        ["gray"] = ("#787774", "120, 119, 116"), ["brown"] = ("#9F6B53", "159, 107, 83"), ["orange"] = ("#D9730D", "217, 115, 13"), ["yellow"] = ("#CB912F", "250, 204, 21"),
        ["teal"] = ("#448361", "68, 131, 97"), ["green"] = ("#448361", "68, 131, 97"), ["blue"] = ("#337EA9", "51, 126, 169"), ["purple"] = ("#9065B0", "144, 101, 176"),
        ["pink"] = ("#C14C8A", "193, 76, 138"), ["red"] = ("#D44C47", "212, 76, 71")
    };

    [GeneratedRegex(@"\b(?:highlight|block-color)-([a-z]+)(_background)?\b")]
    private static partial Regex ColorClass();

    private static (string Text, string Behind, bool IsBehind)? NotionColor(IElement element)
        => ColorClass().Match(element.ClassName ?? "") is { Success: true } match && Colors.TryGetValue(match.Groups[1].Value, out var color)
            ? (color.Text, color.Behind, match.Groups[2].Success) : null;

    private static JsonObject? ColorOf(IElement element)
        => element.ClassList.Contains("callout") || NotionColor(element) is not { } color ? null
            : color.IsBehind ? ColorMark("highlight", $"rgba({color.Behind}, 0.3)") : ColorMark("textStyle", color.Text);

    private static string? CalloutTint(IElement callout) => NotionColor(callout) is { IsBehind: true } color ? color.Text : null;
}
