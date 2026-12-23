using System.Globalization;
using System.Text;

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

    /// <summary>The page of a CF_HTML payload, without the header before it. The whole of it, not
    /// only the marked fragment: the styles of what was copied, and the table around copied rows,
    /// lie outside the marks (the editor page cuts the fragment out, pasteHtml.ts).</summary>
    internal static string? Page(string? payload)
        => string.IsNullOrEmpty(payload) ? null : payload.IndexOf('<') is var start and >= 0 ? payload[start..] : payload;
}
