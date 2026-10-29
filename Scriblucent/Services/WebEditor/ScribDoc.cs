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
        => value is JsonValue json && json.TryGetValue<double>(out var number) && double.IsFinite(number) ? number : null;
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
