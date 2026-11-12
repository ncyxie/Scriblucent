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

    internal static List<NoteFileAttachment> Attachments(JsonObject doc) => ScribDoc.Descendants(doc)
        .Where(n => ScribDoc.Text(n["type"]) == "attachment" && Valid(n["attrs"] as JsonObject)).Select(n => new NoteFileAttachment
        {
            Id = Guid.Parse(ScribDoc.Text(n["attrs"]?["mediaId"])!), DataFilePath = ScribDoc.Text(n["attrs"]?["src"])!,
            Name = ScribDoc.Text(n["attrs"]?["name"])!, Mime = ScribDoc.Text(n["attrs"]?["mime"])!, Size = (long)(ScribDoc.Number(n["attrs"]?["size"]) ?? 0)
        }).Concat(ScribDoc.Descendants(doc).Where(n => ScribDoc.Text(n["type"]) == "callout" && SafeFile(ScribDoc.Text(n["attrs"]?["iconSrc"])))
            .Select(n => new NoteFileAttachment { Id = IconId(ScribDoc.Text(n["attrs"]?["iconSrc"])!), DataFilePath = ScribDoc.Text(n["attrs"]?["iconSrc"])!, Name = "Callout icon", Mime = "image/png" }))
        .DistinctBy(f => f.Id).ToList();

    private static Guid IconId(string file) => Guid.TryParse(file.Split('-')[0], out var id) ? id : new Guid(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(file)).AsSpan(0, 16));
    internal static IEnumerable<NoteFileAttachment> All(NoteDocument note) => note.Attachments.Concat(note.EditHistory.SelectMany(h => h.Attachments ?? []));
    internal static IEnumerable<string> FileNames(JsonObject doc) => ScribDocImages.Nodes(doc).Select(n => ScribDoc.Text(n["attrs"]?["src"])!).Concat(Attachments(doc).Select(f => f.DataFilePath)).Distinct(StringComparer.OrdinalIgnoreCase);
    internal static string Mime(string name) => Path.GetExtension(name).ToLowerInvariant() switch
    { ".pdf" => "application/pdf", ".mp3" => "audio/mpeg", ".wav" => "audio/wav", ".mp4" => "video/mp4", ".webm" => "video/webm", _ => "application/octet-stream" };
}
