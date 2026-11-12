using System.Text.Json;
using System.Text.Json.Nodes;
using Scriblucent.Models;

namespace Scriblucent.Services.WebEditor;

/// <summary>
/// The web editor's document: a ProseMirror document as JSON, stored in
/// <see cref="NoteDocument.Content"/> when <see cref="NoteDocument.ContentFormat"/> is
/// <see cref="Format"/>. Stored JSON is canonical (object keys sorted, no whitespace), so the
/// same document always produces the same string and content comparisons stay exact.
/// </summary>
internal static class ScribDoc
{
    internal const string Format = "scribdoc/1";

    internal static bool IsScribDoc(NoteDocument note) => note.ContentFormat == Format;

    internal static JsonObject Empty() => Doc([Paragraph(null)]);

    /// <summary>Parses stored content; anything unreadable becomes an empty document.</summary>
    internal static JsonObject Parse(string? content)
    {
        if (string.IsNullOrWhiteSpace(content)) return Empty();
        try
        {
            return JsonNode.Parse(content) is JsonObject { } doc && Text(doc["type"]) == "doc" ? doc : Empty();
        }
        catch (JsonException)
        {
            return Empty();
        }
    }

    /// <summary>Editing must distinguish a damaged document from an intentionally empty one.
    /// The page additionally validates the exact schema before accepting a load or replacement.</summary>
    internal static bool TryParse(string? content, out JsonObject? document)
    {
        document = null;
        try
        {
            if (JsonNode.Parse(content ?? "") is not JsonObject doc || Text(doc["type"]) != "doc"
                || doc["content"] is not JsonArray { Count: > 0 } || !ValidNode(doc, 0)) return false;
            var ids=ScribDocImages.Nodes(doc).Select(n=>Guid.Parse(Text(n["attrs"]?["mediaId"])!)).ToArray();
            if (ids.Distinct().Count()!=ids.Length) return false;
            var blocks = Descendants(doc).Select(n => Text(n["attrs"]?["blockId"])).Where(id => id is not null).ToArray();
            if (blocks.Any(id => !Guid.TryParse(id, out _)) || blocks.Distinct(StringComparer.OrdinalIgnoreCase).Count() != blocks.Length) return false;
            if (Descendants(doc).Where(n => Text(n["type"]) == "attachment").GroupBy(n => Guid.Parse(Text(n["attrs"]?["mediaId"])!))
                .Any(group => group.Select(n => Text(n["attrs"]?["src"])).Distinct().Count() > 1)) return false;
            document = doc;
            return true;
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or ArgumentException) { return false; }
    }

