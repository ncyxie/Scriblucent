using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Windows;

namespace Scriblucent.Services.WebEditor;

/// <summary>
/// The plain text of a <see cref="ScribDoc"/>, as the RichTextBox editor produced it, with pictures as
/// U+FFFC slots, as card previews expect. What AI reads is <see cref="ScribDocMarkdown"/>.
/// </summary>
internal static partial class ScribDocText
{
    internal const char ImageSlot = '￼';

    internal static string Plain(JsonObject doc)
    {
        var text = new StringBuilder();
        AppendBlocks(doc["content"] as JsonArray, text, 0);
        return text.ToString().TrimEnd('\n');
    }

    /// <summary>The .txt export: list markers after one tab per nesting level, pictures as
    /// spaces and CRLF line ends, as the old editor's plain-text export wrote them.</summary>
    internal static string Export(JsonObject doc, JsonArray? layout = null)
    {
        var text = new StringBuilder();
        AppendBlocks(ScribDocFootnotes.Plain(ScribDocPortable.Project(doc,layout), raised: false)["content"] as JsonArray, text, 0, indent: "\t");
        return text.ToString().TrimEnd('\n').Replace(ImageSlot, ' ').Replace("\n", "\r\n", StringComparison.Ordinal);
    }

    private static void AppendBlocks(JsonArray? blocks, StringBuilder target, int depth, string indent = "  ")
    {
        foreach (var block in blocks?.OfType<JsonObject>() ?? [])
            AppendBlock(block, target, depth, indent);
    }

    private static void AppendBlock(JsonObject block, StringBuilder target, int depth, string indent)
    {
        switch (ScribDoc.Text(block["type"]))
        {
            case "paragraph":
            case "heading":
            case "toggleTitle":
            case "codeBlock":
                // A code block's text keeps its own line breaks.
                AppendInlines(block["content"] as JsonArray, target);
                target.Append('\n');
                break;
            case "horizontalRule":
                target.Append("---\n");
                break;
            case "attachment":
                target.Append('[').Append(ScribDoc.Text(block["attrs"]?["name"]) ?? "Attachment").Append("]\n");
                break;
            case ScribDocEmbeds.Type:
                target.Append('[').Append(ScribDoc.Text(block["attrs"]?["title"])).Append("]\n");
                break;
            case "callout":
                target.Append(ScribDocCallouts.Title(ScribDoc.Text(block["attrs"]?["title"]), ScribDoc.Text(block["attrs"]?["kind"]))).Append('\n');
                AppendBlocks(block["content"] as JsonArray, target, depth, indent);
                break;
            case "mathBlock":
                target.Append("$$").Append(ScribDoc.Text(block["attrs"]?["latex"])).Append("$$\n");
                break;
            case "bulletList":
            case "orderedList":
            case "taskList":
                AppendList(block, target, depth, indent);
                break;
            case "table":
                AppendTable(block, target);
                break;
            case "image":
                target.Append(ImageSlot).Append('\n');
                break;
            default:
                AppendBlocks(block["content"] as JsonArray, target, depth, indent);
                break;
        }
    }

    private static void AppendList(JsonObject list, StringBuilder target, int depth, string indent)
    {
        var index = 0;
        foreach (var item in (list["content"] as JsonArray)?.OfType<JsonObject>() ?? [])
        {
            target.Append(string.Concat(Enumerable.Repeat(indent, depth))).Append(Marker(list, item, index++));
            var start = target.Length;
            AppendBlocks(item["content"] as JsonArray, target, depth + 1, indent);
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

    private static void AppendTable(JsonObject table, StringBuilder target)
    {
        foreach (var row in (table["content"] as JsonArray)?.OfType<JsonObject>() ?? [])
        {
            var cells = (row["content"] as JsonArray)?.OfType<JsonObject>().Select(cell =>
            {
                var text = new StringBuilder();
                AppendBlocks(cell["content"] as JsonArray, text, 0);
                return CellBreaks().Replace(text.ToString(), " ").Trim();
            }).ToList() ?? [];
            target.Append(string.Join('\t', cells)).Append('\n');
        }
    }

    private static void AppendInlines(JsonArray? inlines, StringBuilder target)
    {
        foreach (var node in inlines?.OfType<JsonObject>() ?? [])
        {
            switch (ScribDoc.Text(node["type"]))
            {
                case "text":
                    target.Append(ScribDoc.Text(node["text"]));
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

    [GeneratedRegex(@"[\t\r\n]+")] private static partial Regex CellBreaks();
}
