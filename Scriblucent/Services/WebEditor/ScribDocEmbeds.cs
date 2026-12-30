using System.Text.Json.Nodes;

namespace Scriblucent.Services.WebEditor;

/// <summary>Notes shown inside a note ("noteEmbed"): which part of the other note that is, by a block's id or
/// by a heading's words. Drawn on the page by embeds.ts; <see cref="EmbeddedNotes"/> brings them there.</summary>
internal static class ScribDocEmbeds
{
    internal const string Type = "noteEmbed";

    private static string? TypeOf(JsonObject node) => ScribDoc.Text(node["type"]);
    private static IEnumerable<JsonObject> Blocks(JsonObject node) => (node["content"] as JsonArray)?.OfType<JsonObject>() ?? [];
    internal static Guid Note(JsonObject embed) => Guid.TryParse(ScribDoc.Text(embed["attrs"]?["note"]), out var id) ? id : default;
    internal static bool IsWhole(JsonObject? part) => ScribDoc.Text(part?["block"]) is null && ScribDoc.Text(part?["heading"]) is null;

    /// <summary>A heading's level; a section's that has one too; 0 for anything else.</summary>
    private static int Level(JsonObject node) => TypeOf(node) switch
    {
        "heading" => ScribDoc.Integer(node["attrs"]?["level"]) ?? 1,
        "toggle" => ScribDoc.Integer(node["attrs"]?["level"]) ?? 0,
        _ => 0
    };
    private static string Words(JsonObject node) => string.Concat(ScribDoc.Descendants(TypeOf(node) == "toggle" ? Blocks(node).First() : node).Select(n => ScribDoc.Text(n["text"]))).Trim();

    internal static List<(JsonObject Node, int Level, string Words)> Headings(JsonObject doc)
        => ScribDoc.Descendants(doc).Where(node => Level(node) > 0).Select(node => (node, Level(node), Words(node))).ToList();

    /// <summary>The parts there are to choose from.</summary>
    internal static JsonArray Parts(JsonObject doc)
    {
        var headings = Headings(doc);
        return new(headings.Select((heading, nth) => (JsonNode?)new JsonObject
        {
            ["level"] = heading.Level, ["heading"] = heading.Words, ["nth"] = nth, ["of"] = headings.Count, ["block"] = ScribDoc.Text(heading.Node["attrs"]?["blockId"])
        }).Where(part => ScribDoc.Text(part!["heading"]) is { Length: > 0 }).ToArray());
    }

    /// <summary>The block a part begins with; null when it is not in the note any more. A heading is found by its
    /// words, the nearest to where it was; reworded, by its place, as long as there are as many as before.</summary>
    internal static JsonObject? Begin(JsonObject doc, JsonObject part)
    {
        if (ScribDoc.Text(part["block"]) is { } block)
            return ScribDoc.Descendants(doc).FirstOrDefault(node => string.Equals(ScribDoc.Text(node["attrs"]?["blockId"]), block, StringComparison.OrdinalIgnoreCase));
        var headings = Headings(doc); var nth = ScribDoc.Integer(part["nth"]) ?? 0;
        var found = headings.Select((heading, at) => (heading, at)).Where(one => one.heading.Words == ScribDoc.Text(part["heading"])).OrderBy(one => Math.Abs(one.at - nth)).FirstOrDefault();
        return found.heading.Node ?? (nth < headings.Count && headings.Count == ScribDoc.Integer(part["of"]) ? headings[nth].Node : null);
    }

