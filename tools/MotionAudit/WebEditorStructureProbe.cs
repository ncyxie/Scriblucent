using System.IO;
using System.Text;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Media;
using Microsoft.Web.WebView2.Wpf;
using Scriblucent.Controls;
using Scriblucent.Localization;
using Scriblucent.Models;
using Scriblucent.Services;
using Scriblucent.Services.WebEditor;
using Scriblucent.Views;

internal static partial class Program
{
    private static void ProbeWebEditorStructure()
    {
        var checks = new List<string>();
        void Pass(string text) { checks.Add("PASS " + text); Console.WriteLine("PASS " + text); }
        const string target = "753756a8-2196-4e4d-9b27-a1ccab333c14";
        var json = """
          {"type":"doc","content":[
          {"type":"heading","attrs":{"level":1},"content":[{"type":"text","text":"A clearer workspace"}]},
          {"type":"paragraph","content":[{"type":"text","text":"Columns, sections and original files stay together in your note."}]},
          {"type":"columns","attrs":{"weights":[1,1]},"content":[
            {"type":"column","content":[{"type":"callout","attrs":{"kind":"tip","title":"Keep the useful details","icon":"✦","tint":"#8873d8"},"content":[{"type":"paragraph","content":[{"type":"text","text":"A small, personal accent with the same calm typography."}]}]}]},
            {"type":"column","content":[{"type":"toggle","attrs":{"level":2,"blockId":"753756a8-2196-4e4d-9b27-a1ccab333c14"},"content":[
              {"type":"toggleTitle","content":[{"type":"text","text":"Project details"}]},
              {"type":"toggleBody","content":[{"type":"paragraph","content":[{"type":"text","text":"Hidden detail can be found even when this section is folded."}]}]}]}]}]},
          {"type":"attachment","attrs":{"mediaId":"753756a8-2196-4e4d-9b27-a1ccab333c14","src":"sample.pdf","name":"Project notes.pdf","size":600,"mime":"application/pdf"}},
          {"type":"paragraph","content":[{"type":"text","text":"Continue writing here."}]}]}
          """;
        Directory.CreateDirectory(WebEditorHost.MediaDirectory);
        File.WriteAllBytes(Path.Combine(WebEditorHost.MediaDirectory, "sample.pdf"), SampleNotePdf());
        using var surface = new WebEditorSurface();
        var window = new Window { Content = surface, Width = 920, Height = 680, ShowInTaskbar = false, Title = "Note structure verification" };
        _app.MainWindow = window; window.Show();
        try
        {
            Wait(surface.InitializeAsync(Colors.White));
            JsonObject Options(bool dark = false) => new() { ["noteId"] = Guid.NewGuid().ToString(), ["fontFamily"] = "Segoe UI", ["fontSize"] = 16, ["audioVolume"] = 65,
                ["theme"] = new JsonObject { ["background"] = dark ? "#22242c" : "#ffffff", ["foreground"] = dark ? "#ececf4" : "#242733", ["text-secondary"] = dark ? "#b6b8c7" : "#606573", ["menu-background"] = dark ? "#303440" : "#f6f7fb", ["menu-foreground"] = dark ? "#ececf4" : "#242733", ["menu-border"] = dark ? "#565b70" : "#d3d8e7", ["link"] = dark ? "#a5adff" : "#5964d8", ["selection"] = dark ? "#41465f" : "#e4e8fa", ["danger"] = dark ? "#f09494" : "#9f2d2d", ["slider-track"] = dark ? "#5e5e5e" : "#c5c5ce", ["slider-fill"] = dark ? "#5568f0" : "#435cec", ["slider-thumb-bg"] = dark ? "#f2f2f2" : "#ffffff", ["slider-thumb-border"] = dark ? "#5568f0" : "#435cec" } };
            var options = Options();
            Wait(surface.LoadAsync(ScribDoc.Parse(json), (JsonObject)options.DeepClone())); Pump(400);
            var core = surface.Core!;
            // The audit window need not own desktop focus for keyboard-affordance checks.
            Wait(core.CallDevToolsProtocolMethodAsync("Emulation.setFocusEmulationEnabled", "{\"enabled\":true}"));
            void CaptureColumns(string name)
            {
                using var file = File.Create(Path.Combine(_output, name));
                Wait(core.CapturePreviewAsync(Microsoft.Web.WebView2.Core.CoreWebView2CapturePreviewImageFormat.Png, file));
            }
            string Js(string script) => Wait(core.ExecuteScriptAsync(script));
            bool True(string script) => Js(script) == "true";
            var before = Wait(surface.FlushAsync()).Content;
            Require(True("!!document.querySelector('.note-toggle') && !!document.querySelector('.column-content')"), "Structural node views did not load.");
            Js("document.querySelector('.toggle-disclosure').click()"); Pump(150);
            Require(True("getComputedStyle(document.querySelector('[data-toggle-body]')).display === 'none'"), "The section did not collapse.");
            Require(before == Wait(surface.FlushAsync()).Content, "Folding changed stored content."); Pass("folding is local view state, without content edits");
            Wait(surface.LoadAsync(ScribDoc.Parse(json), (JsonObject)options.DeepClone())); Pump(100);
            Require(True("document.querySelector('.note-toggle').classList.contains('folded')"), "The same note forgot its folded section on reopen.");
            var otherOptions = (JsonObject)options.DeepClone(); otherOptions["noteId"] = Guid.NewGuid().ToString();
            Wait(surface.LoadAsync(ScribDoc.Parse(json), otherOptions)); Pump(100);
            Require(True("!document.querySelector('.note-toggle').classList.contains('folded')"), "One note inherited another note's folding.");
            Wait(surface.LoadAsync(ScribDoc.Parse(json), (JsonObject)options.DeepClone())); Pump(100);
            Pass("folded sections restore for their own note without leaking into another note");
            var found = Wait(surface.RequestAsync(HostMessage.FindStep, new JsonObject { ["query"] = "Hidden detail", ["matchCase"] = false, ["wholeWord"] = false, ["direction"] = 1, ["wrap"] = true, ["highlight"] = true })); Pump(200);
            Require(True("!document.querySelector('.note-toggle').classList.contains('folded')"), "Find did not reveal folded content."); Pass("find reveals folded content before selecting it");
            Js("document.querySelector('.toggle-disclosure').click()");
            surface.Command(EditorCommand.GoToBlock, new JsonObject { ["id"] = target }); Pump(200);
            Require(True("!document.querySelector('.note-toggle').classList.contains('folded')"), "A precise link did not reveal its section."); Pass("precise links reveal their destination");
            Require(True("!document.querySelector('audio,video,iframe,canvas')"), "An attachment eagerly created a preview."); Pass("ordinary notes create no file preview or audio decoder");
            foreach (var dark in new[] { false, true })
            foreach (var zoom in new[] { 1d, 1.6 })
            {
                var columnOptions = Options(dark); columnOptions["zoom"] = zoom;
                surface.Post(new JsonObject { ["type"] = HostMessage.Options, ["options"] = columnOptions }); Pump(150);
                Js("(() => {const c=document.querySelector('.note-columns');document.activeElement?.blur();c.dispatchEvent(new PointerEvent('pointerleave'));})()"); Pump(180);
                Require(True("getComputedStyle(document.querySelector('.column-divider')).opacity==='0' && getComputedStyle(document.querySelector('[data-note-column]'),'::before').content==='none'"), "Columns show permanent editing chrome.");
                Js("(() => {const c=document.querySelector('.note-columns'),r=c.getBoundingClientRect();c.dispatchEvent(new PointerEvent('pointermove',{clientY:r.top+10}));})()"); Pump(180);
                Require(True("getComputedStyle(document.querySelector('.column-divider')).opacity==='1' && getComputedStyle(document.querySelector('.column-menu-trigger')).opacity==='1' && document.querySelector('.column-divider').getBoundingClientRect().height < 50"), "Top hover did not reveal compact column controls.");
                if (zoom == 1) CaptureColumns($"column-controls-{(dark ? "Dark" : "Light")}.png");
                Js("(() => {const c=document.querySelector('.note-columns'),r=c.getBoundingClientRect();c.dispatchEvent(new PointerEvent('pointermove',{clientY:r.bottom-1}));})()"); Pump(180);
                Require(True("getComputedStyle(document.querySelector('.column-divider')).opacity==='0'"), "Column controls remain visible while reading below the first line.");
                Js("document.querySelector('.column-divider').focus()"); Pump(180);
                Require(True("getComputedStyle(document.querySelector('.column-divider')).opacity==='1'"), "Keyboard focus did not reveal the column resize grip.");
                Js("document.activeElement.blur()"); Pump(180);
                if (zoom == 1) CaptureColumns($"columns-reading-{(dark ? "Dark" : "Light")}.png");
            }
            Pass("columns stay unboxed at rest and reveal compact controls only near the top or on keyboard focus, in both themes and at zoom");
            surface.Post(new JsonObject { ["type"] = HostMessage.Options, ["options"] = Options() }); Pump(100);
            Js("(() => { const d=document.querySelector('.column-divider'), r=d.getBoundingClientRect(); d.dispatchEvent(new PointerEvent('pointerdown',{button:0,clientX:r.x})); window.dispatchEvent(new PointerEvent('pointermove',{clientX:r.x+50})); })()"); Pump(220);
            CaptureColumns("column-resizing-Light.png");
            Js("window.dispatchEvent(new PointerEvent('pointerup'))"); Pump(150);
            Require(True("scriblucent.editor().state.doc.child(2).attrs.weights[0] !== 1"), "Dragging a divider did not store proportions.");
            surface.Command(EditorCommand.Undo); Pump(100);
            Require(True("JSON.stringify(scriblucent.editor().state.doc.child(2).attrs.weights)==='[1,1]'"), "Divider undo required more than one step."); Pass("column resizing stores one undo step");
            window.Width = 330; Pump(300);
            Require(True("document.querySelector('.note-columns').classList.contains('stacked-columns')"), "Narrow columns did not stack.");
            window.Width = 920; Pump(300);
            Require(True("!document.querySelector('.note-columns').classList.contains('stacked-columns')"), "Columns did not restore on grow."); Pass("columns stack and restore without modifying stored proportions");
            Js("document.querySelector('.column-menu-trigger').dispatchEvent(new MouseEvent('click',{bubbles:true,detail:1}))"); Pump(220);
            Require(True("!!document.querySelector('.structural-menu:not([hidden])')"), "The column options menu did not open.");
            Js("(() => { const m = document.querySelector('.structural-menu:not([hidden])'), b = m.querySelector('button:not(:disabled)'), r = b.getBoundingClientRect(); m.dispatchEvent(new PointerEvent('pointermove', { bubbles: true, clientX: r.left + r.width * 0.35, clientY: r.top + r.height * 0.5 })); })()"); Pump(180);
            Require(True("document.querySelector('.structural-menu:not([hidden]) button:not(:disabled)').dataset.light === 'own'"), "Hovering a column menu entry did not activate native pointer light.");
            CaptureColumns("column-menu-Light.png");
            surface.Post(new JsonObject { ["type"] = HostMessage.Options, ["options"] = Options(true) }); Pump(180);
            Js("if (!document.querySelector('.structural-menu:not([hidden])')) document.querySelector('.column-menu-trigger').dispatchEvent(new MouseEvent('click',{bubbles:true,detail:1}))"); Pump(220);
            Js("(() => { const m = document.querySelector('.structural-menu:not([hidden])'), b = m.querySelector('button:not(:disabled)'), r = b.getBoundingClientRect(); m.dispatchEvent(new PointerEvent('pointermove', { bubbles: true, clientX: r.left + r.width * 0.35, clientY: r.top + r.height * 0.5 })); })()"); Pump(180);
            CaptureColumns("column-menu-Dark.png");
            surface.Post(new JsonObject { ["type"] = HostMessage.Options, ["options"] = Options(false) }); Pump(140);
            Js("document.dispatchEvent(new KeyboardEvent('keydown',{key:'Escape',bubbles:true,cancelable:true}))"); Pump(220);
            Require(True("!document.querySelector('.structural-menu:not([hidden])')"), "Escape did not dismiss the structural menu.");
            Pass("structural options open on demand and dismiss without touching content");
            CaptureScreen(window, "note-structure-Light.png");
            surface.Post(new JsonObject { ["type"] = HostMessage.Options, ["options"] = Options(true) }); Pump(200); CaptureScreen(window, "note-structure-Dark.png");
            Pass("both themes render the shared structural chrome");
            VerifyNoteTypography(surface, window, Options, Pass);
            VerifyColumnLayoutWidth(surface, window, Options, Pass);
            VerifyNoteAttachmentTiles(surface, window, Options, Pass);
            Wait(surface.LoadAsync(ScribDoc.Parse(json), Options(true))); Pump(150);
            var reference = ScribDocFiles.Attachments(ScribDoc.Parse(json)).Single();
            var preview = new NoteAttachmentPreview(reference, Options(true)) { Owner = window };
            preview.Show();
            try
            {
                var browser = (WebView2)preview.FindName("Preview"); var clock = System.Diagnostics.Stopwatch.StartNew();
                while (browser.CoreWebView2 is null && clock.ElapsedMilliseconds < 15000) Pump(25);
                Require(browser.CoreWebView2 is not null, "File preview browser did not start.");
                string PreviewJs(string script) => Wait(browser.CoreWebView2!.ExecuteScriptAsync(script));
                while (PreviewJs("!!document.querySelector('canvas')") != "true" && clock.ElapsedMilliseconds < 20000) Pump(100);
                Require(PreviewJs("!!document.querySelector('canvas')") == "true", "The offline PDF did not render: " + PreviewJs("document.body.innerText"));
                Require(PreviewJs("document.querySelector('canvas').width > 300") == "true", "PDF preview resolution is too low.");
                Pump(500);
                var close = (System.Windows.Controls.Button)preview.FindName("CloseButton");
                Require(browser.PointToScreen(new Point(0, browser.ActualHeight)).Y <= close.PointToScreen(new Point(0, 0)).Y - 4, "Preview overlaps its footer.");
                CaptureScreen(preview, "note-pdf-preview-Dark.png"); Pass("offline PDF renders only when its preview opens");
            }
            finally { preview.Close(); }
            var outputNote = new NoteDocument { Content = before, ContentFormat = ScribDoc.Format, Title = "Structured note" };
            using var snapshot = new NoteOutputSnapshot(outputNote, options, WebEditorHost.MediaDirectory);
            using var output = Wait(NoteOutput.PrepareAsync(snapshot, NotePage.Pdf("A4", false), true, CancellationToken.None));
            var path = Path.Combine(_output, "structured.pdf"); Wait(output.SavePdfAsync(path, NotePage.Pdf("A4", false), CancellationToken.None));
            using var pdf = UglyToad.PdfPig.PdfDocument.Open(path); var text = string.Join(" ", pdf.GetPages().Select(p => p.Text));
            Require(text.Contains("Hidden detail") && text.Contains("Project notes.pdf"), "PDF output lost folded content or attachment labels."); Pass("PDF output includes full section contents and attachment references");
            // Exercise the actual dashboard import and hosted editor, not only core helpers.
            var package = NotePackageMedia.Capture(new NoteDocument { Content = before, ContentFormat = ScribDoc.Format, Title = "Structured note" }, WebEditorHost.MediaDirectory);
            NotePackageMedia.Restore(package); File.Delete(Path.Combine(WebEditorHost.MediaDirectory, "sample.pdf"));
            var settings = new AppSettings { Language = "lt", EnableAiFeatures = false, EnableSpellCheck = false };
            typeof(AppSettingsService).GetField("_cachedSettings", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!.SetValue(null, settings);
            LoadNativeControlResources("Dark"); LocalizationService.SetCulture("lt");
            var vm = new Scriblucent.ViewModels.MainViewModel(settings, loadPersistedContent: false, applyThemeAndCulture: false) { PersistenceDirectoryOverride = Path.Combine(_output, "store") };
            vm.Notes.TrySave(); vm.EnsureEditorStoreLoaded(EditorDocumentKind.Note);
            var ready = System.Diagnostics.Stopwatch.StartNew(); while (!vm.Notes.IsReady && ready.ElapsedMilliseconds < 10000) Pump(25);
            var imported = vm.Notes.AddFromFile(package.Document);
            Require(File.Exists(Path.Combine(WebEditorHost.MediaDirectory, "sample.pdf")), "The dashboard import skipped a file-only note.");
            Require(imported.Document.Attachments.Single().Data is null, "Import left original bytes embedded in the library JSON.");
            Pass("dashboard import materializes original files without requiring pictures");
            window.DataContext = vm; var service = new EditorWorkspaceService(window, vm); service.OpenNote(imported);
            var workspace = service.Window!; var controller = (Scriblucent.NoteEditorWindow)workspace.Sessions.Single().Editor;
            var opening = System.Diagnostics.Stopwatch.StartNew(); while (!(controller.WebEditorDocumentReady && workspace.IsVisible) && opening.ElapsedMilliseconds < 15000) Pump(25);
            Require(controller.WebEditorDocumentReady, "The hosted editor did not become ready.");
            string HostedJs(string script) => Wait(controller.WebEditor!.Core!.ExecuteScriptAsync(script));
            var insertButton = (System.Windows.Controls.Button)controller.FindName("InsertMenuButton");
            Require(insertButton.IsVisible, "Insertion commands are not available with the formatting panel closed.");
            insertButton.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent)); Pump(150);
            var insertMenu = insertButton.ContextMenu!;
            var contextInsert = (System.Windows.Controls.MenuItem)typeof(Scriblucent.NoteEditorWindow).GetMethod("BuildNoteInsertMenu", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(controller, null)!;
            string[] Labels(System.Windows.Controls.ItemCollection items) => items.OfType<System.Windows.Controls.MenuItem>().Select(i => i.Header.ToString()!).ToArray();
            Require(Labels(insertMenu.Items).SequenceEqual(Labels(contextInsert.Items)), "Toolbar and context-menu insertion choices differ.");
            CaptureScreen(workspace, "note-insert-menu-Lithuanian.png"); insertMenu.IsOpen = false;
            Pass("one insertion menu exposes the same choices in the toolbar and context menu");
            HostedJs("(() => {const e=scriblucent.editor();e.commands.insertContentAt(e.state.doc.content.size,{type:'paragraph'});e.commands.setTextSelection(e.state.doc.content.size-1);})()");
            var formulaMenu = insertMenu.Items.OfType<System.Windows.Controls.MenuItem>().Single(i => i.Header.ToString() == LocalizationService.GetString("SlashFormula"));
            ((System.Windows.Controls.MenuItem)formulaMenu.Items[0]).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.MenuItem.ClickEvent)); Pump(200);
            controller.WebEditor!.Post(new JsonObject { ["type"] = HostMessage.Focus }); Pump(150);
            Require(HostedJs("!!document.activeElement?.matches('.note-math-source')") == "true", "A formula inserted from the toolbar did not keep its editing focus.");
            HostedJs("document.activeElement.dispatchEvent(new KeyboardEvent('keydown',{key:'Escape',bubbles:true,cancelable:true}))");
            Pass("toolbar formulas open for editing and survive native menu focus restoration");
            Require(HostedJs("Array.from(document.querySelectorAll('.container-actions button')).some(b=>b.textContent==='Pridėti stulpelį')") == "true", "The structural controls did not receive Lithuanian labels: " + HostedJs("Array.from(document.querySelectorAll('.container-actions button')).map(b=>b.textContent)"));
            LocalizationService.SetCulture("en"); Pump(200);
            Require(HostedJs("Array.from(document.querySelectorAll('.container-actions button')).some(b=>b.textContent==='Add column')") == "true", "Open structural controls did not follow a language change.");
            LocalizationService.SetCulture("lt"); Pump(200);
            Pass("structural labels follow language changes without reopening the editor");
            HostedJs("scriblucent.editor().commands.setTextSelection(scriblucent.editor().state.doc.content.size-1)");
            controller.WebEditor!.Command(EditorCommand.Container, new JsonObject { ["kind"] = "toggle" }); Pump(200);
            var saved = EditorHosting.Clone(imported.Document); controller.SaveToDocument(saved);
            Require(saved.Attachments.Count == 1 && ScribDoc.TryParse(saved.Content, out _), "Saving the hosted editor lost its attachment or structural content.");
            Require(ScribDocText.Plain(ScribDoc.Parse(saved.Content)).Contains("Continue writing here."), "Structural editing lost existing text.");
            CaptureScreen(workspace, "note-structure-Hosted-Lithuanian.png");
            Pass("hosted editor localizes, edits and saves structured notes with their attachments");
            controller.LoadFromDocument(saved); var reopen = System.Diagnostics.Stopwatch.StartNew(); while (!controller.WebEditorDocumentReady && reopen.ElapsedMilliseconds < 15000) Pump(25);
            Require(controller.WebEditorDocumentReady, "The saved structured note did not reopen."); Pass("saved structures reopen in the actual editor workspace");
            controller.DisposeHostedEditor(); workspace.Close();
        }
        finally { window.Close(); File.WriteAllLines(Path.Combine(_output, "structure-checks.txt"), checks); }
    }

    private static void VerifyColumnLayoutWidth(WebEditorSurface surface, Window window, Func<bool, JsonObject> options, Action<string> pass)
    {
        var document = ScribDoc.Parse("""
            {"type":"doc","content":[{"type":"columns","attrs":{"weights":[1,2]},"content":[
            {"type":"column","content":[{"type":"paragraph","content":[{"type":"text","text":"Left column"}]}]},
            {"type":"column","content":[{"type":"paragraph","content":[{"type":"text","text":"Right column"}]}]}]},
            {"type":"paragraph","content":[{"type":"text","text":"Content after the layout"}]}]}
            """);
        string Js(string script) => Wait(surface.Core!.ExecuteScriptAsync(script));
        bool True(string script) => Js(script) == "true";
        foreach (var dark in new[] { false, true })
        foreach (var zoom in new[] { 1d, 1.6 })
        {
            window.Width = 1200; var settings = options(dark); settings["zoom"] = zoom; settings["fullWidth"] = true;
            Wait(surface.LoadAsync((JsonObject)document.DeepClone(), settings)); Pump(200);
            var before = Wait(surface.FlushAsync()).Content;
            Js("window.columnStart=document.querySelector('.note-columns').offsetWidth");
            Js($"(() => {{const d=document.querySelector('.column-edge'),r=d.getBoundingClientRect();d.dispatchEvent(new PointerEvent('pointerdown',{{button:0,clientX:r.x}}));window.dispatchEvent(new PointerEvent('pointermove',{{clientX:r.x-{160 * zoom}}}));}})()"); Pump(100);
            Require(before == Wait(surface.FlushAsync()).Content, "A column width preview changed saved content before release.");
            Require(True("document.querySelector('.note-columns').offsetWidth <= window.columnStart-159"), "Columns did not follow the drag.");
            Js("window.dispatchEvent(new PointerEvent('pointerup'))"); Pump(150);
            Require(True("!!scriblucent.editor().state.doc.firstChild.attrs.width && JSON.stringify(scriblucent.editor().state.doc.firstChild.attrs.weights)==='[1,2]'"), "Narrowing columns lost their proportions.");
            var saved = Wait(surface.FlushAsync()).Content;
            Require(ScribDoc.TryParse(saved, out _), "The native reader rejected saved column width.");
            surface.Command(EditorCommand.Undo); Pump(100);
            Require(True("scriblucent.editor().state.doc.firstChild.attrs.width===null"), "Column width did not undo in one step.");
            surface.Command(EditorCommand.Redo); Pump(100);
            Require(saved == Wait(surface.FlushAsync()).Content, "Column width redo did not restore the saved document.");
            Wait(surface.LoadAsync(ScribDoc.Parse(saved), (JsonObject)settings.DeepClone())); Pump(150);
            Require(True("Math.abs(document.querySelector('.note-columns').offsetWidth-scriblucent.editor().state.doc.firstChild.attrs.width)<2"), "Column width was not restored on reopen.");
            settings["fullWidth"] = false; surface.Post(new JsonObject { ["type"] = HostMessage.Options, ["options"] = settings.DeepClone() }); Pump(150);
            Require(True("document.querySelector('#editor').scrollWidth<=document.querySelector('#editor').clientWidth+1"), "Columns overflow the text column.");
            Require(saved == Wait(surface.FlushAsync()).Content, "Toggling full width rewrote column width.");
            settings["fullWidth"] = true; surface.Post(new JsonObject { ["type"] = HostMessage.Options, ["options"] = settings.DeepClone() }); Pump(150);
            Js($"(() => {{const d=document.querySelector('.column-edge'),r=d.getBoundingClientRect();d.dispatchEvent(new PointerEvent('pointerdown',{{button:0,clientX:r.x}}));window.dispatchEvent(new PointerEvent('pointermove',{{clientX:r.x+{80 * zoom}}}));window.dispatchEvent(new KeyboardEvent('keydown',{{key:'Escape',bubbles:true,cancelable:true}}));}})()"); Pump(100);
            Require(saved == Wait(surface.FlushAsync()).Content && True("Math.abs(document.querySelector('.note-columns').offsetWidth-scriblucent.editor().state.doc.firstChild.attrs.width)<2 && !document.body.classList.contains('columns-resizing')"), "Canceling a column resize left a preview or changed content.");
            Js("(() => {const edge=()=>document.querySelector('.column-edge');edge().focus();for(let i=0;i<2;i++)edge().dispatchEvent(new KeyboardEvent('keydown',{key:'ArrowRight',bubbles:true,cancelable:true}));})()"); Pump(100);
            Require(True("document.activeElement===document.querySelector('.column-edge') && scriblucent.editor().state.doc.firstChild.attrs.width>=window.columnStart-129"), "Keyboard resizing lost focus or failed to widen columns.");
            Js("document.querySelector('.container-actions > button:nth-child(3)').click()"); Pump(100);
            Require(True("scriblucent.editor().state.doc.firstChild.attrs.width===null && Math.abs(document.querySelector('.note-columns').offsetWidth-window.columnStart)<2"), "Fit to editor did not clear the authored width.");
            Require(True("scriblucent.editor().state.doc.textContent==='Left columnRight columnContent after the layout'"), "Column resizing lost note content.");
        }
        window.Width = 920;
        pass("column layouts follow a drag, retain ratios and saved width, stay inside the page, and support undo, cancellation, keyboard resize and reset in both themes and zoom");
    }

    private static void VerifyNoteAttachmentTiles(WebEditorSurface surface, Window window, Func<bool, JsonObject> options, Action<string> pass)
    {
        JsonObject FileNode(string name, string mime) => new()
        {
            ["type"] = "attachment", ["attrs"] = new JsonObject { ["mediaId"] = Guid.NewGuid().ToString(), ["src"] = Guid.NewGuid().ToString("N") + Path.GetExtension(name), ["name"] = name, ["mime"] = mime, ["size"] = 2048 }
        };
        var heading = ScribDoc.Paragraph("Files that belong to your note"); heading["type"] = "heading"; heading["attrs"] = new JsonObject { ["level"] = 1 };
        var files = ScribDoc.Doc([heading,
            FileNode("Project notes.pdf", "application/pdf"), FileNode("Lecture recording.mp3", "audio/mpeg"),
            FileNode("A longer descriptive filename that needs to stay readable in a narrow editor window.zip", "application/zip"),
            new JsonObject { ["type"] = "columns", ["content"] = new JsonArray(
                new JsonObject { ["type"] = "column", ["content"] = new JsonArray(FileNode("Reference.pdf", "application/pdf")) },
                new JsonObject { ["type"] = "column", ["content"] = new JsonArray(FileNode("Interview.wav", "audio/wav")) }) }]);
        string Js(string script) => Wait(surface.Core!.ExecuteScriptAsync(script));
        foreach (var dark in new[] { false, true })
        foreach (var width in new[] { 920, 420, 290 })
        foreach (var zoom in new[] { 1d, 1.6 })
        {
            window.Width = width; var settings = options(dark); settings["zoom"] = zoom;
            Wait(surface.LoadAsync((JsonObject)files.DeepClone(), settings)); Pump(160);
            Require(Js("Array.from(document.querySelectorAll('.note-attachment')).every(e=>e.scrollWidth<=e.clientWidth+1 && e.offsetWidth<=441)") == "true", "An attachment overflows or stretches across the note.");
            Require(Js("Array.from(document.querySelectorAll('.note-attachment button:not(.structural-menu button)')).every(b=>b.getBoundingClientRect().right<=b.closest('.note-attachment').getBoundingClientRect().right+1)") == "true", "An attachment action is clipped.");
            if (width == 920 && zoom == 1)
            {
                using (var image = File.Create(Path.Combine(_output, $"attachment-tiles-{(dark ? "Dark" : "Light")}.png")))
                    Wait(surface.Core!.CapturePreviewAsync(Microsoft.Web.WebView2.Core.CoreWebView2CapturePreviewImageFormat.Png, image));
                Js("document.querySelectorAll('.attachment-menu-trigger')[1].click()"); Pump(150);
                Require(Js("!!document.querySelector('.attachment-menu:not([hidden]) input.attachment-volume')") == "true", "Audio settings are not accessible from the compact tile.");
                using var imageMenu = File.Create(Path.Combine(_output, $"attachment-menu-{(dark ? "Dark" : "Light")}.png"));
                Wait(surface.Core!.CapturePreviewAsync(Microsoft.Web.WebView2.Core.CoreWebView2CapturePreviewImageFormat.Png, imageMenu));
                Js("document.dispatchEvent(new KeyboardEvent('keydown',{key:'Escape',bubbles:true,cancelable:true}))"); Pump(120);
                Js("(() => { const h=document.querySelector('.note-attachment .block-drag-handle'), r=h.getBoundingClientRect(), last=document.querySelectorAll('.note-attachment')[2].getBoundingClientRect(); h.dispatchEvent(new PointerEvent('pointerdown',{button:0,clientX:r.left+r.width/2,clientY:r.top+r.height/2,bubbles:true})); document.dispatchEvent(new PointerEvent('pointermove',{clientX:last.left+80,clientY:last.bottom+4,bubbles:true})); })()"); Pump(220);
                Require(Js("!!document.querySelector('.drag-card') && !!document.querySelector('.block-drop-marker')") == "true", "Attachment handle drag did not show lifted card and drop line.");
                using (var imageDrag = File.Create(Path.Combine(_output, $"attachment-drag-{(dark ? "Dark" : "Light")}.png")))
                    Wait(surface.Core!.CapturePreviewAsync(Microsoft.Web.WebView2.Core.CoreWebView2CapturePreviewImageFormat.Png, imageDrag));
                Js("document.dispatchEvent(new PointerEvent('pointerup',{bubbles:true}))"); Pump(180);
                Require(Js("document.querySelectorAll('.note-attachment strong')[0].textContent === 'Lecture recording.mp3'") == "true", "Dragging an attachment via its handle did not reorder it.");
                surface.Command(EditorCommand.Undo); Pump(120);
            }
        }
        window.Width = 920;
        pass("compact attachment tiles and audio options fit both themes, narrow windows, columns and zoom without loading previews");
    }

    private static void VerifyNoteTypography(WebEditorSurface surface, Window window, Func<bool, JsonObject> options, Action<string> pass)
    {
        JsonObject Section(string text, int level = 0, JsonObject? titleAttrs = null, string? size = null) => new()
        {
            ["type"] = "toggle", ["attrs"] = new JsonObject { ["blockId"] = Guid.NewGuid().ToString(), ["level"] = level },
            ["content"] = new JsonArray(new JsonObject { ["type"] = "toggleTitle", ["attrs"] = titleAttrs,
                ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text,
                    ["marks"] = size is null ? null : new JsonArray(new JsonObject { ["type"] = "textStyle", ["attrs"] = new JsonObject { ["fontSize"] = size } }) }) },
                new JsonObject { ["type"] = "toggleBody", ["content"] = new JsonArray(ScribDoc.Paragraph("Section content")) })
        };
        var document = ScribDoc.Doc([Section("A simple section"), Section("A larger heading", 1), Section("A custom text size", size: "44px"), Section("A smaller heading", 6),
            Section("Indented, centered title", titleAttrs: new JsonObject { ["indent"] = 48, ["spaceBefore"] = 12, ["textAlign"] = "center" }),
            Section(string.Concat(Enumerable.Repeat("A wrapping heading stays aligned to its first line. ", 4)), 2)]);
        foreach (var dark in new[] { false, true })
        {
            foreach (var zoom in new[] { 1d, 1.6 })
            {
                var settings = options(dark); settings["zoom"] = zoom;
                Wait(surface.LoadAsync((JsonObject)document.DeepClone(), settings)); Pump(250);
                var geometry = Wait(surface.Core!.ExecuteScriptAsync("""
                  Array.from(document.querySelectorAll('.note-toggle')).map(root=>{
                    const title=root.querySelector('[data-toggle-title]'),walker=document.createTreeWalker(title,NodeFilter.SHOW_TEXT),text=walker.nextNode();
                    const range=document.createRange();range.setStart(text,0);range.setEnd(text,1);
                    const glyph=range.getBoundingClientRect(),arrow=root.querySelector('.toggle-disclosure svg').getBoundingClientRect();
                    return Math.abs(arrow.top+arrow.height/2-glyph.top-glyph.height/2);
                  })
                  """));
                Require(JsonNode.Parse(geometry)!.AsArray().All(v => v!.GetValue<double>() < 2), "Collapse arrows are not aligned with their title's first line: " + geometry);
                if (zoom == 1) CaptureScreen(window, dark ? "section-typography-Dark.png" : "section-typography-Light.png");
            }
        }
        pass("collapse arrows follow headings, inline font sizes, indentation, wrapping and zoom in both themes");
        // Collapsible section options use styled menu rows (no native <select>) and close smoothly after choosing a heading level.
        Wait(surface.Core!.ExecuteScriptAsync("document.querySelector('.note-toggle > .structural-menu-trigger').click()")); Pump(220);
        var sectionMenu = Wait(surface.Core!.ExecuteScriptAsync("(()=>{const m=document.querySelector('.toggle-menu:not([hidden])');if(!m)return 'missing';return [!m.querySelector('select'),m.querySelectorAll('[data-section-level]').length,m.querySelector('[data-section-level=\"0\"]')?.classList.contains('active')].join('|')})()"));
        Require(sectionMenu == "\"true|7|true\"", "Collapsible section menu did not render styled heading rows: " + sectionMenu);
        using (var sectionShot = File.Create(Path.Combine(_output, "section-menu-Dark.png")))
            Wait(surface.Core!.CapturePreviewAsync(Microsoft.Web.WebView2.Core.CoreWebView2CapturePreviewImageFormat.Png, sectionShot));
        Wait(surface.Core!.ExecuteScriptAsync("document.querySelector('.toggle-menu:not([hidden]) [data-section-level=\"2\"]').click()")); Pump(260);
        Require(Wait(surface.Core!.ExecuteScriptAsync("document.querySelector('.note-toggle').dataset.level")) == "\"2\"", "Choosing Heading 2 in collapsible section menu did not update section level.");
        Require(Wait(surface.Core!.ExecuteScriptAsync("!document.querySelector('.toggle-menu:not([hidden])')")) == "true", "Collapsible section menu stayed open after picking a style.");
        pass("collapsible section menu uses styled rows, updates heading level, and closes smoothly");
        // Spell-check zigzags follow collapsible section heading changes and folding without staying at old coordinates.
        var spellOpts = options(false); spellOpts["zoom"] = 1; spellOpts["spellCheck"] = true;
        var spellDoc = ScribDoc.Doc([Section("Wroongword title", 0), ScribDoc.Paragraph("Belooow word")]);
        var spellReceived = false;
        void OnSpell(JsonObject msg)
        {
            if (ScribDoc.Text(msg["type"]) != "spellCheck") return;
            var gen = msg["generation"]!.GetValue<int>();
            var results = new JsonArray();
            foreach (var block in msg["blocks"]!.AsArray())
            {
                var text = ScribDoc.Text(block!["text"]) ?? "";
                var spans = new JsonArray();
                if (text.StartsWith("Wroongword")) { spans.Add(0); spans.Add(10); }
                if (text.StartsWith("Belooow")) { spans.Add(0); spans.Add(7); }
                results.Add(new JsonObject { ["key"] = block["key"]!.GetValue<int>(), ["spans"] = spans });
            }
            surface.Post(new JsonObject { ["type"] = HostMessage.SpellResults, ["generation"] = gen, ["results"] = results });
            spellReceived = true;
        }
        surface.MessageReceived += OnSpell;
        try
        {
            Wait(surface.LoadAsync(spellDoc, spellOpts));
            var waitSpell = System.Diagnostics.Stopwatch.StartNew();
            while ((!spellReceived || Wait(surface.Core!.ExecuteScriptAsync("document.querySelectorAll('.spell-block > div').length")) != "2") && waitSpell.ElapsedMilliseconds < 4000) Pump(40);
            Require(Wait(surface.Core!.ExecuteScriptAsync("document.querySelectorAll('.spell-block > div').length")) == "2", "Spell squiggles did not draw on collapsible section and paragraph.");
            var beforeSquiggle = JsonNode.Parse(JsonNode.Parse(Wait(surface.Core!.ExecuteScriptAsync("JSON.stringify((()=>{const s=[...document.querySelectorAll('.spell-block > div')].map(d=>d.getBoundingClientRect());const t=document.querySelector('[data-toggle-title]').getBoundingClientRect();return {titleW:s[0].width,titleBot:s[0].bottom,titleElBot:t.bottom,belowTop:s[1].top}})())"))!)!.GetValue<string>())!;
            Wait(surface.Core!.ExecuteScriptAsync("document.querySelector('.note-toggle > .structural-menu-trigger').click()")); Pump(150);
            Wait(surface.Core!.ExecuteScriptAsync("document.querySelector('.toggle-menu:not([hidden]) [data-section-level=\"1\"]').click()")); Pump(300);
            var afterLevel = JsonNode.Parse(JsonNode.Parse(Wait(surface.Core!.ExecuteScriptAsync("JSON.stringify((()=>{const s=[...document.querySelectorAll('.spell-block > div')].map(d=>d.getBoundingClientRect());const t=document.querySelector('[data-toggle-title]').getBoundingClientRect();return {count:s.length,titleW:s[0]?.width??0,titleBot:s[0]?.bottom??0,titleElBot:t.bottom,belowTop:s[1]?.top??0}})())"))!)!.GetValue<string>())!;
            Require((int)afterLevel["count"]! == 2 && (double)afterLevel["titleW"]! > (double)beforeSquiggle["titleW"]! + 20 && Math.Abs((double)afterLevel["titleBot"]! - (double)afterLevel["titleElBot"]!) < 6,
                $"Spell squiggle did not grow/reposition when collapsible section became Heading 1: before={beforeSquiggle} after={afterLevel}");
            Wait(surface.Core!.ExecuteScriptAsync("document.querySelector('.toggle-disclosure').click()")); Pump(300);
            var afterFold = JsonNode.Parse(JsonNode.Parse(Wait(surface.Core!.ExecuteScriptAsync("JSON.stringify((()=>{const s=[...document.querySelectorAll('.spell-block > div')].map(d=>d.getBoundingClientRect());const p=document.querySelector('.note-surface > p').getBoundingClientRect();return {count:s.length,belowTop:s[1]?.top??0,pBot:p.bottom}})())"))!)!.GetValue<string>())!;
            Require((int)afterFold["count"]! == 2 && (double)afterFold["belowTop"]! < (double)afterLevel["belowTop"]! - 10 && Math.Abs((double)afterFold["belowTop"]! - (double)afterFold["pBot"]!) < 6,
                $"Spell squiggle below folded collapsible section stayed at old position: afterLevel={afterLevel} afterFold={afterFold}");
            pass("spell-check squiggles follow collapsible section heading level changes and folding");
        }
        finally { surface.MessageReceived -= OnSpell; }
        var calloutOptions = options(true); calloutOptions["zoom"] = 1;
        Wait(surface.LoadAsync(ScribDoc.Doc([new JsonObject { ["type"] = "callout", ["attrs"] = new JsonObject { ["kind"] = "tip" }, ["content"] = new JsonArray(ScribDoc.Paragraph("Callout appearance")) }]), calloutOptions)); Pump(150);
        Wait(surface.Core!.ExecuteScriptAsync("document.querySelector('.note-callout-icon').dispatchEvent(new MouseEvent('mousedown',{bubbles:true,cancelable:true}))")); Pump(200);
        Require(Wait(surface.Core!.ExecuteScriptAsync("(() => {const m=document.querySelector('.note-callout-menu');return m.scrollWidth<=m.clientWidth && getComputedStyle(m).overflowX==='hidden';})()")) == "true", "Callout options overflow horizontally.");
        Wait(surface.Core!.ExecuteScriptAsync("(() => { const m=document.querySelector('.note-callout-menu'); m.scrollTop = m.scrollHeight; })()")); Pump(120);
        using (var calloutShot = File.Create(Path.Combine(_output, "callout-menu-Dark.png")))
            Wait(surface.Core!.CapturePreviewAsync(Microsoft.Web.WebView2.Core.CoreWebView2CapturePreviewImageFormat.Png, calloutShot));
        pass("callout options fit horizontally without a bottom scrollbar");
    }

    private static byte[] SampleNotePdf()
    {
        var objects = new[] { "<< /Type /Catalog /Pages 2 0 R >>", "<< /Type /Pages /Kids [3 0 R] /Count 1 >>", "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 300 400] /Resources << /Font << /F1 4 0 R >> >> /Contents 5 0 R >>", "<< /Type /Font /Subtype /Type1 /BaseFont /Helvetica >>", "<< /Length 54 >>\nstream\nBT /F1 18 Tf 25 340 Td (Original PDF attachment) Tj ET\nendstream" };
        var pdf = new StringBuilder("%PDF-1.4\n"); var offsets = new List<int> { 0 };
        for (var i = 0; i < objects.Length; i++) { offsets.Add(pdf.Length); pdf.Append($"{i + 1} 0 obj\n{objects[i]}\nendobj\n"); }
        var start = pdf.Length; pdf.Append($"xref\n0 {objects.Length + 1}\n0000000000 65535 f \n");
        foreach (var offset in offsets.Skip(1)) pdf.Append($"{offset:D10} 00000 n \n");
        pdf.Append($"trailer\n<< /Size {objects.Length + 1} /Root 1 0 R >>\nstartxref\n{start}\n%%EOF\n"); return Encoding.ASCII.GetBytes(pdf.ToString());
    }
}
