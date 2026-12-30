using System.Globalization;
using System.Text.Json.Nodes;

namespace Scriblucent.Services.WebEditor;

/// <summary>A note's footnotes: numbers in the text ("footnoteRef") and, as the note's last block, the
/// list of their words. The page keeps the list in the numbers' order (footnotes.ts), so a place in it
/// is the number.</summary>
internal static class ScribDocFootnotes
{
    internal static JsonObject? List(JsonObject doc)
        => (doc["content"] as JsonArray)?.LastOrDefault() is JsonObject last && ScribDoc.Text(last["type"]) == "footnotes" ? last : null;

    internal static Dictionary<string, int> Numbers(JsonObject doc)
    {
        var numbers = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var note in Notes(List(doc))) if (ScribDoc.Text(note["attrs"]?["id"]) is { } id) numbers.TryAdd(id, numbers.Count + 1);
        return numbers;
    }

    internal static IEnumerable<JsonObject> Notes(JsonObject? list) => (list?["content"] as JsonArray)?.OfType<JsonObject>() ?? [];

    /// <summary>Turns them, in place, into what every reader of a note knows: numbers as text, and the
    /// words as paragraphs under a line at the end.</summary>
    /// <param name="raised">Numbers raised over the line, for text with formatting; otherwise in brackets.</param>
    internal static JsonObject Plain(JsonObject doc, bool raised)
    {
        if (List(doc) is not { } list) return doc;
        var numbers = Numbers(doc);
        void Rewrite(JsonObject node)
        {
            if (node["content"] is not JsonArray children) return;
            for (var i = 0; i < children.Count; i++)
                if (children[i] is not JsonObject child) continue;
                else if (ScribDoc.Text(child["type"]) != "footnoteRef") Rewrite(child);
                else if (numbers.TryGetValue(ScribDoc.Text(child["attrs"]?["id"]) ?? "", out var number)) children[i] = Number(number, raised);
                else children.RemoveAt(i--);
        }
        Rewrite(doc);
        var blocks = doc["content"]!.AsArray();
        blocks.RemoveAt(blocks.Count - 1);
        blocks.Add((JsonNode)new JsonObject { ["type"] = "horizontalRule" });
        var at = 0;
        foreach (var note in Notes(list))
        {
            var words = (note["content"] as JsonArray)?.OfType<JsonObject>().Select(block => (JsonObject)block.DeepClone()).ToList() ?? [];
            if (words.FirstOrDefault() is not { } first || ScribDoc.Text(first["type"]) != "paragraph") words.Insert(0, first = new JsonObject { ["type"] = "paragraph" });
            if (first["content"] is not JsonArray line) first["content"] = line = [];
            line.Insert(0, new JsonObject { ["type"] = "text", ["text"] = " " });
            line.Insert(0, Number(++at, raised));
            foreach (var block in words) blocks.Add((JsonNode)block);
        }
        return doc;
    }

    private static JsonObject Number(int number, bool raised)
    {
        var text = number.ToString(CultureInfo.InvariantCulture);
        return raised ? new() { ["type"] = "text", ["text"] = text, ["marks"] = new JsonArray(new JsonObject { ["type"] = "superscript" }) } : new() { ["type"] = "text", ["text"] = $"[{text}]" };
    }
}
