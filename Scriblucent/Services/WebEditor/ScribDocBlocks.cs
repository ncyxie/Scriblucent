using System.Text.Json.Nodes;

namespace Scriblucent.Services.WebEditor;

internal static class ScribDocBlocks
{
    internal static string Duplicate(string content, Guid sourceNote, Guid targetNote)
    {
        if (!content.Contains("\"blockId\"", StringComparison.Ordinal)) return content;
        if (!ScribDoc.TryParse(content, out var doc)) return content;
        var ids = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var node in ScribDoc.Descendants(doc!))
            if (ScribDoc.Text(node["attrs"]?["blockId"]) is { } id) ids[id] = Guid.NewGuid().ToString();
        if (ids.Count == 0) return content;
        foreach (var node in ScribDoc.Descendants(doc!))
        {
            if (ScribDoc.Text(node["attrs"]?["blockId"]) is { } id) node["attrs"]!["blockId"] = ids[id];
            foreach (var mark in (node["marks"] as JsonArray)?.OfType<JsonObject>() ?? [])
                if (ScribDoc.Text(mark["type"]) == "link" && Uri.TryCreate(ScribDoc.Text(mark["attrs"]?["href"]), UriKind.Absolute, out var uri)
                    && uri.Scheme == "scriblucent-note" && Guid.TryParse(uri.Host, out var note) && note == sourceNote && ids.TryGetValue(uri.Fragment.TrimStart('#'), out var fresh))
                    mark["attrs"]!["href"] = $"scriblucent-note://{targetNote}#{fresh}";
        }
        return ScribDoc.Serialize(doc!);
    }
}
