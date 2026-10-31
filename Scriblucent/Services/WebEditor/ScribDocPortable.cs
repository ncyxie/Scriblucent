using System.Text.Json.Nodes;
using Scriblucent.Models;

namespace Scriblucent.Services.WebEditor;

/// <summary>Portable output is an owned projection; the editable document stays unchanged.</summary>
internal static class ScribDocPortable
{
    internal static JsonObject Project(JsonObject source, JsonArray? layout = null, JsonObject? captionText = null)
    {
        var doc = (JsonObject)source.DeepClone();
        var positions = (layout ?? []).OfType<JsonObject>().Where(p => ScribDoc.Text(p["id"]) is not null)
            .GroupBy(p => ScribDoc.Text(p["id"])!).ToDictionary(g => g.Key, g => ScribDoc.Number(g.First()["y"]) ?? 0);
        var counts = new Dictionary<string, int>(); var captions = new Dictionary<string, string>();
        foreach (var node in ScribDocImages.Nodes(doc).OrderBy(n => positions.GetValueOrDefault(ScribDoc.Text(n["attrs"]?["mediaId"]) ?? "", 0)))
        {
            if (node["attrs"]?["caption"] is not JsonObject c) continue;
            var label = ScribDoc.Text(c["label"]) ?? ""; var number = counts.GetValueOrDefault(label) + 1; counts[label] = number;
            var ordinal = CaptionFormatter.Number(number, (CaptionNumbering)(ScribDoc.Integer(c["numbering"]) ?? 0));
            var prefix = ScribDoc.Flag(c["excludeLabel"]) == true ? ordinal : $"{label} {ordinal}".Trim();
            var text = ScribDoc.Text(c["text"]) ?? "";
            captions[ScribDoc.Text(node["attrs"]?["mediaId"])!] = (prefix + (text.Length > 0 ? ScribDoc.Text(c["separator"]) : "") + text).Trim();
        }
        void Rewrite(JsonObject node)
        {
            if (node["content"] is not JsonArray children) return;
            for (var i = 0; i < children.Count; i++)
            {
                if (children[i] is not JsonObject child) continue;
                if (ScribDoc.Text(child["type"]) != "image") { Rewrite(child); continue; }
                var attrs = child["attrs"]!.AsObject(); attrs["wrap"] = "inline";
                if (!captions.TryGetValue(ScribDoc.Text(attrs["mediaId"])!, out var text)) continue;
                text = ScribDoc.Text(captionText?[ScribDoc.Text(attrs["mediaId"])!]) ?? text;
                var above = ScribDoc.Integer(attrs["caption"]?["position"]) == 1; attrs["caption"] = null;
                if (text.Length == 0) continue;
                var caption = new JsonObject { ["type"] = "text", ["text"] = text };
                var items = new[] { Break(), caption, Break() };
                var at = above ? i : i + 1;
                foreach (var item in items) children.Insert(at++, item);
                i += items.Length;
            }
        }
        Rewrite(doc); return doc;
    }
    private static JsonObject Break() => new() { ["type"] = "hardBreak" };
}
