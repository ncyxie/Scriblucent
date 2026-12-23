using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Windows;

namespace Scriblucent.Services.WebEditor;

/// <summary>
/// Text views of a <see cref="ScribDoc"/>, matching what the RichTextBox editor produced:
/// plain text (pictures as U+FFFC slots, as card previews expect) and the AI text the convert
/// features read (list markers, links with their address, tab-separated tables).
/// </summary>
internal static partial class ScribDocText
{
    internal const char ImageSlot = '￼';

    internal static string Plain(JsonObject doc)
    {
        var text = new StringBuilder();
        AppendBlocks(doc["content"] as JsonArray, text, 0, ai: false);
        return text.ToString().TrimEnd('\n');
    }

    /// <summary>The .txt export: list markers after one tab per nesting level, pictures as
    /// spaces and CRLF line ends, as the old editor's plain-text export wrote them.</summary>
    internal static string Export(JsonObject doc, JsonArray? layout = null)
    {
        var text = new StringBuilder();
        AppendBlocks(ScribDocPortable.Project(doc,layout)["content"] as JsonArray, text, 0, ai: false, indent: "\t");
        return text.ToString().TrimEnd('\n').Replace(ImageSlot, ' ').Replace("\n", "\r\n", StringComparison.Ordinal);
    }

    /// <summary>Same shaping as the former <c>GetEditorAiText</c>.</summary>
    internal static string Ai(JsonObject doc)
    {
        var builder = new StringBuilder();
        AppendBlocks(doc["content"] as JsonArray, builder, 0, ai: true);
        var text = builder.ToString().Replace(ImageSlot, ' ');
        text = InnerSpaces().Replace(text, " ");
        text = BlankLines().Replace(text, "\n\n");
        text = TrailingSpaces().Replace(text, "\n");
        return text.Trim();
    }

    private static void AppendBlocks(JsonArray? blocks, StringBuilder target, int depth, bool ai, string indent = "  ")
    {
        foreach (var block in blocks?.OfType<JsonObject>() ?? [])
            AppendBlock(block, target, depth, ai, indent);
    }

    private static void AppendBlock(JsonObject block, StringBuilder target, int depth, bool ai, string indent)
    {
        switch (ScribDoc.Text(block["type"]))
        {
            case "paragraph":
            case "heading":
            case "toggleTitle":
            case "codeBlock":
                // A code block's text keeps its own line breaks.
                AppendInlines(block["content"] as JsonArray, target, ai);
                target.Append('\n');
                break;
            case "horizontalRule":
                target.Append("---\n");
                break;
            case "attachment":
                target.Append('[').Append(ScribDoc.Text(block["attrs"]?["name"]) ?? "Attachment").Append("]\n");
                break;
            case "callout":
                target.Append(ScribDocCallouts.Title(ScribDoc.Text(block["attrs"]?["title"]), ScribDoc.Text(block["attrs"]?["kind"]))).Append('\n');
                AppendBlocks(block["content"] as JsonArray, target, depth, ai, indent);
                break;
            case "mathBlock":
                target.Append("$$").Append(ScribDoc.Text(block["attrs"]?["latex"])).Append("$$\n");
                break;
            case "bulletList":
            case "orderedList":
            case "taskList":
                AppendList(block, target, depth, ai, indent);
                if (ai) target.Append('\n');
                break;
            case "table":
                AppendTable(block, target, ai);
                break;
            case "image":
                target.Append(ImageSlot).Append('\n');
                break;
            default:
                AppendBlocks(block["content"] as JsonArray, target, depth, ai, indent);
                break;
        }
    }

    private static void AppendList(JsonObject list, StringBuilder target, int depth, bool ai, string indent)
    {
        var index = 0;
        foreach (var item in (list["content"] as JsonArray)?.OfType<JsonObject>() ?? [])
        {
            target.Append(string.Concat(Enumerable.Repeat(indent, depth))).Append(Marker(list, item, index++));
            var start = target.Length;
            AppendBlocks(item["content"] as JsonArray, target, depth + 1, ai, indent);
            if (target.Length == start) target.Append('\n');
        }
    }

