using System.IO;
using System.Text.Json.Nodes;
using Scriblucent.Models;

namespace Scriblucent.Services.WebEditor;

/// <summary>Picture references and compatibility projections; geometry lives in ScribDoc.</summary>
internal static class ScribDocImages
{
    internal static IEnumerable<JsonObject> Nodes(JsonNode? node)
    {
        if (node is not JsonObject obj) yield break;
        if (ScribDoc.Text(obj["type"]) == "image") yield return obj;
        if (obj["content"] is JsonArray children)
            foreach (var child in children)
                foreach (var image in Nodes(child)) yield return image;
    }

    internal static bool Valid(JsonObject a)
    {
        var idText=ScribDoc.Text(a["mediaId"]);
        if (!(Guid.TryParseExact(idText,"D",out var id)||Guid.TryParseExact(idText,"N",out id)) || id==Guid.Empty || !SafeFile(ScribDoc.Text(a["src"]))) return false;
        if (a["wrap"] is not null && ScribDoc.Text(a["wrap"]) is not ("inline" or "square" or "topBottom" or "inFront")) return false;
        foreach (var key in new[] { "width", "height" })
            if (a.ContainsKey(key) && (ScribDoc.Number(a[key]) is not { } value || value <= 0 || value > 100000)) return false;
        foreach (var key in new[] { "offsetX", "offsetY", "zIndex" })
            if (a[key] is not null && ScribDoc.Number(a[key]) is null) return false;
        if (a["lockAspect"] is not null && ScribDoc.Flag(a["lockAspect"]) is null) return false;
        if (a["side"] is not null && ScribDoc.Text(a["side"]) is not ("left" or "right")) return false;
        if (a["positioning"] is not null && ScribDoc.Text(a["positioning"]) != "canvas") return false;
        if (a["caption"] is { } caption)
        {
            if (caption is not JsonObject c || c.Any(p => !new[] { "label", "text", "numbering", "separator", "position", "excludeLabel" }.Contains(p.Key))
                || ScribDoc.Text(c["label"]) is null || ScribDoc.Text(c["text"]) is null || ScribDoc.Text(c["separator"]) is null
                || ScribDoc.Flag(c["excludeLabel"]) is null || ScribDoc.Number(c["numbering"]) is not { } numbering || numbering != Math.Truncate(numbering)
                || numbering is < 0 or > 5 || ScribDoc.Number(c["position"]) is not (0 or 1)) return false;
        }
        return true;
    }

    private static bool SafeFile(string? file) => file is { Length: > 0 } && file is not "." and not ".."
        && file.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '-' or '_' or '.');

    internal static JsonObject Attributes(NoteImageAttachment image, string file) => new()
    {
        ["mediaId"] = image.Id.ToString(), ["src"] = file,
        ["width"] = image.Width, ["height"] = image.Height, ["lockAspect"] = image.LockAspectRatio,
        ["wrap"] = image.WrapMode switch { NoteImageWrapMode.Inline => "inline", NoteImageWrapMode.Square => "square", NoteImageWrapMode.TopAndBottom => "topBottom", _ => "inFront" },
        ["offsetX"] = image.Left, ["offsetY"] = image.Top, ["zIndex"] = image.ZIndex,
        ["caption"] = image.CaptionLabel is null ? null : new JsonObject
        {
            ["label"] = image.CaptionLabel, ["text"] = image.CaptionText ?? "", ["numbering"] = (int)image.CaptionNumbering,
            ["separator"] = image.CaptionSeparator ?? ": ", ["position"] = (int)image.CaptionPosition, ["excludeLabel"] = image.CaptionExcludeLabel
        }
    };

    internal static List<NoteImageAttachment> Attachments(JsonObject doc, string directory, bool selfContained = false, JsonArray? layout = null)
    {
        var result = new List<NoteImageAttachment>();
        var offset = 0;
        void Visit(JsonObject node)
        {
            var type = ScribDoc.Text(node["type"]);
            if (type == "text") offset += ScribDoc.Text(node["text"])?.Length ?? 0;
            if (type == "mathInline") offset++;
            if (type == "image" && node["attrs"] is JsonObject a)
            {
                var c = a["caption"] as JsonObject;
                var file = ScribDoc.Text(a["src"]) ?? "";
                var path = NoteMediaStore.Resolve(directory, file);
                result.Add(new NoteImageAttachment
                {
                    Id = Guid.Parse(ScribDoc.Text(a["mediaId"])!), DataFilePath = selfContained ? "" : file,
                    Data = selfContained && path is not null && File.Exists(path) ? Convert.ToBase64String(File.ReadAllBytes(path)) : "",
                    Width = ScribDoc.Number(a["width"]) ?? 200, Height = ScribDoc.Number(a["height"]) ?? 150,
                    Left = ScribDoc.Number(a["offsetX"]) ?? 0, Top = ScribDoc.Number(a["offsetY"]) ?? 0,
                    WrapMode = ScribDoc.Text(a["wrap"]) switch { "square" => NoteImageWrapMode.Square, "topBottom" => NoteImageWrapMode.TopAndBottom, "inFront" => NoteImageWrapMode.None, _ => NoteImageWrapMode.Inline },
                    LockAspectRatio = ScribDoc.Flag(a["lockAspect"]) != false, InlineAnchorOffset = offset,
                    ZIndex = ScribDoc.Integer(a["zIndex"]) ?? 0, CaptionLabel = ScribDoc.Text(c?["label"]), CaptionText = ScribDoc.Text(c?["text"]) ?? "",
                    CaptionNumbering = (CaptionNumbering)(ScribDoc.Integer(c?["numbering"]) ?? 0), CaptionSeparator = ScribDoc.Text(c?["separator"]) ?? ": ",
                    CaptionPosition = (CaptionPosition)(ScribDoc.Integer(c?["position"]) ?? 0), CaptionExcludeLabel = ScribDoc.Flag(c?["excludeLabel"]) == true
                });
                offset++;
            }
            foreach (var child in (node["content"] as JsonArray ?? []).OfType<JsonObject>()) Visit(child);
            if (type is "paragraph" or "heading" or "hardBreak") offset++;
        }
        Visit(doc);
        foreach (var position in layout?.OfType<JsonObject>() ?? [])
            if (Guid.TryParse(ScribDoc.Text(position["id"]), out var id) && result.FirstOrDefault(i => i.Id == id) is { } image
                && ScribDoc.Number(position["x"]) is { } x && ScribDoc.Number(position["y"]) is { } y) { image.Left = x; image.Top = y; }
        return result;
    }

    internal static void Materialize(JsonObject doc, IEnumerable<NoteImageAttachment> images, string directory)
    {
        var attachments = images.GroupBy(i => i.Id).ToDictionary(g => g.Key, g => g.First());
        foreach (var node in Nodes(doc))
        {
            var a = node["attrs"]!.AsObject();
            if (!Guid.TryParse(ScribDoc.Text(a["mediaId"]), out var id) || !attachments.TryGetValue(id, out var image)) continue;
            var current = NoteMediaStore.Resolve(directory, ScribDoc.Text(a["src"]));
            if (string.IsNullOrEmpty(image.Data) && current is not null && File.Exists(current)) continue;
            var bytes = !string.IsNullOrEmpty(image.Data) ? Convert.FromBase64String(image.Data) : NoteMediaStore.Read(image, directory);
            if (bytes is { Length: > 0 }) a["src"] = NoteMediaStore.Put(directory, id, bytes);
        }
    }
}
