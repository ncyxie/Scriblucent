using System.IO;
using System.Text;
using System.Windows;
using Scriblucent.Models;
using Scriblucent.Services;

namespace Scriblucent.Tests;

public class EditorPasteTests
{
    [Fact]
    public void Plain_text_is_not_formatted()
    {
        var data = new DataObject();
        data.SetData(DataFormats.UnicodeText, "Just words");
        data.SetData(DataFormats.Text, "Just words");
        Assert.False(EditorPaste.HasRichFormatting(data));
        Assert.Equal(EditorPaste.PasteAction.PlainText, EditorPaste.Resolve(EditorPasteMode.KeepFormatting, data));
    }

    [Fact]
    public void Rtf_and_html_count_as_formatted()
    {
        var rtf = new DataObject();
        rtf.SetData(DataFormats.Rtf, "{\\rtf1\\pard Hello\\par}");
        rtf.SetData(DataFormats.UnicodeText, "Hello");
        Assert.True(EditorPaste.HasRichFormatting(rtf));

        var html = new DataObject();
        html.SetData(DataFormats.Html, "<html><body><b>Hello</b></body></html>");
        html.SetData(DataFormats.UnicodeText, "Hello");
        Assert.True(EditorPaste.HasRichFormatting(html));
    }

    [Fact]
    public void A_photo_wrapped_in_html_stays_a_photo()
    {
        var data = new DataObject();
        data.SetData("PNG", new byte[] { 137, 80, 78, 71 });
        data.SetData(DataFormats.Html,
            "Version:0.9\nStartHTML:00000000\n<html><body><!--StartFragment-->"
            + "<img src=\"https://example.com/a.png\" alt=\"shot\"><!--EndFragment--></body></html>");
        data.SetData(DataFormats.UnicodeText, "https://example.com/a.png");

        Assert.True(EditorPaste.HasRichFormatting(data));
        Assert.True(EditorPaste.IsPhoto(data));
        Assert.False(EditorPaste.OffersTextPasteChoices(data));
        Assert.Equal(EditorPaste.PasteAction.Image, EditorPaste.Resolve(EditorPasteMode.KeepFormatting, data));
        Assert.Equal(EditorPaste.PasteAction.Image, EditorPaste.Resolve(EditorPasteMode.TextOnly, data));
    }

    [Fact]
    public void Formatted_words_beside_a_picture_stay_text()
    {
        var data = new DataObject();
        data.SetData("PNG", new byte[] { 1, 2, 3 });
        data.SetData(DataFormats.Html, "<html><body><b>Hello</b><img src=\"x.png\"></body></html>");
        data.SetData(DataFormats.UnicodeText, "Hello");

        Assert.False(EditorPaste.IsPhoto(data));
        Assert.True(EditorPaste.OffersTextPasteChoices(data));
        Assert.Equal(EditorPaste.PasteAction.RichFragment, EditorPaste.Resolve(EditorPasteMode.KeepFormatting, data));
    }
}
