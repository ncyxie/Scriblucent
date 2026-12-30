using System.IO;
using System.Text.Json.Nodes;
using System.Windows;
using Scriblucent.Controls;
using Scriblucent.Models;
using Scriblucent.Localization;
using Scriblucent.Services;
using Scriblucent.Services.WebEditor;

namespace Scriblucent;

public partial class NoteEditorWindow
{
    /// <summary>Ctrl+V, Shift+Insert and the menu's paste items: the old editor's paste rules
    /// (photo, rich or plain text, the default paste mode, U+FFFC removed) applied to the page.</summary>
    private void PasteIntoWebEditor(EditorPasteMode? mode)
    {
        if (_protectedWebContent || _webEditor is null || TryGetClipboard() is not { } clipboard) return;
        if (clipboard.GetDataPresent(PictureClipboardFormat)) { _ = PasteWebPictureAsync(clipboard); return; }
        // A page's link alone (Copy link, Copy link to block): the page's name, linked, as Notion
        // pastes one; over chosen text, that text linked.
        if (PageLinkTitle(EditorPaste.Read(clipboard, DataFormats.UnicodeText) as string) is var (href, title)) { _ = PastePageLinkAsync(href, title); return; }
        if (clipboard.GetDataPresent(NoteTableData.ClipboardGridFormat) && !NoteTableData.TryReadGrid(clipboard, out _)) return;
        mode ??= AppSettingsService.Load().DefaultPasteMode;
        // Read the custom format before sanitizing: it contains quoted tabs and newlines. With its
        // formatting, a copied table fills the cells through the page instead (insertPasted).
        if ((mode != EditorPasteMode.KeepFormatting || !EditorPaste.HasRichFormatting(clipboard)) && WebStateFlag("inTable") && ScribDoc.Flag(_webToolbarState?["table"]?["rectangular"]) == true
            && NoteTableData.TryReadGrid(clipboard, out var grid))
        {
            _webEditor.Command(EditorCommand.PasteGrid, new JsonObject { ["grid"] = JsonSerializerGrid(grid) });
            return;
        }
        if (mode == EditorPasteMode.KeepFormatting && EditorPaste.Read(clipboard, DocumentFragment.ClipboardFormat) is string fragment)
        { _ = PasteWebFragmentAsync(fragment); return; }
        var data = SanitizePasteDataObject(clipboard);
        switch (EditorPaste.Resolve(mode.Value, data))
        {
            case EditorPaste.PasteAction.Image:
                _ = PasteWebPictureAsync(data);
                return;
            case EditorPaste.PasteAction.RichFragment when ClipboardHtml.Page(data.GetData(DataFormats.Html) as string) is { Length: > 0 } html:
                _ = PasteWebHtmlAsync(html, EditorPaste.PlainText(data), data.GetData(DataFormats.Rtf) as string);
                return;
            case EditorPaste.PasteAction.RichFragment when data.GetData(DataFormats.Rtf) is string rtf:
                _ = PasteWebRtfAsync(rtf);
                return;
        }
        var text = data.GetData(DataFormats.UnicodeText) as string ?? data.GetData(DataFormats.Text) as string;
        if (!string.IsNullOrEmpty(text))
            _webEditor.Command(EditorCommand.Paste, new JsonObject { ["text"] = text, ["literal"] = mode == EditorPasteMode.TextOnly });
    }

    private (string Href, string Title)? PageLinkTitle(string? text)
    {
        if (ViewModels.PageActionCatalog.LinkedPage(text) is not Guid id || PageViewModel?.Notes.Find(id) is not { } page) return null;
        var title = (Application.Current.MainWindow as MainWindow)?.EditorWorkspace.CurrentTitle(new(EditorDocumentKind.Note, id), page.Title) ?? page.Title;
        return (text!.Trim(), string.IsNullOrWhiteSpace(title) ? text!.Trim() : title);
    }

