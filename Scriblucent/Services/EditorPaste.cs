using System.IO;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using Scriblucent.Models;

namespace Scriblucent.Services;

/// <summary>Chooses how a clipboard fragment enters a note. Keep formatting inserts the
/// source font and styles. Either text paste then takes the note's line spacing.
/// A photo is pasted as the note's own photo, even when the clipboard wraps it in HTML.</summary>
internal static class EditorPaste
{
    internal enum PasteAction
    {
        RichFragment,
        PlainText,
        Image
    }

    internal static bool HasRichFormatting(IDataObject data)
        => !string.IsNullOrEmpty(ReadText(data, DataFormats.Rtf))
            || !string.IsNullOrEmpty(ReadText(data, DataFormats.Html));

    /// <summary>True when the clipboard is a picture rather than words. An HTML or RTF
    /// wrapper around that picture does not make it formatted text.</summary>
    internal static bool IsPhoto(IDataObject data)
        => IsImageData(data)
            && !HasProse(PlainText(data))
            && !HasProse(HtmlVisibleText(ReadText(data, DataFormats.Html)));

    /// <summary>Keep-formatting and paste-as-text apply to copied words, not to a photo.</summary>
    internal static bool OffersTextPasteChoices(IDataObject data)
        => HasRichFormatting(data) && !IsPhoto(data);

    internal static PasteAction Resolve(EditorPasteMode mode, IDataObject data)
    {
        if (IsPhoto(data))
            return PasteAction.Image;
        if (mode == EditorPasteMode.KeepFormatting && HasRichFormatting(data))
            return PasteAction.RichFragment;
        if (IsImageData(data) && !HasText(data))
            return PasteAction.Image;
        return PasteAction.PlainText;
    }

    internal static string? PlainText(IDataObject data)
        => ReadText(data, DataFormats.UnicodeText) ?? ReadText(data, DataFormats.Text);

    private static bool HasText(IDataObject data)
        => !string.IsNullOrEmpty(PlainText(data));

    private static bool HasProse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return false;

        var stripped = text.Replace('\uFFFC', ' ');
        stripped = UrlPattern.Replace(stripped, " ");
        return stripped.Any(char.IsLetterOrDigit);
    }

    private static string? HtmlVisibleText(string? html)
    {
        if (string.IsNullOrEmpty(html))
            return null;

        const string fragmentStart = "<!--StartFragment-->";
        const string fragmentEnd = "<!--EndFragment-->";
        var start = html.IndexOf(fragmentStart, StringComparison.OrdinalIgnoreCase);
        var end = html.IndexOf(fragmentEnd, StringComparison.OrdinalIgnoreCase);
        string body;
        if (start >= 0 && end > start)
            body = html.Substring(start + fragmentStart.Length, end - start - fragmentStart.Length);
        else
        {
            var htmlStart = html.IndexOf("<html", StringComparison.OrdinalIgnoreCase);
            body = htmlStart >= 0 ? html[htmlStart..] : html;
        }

        body = ImageTag.Replace(body, " ");
        body = HtmlTag.Replace(body, " ");
        return WebUtility.HtmlDecode(body);
    }

    private static readonly Regex UrlPattern = new(@"https?://\S+", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex ImageTag = new(@"<img\b[^>]*>", RegexOptions.IgnoreCase | RegexOptions.Compiled);
    private static readonly Regex HtmlTag = new(@"<[^>]+>", RegexOptions.Compiled);

    private static bool IsImageData(IDataObject data)
    {
        try
        {
            return data.GetDataPresent(DataFormats.Bitmap)
                || data.GetDataPresent(DataFormats.Dib)
                || data.GetDataPresent(DataFormats.Tiff)
                || data.GetDataPresent("PNG");
        }
        catch (System.Runtime.InteropServices.COMException)
        {
            return false;
        }
    }

    private static string? ReadText(IDataObject data, string format)
        => Read(data, format) switch
        {
            string text => text,
            MemoryStream stream => ReadStream(stream),
            _ => null
        };

    /// <summary>One format of the clipboard. While another program has the clipboard open (Windows'
    /// own history, a clipboard manager), a format that is there reads as nothing or as empty text,
    /// without an error (3 in 100 reads right after a copy); within some 35 ms it reads right.</summary>
    internal static object? Read(IDataObject data, string format)
    {
        for (var attempt = 0; ; attempt++)
        {
            object? value = null;
            try
            {
                if (!data.GetDataPresent(format)) return null;
                if ((value = data.GetData(format)) is not (null or "")) return value;
            }
            catch (System.Runtime.InteropServices.COMException) { }
            if (attempt == 20) return value;
            System.Threading.Thread.Sleep(5);
        }
    }

    private static string ReadStream(MemoryStream stream)
    {
        using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, leaveOpen: true);
        return reader.ReadToEnd();
    }
}