    private static bool ValidNode(JsonObject node, int depth)
    {
        if (depth > 64 || Text(node["type"]) is not { } type || !NodeTypes.Contains(type)) return false;
        if (node.Any(pair => pair.Key is not ("type" or "attrs" or "content" or "marks" or "text"))) return false;
        if (type == "text" && (Text(node["text"]) is not { Length: > 0 } || node.ContainsKey("content"))) return false;
        if (type != "text" && node.ContainsKey("text")) return false;
        if (node["attrs"] is not null and not JsonObject) return false;
        if (node["attrs"] is JsonObject attrs && !KnownAttributes(type, attrs, false)) return false;
        if (type == "callout")
        {
            foreach (var key in new[] { "tint", "titleColor" })
                if (node["attrs"]?[key] is not null && (Text(node["attrs"]?[key]) is not { Length: 7 } color || color[0] != '#' || !color.AsSpan(1).ToArray().All(char.IsAsciiHexDigit))) return false;
            if (node["attrs"]?["icon"] is not null && Text(node["attrs"]?["icon"]) is not { Length: <= 32 }) return false;
            if (node["attrs"]?["iconSrc"] is not null && !ScribDocFiles.SafeFile(Text(node["attrs"]?["iconSrc"]))) return false;
        }
        if (node["attrs"]?["margin"] is { } margin && (margin is not JsonArray { Count: 4 } insets
            || insets.Any(v => Number(v) is not { } n || n < 0))) return false;
        if (node["marks"] is { } marks)
        {
            if (marks is not JsonArray array || array.Any(mark => mark is not JsonObject obj
                || Text(obj["type"]) is not { } name || !MarkTypes.Contains(name) || obj["attrs"] is not null and not JsonObject
                || obj.Any(pair => pair.Key is not ("type" or "attrs"))
                || obj["attrs"] is JsonObject markAttrs && !KnownAttributes(name, markAttrs, true))) return false;
            if (array.Count > 0 && type is not ("text" or "hardBreak" or "image" or "mathInline")) return false;
        }
        if (node["content"] is { } children && (children is not JsonArray list
            || list.Any(child => child is not JsonObject obj || !ValidNode(obj, depth + 1)))) return false;
        var content = node["content"] as JsonArray ?? [];
        bool All(params string[] names) => content.All(child => names.Contains(Text(child?["type"])));
        bool Blocks() => content.All(child => BlockTypes.Contains(Text(child?["type"]) ?? ""));
        return type switch
        {
            "doc" or "blockquote" or "callout" or "tableCell" or "tableHeader" => content.Count > 0 && Blocks(),
            "paragraph" or "heading" or "toggleTitle" => All("text", "hardBreak", "image", "mathInline"),
            "toggle" => content.Count == 2 && Text(content[0]?["type"]) == "toggleTitle" && Text(content[1]?["type"]) == "toggleBody"
                && (node["attrs"]?["level"] is null || Number(node["attrs"]?["level"]) is { } level && level is >= 0 and <= 6 && level == Math.Truncate(level)),
            "toggleBody" or "column" => content.Count > 0 && Blocks(),
            "columns" => content.Count is >= 2 and <= 6 && All("column") && (node["attrs"]?["weights"] is null
                || node["attrs"]?["weights"] is JsonArray weights && weights.Count == content.Count && weights.All(w => Number(w) is > 0))
                && (node["attrs"]?["width"] is null || Number(node["attrs"]?["width"]) is > 0 and <= 100000),
            "attachment" => content.Count == 0 && ScribDocFiles.Valid(node["attrs"] as JsonObject),
            "mathInline" or "mathBlock" => content.Count == 0 && Text(node["attrs"]?["latex"]) is not null,
            "codeBlock" => All("text") && content.All(child => child?["marks"] is not JsonArray { Count: > 0 }),
            "bulletList" or "orderedList" => content.Count > 0 && All("listItem"),
            "taskList" => content.Count > 0 && All("taskItem"),
            "listItem" or "taskItem" => content.Count > 0 && Text(content[0]?["type"]) == "paragraph" && Blocks(),
            "table" => content.Count > 0 && All("tableRow") && ScribDocTables.TryRead(node, out _),
            "tableRow" => All("tableCell", "tableHeader"),
            "image" => content.Count == 0 && node["attrs"] is JsonObject image && ScribDocImages.Valid(image),
            _ => content.Count == 0
        };
    }

    private static bool KnownAttributes(string type, JsonObject attributes, bool mark)
    {
        if (!mark && attributes["emptyMarks"] is { } emptyMarks && (emptyMarks is not JsonArray
            || !ValidNode(new JsonObject { ["type"] = "text", ["text"] = "x", ["marks"] = emptyMarks.DeepClone() }, 0))) return false;
        if (mark && type == "textStyle" && attributes["fontWeight"] is { } weight && Text(weight) != "normal") return false;
        var allowed = (mark ? type switch
        {
            "textStyle" => "fontFamily fontSize color fontWeight", "highlight" => "color", "link" => "href target rel class", _ => ""
        } : type switch
        {
            "paragraph" or "toggleTitle" => "lineHeight indent firstLineIndent spaceBefore spaceAfter textAlign emptyMarks",
            "heading" => "level lineHeight indent firstLineIndent spaceBefore spaceAfter textAlign emptyMarks",
            "orderedList" => "start type listStyle explicitStyle indent listId continuesFrom",
            "bulletList" or "taskList" => "listStyle explicitStyle indent",
            "listItem" => "margin", "taskItem" => "checked margin", "codeBlock" => "language",
            "table" => "cellSpacing",
            "tableCell" or "tableHeader" => "colspan rowspan colwidth align shading padding borderWidths borderColor",
            "image" => "mediaId src width height lockAspect wrap side offsetX offsetY zIndex caption positioning",
            "callout" => "kind title icon iconSrc tint titleColor", "mathInline" or "mathBlock" => "latex",
            "toggle" => "level", "columns" => "weights width", "attachment" => "mediaId src name size mime",
            _ => ""
        }).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return attributes.All(pair => allowed.Contains(pair.Key) || !mark && pair.Key == "blockId" && BlockTypes.Contains(type));
    }

