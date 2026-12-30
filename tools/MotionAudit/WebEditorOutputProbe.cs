using System.IO;
using System.Reflection;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Scriblucent.Controls;
using Scriblucent.Models;
using Scriblucent.Services;
using Scriblucent.Services.WebEditor;
using Scriblucent;
using Scriblucent.Animations;
using Scriblucent.ViewModels;
using Scriblucent.Localization;
using UglyToad.PdfPig;

internal static partial class Program
{
    private static void ProbeWebEditorOutput()
    {
        var media = WebEditorHost.MediaDirectory;
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(Brushes.CornflowerBlue, null, new Rect(0, 0, 1200, 800));
            dc.DrawEllipse(Brushes.MediumPurple, null, new Point(600, 400), 300, 260);
        }
        var bitmap = new RenderTargetBitmap(1200, 800, 96, 96, PixelFormats.Pbgra32); bitmap.Render(visual);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var bytes = new MemoryStream(); encoder.Save(bytes);
        var id = Guid.NewGuid(); var file = NoteMediaStore.Put(media, id, bytes.ToArray());
        var checks = new List<string>();
        void Pass(string text) { checks.Add("PASS " + text); Console.WriteLine("PASS " + text); }
        // A PDF's words come in the note's order, whatever they stand in.
        var numbered = 0;
        JsonObject Word() => new() { ["type"] = "text", ["text"] = $"W{++numbered:00}W" };
        JsonObject Block(string type, JsonObject? about, params JsonObject[] inside) { var block = new JsonObject { ["type"] = type, ["content"] = new JsonArray(inside) }; if (about is not null) block["attrs"] = about; return block; }
        JsonObject Line() => Block("paragraph", null, Word());
        var mixed = new NoteDocument { Title = "Order", ContentFormat = ScribDoc.Format, FontFamily = "Segoe UI", FontSize = 14, Content = ScribDoc.Serialize(ScribDoc.Doc([
            Line(), Block("bulletList", null, Block("listItem", null, Line(), Block("bulletList", null, Block("listItem", null, Line())))), Line(),
            Block("taskList", null, Block("taskItem", new() { ["checked"] = true }, Line()), Block("taskItem", new() { ["checked"] = false }, Line())), Block("heading", new() { ["level"] = 2 }, Word()),
            Block("table", null, Block("tableRow", null, Block("tableCell", null, Line()), Block("tableCell", null, Line()))), Line(), Block("callout", new() { ["kind"] = "tip" }, Line(), Block("orderedList", null, Block("listItem", null, Line()))),
            Block("blockquote", null, Line()), Block("toggle", null, Block("toggleTitle", null, Word()), Block("toggleBody", null, Line())), Block("columns", null, Block("column", null, Line()), Block("column", null, Line())), Block("codeBlock", null, Word()), Line()])) };
        using (var snapshot = new NoteOutputSnapshot(mixed, new JsonObject { ["fontFamily"] = "Segoe UI", ["fontSize"] = 14 }, media))
        using (var output = Wait(NoteOutput.PrepareAsync(snapshot, NotePage.Pdf("A4", false), true, CancellationToken.None)))
        {
            var path = Path.Combine(_output, "order.pdf"); Wait(output.SavePdfAsync(path, NotePage.Pdf("A4", false), CancellationToken.None));
            using var pdf = PdfDocument.Open(path); var words = string.Join(" ", System.Text.RegularExpressions.Regex.Matches(string.Concat(pdf.GetPages().Select(p => p.Text)), @"W(\d\d)W").Select(m => m.Groups[1].Value));
            Require(words == string.Join(" ", Enumerable.Range(1, numbered).Select(n => n.ToString("00"))), "The words of a PDF are out of order: " + words); Pass("a PDF's words come in the note's order");
        }
        foreach (var mode in new[] { "inline", "square", "topBottom", "inFront" })
        {
            var attrs = ScribDocImages.Attributes(new NoteImageAttachment { Id = id, Width = 240, Height = 160, CaptionLabel = "Figure", CaptionText = "Original caption" }, file);
            attrs["wrap"] = mode; attrs["offsetX"] = 140; attrs["offsetY"] = 70;
            var doc = ScribDoc.Doc([new JsonObject { ["type"]="paragraph",["content"]=new JsonArray(
                new JsonObject {["type"]="image",["attrs"]=attrs},
                new JsonObject {["type"]="text",["text"]="START "+string.Concat(Enumerable.Repeat("Words around the picture remain readable. ",150))+" END"}) }]);
            var original = ScribDoc.Serialize(doc);
            var note = new NoteDocument
            {
                Title = "Output " + mode,
                ContentFormat = ScribDoc.Format,
                Content = original,
                Images = ScribDocImages.Attachments(doc, media),
                FontFamily = "Segoe UI",
                FontSize = 14
            };
            foreach (var paper in new[] { "A4", "Letter" }) foreach (var landscape in new[] { false, true })
            {
                var page = NotePage.Pdf(paper, landscape);
                using var snapshot = new NoteOutputSnapshot(note, new JsonObject { ["fontFamily"] = "Segoe UI", ["fontSize"] = 14 }, media);
                using var output = Wait(NoteOutput.PrepareAsync(snapshot, page, true, CancellationToken.None));
                var path = Path.Combine(_output, $"{mode}-{paper}-{landscape}.pdf");
                Wait(output.SavePdfAsync(path, page, CancellationToken.None));
                using var pdf = PdfDocument.Open(path);
                var first = pdf.GetPage(1); var width = (landscape ? page.Height : page.Width) * .75; var height = (landscape ? page.Width : page.Height) * .75;
                Require(Math.Abs(first.Width - width) < 1 && Math.Abs(first.Height - height) < 1, "Incorrect PDF paper dimensions.");
                var text = string.Join(" ", pdf.GetPages().Select(p => p.Text));
                Require(text.Contains("START") && text.Contains("END") && text.Contains("Original caption"), "PDF lost text/caption.");
                Require(pdf.GetPages().Sum(p => p.NumberOfImages) >= 1, "PDF lost its image.");
                Require(pdf.GetPages().SelectMany(p => p.GetImages()).Any(p => p.WidthInSamples >= 720), "PDF used a screen-resolution picture.");
                if (mode is "square" or "topBottom") foreach (var pdfPage in pdf.GetPages())
                    foreach (var picture in pdfPage.GetImages())
                        Require(!pdfPage.Letters.Where(l => !string.IsNullOrWhiteSpace(l.Value)).Any(l =>
                            l.BoundingBox.Left < picture.BoundingBox.Right - 1 && l.BoundingBox.Right > picture.BoundingBox.Left + 1
                            && l.BoundingBox.Top > picture.BoundingBox.Bottom + 1 && l.BoundingBox.Bottom < picture.BoundingBox.Top - 1),
                            "PDF text overlaps a wrapped picture.");
                Require(note.Content == original && snapshot.Note.Content == original, "Output mutated source content.");
                if (output.MissingPictures != 0) Console.WriteLine(Wait(output.Surface.Core!.ExecuteScriptAsync("JSON.stringify([...document.images].map(i=>({src:i.src,w:i.naturalWidth,cls:i.className,complete:i.complete})))")));
                Require(output.MissingPictures == 0, "Output reported a missing fixture.");
            }
            Pass(mode + ": A4/Letter portrait/landscape, actual PDF dimensions/text/images; source unchanged");
            var rtf = Wait(PortableRichText.CreateAsync(doc, note, media));
            Require(rtf.Contains("\\pict") && rtf.Contains("Original caption"), "RTF lost its picture/caption.");
            var pathPackage = Path.Combine(_output, mode + ".scribnote"); NoteFileService.SaveNotePackage(pathPackage, note, media);
            var loaded = NoteFileService.ReadNotePackage(pathPackage);
            Require(loaded.Images.Single().Data == Convert.ToBase64String(bytes.ToArray()), "Package lost original bytes.");
        }
        Pass("RTF embeds real pictures and captions; v2 packages retain original image bytes");
        ProbeOutputPages(file, checks);
        ProbeOutputClipboard(file, checks);
        File.WriteAllLines(Path.Combine(_output, "web-editor-output.txt"), checks);
    }

    private static void ProbeOutputPages(string file, List<string> checks)
    {
        JsonObject P(string text) => new() { ["type"] = "paragraph", ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text }) };
        var page = NotePage.Pdf("A4", false);
        foreach (var mode in new[] { "inline", "square", "topBottom", "inFront" })
        {
            var id = Guid.NewGuid(); var attrs = ScribDocImages.Attributes(new NoteImageAttachment { Id = id, Width = 240, Height = 160, CaptionLabel = "Figure", CaptionText = "EDGE_CAPTION" }, file);
            attrs["wrap"] = mode; attrs["offsetY"] = page.ContentHeight - 130;
            var paragraph = P("Page edge " + string.Concat(Enumerable.Repeat("Text remains visible at a page boundary. ", 200)));
            paragraph["content"]!.AsArray().Insert(0, new JsonObject { ["type"] = "image", ["attrs"] = attrs });
            var doc = ScribDoc.Doc([paragraph, P("AFTER_EDGE")]);
            var note = new NoteDocument { Title = "Boundary", ContentFormat = ScribDoc.Format, Content = ScribDoc.Serialize(doc), Images = ScribDocImages.Attachments(doc, WebEditorHost.MediaDirectory) };
            using var snapshot = new NoteOutputSnapshot(note, new JsonObject(), WebEditorHost.MediaDirectory);
            using var output = Wait(NoteOutput.PrepareAsync(snapshot, page, true, CancellationToken.None));
            var path = Path.Combine(_output, "edge-" + mode + ".pdf"); Wait(output.SavePdfAsync(path, page, CancellationToken.None));
            using var pdf = PdfDocument.Open(path);
            var imagePages = pdf.GetPages().Where(p => p.NumberOfImages > 0).ToArray();
            Require(imagePages.Length == 1, mode + ": picture split across pages.");
            var imagePage = imagePages.Single(); Require(imagePage.Text.Contains("EDGE_CAPTION"), mode + ": caption separated from picture.");
            foreach (var picture in imagePage.GetImages()) Require(picture.BoundingBox.Bottom >= NotePage.Margin * .75 - 1 && picture.BoundingBox.Top <= imagePage.Height - NotePage.Margin * .75 + 1, mode + ": picture clipped at page boundary.");
            var caption = imagePage.Letters.Where(l => l.Value == "E").Where(l => imagePage.Letters.SkipWhile(x => !ReferenceEquals(x, l)).Take(4).Select(x => x.Value).Aggregate("", (a, b) => a + b) == "EDGE").FirstOrDefault();
            if (caption is not null) Require(imagePage.GetImages().All(picture => caption.BoundingBox.Top <= picture.BoundingBox.Bottom + 1), mode + ": caption overlaps the picture.");
            if (mode is "square" or "topBottom")
                foreach (var letter in imagePage.Letters.Where(l => Math.Abs(l.FontSize - 9.75) < .1))
                    Require(!imagePage.Letters.Where(l => Math.Abs(l.FontSize - 9.75) > .1 && !string.IsNullOrWhiteSpace(l.Value)).Any(l =>
                        l.BoundingBox.Left < letter.BoundingBox.Right - .5 && l.BoundingBox.Right > letter.BoundingBox.Left + .5
                        && l.BoundingBox.Bottom < letter.BoundingBox.Top - .5 && l.BoundingBox.Top > letter.BoundingBox.Bottom + .5), mode + ": text overlaps a picture caption.");
        }
        checks.Add("PASS picture/caption groups at page boundaries in all wrap modes"); Console.WriteLine(checks[^1]);
        JsonObject Cell(string text, int span = 1) => new() { ["type"] = "tableCell", ["attrs"] = new JsonObject { ["colspan"] = span, ["colwidth"] = new JsonArray(Enumerable.Range(0, span).Select(_ => (JsonNode)JsonValue.Create(1200)!).ToArray()) }, ["content"] = new JsonArray(P(text)) };
        var table = new JsonObject
        {
            ["type"] = "table",
            ["content"] = new JsonArray(
            new JsonObject { ["type"] = "tableRow", ["content"] = new JsonArray(Cell("MERGED_CELL", 2)) },
            new JsonObject { ["type"] = "tableRow", ["content"] = new JsonArray(Cell("LEFT_CELL"), Cell("RIGHT_CELL")) })
        };
        var nested = (JsonObject)table.DeepClone(); nested["content"]![0]!["content"]![0]!["content"]!.AsArray().Add(table.DeepClone());
        var big = ScribDocImages.Attributes(new NoteImageAttachment { Id = Guid.NewGuid(), Width = 2000, Height = 4000, CaptionLabel = "Figure", CaptionText = "OVERSIZE_CAPTION" }, file);
        var missing = ScribDocImages.Attributes(new NoteImageAttachment { Id = Guid.NewGuid(), Width = 160, Height = 100, WrapMode = NoteImageWrapMode.Inline }, Guid.NewGuid().ToString("N") + "-missing.png");
        var cases = new Dictionary<string, JsonObject>
        {
            ["blank"] = ScribDoc.Empty(),
            ["tables"] = ScribDoc.Doc([P("\u0104\u010d\u0119\u0117\u012f\u0161\u0173\u016b\u017e \u03a9 \u6f22\u5b57"), nested, P("TABLE_END")]),
            ["oversize"] = ScribDoc.Doc([new JsonObject { ["type"] = "paragraph", ["content"] = new JsonArray(new JsonObject { ["type"] = "image", ["attrs"] = big }) }, P("OVERSIZE_END")]),
            ["missing"] = ScribDoc.Doc([new JsonObject { ["type"] = "paragraph", ["content"] = new JsonArray(new JsonObject { ["type"] = "image", ["attrs"] = missing }) }]),
            ["large"] = ScribDoc.Doc(Enumerable.Range(0, 200).Select(i => P("Paragraph " + i + " " + string.Concat(Enumerable.Repeat("A longer note must export without losing content. ", 12)))).ToArray())
        };
        foreach (var (name, doc) in cases)
        {
            var note = new NoteDocument { Title = "NO_PRINT_HEADER", ContentFormat = ScribDoc.Format, Content = ScribDoc.Serialize(doc), Images = ScribDocImages.Attachments(doc, WebEditorHost.MediaDirectory) };
            using var snapshot = new NoteOutputSnapshot(note, new JsonObject { ["fullWidth"] = name == "tables" }, WebEditorHost.MediaDirectory);
            var clock = System.Diagnostics.Stopwatch.StartNew();
            using var output = Wait(NoteOutput.PrepareAsync(snapshot, page, false, CancellationToken.None));
            var path = Path.Combine(_output, name + ".pdf"); Wait(output.SavePdfAsync(path, page, CancellationToken.None));
            using var pdf = PdfDocument.Open(path); var text = string.Join(" ", pdf.GetPages().Select(p => p.Text));
            if (name == "large")
            {
                Require(text.Contains("Paragraph 199"), "Large output lost its end.");
                File.WriteAllText(Path.Combine(_output, "large-note-output.txt"), $"200 paragraphs: {clock.ElapsedMilliseconds} ms; {pdf.NumberOfPages} pages; {new FileInfo(path).Length} bytes");
            }
            Require(!text.Contains("NO_PRINT_HEADER"), "Ordinary print projection included a PDF title header.");
            if (name == "tables")
            {
                Require(Wait(output.Surface.Core!.ExecuteScriptAsync("Array.from(document.querySelectorAll('table')).every(t=>t.getBoundingClientRect().right<=document.body.clientWidth+1)")) == "true", "Unwrapped oversized tables did not fit the printed page.");
                Require(text.Contains("MERGED_CELL") && text.Contains("TABLE_END"), "PDF lost merged/nested table content.");
                Require(text.Contains("\u0104\u010d\u0119\u0117\u012f\u0161\u0173\u016b\u017e") && text.Contains("\u03a9") && text.Contains("\u6f22\u5b57"), "PDF lost Unicode text.");
                var rtf = Wait(PortableRichText.CreateAsync(doc, note, WebEditorHost.MediaDirectory));
                Require(rtf.Contains("\\trowd") && rtf.Contains("MERGED_CELL"), "RTF lost tables.");
                var converted = LegacyNoteConverter.Convert(new NoteDocument { Content = Convert.ToBase64String(System.Text.Encoding.ASCII.GetBytes(rtf)) });
                Require(converted.Document is not null && ScribDocText.Plain(converted.Document).Contains("RIGHT_CELL"), "RTF could not be imported again.");
            }
            if (name == "oversize")
            {
                Require(pdf.GetPages().Count(p => p.NumberOfImages > 0) == 1, "Oversized image was split.");
                Require(text.Contains("OVERSIZE_END") && text.Contains("OVERSIZE_CAPTION"), "Oversized output lost text/caption.");
            }
            if (name == "missing") Require(output.MissingPictures == 1 && text.Contains("Picture unavailable"), "Missing picture lacks a visible placeholder/report.");
            if (name == "blank") Require(pdf.NumberOfPages == 1, "Blank document produced extra pages.");
            var sentinel = Path.Combine(_output, "cancelled.pdf"); File.WriteAllText(sentinel, "KEEP_EXISTING");
            using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
            try { Wait(output.SavePdfAsync(sentinel, page, cancelled.Token)); throw new InvalidOperationException("Cancellation ignored."); }
            catch (OperationCanceledException) { }
            Require(File.ReadAllText(sentinel) == "KEEP_EXISTING" && !Directory.GetFiles(_output, "cancelled.pdf.*.tmp").Any(), "Cancellation damaged an existing file or left staging output.");
        }
        checks.Add("PASS blank/missing/oversized pictures, Unicode, merged/nested tables, RTF re-import, print body-only and cancellation"); Console.WriteLine(checks[^1]);
    }

    private static void ProbeOutputClipboard(string file, List<string> checks)
    {
        var settings = new AppSettings { EnableAiFeatures = false, EnableSpellCheck = false };
        typeof(AppSettingsService).GetField("_cachedSettings", BindingFlags.Static | BindingFlags.NonPublic)!.SetValue(null, settings);
        LoadNativeControlResources("Light"); LocalizationService.SetCulture("en");
        var store = Path.Combine(_output, "store"); Directory.CreateDirectory(store);
        var vm = new MainViewModel(settings, false, false) { PersistenceDirectoryOverride = store };
        Require(vm.Notes.TrySave(), "Isolated clipboard store failed."); vm.EnsureEditorStoreLoaded(EditorDocumentKind.Note);
        var clock = System.Diagnostics.Stopwatch.StartNew(); while (!vm.Notes.IsReady && clock.ElapsedMilliseconds < 5000) Pump(25);
        var owner = new Window { DataContext = vm, Content = new TextBlock { Text = "Output probe" }, Width = 800, Height = 600, ShowInTaskbar = false };
        _app.MainWindow = owner; owner.Show(); var service = new EditorWorkspaceService(owner, vm);
        var previous = Clipboard.GetDataObject();
        var image = new NoteImageAttachment { Id = Guid.NewGuid(), Width = 240, Height = 160, CaptionLabel = "Figure", CaptionText = "Clipboard caption", WrapMode = NoteImageWrapMode.Square };
        var attrs = ScribDocImages.Attributes(image, file);
        var doc = ScribDoc.Doc([new JsonObject {["type"]="paragraph",["content"]=new JsonArray(
            new JsonObject {["type"]="text",["text"]="Before "},new JsonObject {["type"]="image",["attrs"]=attrs},new JsonObject {["type"]="text",["text"]=" after"})}]);
        var note = vm.Notes.AddFromFile(new NoteDocument { Title = "Clipboard", ContentFormat = ScribDoc.Format, Content = ScribDoc.Serialize(doc), Images = ScribDocImages.Attachments(doc, WebEditorHost.MediaDirectory) });
        try
        {
            service.OpenNote(note); var workspace = service.Window!;
            var editor = (NoteEditorWindow)workspace.Sessions.Single(s => s.Key.Id == note.Document.Id).Editor;
            clock.Restart(); while (!editor.WebEditorDocumentReady && clock.ElapsedMilliseconds < 15000) Pump(25);
            Require(editor.WebEditorDocumentReady, "Clipboard editor did not open.");
            var surface = editor.WebEditor!;
            string Js(string script) => Wait(surface.Core!.ExecuteScriptAsync(script));
            JsonObject Doc() => JsonNode.Parse(JsonNode.Parse(Js("JSON.stringify(scriblucent.editor().getJSON())"))!.GetValue<string>())!.AsObject();
            void Paste(EditorPasteMode mode) => typeof(NoteEditorWindow).GetMethod("PasteIntoWebEditor", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(editor, [mode]);
            surface.Command("selectAll"); Pump(100);
            Wait((Task)typeof(NoteEditorWindow).GetMethod("CopyFromWebEditorAsync", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(editor, [false])!);
            var raw = Clipboard.GetDataObject()!; var data = new DataObject();
            foreach (var format in new[] { DataFormats.UnicodeText, DataFormats.Html, DataFormats.Rtf, DocumentFragment.ClipboardFormat })
                if (raw.GetData(format) is { } value) data.SetData(format, value);
            Require(data.GetDataPresent(DocumentFragment.ClipboardFormat) && data.GetDataPresent(DataFormats.Rtf) && data.GetDataPresent(DataFormats.Html), "Rich clipboard formats missing.");
            Require((data.GetData(DataFormats.Rtf) as string)?.Contains("\\pict") == true, "Clipboard RTF lacks original picture.");
            Require((data.GetData(DataFormats.Html) as string)?.Contains("data:image/png;base64,") == true, "Clipboard HTML lacks embedded picture.");
            surface.Command("replaceDocument", new JsonObject { ["doc"] = ScribDoc.Empty() }); Pump(100);
            Paste(EditorPasteMode.KeepFormatting); Pump(700);
            var pasted = Doc(); var pastedImage = ScribDocImages.Nodes(pasted).Single();
            Require(ScribDoc.Text(pastedImage["attrs"]?["wrap"]) == "square", "Private clipboard lost wrapping.");
            Require(ScribDoc.Text(pastedImage["attrs"]?["mediaId"]) != image.Id.ToString(), "Paste reused picture identity.");
            Require(ScribDocText.Plain(pasted).Contains("Before") && ScribDocText.Plain(pasted).Contains("after"), "Private clipboard lost text.");
            surface.Command("undo"); Pump(100); Require(!ScribDocImages.Nodes(Doc()).Any() && ScribDocText.Plain(Doc()).Trim().Length == 0, "Rich paste was not one undo step.");
            var html = new DataObject(); html.SetData(DataFormats.Html, ClipboardHtml.Wrap("<p><b>Embedded</b><img width=\"240\" height=\"160\" src=\"data:image/png;base64," + Convert.ToBase64String(File.ReadAllBytes(Path.Combine(WebEditorHost.MediaDirectory, file))) + "\"> After</p>")); html.SetText("Embedded After"); Clipboard.SetDataObject(html, true);
            Paste(EditorPasteMode.KeepFormatting); Pump(700);
            Require(ScribDocImages.Nodes(Doc()).Count() == 1 && ScribDocText.Plain(Doc()).Contains("Embedded"), "HTML embedded picture paste failed.");
            surface.Command("replaceDocument", new JsonObject { ["doc"] = ScribDoc.Empty() }); Pump(100);
            Clipboard.SetDataObject(data, true); Paste(EditorPasteMode.TextOnly); Pump(250);
            Require(!ScribDocImages.Nodes(Doc()).Any() && ScribDocText.Plain(Doc()).Contains("Before"), "Default plain-text paste policy changed.");
            var bookmark = Wait(surface.RequestAsync("pictureInsertion", new JsonObject()));
            var fragment = DocumentFragment.Read((string)data.GetData(DocumentFragment.ClipboardFormat)!);
            surface.Command("replaceDocument", new JsonObject { ["doc"] = ScribDoc.Empty() }); Pump(100);
            surface.Command("pasteFragment", new JsonObject { ["slice"] = fragment["slice"]!.DeepClone(), ["bookmark"] = bookmark["bookmark"]!.DeepClone() }); Pump(100);
            Require(ScribDocText.Plain(Doc()).Trim().Length == 0, "Delayed paste crossed a document replacement.");
            var active = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously); var entered = false; var second = false;
            Task Run(Func<NoteOutputSnapshot, CancellationToken, Task> operation) => (Task)typeof(NoteEditorWindow).GetMethod("RunWebOutputAsync", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(editor, [operation])!;
            var running = Run((snapshot, token) => { entered = true; return active.Task; }); Pump(150); Require(entered, "Output operation did not start.");
            Wait(Run((snapshot, token) => { second = true; return Task.CompletedTask; })); Require(!second, "Workspace started overlapping output jobs.");
            active.SetResult(); Wait(running);
            var external = new DataObject(); external.SetText("Local photo"); external.SetData(DataFormats.Html, ClipboardHtml.Wrap("<p>Local photo<img src=\"" + new Uri(Path.Combine(WebEditorHost.MediaDirectory, file)).AbsoluteUri + "\"></p>"));
            Clipboard.SetDataObject(external, true); Paste(EditorPasteMode.KeepFormatting); Pump(700); Require(ScribDocImages.Nodes(Doc()).Count() == 1, "Local HTML picture import failed.");
            var remote = new DataObject(); remote.SetText("Remote photo"); remote.SetData(DataFormats.Html, ClipboardHtml.Wrap("<p>Remote photo<img src=\"https://example.invalid/photo.png\"></p>"));
            Clipboard.SetDataObject(remote, true); Paste(EditorPasteMode.KeepFormatting);
            // It is looked for online first.
            Until(() => ScribDocImages.Nodes(Doc()).Count() == 2, "A remote picture that cannot be had was not pasted.");
            Require(ScribDocImages.Nodes(Doc()).Count() == 2 && ScribDocImages.Nodes(Doc()).Any(i => ScribDoc.Text(i["attrs"]?["src"])!.EndsWith("-missing.png")), "Remote picture did not retain a missing placeholder.");
            foreach (var theme in new[] { "Light", "Dark" }) foreach (var language in new[] { "en", "lt" })
            {
                LoadNativeControlResources(theme); LocalizationService.SetCulture(language);
                var options = new Scriblucent.Views.NotePdfOptionsDialog("Letter", true) { Owner = workspace }; options.Show(); Pump(650);
                Require(options.Paper == "Letter" && options.Landscape, "PDF options did not restore the last choice.");
                var shot = new RenderTargetBitmap((int)Math.Ceiling(options.ActualWidth), (int)Math.Ceiling(options.ActualHeight), 96, 96, PixelFormats.Pbgra32); shot.Render(options);
                var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(shot)); using (var stream = File.Create(Path.Combine(_output, $"pdf-options-{theme}-{language}.png"))) png.Save(stream); options.Close();
            }
            checks.Add("PASS native rich clipboard formats, original media, fresh IDs, one-step undo, embedded/local HTML, remote placeholders, plain-text policy, stale paste protection, workspace output serialization; PDF options in both themes and languages");
            Console.WriteLine(checks[^1]);
        }
        finally
        {
            RespondToWorkspaceDialogs(ModernDialogResult.Primary, ModernDialogResult.Primary, ModernDialogResult.Primary);
            WindowCloseCascade.TryCloseOwnedWindows(owner); owner.Close(); Pump(100);
            if (previous is not null) Clipboard.SetDataObject(previous, true); else Clipboard.Clear();
        }
    }
}
