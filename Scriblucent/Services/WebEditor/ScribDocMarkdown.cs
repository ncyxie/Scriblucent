using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Scriblucent.Services.WebEditor;

/// <summary>A note as Markdown, the way AI reads it: headings, lists, tables, formulas and code keep their
/// shape; pictures, files and the addresses of links are left out. An empty line in the note is one here.</summary>
internal static partial class ScribDocMarkdown
{
    /// <param name="title">Empty when the note was given none; a heading at its very start is then the title.</param>
    internal static string Write(JsonObject doc, string title)
    {
        var blocks = Blocks(doc).SkipWhile(IsEmpty).ToList();
        if (blocks.FirstOrDefault() is { } first && Type(first) == "heading" && (title == "" || Inline(first) == title))
        {
            title = Inline(first);
            blocks.RemoveAt(0);
        }
        var text = new StringBuilder();
        if (title != "") text.Append("# ").Append(title).Append("\n\n");
        foreach (var block in blocks) Append(block, text, "");
        return Gaps().Replace(text.ToString(), "\n\n").Trim();
    }

    private static string? Type(JsonObject node) => ScribDoc.Text(node["type"]);
    private static IEnumerable<JsonObject> Blocks(JsonObject node) => (node["content"] as JsonArray)?.OfType<JsonObject>() ?? [];
    private static bool IsEmpty(JsonObject block) => Type(block) == "paragraph" && Inline(block) == "";

    private static void Append(JsonObject block, StringBuilder text, string indent)
    {
        switch (Type(block))
        {
            case "paragraph" or "toggleTitle":
                foreach (var line in Inline(block).Split('\n')) text.Append(indent).Append(line).Append('\n');
                break;
            case "heading":
                // The title is the only one with a single #.
                text.Append('\n').Append('#', Math.Min(6, (ScribDoc.Integer(block["attrs"]?["level"]) ?? 1) + 1)).Append(' ').Append(Inline(block).Replace('\n', ' ')).Append("\n\n");
                break;
            case "codeBlock":
                text.Append("```\n").Append(Raw(block)).Append("\n```\n");
                break;
            case "mathBlock":
                text.Append(indent).Append("$$").Append(ScribDoc.Text(block["attrs"]?["latex"])).Append("$$\n");
                break;
            case "horizontalRule":
                text.Append('\n');
                break;
            case "callout":
                if (ScribDoc.Text(block["attrs"]?["title"]) is { Length: > 0 } name) text.Append(name).Append('\n');
                foreach (var inner in Blocks(block)) Append(inner, text, indent);
                break;
            case "bulletList" or "orderedList" or "taskList":
                AppendList(block, text, indent);
                break;
            case "table":
                AppendTable(block, text);
                break;
            // A note shown here is another note: AI reads it when it is given that one.
            case "image" or "attachment" or ScribDocEmbeds.Type:
                break;
            default:
                foreach (var inner in Blocks(block)) Append(inner, text, indent);
                break;
        }
    }

    private static void AppendList(JsonObject list, StringBuilder text, string indent)
    {
        var number = ScribDoc.Integer(list["attrs"]?["start"]) ?? 1;
        foreach (var item in Blocks(list))
        {
            var mark = Type(list) == "orderedList" ? $"{number++}. " : "- ";
            var inner = new StringBuilder();
            foreach (var block in Blocks(item)) Append(block, inner, Type(block) is "bulletList" or "orderedList" or "taskList" ? indent + "  " : "");
            if (inner.ToString().Trim() != "") text.Append(indent).Append(mark).Append(inner);
        }
    }

    private static void AppendTable(JsonObject table, StringBuilder text)
    {
        var first = true;
        text.Append('\n');
        foreach (var row in Blocks(table))
        {
            var cells = Blocks(row).Select(OneLine).ToList();
            if (cells.All(cell => cell == "")) continue;
            text.Append("| ").AppendJoin(" | ", cells).Append(" |\n");
            if (first) text.Append('|').Append(string.Concat(cells.Select(_ => "---|"))).Append('\n');
            first = false;
        }
        text.Append('\n');
    }

    /// <summary>All a cell holds. A list there has no marks: on one line a number would read as part of what is said.</summary>
    private static string OneLine(JsonObject cell) => string.Join(" ", Blocks(cell).Select(block =>
    {
        if (Type(block) is "bulletList" or "orderedList" or "taskList") return string.Join("; ", Blocks(block).Select(OneLine).Where(item => item != ""));
        var inner = new StringBuilder();
        Append(block, inner, "");
        return Breaks().Replace(inner.ToString().Trim(), " ");
    }).Where(text => text != ""));

    private static string Raw(JsonObject block) => string.Concat(Blocks(block).Select(node => Type(node) switch
    {
        "text" => ScribDoc.Text(node["text"]),
        "hardBreak" => "\n",
        "mathInline" => $"${ScribDoc.Text(node["attrs"]?["latex"])}$",
        _ => " "
    }));

    private static string Inline(JsonObject block) => Spaces().Replace(Raw(block), match => match.Value.Contains('\n') ? "\n" : " ").Trim();

    [GeneratedRegex(@"\s+")] private static partial Regex Spaces();
    [GeneratedRegex(@"\s*\n\s*")] private static partial Regex Breaks();
    [GeneratedRegex(@"\n{3,}")] private static partial Regex Gaps();
}