    private async Task PastePageLinkAsync(string href, string title)
    {
        if (_webEditor is not { IsReady: true } surface) return;
        var chosen = ScribDoc.Text((await surface.RequestAsync(HostMessage.SelectionText, new JsonObject()))["text"]) ?? string.Empty;
        if (!ReferenceEquals(_webEditor, surface)) return;
        SendWebEditorCommand(EditorCommand.SetLink, new JsonObject { ["href"] = href, ["label"] = chosen.Length > 0 ? chosen : title });
    }

    /// <summary>Copy and cut from the context menu. The page cannot write the clipboard for a
    /// request that is not a key press, so it hands over the selection's text and HTML. Cut
    /// removes the selection only once the clipboard holds it.</summary>
    private async Task CopyFromWebEditorAsync(bool cut)
    {
        if (_webEditor is not { } surface) return;
        var generation = surface.DocumentGeneration;
        List<IDisposable> held = [];
        try
        {
            var reply = await surface.RequestAsync(HostMessage.CopySelection, new JsonObject());
            if (!ReferenceEquals(_webEditor, surface) || generation != surface.DocumentGeneration) return;
            if (ScribDoc.Text(reply["image"]?["mediaId"]) is { } imageId) { await WebPictureActionAsync(cut ? "cut" : "copy", imageId); return; }
            var text = ScribDoc.Text(reply["text"]) ?? string.Empty;
            var html = ScribDoc.Text(reply["html"]) ?? string.Empty;
            if (text.Length == 0 && html.Length == 0) return;
            var slice = reply["slice"]?.DeepClone().AsObject() ?? throw new InvalidDataException("Missing clipboard selection.");
            var directory = WebEditorHost.MediaDirectory;
            var note = new NoteDocument { FontFamily = GetPrimaryFontFamily(_editorFontFamily.Source), FontSize = _editorFontSize, IndentSize = _indentSize };
            var (doc, fragment, missing) = await Task.Run(() =>
            {
                var document = DocumentFragment.Document(slice);
                // Not deleted while the copy is made, whatever happens to the note meanwhile.
                held.AddRange(ScribDocFiles.FileNames(document).Where(file => NoteMediaStore.Resolve(directory, file) is not null).Select(file => NoteMediaStore.Retain(directory, file)));
                var captured = DocumentFragment.Capture(slice, directory);
                return (document, captured.ToJsonString(), captured["media"]!.AsObject().Any(pair => pair.Value is null));
            });
            // Portable HTML comes from the same projected selection, with real picture bytes.
            html = await ClipboardHtml.WithPicturesAsync(html);
            var rtf = await PortableRichText.CreateAsync(EmbeddedNotes.Filled(doc), note, directory, reply["pictureLayout"] as JsonArray, _lineSpacingMultiplier, reply["captions"] as JsonObject);
            if (!ReferenceEquals(_webEditor, surface) || generation != surface.DocumentGeneration) return;
            var data = new DataObject();
            data.SetText(text, TextDataFormat.UnicodeText);
            data.SetData(DocumentFragment.ClipboardFormat, fragment);
            data.SetData(DataFormats.Rtf, rtf);
            if (html.Length > 0) data.SetData(DataFormats.Html, ClipboardHtml.Wrap(html));
            if (ScribDoc.Text(reply["grid"]) is { } grid) data.SetData(NoteTableData.ClipboardGridFormat, grid);
            try
            {
                Clipboard.SetDataObject(data, copy: true);
            }
            catch (System.Runtime.InteropServices.ExternalException error)
            {
                CrashLog.Append("WebEditorCopy", error);
                return;
            }
            if (cut) SendWebEditorCommand(EditorCommand.CutSelection, new JsonObject
            {
                ["version"] = reply["version"]?.DeepClone(),
                ["selection"] = reply["selection"]?.DeepClone()
            });
            if (missing) ShowStatusIndicator(LocalizationService.GetString("NotePasteMissingPictures"));
        }
        catch (Exception error) { if (!_isDisposed) ShowWebPictureError(error); }
        finally { held.ForEach(file => file.Dispose()); }
    }

