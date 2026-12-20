using System.IO;
using System.Text.Json.Nodes;
using Scriblucent.Models;

namespace Scriblucent.Services.WebEditor;

internal static class ScribDocFiles
{
    internal static bool Valid(JsonObject? attrs) => attrs is not null
        && (Guid.TryParseExact(ScribDoc.Text(attrs["mediaId"]), "D", out _) || Guid.TryParseExact(ScribDoc.Text(attrs["mediaId"]), "N", out _))
        && SafeFile(ScribDoc.Text(attrs["src"]))
        && ScribDoc.Text(attrs["name"]) is { Length: > 0 and <= 512 }
        && (attrs["size"] is null || ScribDoc.Number(attrs["size"]) is { } size && size is >= 0 and <= 9007199254740991 && size == Math.Truncate(size))
        && ScribDoc.Text(attrs["mime"]) is { Length: > 0 and <= 128 } mime && System.Text.RegularExpressions.Regex.IsMatch(mime, @"^[a-zA-Z0-9.+-]+/[a-zA-Z0-9.+-]+$");

    internal static bool SafeFile(string? file) => file is { Length: > 0 } && file is not "." and not ".." && file.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or '.');

    internal static List<NoteFileAttachment> Attachments(JsonObject doc) => Read(doc).Files;

    /// <summary>The picture files and the attached files a note names, in one pass over its blocks.</summary>
    private static (List<string> Pictures, List<NoteFileAttachment> Files) Read(JsonObject doc)
    {
        List<string> pictures = [];
        List<NoteFileAttachment> files = [], icons = [];
        void Visit(JsonObject node)
        {
            switch (ScribDoc.Text(node["type"]))
            {
                case "image" when ScribDoc.Text(node["attrs"]?["src"]) is { } picture:
                    pictures.Add(picture);
                    break;
                case "attachment" when Valid(node["attrs"] as JsonObject):
                    files.Add(new NoteFileAttachment
                    {
                        Id = Guid.Parse(ScribDoc.Text(node["attrs"]?["mediaId"])!), DataFilePath = ScribDoc.Text(node["attrs"]?["src"])!,
                        Name = ScribDoc.Text(node["attrs"]?["name"])!, Mime = ScribDoc.Text(node["attrs"]?["mime"])!, Size = (long)(ScribDoc.Number(node["attrs"]?["size"]) ?? 0)
                    });
                    break;
                case "callout" when SafeFile(ScribDoc.Text(node["attrs"]?["iconSrc"])):
                    var icon = ScribDoc.Text(node["attrs"]?["iconSrc"])!;
                    icons.Add(new NoteFileAttachment { Id = IconId(icon), DataFilePath = icon, Name = "Callout icon", Mime = "image/png" });
                    break;
            }
            foreach (var child in node["content"] as JsonArray ?? [])
                if (child is JsonObject obj) Visit(obj);
        }
        Visit(doc);
        return (pictures, files.Concat(icons).DistinctBy(f => f.Id).ToList());
    }

    private static Guid IconId(string file) => Guid.TryParse(file.Split('-')[0], out var id) ? id : new Guid(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(file)).AsSpan(0, 16));
    internal static IEnumerable<NoteFileAttachment> All(NoteDocument note) => note.Attachments.Concat(note.EditHistory.SelectMany(h => h.Attachments ?? []));
    /// <summary>Whether a note's stored text names any file; most name none, and need no search.</summary>
    internal static bool MayHave(string content)
        => content.Contains("\"mediaId\"", StringComparison.Ordinal) || content.Contains("\"iconSrc\"", StringComparison.Ordinal);

    internal static IReadOnlyList<string> FileNames(JsonObject doc)
    {
        var (pictures, files) = Read(doc);
        return pictures.Concat(files.Select(f => f.DataFilePath)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }
    internal static string Mime(string name) => Path.GetExtension(name).ToLowerInvariant() switch
    { ".pdf" => "application/pdf", ".mp3" => "audio/mpeg", ".wav" => "audio/wav", ".mp4" => "video/mp4", ".webm" => "video/webm", _ => "application/octet-stream" };
}