    private static readonly HashSet<string> NodeTypes = ["doc", "paragraph", "text", "hardBreak", "heading", "blockquote", "codeBlock", "horizontalRule",
        "bulletList", "orderedList", "taskList", "listItem", "taskItem", "table", "tableRow", "tableCell", "tableHeader", "image",
        "callout", "mathInline", "mathBlock", "toggle", "toggleTitle", "toggleBody", "columns", "column", "attachment"];
    private static readonly HashSet<string> MarkTypes = ["bold", "italic", "underline", "strike", "subscript", "superscript", "textStyle", "highlight", "link", "code"];
    private static readonly HashSet<string> BlockTypes = ["paragraph", "heading", "blockquote", "codeBlock", "horizontalRule", "bulletList", "orderedList", "taskList", "table",
        "callout", "mathBlock", "toggle", "columns", "attachment"];

    internal static IEnumerable<JsonObject> Descendants(JsonObject node)
    {
        yield return node;
        foreach (var child in (node["content"] as JsonArray)?.OfType<JsonObject>() ?? [])
            foreach (var nested in Descendants(child)) yield return nested;
    }

    internal static string Serialize(JsonNode doc) => Canonicalize(doc)?.ToJsonString() ?? "null";

    /// <summary>A copy with every object's keys in ordinal order (arrays keep their order).</summary>
    internal static JsonNode? Canonicalize(JsonNode? node) => node switch
    {
        JsonObject obj => new JsonObject(obj.OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .Select(pair => KeyValuePair.Create(pair.Key, Canonicalize(pair.Value)))),
        JsonArray array => new JsonArray(array.Select(Canonicalize).ToArray()),
        null => null,
        _ => node.DeepClone()
    };

    /// <summary>One paragraph per line, as plain-text notes and .txt imports are shown today.</summary>
    internal static JsonObject FromPlainText(string? text)
    {
        var lines = (text ?? string.Empty).Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n').Split('\n');
        return Doc(lines.Select(line => Paragraph(line)).ToArray());
    }

    internal static JsonObject Doc(JsonNode[] blocks) => new() { ["type"] = "doc", ["content"] = new JsonArray(blocks) };

    // Tolerant readers: a damaged or hand-edited document reads a wrong-typed value as missing.
    internal static double? Number(JsonNode? value)
    {
        if (value is not JsonValue json) return null;
        if (json.TryGetValue<double>(out var number)) return double.IsFinite(number) ? number : null;
        if (json.TryGetValue<int>(out var integer)) return integer;
        if (json.TryGetValue<long>(out var large)) return large;
        return null;
    }
    internal static int? Integer(JsonNode? value) => Number(value) is { } number ? (int)Math.Clamp(number, int.MinValue, int.MaxValue) : null;
    internal static bool? Flag(JsonNode? value) => value is JsonValue json && json.TryGetValue<bool>(out var flag) ? flag : null;
    internal static string? Text(JsonNode? value) => value is JsonValue json && json.TryGetValue<string>(out var text) ? text : null;

    internal static JsonObject Paragraph(string? text)
    {
        var paragraph = new JsonObject { ["type"] = "paragraph" };
        if (!string.IsNullOrEmpty(text))
            paragraph["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text });
        return paragraph;
    }
}
