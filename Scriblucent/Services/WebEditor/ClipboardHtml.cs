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
    private const string StartMarker = "<!--StartFragment-->";
    private const string EndMarker = "<!--EndFragment-->";

    internal static string Wrap(string fragment)
    {
        var startHtml = Encoding.UTF8.GetByteCount(string.Format(CultureInfo.InvariantCulture, HeaderFormat, 0, 0, 0, 0));
        var startFragment = startHtml + Encoding.UTF8.GetByteCount(Prefix);
        var endFragment = startFragment + Encoding.UTF8.GetByteCount(fragment);
        var endHtml = endFragment + Encoding.UTF8.GetByteCount(Suffix);
        return string.Format(CultureInfo.InvariantCulture, HeaderFormat, startHtml, endHtml, startFragment, endFragment)
            + Prefix + fragment + Suffix;
    }

    /// <summary>The fragment of a CF_HTML payload (between its markers, else the body, else all
    /// of it). The header's offsets are UTF-8 bytes, so the markers are the reliable anchors.</summary>
    internal static string? Fragment(string? payload)
    {
        if (string.IsNullOrEmpty(payload)) return null;
        var start = payload.IndexOf(StartMarker, StringComparison.OrdinalIgnoreCase);
        var end = payload.IndexOf(EndMarker, StringComparison.OrdinalIgnoreCase);
        if (start >= 0 && end > start)
            return payload[(start + StartMarker.Length)..end];

        var body = payload.IndexOf("<body", StringComparison.OrdinalIgnoreCase);
        if (body >= 0 && payload.IndexOf('>', body) is var open and > 0)
        {
            var close = payload.LastIndexOf("</body>", StringComparison.OrdinalIgnoreCase);
            return close > open ? payload[(open + 1)..close] : payload[(open + 1)..];
        }

        var html = payload.IndexOf("<html", StringComparison.OrdinalIgnoreCase);
        return html >= 0 ? payload[html..] : payload;
    }
}