    private async Task PasteWebFragmentAsync(string json)
        => await PasteWebContentAsync(async (surface, generation) =>
        {
            var envelope = await Task.Run(() => DocumentFragment.Read(json));
            var slice = envelope["slice"]!.AsObject(); var missing = 0;
            if (ScribDocFiles.MayHave(json)) missing = await RestoreFragmentFilesAsync(surface, generation, envelope, slice);
            envelope.Remove("slice");
            return (EditorCommand.PasteFragment, new JsonObject { ["slice"] = slice }, missing);
        });

    /// <summary>The pictures and files that came with a copied fragment, stored in this library; how many it lacks.</summary>
    private async Task<int> RestoreFragmentFilesAsync(WebEditorSurface surface, int generation, JsonObject envelope, JsonObject slice)
    {
        var doc = DocumentFragment.Document(slice); var missing = 0;
        foreach (var file in ScribDocFiles.Attachments(doc))
        {
            var data = ScribDoc.Text(envelope["media"]?[file.DataFilePath]);
            if (data is null) { missing++; continue; }
            await Task.Run(() => NoteMediaStore.RestoreFile(WebEditorHost.MediaDirectory, file.DataFilePath, Convert.FromBase64String(data)));
            if (!_isDisposed && generation == surface.DocumentGeneration) surface.RetainMedia(file.DataFilePath);
        }
        foreach (var image in ScribDocImages.Nodes(doc))
        {
            var attrs = image["attrs"]!.AsObject(); var src = ScribDoc.Text(attrs["src"])!;
            var id = Guid.NewGuid(); var data = ScribDoc.Text(envelope["media"]?[src]);
            attrs["mediaId"] = id.ToString();
            if (!string.IsNullOrEmpty(data))
            {
                var bytes = await Task.Run(() => Convert.FromBase64String(data));
                attrs["src"] = await StoreWebPictureAsync(surface, generation, id, bytes) ?? throw new OperationCanceledException();
            }
            else { attrs["src"] = id.ToString("N") + "-missing.png"; missing++; }
        }
        DocumentFragment.Keep(slice, doc);
        return missing;
    }

    private async Task PasteWebHtmlAsync(string html, string? text, string? rtf)
        => await PasteWebContentAsync(async (surface, generation) =>
        {
            var parsed = await surface.RequestAsync(HostMessage.ParseClipboardHtml, new JsonObject { ["html"] = html, ["text"] = text });
            if (parsed["doc"] is not JsonObject doc || parsed["sources"] is not JsonArray sources) throw new InvalidDataException("Clipboard HTML could not be read.");
            var missing = 0;
            var online = sources.OfType<JsonObject>().Select(source => ScribDoc.Text(source["src"]) ?? "")
                .Where(src => src.StartsWith("http", StringComparison.OrdinalIgnoreCase) && !src.StartsWith($"https://{WebEditorHost.MediaHostName}/", StringComparison.OrdinalIgnoreCase)).Distinct().ToList();
            if (online.Count > 0) ShowStatusIndicator(LocalizationService.GetString("NotePasteDownloading"));
            // The rest of the paste waits for them, but not long.
            var downloaded = await OnlinePictures.DownloadAsync(online, TimeSpan.FromSeconds(12), TimeSpan.FromSeconds(12));
            foreach (var source in sources.OfType<JsonObject>())
            {
                var id = Guid.Parse(ScribDoc.Text(source["id"])!);
                var attrs = ScribDocImages.Nodes(doc).Select(i => i["attrs"]!.AsObject()).First(a => ScribDoc.Text(a["mediaId"]) == id.ToString());
                var bytes = downloaded.GetValueOrDefault(ScribDoc.Text(source["src"]) ?? "") ?? await ReadClipboardPictureAsync(ScribDoc.Text(source["src"]) ?? "");
                if (bytes is null) { missing++; continue; }
                NotePicture image;
                try { image = await NotePictures.ReadAsync(bytes); }
                catch (InvalidDataException) { missing++; continue; }
                var file = await StoreWebPictureAsync(surface, generation, id, image.Bytes) ?? throw new OperationCanceledException();
                attrs["src"] = file;
                // HTML without explicit dimensions follows the picture's natural aspect ratio.
                if (ScribDoc.Flag(source["naturalSize"]) == true)
                {
                    var size = NoteImageLoader.FitWithinBox(image.Width, image.Height, 400, 300);
                    attrs["width"] = size.Width; attrs["height"] = size.Height;
                }
            }
            // Pictures the HTML only points at may be inside the RTF beside it.
            if (missing > 0 && rtf?.Contains("\\pict", StringComparison.Ordinal) == true) return await ReadClipboardRtfAsync(surface, rtf);
            return (EditorCommand.PasteDocument, new JsonObject { ["doc"] = doc.DeepClone() }, missing);
        });

