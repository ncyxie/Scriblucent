using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;

namespace Scriblucent.Services.WebEditor;

/// <summary>
/// Builds a WPF FlowDocument from a <see cref="ScribDoc"/>, so code that reads notes as
/// FlowDocuments (card previews, edit history, RTF/TXT export) handles the web editor's notes.
/// Lists and checklists use the same shapes the RichTextBox editor stored (checklists as a
/// marker-less list whose items start with "☐ " or "☑ "), and inline pictures become the U+FFFC
/// marker that previews already map to the note's attachments.
/// </summary>
internal static class ScribDocFlowBuilder
{
    internal static FlowDocument Build(JsonObject doc)
    {
        var document = new FlowDocument();
        AddBlocks(document.Blocks, doc["content"] as JsonArray);
        if (document.Blocks.Count == 0)
            document.Blocks.Add(new Paragraph());
        return document;
    }

    private static IEnumerable<JsonObject> Children(JsonNode? node)
        => (node?["content"] as JsonArray)?.OfType<JsonObject>() ?? [];

    private static JsonObject? Attrs(JsonObject node) => node["attrs"] as JsonObject;

    private static void AddBlocks(BlockCollection target, JsonArray? blocks)
    {
        foreach (var block in blocks?.OfType<JsonObject>() ?? [])
            if (BuildBlock(block) is { } built)
                target.Add(built);
    }

    private static Block? BuildBlock(JsonObject block) => ScribDoc.Text(block["type"]) switch
    {
        "paragraph" or "heading" => BuildParagraph(block),
        "bulletList" => BuildList(block, ScribDocText.BulletStyle(ScribDoc.Text(Attrs(block)?["listStyle"])), task: false),
        "orderedList" => BuildList(block, ScribDocText.OrderedStyle(ScribDoc.Text(Attrs(block)?["listStyle"])), task: false),
        "taskList" => BuildList(block, TextMarkerStyle.None, task: true),
        "table" => BuildTable(block),
        "image" => new Paragraph(new Run(ScribDocText.ImageSlot.ToString())) { Margin = new Thickness(0) },
        _ => null
    };

    private static Paragraph BuildParagraph(JsonObject block, string? prefix = null)
    {
        var paragraph = new Paragraph { Margin = new Thickness(0) };
        var attrs = Attrs(block);
        if (ScribDoc.Number(attrs?["indent"]) is { } indent && indent > 0)
            paragraph.Margin = new Thickness(indent, 0, 0, 0);
        if (attrs?["spaceBefore"] is not null || attrs?["spaceAfter"] is not null)
            paragraph.Margin = new Thickness(paragraph.Margin.Left, ScribDoc.Number(attrs?["spaceBefore"]) ?? 0, 0, ScribDoc.Number(attrs?["spaceAfter"]) ?? 0);
        if (ScribDoc.Number(attrs?["firstLineIndent"]) is { } firstLine)
            paragraph.TextIndent = firstLine;
        paragraph.TextAlignment = ScribDoc.Text(attrs?["textAlign"]) switch
        {
            "center" => TextAlignment.Center,
            "right" => TextAlignment.Right,
            "justify" => TextAlignment.Justify,
            _ => TextAlignment.Left
        };
        if (prefix is not null)
            paragraph.Inlines.Add(new Run(prefix));
        foreach (var node in Children(block))
            if (BuildInline(node) is { } inline)
                paragraph.Inlines.Add(inline);
        return paragraph;
    }

    private static Inline? BuildInline(JsonObject node)
    {
        switch (ScribDoc.Text(node["type"]))
        {
            case "text":
                Inline inline = new Run(ScribDoc.Text(node["text"]) ?? string.Empty);
                foreach (var mark in (node["marks"] as JsonArray)?.OfType<JsonObject>() ?? [])
                    inline = ApplyMark(inline, mark);
                return inline;
            case "hardBreak":
                return new LineBreak();
            case "image":
                return new Run(ScribDocText.ImageSlot.ToString());
            default:
                return null;
        }
    }

