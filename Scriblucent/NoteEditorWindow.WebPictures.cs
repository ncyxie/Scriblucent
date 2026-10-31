using System.IO;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using Scriblucent.Controls;
using Scriblucent.Localization;
using Scriblucent.Models;
using Scriblucent.Services;
using Scriblucent.Services.WebEditor;
using Scriblucent.Views;

namespace Scriblucent;

public partial class NoteEditorWindow
{
    private const string PictureClipboardFormat = "Scriblucent.Picture";
    private JsonObject? WebSelectedPicture => _webToolbarState?["image"] as JsonObject;

    // A private media hostname is meaningful only inside the app. Clipboard HTML carries
    // the original bytes so pictures also survive pasting into other applications.
    internal static async Task<string> EmbedWebClipboardPicturesAsync(string html)
    {
        var sources = System.Text.RegularExpressions.Regex.Matches(html, "src=\"https://media\\.scriblucent/([A-Za-z0-9_.-]+)\"")
            .Select(match => match.Groups[1].Value).Distinct().ToArray();
        foreach (var file in sources)
        {
            var path = NoteMediaStore.Resolve(WebEditorHost.MediaDirectory, file);
            if (path is null || !File.Exists(path))
            {
                html = System.Text.RegularExpressions.Regex.Replace(html,
                    "<img\\b[^>]*src=\"https://media\\.scriblucent/" + System.Text.RegularExpressions.Regex.Escape(file) + "\"[^>]*>",
                    _ => "[" + System.Net.WebUtility.HtmlEncode(LocalizationService.GetString("PictureUnavailable")) + "]");
                continue;
            }
            var bytes = await File.ReadAllBytesAsync(path);
            var mime = Path.GetExtension(file).ToLowerInvariant() switch { ".jpg" or ".jpeg" => "image/jpeg", ".gif" => "image/gif",
                ".bmp" => "image/bmp", ".webp" => "image/webp", _ => "image/png" };
            html = html.Replace($"src=\"https://media.scriblucent/{file}\"", $"src=\"data:{mime};base64,{Convert.ToBase64String(bytes)}\"", StringComparison.Ordinal);
        }
        return html;
    }

    private async Task<string?> StoreWebPictureAsync(WebEditorSurface surface, int generation, Guid id, byte[] bytes)
    {
        var file=await Task.Run(()=>NoteMediaStore.FileName(id,bytes));
        if (!ReferenceEquals(_webEditor,surface) || generation!=surface.DocumentGeneration) return null;
        surface.RetainMedia(file);
        await Task.Run(()=>NoteMediaStore.Put(WebEditorHost.MediaDirectory,id,bytes));
        return ReferenceEquals(_webEditor,surface) && generation==surface.DocumentGeneration ? file : null;
    }

    private async Task PasteWebRtfAsync(string rtf)
    {
        await PasteWebContentAsync(async(surface,generation)=>{
            var result = LegacyNoteConverter.Convert(new NoteDocument { Content = Convert.ToBase64String(System.Text.Encoding.ASCII.GetBytes(rtf)),
                FontFamily = GetPrimaryFontFamily(_editorFontFamily.Source), FontSize = _editorFontSize });
            if (result.Document is null) throw new InvalidDataException(LocalizationService.GetString("WebEditorContentUnsupported"));
            surface.RetainMedia(result.Document);
            await Task.Run(() => ScribDocImages.Materialize(result.Document, result.Media ?? [], WebEditorHost.MediaDirectory));
            return (EditorCommand.PasteDocument,new JsonObject {["doc"]=result.Document},0);
        });
    }

    private void UpdateWebPictureToolbar()
    {
        var picture = WebSelectedPicture;
        EditorToolbarReveal.SetVisible(CaptionActionsSlot, picture is not null);
        var key = picture?["caption"] is null ? "InsertCaption" : "EditCaption";
        CaptionActionText.Text = LocalizationService.GetString(key);
        InsertCaptionButton.ToolTip = LocalizationService.GetString(key);
    }

    private async void OnWebPicturesDropped(string[] files, int? at)
    {
        var surface = _webEditor; var generation = surface?.DocumentGeneration;
        foreach (var file in files)
        {
            if (!ReferenceEquals(surface, _webEditor) || surface?.DocumentGeneration != generation) break;
            await InsertWebPictureAsync(file, at: at);
        }
    }