    private async Task PasteWebContentAsync(Func<WebEditorSurface, int, Task<(string Command, JsonObject Args, int Missing)>> prepare)
    {
        if (_webEditor is not { IsReady: true } surface || _protectedWebContent) return;
        var generation = surface.DocumentGeneration; JsonObject? bookmark = null;
        bool Current() => !_isDisposed && ReferenceEquals(surface, _webEditor) && generation == surface.DocumentGeneration;
        try
        {
            bookmark = await surface.RequestAsync(HostMessage.PictureInsertion, new JsonObject());
            var result = await prepare(surface, generation);
            if (!Current()) return;
            result.Args["bookmark"] = bookmark["bookmark"]?.DeepClone(); surface.Command(result.Command, result.Args);
            if (result.Missing > 0) ShowStatusIndicator(LocalizationService.GetString("NotePasteMissingPictures"));
        }
        catch (OperationCanceledException) { }
        catch (Exception error) { if (Current()) ShowWebPictureError(error); }
        finally { if (bookmark is not null && Current()) surface.Command(EditorCommand.CancelInsertion, new JsonObject { ["bookmark"] = bookmark["bookmark"]?.DeepClone() }); }
    }

    // Pasting asks for what was copied, so pictures the page only points at are downloaded. Blob
    // addresses mean nothing outside the page they come from: those stay missing.
    private static async Task<byte[]?> ReadClipboardPictureAsync(string source)
    {
        try
        {
            if (source.StartsWith("data:image/", StringComparison.OrdinalIgnoreCase))
            {
                var comma = source.IndexOf(',');
                if (comma < 0 || !source[..comma].EndsWith(";base64", StringComparison.OrdinalIgnoreCase)) return null;
                return Convert.FromBase64String(source[(comma + 1)..]);
            }
            if (Uri.TryCreate(source, UriKind.Absolute, out var uri) && uri.IsFile && !uri.IsUnc) return await File.ReadAllBytesAsync(uri.LocalPath);
            if (source.StartsWith("https://media.scriblucent/", StringComparison.OrdinalIgnoreCase))
            {
                var name = Uri.UnescapeDataString(new Uri(source).AbsolutePath.TrimStart('/'));
                if (NoteMediaStore.Resolve(WebEditorHost.MediaDirectory, name) is { } path && File.Exists(path)) return await File.ReadAllBytesAsync(path);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or FormatException or UriFormatException) { }
        return null;
    }


        private static DataObject SanitizePasteDataObject(IDataObject data)
        {
            var sanitized = new DataObject();
            if (EditorPaste.Read(data, DataFormats.UnicodeText) is string unicode)
                sanitized.SetData(DataFormats.UnicodeText, unicode.Replace('\uFFFC', ' '));
            if (EditorPaste.Read(data, DataFormats.Text) is string text)
                sanitized.SetData(DataFormats.Text, text.Replace('\uFFFC', ' '));
            if (EditorPaste.Read(data, DataFormats.Rtf) is string rtf)
                sanitized.SetData(DataFormats.Rtf, System.Text.RegularExpressions.Regex.Replace(rtf, @"\\u-4\?", " "));
            if (EditorPaste.Read(data, DataFormats.Html) is string html)
                sanitized.SetData(DataFormats.Html, html.Replace('\uFFFC', ' '));

            return sanitized;
        }

}
