using System.Buffers;
using System.Collections.Frozen;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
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

    /// <summary>Longer stored text than this takes more than a frame to read, check or write, so
    /// the window's thread leaves that to another one.</summary>
    internal const int LongLength = 200_000;

    internal static bool IsLong(NoteDocument note) => IsScribDoc(note) && note.Text.Length > LongLength;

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
            // Checked as text: turning a long note into nodes first takes several times as long.
            if (JsonElement.Parse(content ?? "", new JsonDocumentOptions { AllowDuplicateProperties = false }) is var root && (root.ValueKind != JsonValueKind.Object
                || Text(Value(root, "type")) != "doc" || Value(root, "content") is not { ValueKind: JsonValueKind.Array } blocks || blocks.GetArrayLength() == 0
                || !ValidNode(root, 0, new Identities()))) return false;
            document = JsonObject.Create(root);
            return true;
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or ArgumentException) { return false; }
    }

    /// <summary>The first blocks of a long note, checked, for showing before the rest is read: only
    /// the beginning of the text is looked at. Null when they cannot be shown on their own; the whole
    /// note's check then tells why.</summary>
    internal static JsonObject? Start(string content)
    {
        const int MaxBlocks = 200, MaxCharacters = 100_000;
        try
        {
            var text = Encoding.UTF8.GetBytes(content, 0, Math.Min(content.Length, MaxCharacters));
            var reader = new Utf8JsonReader(text, isFinalBlock: false, default);
            // Stored notes have their keys in order, so the blocks come first.
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject || !reader.Read() || !reader.ValueTextEquals("content")
                || !reader.Read() || reader.TokenType != JsonTokenType.StartArray) return null;
            var start = new JsonArray();
            var ids = new Identities();
            while (start.Count < MaxBlocks && reader.Read() && reader.TokenType == JsonTokenType.StartObject
                && JsonElement.TryParseValue(ref reader, out var block))
            {
                if (!ValidNode(block.Value, 1, ids)) return null;
                if (Text(Value(block, "type")) == "footnotes") break;
                if (!BlockTypes.Contains(Text(Value(block, "type"))!)) return null;
                start.Add(JsonObject.Create(block.Value));
            }
            return start.Count > 0 ? new JsonObject { ["type"] = "doc", ["content"] = start } : null;
        }
        catch (Exception error) when (error is JsonException or InvalidOperationException or ArgumentException) { return null; }
    }

    /// <summary>What a note may hold only once, collected while its blocks are checked.</summary>
    private sealed class Identities
    {
        private readonly HashSet<Guid> _pictures = [];
        private readonly HashSet<string> _blocks = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _footnotes = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<Guid, string?> _files = [];

        internal bool Add(string type, JsonElement attrs)
        {
            if (Text(Value(attrs, "blockId")) is { } id && (!Guid.TryParse(id, out _) || !_blocks.Add(id))) return false;
            if (type == "footnote") return _footnotes.Add(Text(Value(attrs, "id"))!);
            if (type == "image") return _pictures.Add(Guid.Parse(Text(Value(attrs, "mediaId"))!));
            if (type != "attachment") return true;
            var file = Guid.Parse(Text(Value(attrs, "mediaId"))!);
            var source = Text(Value(attrs, "src"));
            return _files.TryAdd(file, source) || _files[file] == source;
        }
    }

    /// <summary>A property's value; missing and null are the same.</summary>
    private static JsonElement? Value(JsonElement? owner, string name)
        => owner is { ValueKind: JsonValueKind.Object } obj && obj.TryGetProperty(name, out var value) && value.ValueKind != JsonValueKind.Null ? value : null;
    private static string? Text(JsonElement? value) => value is { ValueKind: JsonValueKind.String } text ? text.GetString() : null;
    private static double? Number(JsonElement? value)
        => value is { ValueKind: JsonValueKind.Number } json && json.TryGetDouble(out var number) && double.IsFinite(number) ? number : null;

    private static bool ValidNode(JsonElement node, int depth, Identities ids)
    {
        if (depth > 64 || node.ValueKind != JsonValueKind.Object) return false;
        JsonElement? typeValue = null, attrs = null, marks = null, content = null, text = null;
        bool hasText = false, hasContent = false;
        foreach (var property in node.EnumerateObject())
        {
            JsonElement? value = property.Value.ValueKind == JsonValueKind.Null ? null : property.Value;
            if (property.NameEquals("type")) typeValue = value;
            else if (property.NameEquals("attrs")) attrs = value;
            else if (property.NameEquals("marks")) marks = value;
            else if (property.NameEquals("content")) (content, hasContent) = (value, true);
            else if (property.NameEquals("text")) (text, hasText) = (value, true);
            else return false;
        }
        if (Text(typeValue) is not { } type || !NodeTypes.Contains(type)) return false;
        if (type == "text" ? Text(text) is not { Length: > 0 } || hasContent : hasText) return false;
        if (attrs is { } known && !KnownAttributes(type, known)) return false;
        if (type == "callout")
        {
            foreach (var key in new[] { "tint", "titleColor" })
                if (Value(attrs, key) is { } tint && (Text(tint) is not { Length: 7 } color || color[0] != '#' || !color.AsSpan(1).ToArray().All(char.IsAsciiHexDigit))) return false;
            if (Value(attrs, "icon") is { } icon && Text(icon) is not { Length: <= 32 }) return false;
            if (Value(attrs, "iconSrc") is { } source && !ScribDocFiles.SafeFile(Text(source))) return false;
        }
        if (Value(attrs, "margin") is { } margin && (margin.ValueKind != JsonValueKind.Array || margin.GetArrayLength() != 4
            || margin.EnumerateArray().Any(v => Number(v) is not { } n || n < 0))) return false;
        if (marks is { } list)
        {
            if (list.ValueKind != JsonValueKind.Array || !ValidMarks(list)) return false;
            if (list.GetArrayLength() > 0 && type is not ("text" or "hardBreak" or "image" or "mathInline" or "footnoteRef")) return false;
        }
        if (content is { ValueKind: not JsonValueKind.Array }) return false;
        var count = 0;
        string? first = null, second = null, last = null;
        if (content is { } children)
            foreach (var child in children.EnumerateArray())
            {
                if (!ValidNode(child, depth + 1, ids)) return false;
                var name = Text(Value(child, "type"))!;
                // The footnotes are a note's last block, after others.
                if (last == "footnotes" || name == "footnotes" && count == 0) return false;
                last = name;
                if (!Holds(type, name) || type == "codeBlock" && Value(child, "marks") is { } styled && styled.GetArrayLength() > 0) return false;
                if (count == 0) first = name; else if (count == 1) second = name;
                count++;
            }
        var fits = type switch
        {
            "paragraph" or "heading" or "toggleTitle" or "codeBlock" or "tableRow" => true,
            "toggle" => count == 2 && first == "toggleTitle" && second == "toggleBody"
                && (Value(attrs, "level") is not { } folded || Number(folded) is { } level && level is >= 0 and <= 6 && level == Math.Truncate(level)),
            "columns" => count is >= 2 and <= 6 && (Value(attrs, "weights") is not { } weights
                || weights.ValueKind == JsonValueKind.Array && weights.GetArrayLength() == count && weights.EnumerateArray().All(w => Number(w) is > 0))
                && (Value(attrs, "width") is not { } width || Number(width) is > 0 and <= 100000),
            "attachment" => ScribDocFiles.Valid(attrs is { } file ? JsonObject.Create(file) : null),
            "noteEmbed" => count == 0 && Guid.TryParse(Text(Value(attrs, "note")), out _) && (Text(Value(attrs, "block")) is not { } block || Guid.TryParse(block, out _)),
            "footnoteRef" => Guid.TryParse(Text(Value(attrs, "id")), out _),
            "footnote" => count > 0 && Guid.TryParse(Text(Value(attrs, "id")), out _),
            "mathInline" => Text(Value(attrs, "latex")) is not null,
            "mathBlock" => Text(Value(attrs, "latex")) is not null
                && (Value(attrs, "fontSize") is not { } blockSize || Text(blockSize) is { Length: > 0 and <= 32 } css && ScribDocFlowBuilder.FontSize(css) is > 0 and <= 300),
            "listItem" or "taskItem" => first == "paragraph",
            "table" => count > 0 && ScribDocTables.TryRead(JsonObject.Create(node)!, out _),
            "image" => attrs is { } image && ScribDocImages.Valid(JsonObject.Create(image)!),
            "text" or "hardBreak" or "horizontalRule" => true,
            _ => count > 0
        };
        return fits && (attrs is not { } named || ids.Add(type, named));
    }

    /// <summary>Whether a block may hold a child of this type.</summary>
    private static bool Holds(string type, string child) => type switch
    {
        "paragraph" or "heading" or "toggleTitle" => child is "text" or "hardBreak" or "image" or "mathInline" or "footnoteRef",
        "codeBlock" => child == "text",
        "bulletList" or "orderedList" => child == "listItem",
        "taskList" => child == "taskItem",
        "toggle" => child is "toggleTitle" or "toggleBody",
        "columns" => child == "column",
        "table" => child == "tableRow",
        "tableRow" => child is "tableCell" or "tableHeader",
        "footnotes" => child == "footnote",
        "doc" => child == "footnotes" || BlockTypes.Contains(child),
        "footnote" or "blockquote" or "callout" or "tableCell" or "tableHeader" or "toggleBody" or "column" or "listItem" or "taskItem" => BlockTypes.Contains(child),
        _ => false
    };

    private static bool ValidMarks(JsonElement marks)
    {
        foreach (var mark in marks.EnumerateArray())
            if (!ValidMark(mark)) return false;
        return true;
    }

    private static bool ValidMark(JsonElement mark)
    {
        if (mark.ValueKind != JsonValueKind.Object || Text(Value(mark, "type")) is not { } type || !MarkTypes.Contains(type)) return false;
        foreach (var property in mark.EnumerateObject())
            if (!property.NameEquals("type") && !property.NameEquals("attrs")) return false;
        if (Value(mark, "attrs") is not { } attrs) return true;
        if (attrs.ValueKind != JsonValueKind.Object) return false;
        if (type == "textStyle" && Value(attrs, "fontWeight") is { } weight && Text(weight) != "normal") return false;
        var allowed = MarkAttributes.GetValueOrDefault(type, NoAttributes);
        foreach (var property in attrs.EnumerateObject())
            if (!allowed.Contains(property.Name)) return false;
        return true;
    }

    private static bool KnownAttributes(string type, JsonElement attributes)
    {
        if (attributes.ValueKind != JsonValueKind.Object) return false;
        if (Value(attributes, "emptyMarks") is { } marks && (marks.ValueKind != JsonValueKind.Array || !ValidMarks(marks))) return false;
        var allowed = NodeAttributes.GetValueOrDefault(type, NoAttributes);
        foreach (var property in attributes.EnumerateObject())
            if (!allowed.Contains(property.Name) && !(property.NameEquals("blockId") && BlockTypes.Contains(type))) return false;
        return true;
    }

    private static readonly FrozenSet<string> NoAttributes = FrozenSet<string>.Empty;
    private static FrozenDictionary<string, FrozenSet<string>> Attributes(params (string Types, string Names)[] known)
        => known.SelectMany(entry => entry.Types.Split(' ').Select(type => KeyValuePair.Create(type, entry.Names.Split(' ').ToFrozenSet()))).ToFrozenDictionary();
    private static readonly FrozenDictionary<string, FrozenSet<string>> MarkAttributes = Attributes(
        ("textStyle", "fontFamily fontSize color fontWeight"), ("highlight", "color"), ("link", "href target rel class"));
    private static readonly FrozenDictionary<string, FrozenSet<string>> NodeAttributes = Attributes(
        ("paragraph toggleTitle", "lineHeight indent firstLineIndent spaceBefore spaceAfter textAlign emptyMarks"),
        ("heading", "level lineHeight indent firstLineIndent spaceBefore spaceAfter textAlign emptyMarks"),
        ("orderedList", "start type listStyle explicitStyle indent listId continuesFrom"),
        ("bulletList taskList", "listStyle explicitStyle indent"),
        ("listItem", "margin"), ("taskItem", "checked margin"), ("codeBlock", "language"), ("table", "cellSpacing"),
        ("tableCell tableHeader", "colspan rowspan colwidth align shading padding borderWidths borderColor"),
        ("image", "mediaId src width height lockAspect wrap side offsetX offsetY zIndex caption positioning"),
        ("callout", "kind title icon iconSrc tint titleColor"), ("mathInline", "latex"), ("mathBlock", "latex fontSize"),
        ("footnoteRef footnote", "id"), ("toggle", "level"), ("columns", "weights width"), ("attachment", "mediaId src name size mime"),
        ("noteEmbed", "note title block heading nth of"));

    private static readonly HashSet<string> NodeTypes = ["doc", "paragraph", "text", "hardBreak", "heading", "blockquote", "codeBlock", "horizontalRule",
        "bulletList", "orderedList", "taskList", "listItem", "taskItem", "table", "tableRow", "tableCell", "tableHeader", "image",
        "callout", "mathInline", "mathBlock", "toggle", "toggleTitle", "toggleBody", "columns", "column", "attachment", "noteEmbed", "footnoteRef", "footnotes", "footnote"];
    private static readonly HashSet<string> MarkTypes = ["bold", "italic", "underline", "strike", "subscript", "superscript", "textStyle", "highlight", "link", "code"];
    private static readonly HashSet<string> BlockTypes = ["paragraph", "heading", "blockquote", "codeBlock", "horizontalRule", "bulletList", "orderedList", "taskList", "table",
        "callout", "mathBlock", "toggle", "columns", "attachment", "noteEmbed"];
    internal static bool IsBlock(string type) => BlockTypes.Contains(type);

    internal static IEnumerable<JsonObject> Descendants(JsonObject node)
    {
        yield return node;
        foreach (var child in (node["content"] as JsonArray)?.OfType<JsonObject>() ?? [])
            foreach (var nested in Descendants(child)) yield return nested;
    }

    /// <summary>The stored form: every object's keys in ordinal order (arrays keep their order), no whitespace.</summary>
    internal static string Serialize(JsonNode doc)
    {
        var text = new ArrayBufferWriter<byte>(4096);
        using (var writer = new Utf8JsonWriter(text)) doc.WriteTo(writer);
        return Serialize(JsonElement.Parse(text.WrittenSpan));
    }

    internal static string Serialize(JsonElement doc)
    {
        var text = new ArrayBufferWriter<byte>(4096);
        using (var writer = new Utf8JsonWriter(text)) Write(writer, doc);
        return Encoding.UTF8.GetString(text.WrittenSpan);
    }

    private static void Write(Utf8JsonWriter writer, JsonElement value)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Object:
                writer.WriteStartObject();
                // Sorted by hand: a long note is tens of thousands of objects with a few keys each,
                // where this takes a third less time than the library's sort.
                var count = 0;
                var names = new string[value.GetPropertyCount()];
                var values = new JsonElement[names.Length];
                foreach (var property in value.EnumerateObject())
                {
                    var name = property.Name;
                    var at = count++;
                    for (; at > 0 && string.CompareOrdinal(names[at - 1], name) > 0; at--) (names[at], values[at]) = (names[at - 1], values[at - 1]);
                    (names[at], values[at]) = (name, property.Value);
                }
                for (var i = 0; i < count; i++)
                {
                    writer.WritePropertyName(names[i]);
                    Write(writer, values[i]);
                }
                writer.WriteEndObject();
                break;
            case JsonValueKind.Array:
                writer.WriteStartArray();
                foreach (var item in value.EnumerateArray()) Write(writer, item);
                writer.WriteEndArray();
                break;
            default:
                value.WriteTo(writer);
                break;
        }
    }

    /// <summary>Half of a character written in two (an emoji cut apart by another program) can neither be read from
    /// JSON nor stored, and with it the whole note could not: U+FFFD takes its place.</summary>
    internal static string WithoutHalves(string json) => json.Contains("\\ud", StringComparison.OrdinalIgnoreCase)
        ? Regex.Replace(json, @"\\u[dD][89abAB]..\\u[dD][c-fC-F]..|\\u[dD][89a-fA-F]..|\\.", match => match.Length == 6 ? @"\uFFFD" : match.Value) : json;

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
