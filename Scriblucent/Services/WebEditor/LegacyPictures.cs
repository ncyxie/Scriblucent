using System.IO;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Scriblucent.Models;

namespace Scriblucent.Services.WebEditor;

/// <summary>One-time attachment/slot conversion. Never instantiates a live editor or writes files.</summary>
internal static partial class LegacyPictures
{
    internal sealed class InvalidPictureException(string message) : Exception(message);
    internal static JsonObject Attach(JsonObject doc, NoteDocument note, IReadOnlyList<NoteImageAttachment>? embedded = null)
    {
        var images = (note.Images ?? []).Concat(embedded ?? []).ToList();
        if (images.Count == 0 && !ScribDocText.Plain(doc).Contains("\uFFFC") && !ScribDocText.Plain(doc).Contains("[[ScriblucentImage:")) return doc;
        if (images.Any(i => i.Id == Guid.Empty || !double.IsFinite(i.Width) || !double.IsFinite(i.Height) || i.Width <= 0 || i.Height <= 0
            || !double.IsFinite(i.Left) || !double.IsFinite(i.Top)) || images.Select(i => i.Id).Distinct().Count() != images.Count)
            throw new InvalidPictureException("Invalid legacy picture geometry or identity.");
        var used = new HashSet<Guid>();
        var inline = images.Where(i => i.WrapMode == NoteImageWrapMode.Inline).OrderBy(i => i.InlineAnchorOffset ?? int.MaxValue).ToArray();
        JsonObject Picture(NoteImageAttachment image)
        {
            used.Add(image.Id);
            var file = image.DataFilePath;
            if (string.IsNullOrEmpty(file)) file = string.IsNullOrEmpty(image.Data) ? image.Id.ToString("N") + "-missing.png"
                : NoteMediaStore.FileName(image.Id, Convert.FromBase64String(image.Data));
            var attrs = ScribDocImages.Attributes(image, file);
            if (images.All(i=>i.ZIndex==0)) attrs["zIndex"]=images.IndexOf(image);
            if (!ScribDocImages.Valid(attrs)) throw new InvalidPictureException("Unsupported legacy picture metadata.");
            return new JsonObject { ["type"] = "image", ["attrs"] = attrs };
        }
        var paragraphs = new List<JsonObject>();
        void Visit(JsonObject block)
        {
            if (ScribDoc.Text(block["type"]) == "image") { used.Add(Guid.Parse(ScribDoc.Text(block["attrs"]?["mediaId"])!)); return; }
            if (ScribDoc.Text(block["type"]) is "paragraph" or "heading") paragraphs.Add(block);
            if (block["content"] is not JsonArray content) return;
            for (var i = 0; i < content.Count; i++)
            {
                if (content[i] is not JsonObject child) continue;
                if (ScribDoc.Text(child["type"]) != "text") { Visit(child); continue; }
                var runs = new List<(JsonObject Node, int Start, int Length)>();
                var joined = new System.Text.StringBuilder();
                var end = i;
                while (end < content.Count && content[end] is JsonObject run && ScribDoc.Text(run["type"]) == "text")
                {
                    var value = ScribDoc.Text(run["text"]) ?? "";
                    runs.Add((run, joined.Length, value.Length)); joined.Append(value); end++;
                }
                var text = joined.ToString();
                var matches = Slots().Matches(text);
                if (matches.Count == 0) { i = end - 1; continue; }
                var replacement = new List<JsonObject>(); var start = 0;
                void Text(int from, int to)
                {
                    foreach (var run in runs)
                    {
                        var left = Math.Max(from, run.Start); var right = Math.Min(to, run.Start + run.Length);
                        if (right <= left) continue;
                        var copy = (JsonObject)run.Node.DeepClone(); copy["text"] = text[left..right]; replacement.Add(copy);
                    }
                }
                foreach (Match match in matches)
                {
                    Text(start, match.Index);
                    var image = Guid.TryParse(match.Groups[1].Value, out var known) ? images.FirstOrDefault(i => i.Id == known)
                        : inline.FirstOrDefault(i => !used.Contains(i.Id));
                    if (image is null || used.Contains(image.Id)) throw new InvalidPictureException("The picture slot has no unique attachment.");
                    var picture = Picture(image);
                    var marks = runs.First(r => r.Start <= match.Index && r.Start + r.Length > match.Index).Node["marks"];
                    if (marks is not null) picture["marks"] = marks.DeepClone();
                    replacement.Add(picture); start = match.Index + match.Length;
                }
                Text(start, text.Length);
                for (var remove = end - i; remove > 0; remove--) content.RemoveAt(i);
                foreach (var run in replacement) content.Insert(i++, run);
                i--;
            }
        }
        Visit(doc);
        if (paragraphs.Count == 0 && images.Count > 0) throw new InvalidPictureException("The picture has no paragraph anchor.");
        foreach (var image in images.Where(i => !used.Contains(i.Id)))
        {
            if (image.WrapMode == NoteImageWrapMode.Inline) throw new InvalidPictureException("The inline picture has no text slot.");
            var index = 0;
            var picture = Picture(image);
            picture["attrs"]!["offsetY"] = Math.Max(0, image.Top);
            picture["attrs"]!["side"] = image.Left + image.Width / 2 > (note.PreviewLayoutWidth ?? 720) / 2 ? "right" : "left";
            var content = paragraphs[index]["content"] as JsonArray;
            if (content is null) paragraphs[index]["content"] = content = new JsonArray();
            content.Insert(0, picture);
        }
        return doc;
    }

    [GeneratedRegex("\uFFFC|\\[\\[ScriblucentImage:([^\\]]+)\\]\\]")]
    private static partial Regex Slots();
}
