using System.IO;
using System.Text.Json.Nodes;

namespace Scriblucent.Services.WebEditor;

/// <summary>Lossless app clipboard data, independent of the source editor and media folder.</summary>
internal static class DocumentFragment
{
    internal const string ClipboardFormat = "Scriblucent.DocumentFragment";
    internal static JsonObject Capture(JsonObject slice, string directory)
    {
        var media = new JsonObject();
        foreach (var image in ScribDocImages.Nodes(Document(slice)))
        {
            var file = ScribDoc.Text(image["attrs"]?["src"])!;
            var path = NoteMediaStore.Resolve(directory, file);
            media[file] = path is not null && File.Exists(path) ? Convert.ToBase64String(File.ReadAllBytes(path)) : null;
        }
        return new JsonObject { ["version"] = 1, ["slice"] = slice.DeepClone(), ["media"] = media };
    }

    internal static JsonObject Read(string json)
    {
        if (JsonNode.Parse(json) is not JsonObject envelope || ScribDoc.Integer(envelope["version"]) != 1
            || envelope["slice"] is not JsonObject slice || envelope["media"] is not JsonObject media
            || !ScribDoc.TryParse(ScribDoc.Serialize(Document(slice)), out _)) throw new InvalidDataException("Invalid note clipboard fragment.");
        foreach (var key in new[] { "openStart", "openEnd" })
            if (slice[key] is not null && (ScribDoc.Integer(slice[key]) is not { } depth || depth < 0 || depth > 64))
                throw new InvalidDataException("Invalid clipboard selection depth.");
        foreach (var image in ScribDocImages.Nodes(Document(slice)))
        {
            var file = ScribDoc.Text(image["attrs"]?["src"])!;
            if (!media.ContainsKey(file) || NoteMediaStore.Resolve("media", file) is null) throw new InvalidDataException("Invalid clipboard picture.");
            if (media[file] is { } bytes) _ = Convert.FromBase64String(ScribDoc.Text(bytes) ?? throw new InvalidDataException("Invalid clipboard bytes."));
        }
        return envelope;
    }

    internal static JsonObject Document(JsonObject slice) => new() { ["type"] = "doc", ["content"] = slice["content"]?.DeepClone() ?? new JsonArray() };
}
