using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Scriblucent.Services.WebEditor;

/// <summary>Lossless app clipboard data, independent of the source editor and media folder.</summary>
internal static class DocumentFragment
{
    internal const string ClipboardFormat = "Scriblucent.DocumentFragment";
    internal static JsonObject Capture(JsonObject slice, string directory)
    {
        var media = new JsonObject();
        foreach (var file in ScribDocFiles.FileNames(Document(slice)))
        {
            var path = NoteMediaStore.Resolve(directory, file);
            media[file] = path is not null && File.Exists(path) ? Convert.ToBase64String(File.ReadAllBytes(path)) : null;
        }
        return new JsonObject { ["version"] = 1, ["slice"] = slice.DeepClone(), ["media"] = media };
    }

    internal static JsonObject Read(string json)
    {
        // The text itself is checked as text and stays text: as nodes, a very long one takes several times as long.
        var root = JsonElement.Parse(json);
        if (root.ValueKind != JsonValueKind.Object || JsonObject.Create(root) is not { } envelope || ScribDoc.Integer(envelope["version"]) != 1
            || envelope["slice"] is not JsonObject slice || envelope["media"] is not JsonObject media
            || !root.GetProperty("slice").TryGetProperty("content", out var content)
            || !ScribDoc.TryParse(WithFootnotes(content, root.GetProperty("slice")), out var doc)) throw new InvalidDataException("Invalid note clipboard fragment.");
        foreach (var key in new[] { "openStart", "openEnd" })
            if (slice[key] is not null && (ScribDoc.Integer(slice[key]) is not { } depth || depth < 0 || depth > 64))
                throw new InvalidDataException("Invalid clipboard selection depth.");
        if (ScribDocFiles.MayHave(json)) foreach (var file in ScribDocFiles.FileNames(doc!))
        {
            if (!media.ContainsKey(file) || NoteMediaStore.Resolve("media", file) is null) throw new InvalidDataException("Invalid clipboard picture.");
            if (media[file] is { } bytes) _ = Convert.FromBase64String(ScribDoc.Text(bytes) ?? throw new InvalidDataException("Invalid clipboard bytes."));
        }
        return envelope;
    }

    private static string WithFootnotes(JsonElement content, JsonElement slice)
    {
        var blocks = content.GetRawText();
        if (slice.TryGetProperty("footnotes", out var footnotes) && footnotes.ValueKind == JsonValueKind.Array && footnotes.GetArrayLength() > 0)
            blocks = $$"""{{blocks.AsSpan().TrimEnd()[..^1]}},{"type":"footnotes","content":{{footnotes.GetRawText()}}}]""";
        return $$"""{"type":"doc","content":{{blocks}}}""";
    }

    /// <summary>The copied piece as a note, with the words of its footnotes at the end.</summary>
    internal static JsonObject Document(JsonObject slice)
    {
        var blocks = slice["content"]?.DeepClone().AsArray() ?? [];
        if (slice["footnotes"] is JsonArray { Count: > 0 } footnotes) blocks.Add((JsonNode)new JsonObject { ["type"] = "footnotes", ["content"] = footnotes.DeepClone() });
        return new() { ["type"] = "doc", ["content"] = blocks };
    }

    /// <summary>Puts the piece back as <see cref="Document"/> gave it.</summary>
    internal static void Keep(JsonObject slice, JsonObject doc)
    {
        var blocks = doc["content"]!.DeepClone().AsArray();
        if (slice["footnotes"] is JsonArray { Count: > 0 })
        {
            slice["footnotes"] = blocks[^1]!["content"]!.DeepClone();
            blocks.RemoveAt(blocks.Count - 1);
        }
        slice["content"] = blocks;
    }
}