    private async Task OpenWebSketchAsync()
    {
        var surface = _webEditor; var generation = surface?.DocumentGeneration;
        var dialog = new SketchDialog(null) { Owner = GetDialogOwnerWindow() };
        if (dialog.ShowDialog() == true && dialog.SketchPngBytes is { Length: > 0 } bytes
            && ReferenceEquals(surface, _webEditor) && surface?.DocumentGeneration == generation)
            await InsertWebPictureAsync(bytes: bytes);
    }

    private async Task PasteWebPictureAsync(IDataObject data)
    {
        try
        {
            if (data.GetData(PictureClipboardFormat) is string stored && JsonNode.Parse(stored) is JsonObject payload
                && payload["attrs"] is JsonObject attrs && ScribDocImages.Valid(attrs) && _webEditor is { } surface)
            {
                var generation = surface.DocumentGeneration;
                var bookmark=await surface.RequestAsync(HostMessage.PictureInsertion,new JsonObject());
                var bytes = await Task.Run(()=>Convert.FromBase64String(ScribDoc.Text(payload["data"])!));
                var id = Guid.NewGuid();
                var file=await StoreWebPictureAsync(surface,generation,id,bytes); if(file is null) return;
                attrs["mediaId"] = id.ToString(); attrs["src"] = file;
                surface.Command(EditorCommand.Image, new JsonObject { ["action"] = PictureAction.Insert, ["attrs"] = attrs.DeepClone(),["bookmark"]=bookmark["bookmark"]?.DeepClone() });
                return;
            }
            if (TryExtractPngBytes(data) is { Length: > 0 } image) await InsertWebPictureAsync(bytes: image);
        }
        catch (Exception error) { ShowWebPictureError(error); }
    }

    private void WebPictureCommand(string action, JsonObject? attributes = null, string? id = null)
        => _webEditor?.Command(EditorCommand.Image, new JsonObject { ["action"] = action,
            ["id"] = id ?? ScribDoc.Text(WebSelectedPicture?["mediaId"]), ["attrs"] = attributes });

    private async Task InsertWebPictureAsync(string? file = null, byte[]? bytes = null, int? at = null)
    {
        if (_protectedWebContent || _webEditor is not { IsReady: true } surface || _isInsertingPicture || _isWebEditorLoading) return;
        var generation = surface.DocumentGeneration;
        _isInsertingPicture = true;
        JsonObject? bookmark = null;
        InsertPictureButton.IsEnabled = false;
        try
        {
            bookmark = await surface.RequestAsync(HostMessage.PictureInsertion, new JsonObject { ["at"] = at });
            if (file is null && bytes is null)
            {
                var picker = new OpenFileDialog { Title = LocalizationService.GetString("InsertPicture"), Filter = LocalizationService.GetString("ImageOpenFileDialogFilter") };
                if (picker.ShowDialog(GetDialogOwnerWindow()) != true) return;
                file = picker.FileName;
            }
            var result = bytes is not null
                ? await NoteImageLoader.TryLoadFromBytesAsync(bytes, 400, ResolveEditorDpiScale())
                : await NoteImageLoader.TryLoadFromFileAsync(file!, 400, ResolveEditorDpiScale());
            if (!result.Ok || result.Result is not { } load) throw new InvalidDataException(result.Error);
            var id = Guid.NewGuid();
            var stored=await StoreWebPictureAsync(surface,generation,id,load.Bytes);if(stored is null) return;
            var (width, height) = NoteImageLoader.FitWithinBox(load.NaturalPixelWidth, load.NaturalPixelHeight, 400, 300);
            var attrs = ScribDocImages.Attributes(new NoteImageAttachment { Id = id, Width = width, Height = height,
                Left = ScribDoc.Number(bookmark["x"]) ?? 0, Top = ScribDoc.Number(bookmark["y"]) ?? 0 }, stored);
            surface.Command(EditorCommand.Image, new JsonObject { ["action"] = PictureAction.Insert, ["attrs"] = attrs, ["at"] = bookmark["at"]?.DeepClone(), ["bookmark"] = bookmark["bookmark"]?.DeepClone() });
        }
        catch (Exception error) { ShowWebPictureError(error); }
        finally {
            _isInsertingPicture = false; InsertPictureButton.IsEnabled = true;
            if (bookmark is not null && ReferenceEquals(_webEditor, surface) && generation == surface.DocumentGeneration)
                surface.Command(EditorCommand.CancelInsertion, new JsonObject { ["bookmark"] = bookmark["bookmark"]?.DeepClone() });
        }
    }