    /// <summary>What is shown: the whole note, or the part, a heading with all that is under it. Its own copy, with
    /// the footnotes it has numbers for. Null when the part is not there.</summary>
    /// <param name="limit">About how many characters of the stored text to take at most; the first block always comes.</param>
    internal static JsonArray? Take(JsonObject doc, JsonObject part, int limit, out bool rest)
    {
        rest = false;
        List<JsonObject> blocks;
        if (IsWhole(part)) blocks = Blocks(doc).Where(block => TypeOf(block) != "footnotes").ToList();
        else
        {
            if (Begin(doc, part) is not { } first) return null;
            var level = TypeOf(first) == "heading" ? Level(first) : 0;
            blocks = [first];
            if (level > 0) blocks.AddRange(first.Parent!.AsArray().OfType<JsonObject>().SkipWhile(block => block != first).Skip(1)
                .TakeWhile(block => TypeOf(block) != "footnotes" && (Level(block) == 0 || Level(block) > level)));
        }
        var taken = new JsonArray(); var length = 0;
        foreach (var block in blocks)
        {
            if (length > 0 && length >= limit) { rest = true; break; }
            // A list's item or a cell cannot stand by itself: what is in it can.
            var pieces = TypeOf(block) is { } type && ScribDoc.IsBlock(type) ? [block] : Blocks(block);
            foreach (var piece in pieces) { taken.Add(piece.DeepClone()); length += piece.ToJsonString().Length; }
        }
        AddFootnotes(taken, ScribDocFootnotes.Notes(ScribDocFootnotes.List(doc)));
        return taken;
    }

    /// <summary>The note with the text of the notes it shows in their place, each under its name: for files that
    /// other programs read. A note shown inside a shown one is its name alone, as on the page.</summary>
    internal static JsonObject Filled(JsonObject doc, Func<Guid, (string Title, JsonObject? Doc)?> note)
    {
        if (!ScribDoc.Descendants(doc).Any(node => TypeOf(node) == Type)) return doc;
        var filled = (JsonObject)doc.DeepClone(); var footnotes = ScribDocFootnotes.Notes(ScribDocFootnotes.List(filled)).Select(words => (JsonObject)words.DeepClone()).ToList();
        void Fill(JsonObject node)
        {
            if (node["content"] is not JsonArray children) return;
            for (var i = 0; i < children.Count; i++)
            {
                if (children[i] is not JsonObject child) continue;
                if (TypeOf(child) != Type) { Fill(child); continue; }
                var attrs = child["attrs"]!.AsObject(); var source = note(Note(child));
                children[i] = Name(source?.Title ?? ScribDoc.Text(attrs["title"]));
                if (source?.Doc is not { } from || Take(from, attrs, int.MaxValue, out _) is not { } content) continue;
                foreach (var block in content.OfType<JsonObject>().ToList())
                {
                    if (TypeOf(block) == "footnotes") { footnotes.AddRange(Blocks(block).Select(words => (JsonObject)words.DeepClone())); continue; }
                    children.Insert(++i, TypeOf(block) == Type ? Name(ScribDoc.Text(block["attrs"]?["title"])) : block.DeepClone());
                }
            }
        }
        Fill(filled);
        var blocks = filled["content"]!.AsArray();
        if (ScribDocFootnotes.List(filled) is { } list) blocks.Remove(list);
        AddFootnotes(blocks, footnotes);
        return filled;
    }

    private static JsonObject Name(string? title) => new()
    {
        ["type"] = "paragraph",
        ["content"] = string.IsNullOrWhiteSpace(title) ? new JsonArray() : new JsonArray(new JsonObject { ["type"] = "text", ["text"] = title, ["marks"] = new JsonArray(new JsonObject { ["type"] = "bold" }) })
    };

    /// <summary>Ends the blocks with the words of their footnotes, in the order of the numbers.</summary>
    private static void AddFootnotes(JsonArray blocks, IEnumerable<JsonObject> notes)
    {
        var words = notes.GroupBy(note => ScribDoc.Text(note["attrs"]?["id"]) ?? "", StringComparer.OrdinalIgnoreCase).ToDictionary(same => same.Key, same => same.First(), StringComparer.OrdinalIgnoreCase);
        var used = blocks.OfType<JsonObject>().SelectMany(ScribDoc.Descendants).Where(node => TypeOf(node) == "footnoteRef").Select(node => ScribDoc.Text(node["attrs"]?["id"]) ?? "")
            .Distinct(StringComparer.OrdinalIgnoreCase).Where(words.ContainsKey).Select(id => words[id].DeepClone()).ToArray();
        if (used.Length > 0) blocks.Add((JsonNode)new JsonObject { ["type"] = "footnotes", ["content"] = new JsonArray(used) });
    }
}