    private static Inline ApplyMark(Inline inline, JsonObject mark)
    {
        var attrs = Attrs(mark);
        switch (ScribDoc.Text(mark["type"]))
        {
            case "bold":
                inline.FontWeight = FontWeights.Bold;
                break;
            case "italic":
                inline.FontStyle = FontStyles.Italic;
                break;
            case "underline":
                AddDecorations(inline, TextDecorations.Underline);
                break;
            case "strike":
                AddDecorations(inline, TextDecorations.Strikethrough);
                break;
            case "subscript":
                inline.BaselineAlignment = BaselineAlignment.Subscript;
                break;
            case "superscript":
                inline.BaselineAlignment = BaselineAlignment.Superscript;
                break;
            case "highlight" when TryColor(ScribDoc.Text(attrs?["color"])) is { } highlight:
                inline.Background = new SolidColorBrush(highlight);
                break;
            case "textStyle":
                if (ScribDoc.Text(attrs?["fontFamily"]) is { Length: > 0 } family)
                    inline.FontFamily = new FontFamily(family);
                if (FontSize(attrs?["fontSize"]) is { } size)
                    inline.FontSize = size;
                if (TryColor(ScribDoc.Text(attrs?["color"])) is { } color)
                    inline.Foreground = new SolidColorBrush(color);
                break;
            case "link" when ScribDoc.Text(attrs?["href"]) is { Length: > 0 } href
                && Uri.TryCreate(href, UriKind.Absolute, out var uri):
                return new Hyperlink(inline) { NavigateUri = uri };
        }
        return inline;
    }

    private static void AddDecorations(Inline inline, TextDecorationCollection added)
    {
        var decorations = new TextDecorationCollection(inline.TextDecorations ?? []);
        foreach (var decoration in added)
            decorations.Add(decoration);
        inline.TextDecorations = decorations;
    }

    /// <summary>Font sizes are CSS lengths in the page ("14px"); bare numbers are DIPs too.</summary>
    private static double? FontSize(JsonNode? value)
    {
        var text = value?.ToString().Trim();
        if (string.IsNullOrEmpty(text)) return null;
        if (text.EndsWith("px", StringComparison.OrdinalIgnoreCase)) text = text[..^2];
        return double.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var size)
            && size > 0 ? Math.Clamp(size, 1, 300) : null;
    }

    private static Color? TryColor(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        try { return (Color)ColorConverter.ConvertFromString(value); }
        catch (FormatException) { return null; }
    }

    private static List BuildList(JsonObject block, TextMarkerStyle style, bool task)
    {
        var list = new List { MarkerStyle = style, Margin = new Thickness(0) };
        if (ScribDoc.Integer(Attrs(block)?["start"]) is { } start && start > 0)
            list.StartIndex = start;
        foreach (var item in Children(block))
        {
            var listItem = new ListItem();
            var prefix = task ? ScribDoc.Flag(Attrs(item)?["checked"]) == true ? EditorLists.CheckedPrefix : EditorLists.UncheckedPrefix : null;
            foreach (var child in Children(item))
            {
                // The checkbox belongs to the item's first paragraph, as the RichTextBox stored it.
                if (prefix is not null && ScribDoc.Text(child["type"]) == "paragraph")
                {
                    listItem.Blocks.Add(BuildParagraph(child, prefix));
                    prefix = null;
                }
                else if (BuildBlock(child) is { } built)
                {
                    listItem.Blocks.Add(built);
                }
            }
            if (listItem.Blocks.Count == 0)
                listItem.Blocks.Add(new Paragraph(prefix is null ? null : new Run(prefix)) { Margin = new Thickness(0) });
            list.ListItems.Add(listItem);
        }
        return list;
    }

    private static Table BuildTable(JsonObject block)
    {
        var table = new Table { CellSpacing = 0 };
        var widths = (Attrs(block)?["columnWidths"] as JsonArray)?.Select(width => ScribDoc.Number(width)).ToList();
        var group = new TableRowGroup();
        table.RowGroups.Add(group);
        var columns = 0;
        foreach (var rowNode in Children(block))
        {
            var row = new TableRow();
            foreach (var cellNode in Children(rowNode))
            {
                var attrs = Attrs(cellNode);
                var cell = new TableCell
                {
                    BorderBrush = Brushes.Gray,
                    BorderThickness = new Thickness(0.5),
                    Padding = new Thickness(6, 3, 6, 3),
                    ColumnSpan = Math.Max(1, ScribDoc.Integer(attrs?["colspan"]) ?? 1),
                    RowSpan = Math.Max(1, ScribDoc.Integer(attrs?["rowspan"]) ?? 1)
                };
                if (TryColor(ScribDoc.Text(attrs?["shading"])) is { } shading)
                    cell.Background = new SolidColorBrush(shading);
                AddBlocks(cell.Blocks, cellNode["content"] as JsonArray);
                if (cell.Blocks.Count == 0)
                    cell.Blocks.Add(new Paragraph());
                row.Cells.Add(cell);
            }
            columns = Math.Max(columns, row.Cells.Sum(cell => cell.ColumnSpan));
            group.Rows.Add(row);
        }
        for (var i = 0; i < columns; i++)
            table.Columns.Add(new TableColumn
            {
                Width = widths?.ElementAtOrDefault(i) is { } width && width > 0 ? new GridLength(width) : GridLength.Auto
            });
        return table;
    }
}