    /// <summary>What stands before a list's item in plain text: its bullet, number or checkbox, and a space.</summary>
    internal static string Marker(JsonObject list, JsonObject item, int index)
    {
        var attrs = list["attrs"] as JsonObject;
        var style = ScribDoc.Text(attrs?["listStyle"]);
        var number = (ScribDoc.Integer(attrs?["start"]) ?? 1) + index;
        return ScribDoc.Text(list["type"]) switch
        {
            "taskList" => ScribDoc.Flag((item["attrs"] as JsonObject)?["checked"]) == true ? LegacyDocument.CheckedPrefix : LegacyDocument.UncheckedPrefix,
            "orderedList" => LegacyDocument.Marker(OrderedStyle(style), number),
            _ => LegacyDocument.Marker(BulletStyle(style), number)
        };
    }

    internal static System.Windows.TextMarkerStyle BulletStyle(string? style) => style switch
    {
        "circle" => TextMarkerStyle.Circle,
        "square" => TextMarkerStyle.Square,
        _ => TextMarkerStyle.Disc
    };

    internal static System.Windows.TextMarkerStyle OrderedStyle(string? style) => style switch
    {
        "lowerAlpha" => TextMarkerStyle.LowerLatin,
        "upperAlpha" => TextMarkerStyle.UpperLatin,
        "lowerRoman" => TextMarkerStyle.LowerRoman,
        "upperRoman" => TextMarkerStyle.UpperRoman,
        _ => TextMarkerStyle.Decimal
    };

    private static void AppendTable(JsonObject table, StringBuilder target, bool ai)
    {
        var first = true;
        foreach (var row in (table["content"] as JsonArray)?.OfType<JsonObject>() ?? [])
        {
            var cells = (row["content"] as JsonArray)?.OfType<JsonObject>().Select(cell =>
            {
                var text = new StringBuilder();
                AppendBlocks(cell["content"] as JsonArray, text, 0, ai);
                return CellBreaks().Replace(text.ToString(), " ").Trim();
            }).ToList() ?? [];
            target.Append(string.Join('\t', cells)).Append('\n');
            if (ai && first)
                target.Append(string.Join('\t', Enumerable.Repeat("---", cells.Count))).Append('\n');
            first = false;
        }
    }

    private static void AppendInlines(JsonArray? inlines, StringBuilder target, bool ai)
    {
        var nodes = inlines?.OfType<JsonObject>().ToList() ?? [];
        for (var i = 0; i < nodes.Count; i++)
        {
            var node = nodes[i];
            switch (ScribDoc.Text(node["type"]))
            {
                case "text":
                    if (ai && LinkHref(node) is { } href)
                    {
                        // Adjacent text nodes with the same link are one link (marks split them).
                        var label = new StringBuilder(ScribDoc.Text(node["text"]));
                        while (i + 1 < nodes.Count && LinkHref(nodes[i + 1]) == href)
                            label.Append(ScribDoc.Text(nodes[++i]["text"]));
                        var shown = label.ToString().Trim();
                        if (shown.Length > 0) target.Append(shown).Append(" (").Append(href).Append(')');
                    }
                    else
                    {
                        target.Append(ScribDoc.Text(node["text"]));
                    }
                    break;
                case "hardBreak":
                    target.Append('\n');
                    break;
                case "mathInline":
                    target.Append('$').Append(ScribDoc.Text(node["attrs"]?["latex"])).Append('$');
                    break;
                case "image":
                    target.Append(ImageSlot);
                    break;
            }
        }
    }

    private static string? LinkHref(JsonObject node) => (node["marks"] as JsonArray)?.OfType<JsonObject>()
        .Where(mark => ScribDoc.Text(mark["type"]) == "link")
        .Select(mark => ScribDoc.Text((mark["attrs"] as JsonObject)?["href"]))
        .FirstOrDefault(href => !string.IsNullOrEmpty(href));

    [GeneratedRegex(@"(?<=\S)[^\S\r\n]+")] private static partial Regex InnerSpaces();
    [GeneratedRegex(@"\n{3,}")] private static partial Regex BlankLines();
    [GeneratedRegex(@"[ \t]+\n")] private static partial Regex TrailingSpaces();
    [GeneratedRegex(@"[\t\r\n]+")] private static partial Regex CellBreaks();
}