    private async Task WebPictureActionAsync(string action, string? id = null)
    {
        if (_webEditor is not { IsReady: true } surface) return;
        var generation = surface.DocumentGeneration;
        id ??= ScribDoc.Text(WebSelectedPicture?["mediaId"]);
        try
        {
            var snapshot = await surface.FlushAsync();
            var doc = ScribDoc.Parse(snapshot.Content);
            var attrs = ScribDocImages.Nodes(doc).Select(n => n["attrs"]!.AsObject()).FirstOrDefault(a => ScribDoc.Text(a["mediaId"]) == id);
            if (attrs is null) return;
            bool Current() => ReferenceEquals(_webEditor, surface) && generation == surface.DocumentGeneration;
            if (action == "caption")
            {
                var settings = AppSettingsService.Load();
                var c = attrs["caption"] as JsonObject;
                var labels = DefaultCaptionLabels.Concat(settings.CustomCaptionLabels).Where(l => !string.IsNullOrWhiteSpace(l)).Distinct().ToList();
                var dialog = new InsertCaptionDialog(ScribDoc.Text(c?["label"]), ScribDoc.Text(c?["text"]) ?? "",
                    (CaptionNumbering)(ScribDoc.Integer(c?["numbering"]) ?? 0), ScribDoc.Text(c?["separator"]) ?? ": ",
                    (CaptionPosition)(ScribDoc.Integer(c?["position"]) ?? 0), ScribDoc.Flag(c?["excludeLabel"]) == true,
                    labels, DefaultCaptionLabels, label => ScribDocImages.Nodes(doc).Count(n => ScribDoc.Text(n["attrs"]?["caption"]?["label"]) == label) + 1, c is not null)
                { Owner = GetDialogOwnerWindow() };
                if (dialog.ShowDialog() != true || !Current()) return;
                WebPictureCommand(PictureAction.Update, new JsonObject { ["caption"] = dialog.ResultRemoved ? null : new JsonObject
                { ["label"] = dialog.ResultLabel, ["text"] = dialog.ResultText, ["numbering"] = (int)dialog.ResultNumbering,
                    ["separator"] = dialog.ResultSeparator, ["position"] = (int)dialog.ResultPosition, ["excludeLabel"] = dialog.ResultExcludeLabel } }, id);
                settings.CustomCaptionLabels = dialog.Labels.Where(l => !DefaultCaptionLabels.Contains(l)).ToList(); AppSettingsService.Save(settings);
                return;
            }
            var source = NoteMediaStore.Resolve(WebEditorHost.MediaDirectory, ScribDoc.Text(attrs["src"]));
            if (action is "copy" or "cut")
            {
                if (source is null) return;
                var selection = action=="cut" ? await surface.RequestAsync(HostMessage.CopySelection,new JsonObject()) : null;
                var bytes = await File.ReadAllBytesAsync(source);
                using var stream = new MemoryStream(bytes);
                var frame = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad).Frames[0];
                var data = new DataObject(); data.SetImage(frame);
                var png = new MemoryStream(); var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(frame)); encoder.Save(png); png.Position = 0;
                data.SetData("PNG", png);
                data.SetData(PictureClipboardFormat, new JsonObject { ["attrs"] = attrs.DeepClone(), ["data"] = Convert.ToBase64String(bytes) }.ToJsonString());
                if (!Current()) return;
                Clipboard.SetDataObject(data, true);
                if (selection is not null && ScribDoc.Text(selection["image"]?["mediaId"])==id)
                    surface.Command(EditorCommand.CutSelection,new JsonObject { ["version"]=selection["version"]?.DeepClone(),["selection"]=selection["selection"]?.DeepClone() });
                if (Current() && GetDialogOwnerWindow().IsActive) surface.Focus();
                return;
            }
            byte[]? replacement = null;
            if (action == "paint")
            {
                if (source is null) return;
                var dialog = new SketchDialog(await File.ReadAllBytesAsync(source)) { Owner = GetDialogOwnerWindow() };
                if (dialog.ShowDialog() == true) replacement = dialog.SketchPngBytes;
            }
            else if (action == "change")
            {
                var picker = new OpenFileDialog { Title = LocalizationService.GetString("ChangePicture"), Filter = LocalizationService.GetString("ImageOpenFileDialogFilter") };
                if (picker.ShowDialog(GetDialogOwnerWindow()) == true) replacement = await File.ReadAllBytesAsync(picker.FileName);
            }
            if (replacement is not { Length: > 0 } || !Current()) return;
            var result = await NoteImageLoader.TryLoadFromBytesAsync(replacement, 400, ResolveEditorDpiScale());
            if (!result.Ok || result.Result is null) throw new InvalidDataException(result.Error);
            var file=await StoreWebPictureAsync(surface,generation,Guid.Parse(id!),replacement);if(file is null) return;
            var update = new JsonObject { ["src"] = file };
            if (action == "change")
            {
                var size = NoteImageLoader.FitWithinBox(result.Result.NaturalPixelWidth, result.Result.NaturalPixelHeight,
                    ScribDoc.Number(attrs["width"]) ?? 400, ScribDoc.Number(attrs["height"]) ?? 300);
                update["width"] = size.Width; update["height"] = size.Height;
            }
            WebPictureCommand(PictureAction.Update, update, id);
        }
        catch (Exception error) { ShowWebPictureError(error); }
    }

    private void ShowWebPictureError(Exception error)
    {
        if (_isDisposed) return;
        CrashLog.Append("WebPicture", error);
        ModernMessageBox.Show(LocalizationService.GetString("FailedToInsertPicture") + "\n\n" + error.Message,
            LocalizationService.GetString("InsertPicture"), MessageBoxButton.OK, MessageBoxImage.Error);
    }

    private bool AddWebPictureMenu(ContextMenu menu, JsonObject info)
    {
        if (info["image"] is not JsonObject picture) return false;
        var id = ScribDoc.Text(picture["mediaId"]);
        MenuItem Item(string key, Action action, ItemsControl? parent = null)
        {
            var item = new MenuItem { Header = LocalizationService.GetString(key), Tag = key };
            item.Click += (_, _) => action(); (parent ?? menu).Items.Add(item); return item;
        }
        var wrap = Item("TextWrap", () => { });
        foreach (var (key, value) in new[] { ("WrapInline", "inline"), ("WrapSquare", "square"), ("WrapTopAndBottom", "topBottom"), ("WrapNone", "inFront") })
        {
            var item = Item(key, () => WebPictureCommand(PictureAction.Update, new JsonObject { ["wrap"] = value }, id), wrap);
            item.IsCheckable = true; item.IsChecked = (ScribDoc.Text(picture["wrap"]) ?? "inline") == value;
        }
        if ((ScribDoc.Text(picture["wrap"]) ?? "inline") != "inline")
        { Item("BringForward", () => WebPictureCommand(PictureAction.Forward, id: id)); Item("SendBackward", () => WebPictureCommand(PictureAction.Backward, id: id)); }
        var aspect = Item("LockAspectRatio", () => WebPictureCommand(PictureAction.Lock, id: id)); aspect.IsCheckable = true; aspect.IsChecked = ScribDoc.Flag(picture["lockAspect"]) != false;
        menu.Items.Add(new Separator());
        foreach (var (key, action) in new[] { ("CopyImage", "copy"), ("CutImage", "cut"), ("ChangePicture", "change"), ("PaintImage", "paint"), (picture["caption"] is null ? "InsertCaption" : "EditCaption", "caption") })
            Item(key, () => _ = WebPictureActionAsync(action, id));
        Item("DeleteImage", () => WebPictureCommand(PictureAction.Delete, id: id)); return true;
    }


        private static readonly string[] DefaultCaptionLabels =
        {
            "Figure", "Illustration", "Table", "Equation", "Drawing", "Chart"
        };


        /// <summary>Inserts an image from the clipboard as a new floating photo at the caret.
        /// Returns false when the clipboard image could not be loaded.</summary>
        private double ResolveEditorDpiScale()
        {
            var dpi = 1.0;
            if (PresentationSource.FromVisual(this)?.CompositionTarget is { } target)
                dpi = target.TransformToDevice.M11;
            return dpi;
        }

}
