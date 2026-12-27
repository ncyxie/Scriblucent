using System.Globalization;
using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Scriblucent.Localization;

namespace Scriblucent.Services.WebEditor;

/// <summary>
/// The Windows "HTML Format" clipboard payload (CF_HTML): an HTML fragment behind a header
/// that gives the byte offsets of the document and the fragment in UTF-8.
/// </summary>
internal static class ClipboardHtml
{
    private const string HeaderFormat = "Version:0.9\r\nStartHTML:{0:D10}\r\nEndHTML:{1:D10}\r\nStartFragment:{2:D10}\r\nEndFragment:{3:D10}\r\n";
    private const string Prefix = "<html><body>\r\n<!--StartFragment-->";
    private const string Suffix = "<!--EndFragment-->\r\n</body></html>";

    internal static string Wrap(string fragment)
    {
        var startHtml = Encoding.UTF8.GetByteCount(string.Format(CultureInfo.InvariantCulture, HeaderFormat, 0, 0, 0, 0));
        var startFragment = startHtml + Encoding.UTF8.GetByteCount(Prefix);
        var endFragment = startFragment + Encoding.UTF8.GetByteCount(fragment);
        var endHtml = endFragment + Encoding.UTF8.GetByteCount(Suffix);
        return string.Format(CultureInfo.InvariantCulture, HeaderFormat, startHtml, endHtml, startFragment, endFragment)
            + Prefix + fragment + Suffix;
    }

    /// <summary>A picture's address means nothing outside the app: its bytes go along instead, so that it
    /// survives pasting into other applications.</summary>
    internal static async Task<string> WithPicturesAsync(string html)
    {
        var sources = Regex.Matches(html, "src=\"https://media\\.scriblucent/([A-Za-z0-9_.-]+)\"")
            .Select(match => match.Groups[1].Value).Distinct().ToArray();
        foreach (var file in sources)
        {
            var path = NoteMediaStore.Resolve(WebEditorHost.MediaDirectory, file);
            if (path is null || !File.Exists(path))
            {
                html = Regex.Replace(html,
                    "<img\\b[^>]*src=\"https://media\\.scriblucent/" + Regex.Escape(file) + "\"[^>]*>",
                    _ => "[" + WebUtility.HtmlEncode(LocalizationService.GetString("PictureUnavailable")) + "]");
                continue;
            }
            var bytes = await File.ReadAllBytesAsync(path);
            var mime = Path.GetExtension(file).ToLowerInvariant() switch { ".jpg" or ".jpeg" => "image/jpeg", ".gif" => "image/gif",
                ".bmp" => "image/bmp", ".webp" => "image/webp", _ => "image/png" };
            html = html.Replace($"src=\"https://media.scriblucent/{file}\"", $"src=\"data:{mime};base64,{Convert.ToBase64String(bytes)}\"", StringComparison.Ordinal);
        }
        return html;
    }

    /// <summary>The page of a CF_HTML payload, without the header before it. The whole of it, not
    /// only the marked fragment: the styles of what was copied, and the table around copied rows,
    /// lie outside the marks (the editor page cuts the fragment out, pasteHtml.ts).</summary>
    internal static string? Page(string? payload)
        => string.IsNullOrEmpty(payload) ? null : payload.IndexOf('<') is var start and >= 0 ? payload[start..] : payload;
}
