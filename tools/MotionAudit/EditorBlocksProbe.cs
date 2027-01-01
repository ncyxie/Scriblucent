using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using Scriblucent;
using Scriblucent.Animations;
using Scriblucent.Localization;
using Scriblucent.Models;
using Scriblucent.Services;
using Scriblucent.Services.WebEditor;
using Scriblucent.ViewModels;

internal static partial class Program
{
    /// <summary>
    /// Headings 4-6, callouts and formulas in the real editor: a note holding them opens with the
    /// formulas drawn by KaTeX and the callouts in their colours, a formula typed as $...$ and one
    /// edited in place are kept, the note saves as a document the app accepts, and its card
    /// preview builds. Saves pictures of the note in the theme.
    /// </summary>
    private static void ProbeEditorBlocks()
    {
        var theme = Environment.GetCommandLineArgs().Contains("--dark") ? "Dark" : "Light";
        var settings = new AppSettings { EnableAiFeatures = false, EnableSpellCheck = false, Theme = theme };
        typeof(AppSettingsService).GetField("_cachedSettings", BindingFlags.Static | BindingFlags.NonPublic)!.SetValue(null, settings);
        ThemeManager.SetTheme(theme); LoadNativeControlResources(theme); LocalizationService.SetCulture("en"); MotionPolicy.Configure(MotionPreference.Full, false);
        var store = Path.Combine(_output, "store-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(store);
        var vm = new MainViewModel(settings, loadPersistedContent: false, applyThemeAndCulture: false) { PersistenceDirectoryOverride = store };
        Require(vm.Notes.TrySave(), "Could not initialize the isolated note store."); vm.EnsureEditorStoreLoaded(EditorDocumentKind.Note);
        var clock = Stopwatch.StartNew(); while (!vm.Notes.IsReady && clock.ElapsedMilliseconds < 5000) Pump(25);
        var dashboard = new Window { DataContext = vm, Content = new TextBlock { Text = "Blocks probe" }, Width = 800, Height = 600, ShowInTaskbar = false };
        _app.MainWindow = dashboard; dashboard.Show();
        var service = new EditorWorkspaceService(dashboard, vm);
        void Pass(string text) => Console.WriteLine("PASS " + text);
        JsonObject Text(string text) => new() { ["type"] = "text", ["text"] = text };
        JsonObject Block(string type, JsonObject? attrs, params JsonObject[] content)
        {
            var node = new JsonObject { ["type"] = type };
            if (attrs is not null) node["attrs"] = attrs;
            if (content.Length > 0) node["content"] = new JsonArray(content.Select(c => (JsonNode?)c).ToArray());
            return node;
        }
        JsonObject Paragraph(params JsonObject[] content) => Block("paragraph", null, content);
        var doc = ScribDoc.Doc([
            Block("heading", new JsonObject { ["level"] = 1 }, Text("Heading one")),
            Block("heading", new JsonObject { ["level"] = 4 }, Text("Heading four")),
            Block("heading", new JsonObject { ["level"] = 5 }, Text("Heading five")),
            Block("heading", new JsonObject { ["level"] = 6 }, Text("Heading six")),
            Block("callout", new JsonObject { ["kind"] = "warning", ["title"] = "Mind the step" }, Paragraph(Text("A callout with its own title."))),
            Block("callout", new JsonObject { ["kind"] = "tip" }, Paragraph(Text("A tip, titled by its kind.")), Paragraph(Text("Two paragraphs."))),
            Paragraph(Text("Euler: "), Block("mathInline", new JsonObject { ["latex"] = "e^{i\\pi} + 1 = 0" }), Text(" and the area ")),
            Block("mathBlock", new JsonObject { ["latex"] = "\\int_0^1 x^2\\,dx = \\frac{1}{3}" }),
            Paragraph(Text("Typed: "))
        ]);
        var note = vm.Notes.AddFromFile(new NoteDocument { Title = "Blocks", Content = ScribDoc.Serialize(doc), ContentFormat = ScribDoc.Format });
        try
        {
            service.OpenNote(note);
            var window = service.Window!; window.Width = 1000; window.Height = 860; window.Left = 30; window.Top = 30;
            var session = window.Sessions.Single(); var editor = (NoteEditorWindow)session.Editor;
            clock.Restart(); while (!editor.WebEditorDocumentReady && clock.ElapsedMilliseconds < 15000) Pump(25);
            Require(editor.WebEditorDocumentReady, "The note did not open.");
            var core = editor.WebEditor!.Core!;
            string Js(string script) => Wait(core.ExecuteScriptAsync(script));
            clock.Restart(); while (Js("document.querySelectorAll('.katex').length") != "2" && clock.ElapsedMilliseconds < 5000) Pump(50);
            Require(Js("document.querySelectorAll('.katex').length") == "2", "KaTeX did not draw both formulas.");
            Require(Js("[...document.querySelectorAll('.note-callout')].map(c=>c.dataset.callout).join()") == "\"warning,tip\"", "The callouts did not open with their kinds.");
            Require(Js("document.querySelector('.note-callout[data-callout=tip] .note-callout-heading').placeholder") == "\"Tip\"", "An untitled callout does not show its kind's name.");
            Require(Js("[...document.querySelectorAll('.note-surface h4,.note-surface h5,.note-surface h6')].length") == "3", "Headings 4-6 did not open as themselves.");
            Require(Js("getComputedStyle(document.querySelector('.katex')).fontFamily.includes('KaTeX')") == "true", "KaTeX's fonts did not load.");
            Pass("headings 4-6, callouts and KaTeX formulas open in the editor");

            // Switching an existing heading to another heading level updates its rendered tag and font size,
            // reports the heading's scaled size in the toolbar, and overrides custom inline font size (and Normal resets it).
            Js("scriblucent.editor().commands.setTextSelection(2)");
            Pump(150);
            var h1ToolbarSize = ((ComboBoxItem?)editor.FontSizeBox.SelectedItem)?.Content?.ToString();
            Require(h1ToolbarSize == "22", $"Heading 1 did not show scaled size 22 in FontSizeBox: {h1ToolbarSize}");
            var h1Size = double.Parse(Js("parseFloat(getComputedStyle(document.querySelector('.note-surface').firstElementChild).fontSize)"), System.Globalization.CultureInfo.InvariantCulture);
            editor.WebEditor!.Command(EditorCommand.SetBlockType, new JsonObject { ["value"] = "heading3" });
            Pump(200);
            var afterH3 = Js("(()=>{const el=document.querySelector('.note-surface').firstElementChild;return el.tagName+'|'+parseFloat(getComputedStyle(el).fontSize)})()");
            var h3Parts = JsonNode.Parse(afterH3)!.GetValue<string>().Split('|');
            Require(h3Parts[0] == "H3" && double.Parse(h3Parts[1], System.Globalization.CultureInfo.InvariantCulture) < h1Size - 1,
                $"Switching Heading 1 to Heading 3 did not update the rendered heading: {afterH3} (was H1 {h1Size}px)");
            var h3ToolbarSize = ((ComboBoxItem?)editor.FontSizeBox.SelectedItem)?.Content?.ToString();
            Require(h3ToolbarSize == "16", $"Heading 3 did not show scaled size 16 in FontSizeBox: {h3ToolbarSize}");
            Js("scriblucent.editor().commands.setTextSelection({from:1,to:12})");
            editor.WebEditor!.Command(EditorCommand.FontSize, new JsonObject { ["value"] = 36 });
            Pump(150);
            editor.WebEditor!.Command(EditorCommand.SetBlockType, new JsonObject { ["value"] = "paragraph" });
            Pump(200);
            var afterNormal = Js("(()=>{const el=document.querySelector('.note-surface').firstElementChild;return el.tagName+'|'+(el.querySelector('span[style*=\"font-size\"]')?.style.fontSize ?? '')})()");
            Require(afterNormal == "\"P|\"", $"Switching to Normal did not clear custom inline font size: {afterNormal}");
            editor.WebEditor!.Command(EditorCommand.FontSize, new JsonObject { ["value"] = 36 });
            Pump(150);
            editor.WebEditor!.Command(EditorCommand.SetBlockType, new JsonObject { ["value"] = "heading1" });
            Pump(200);
            var afterCustomToH1 = Js("(()=>{const el=document.querySelector('.note-surface').firstElementChild;const span=el.querySelector('span[style*=\"font-size\"]');return [el.tagName,span?span.style.fontSize:'',parseFloat(getComputedStyle(el).fontSize)].join('|')})()");
            var h1Parts = JsonNode.Parse(afterCustomToH1)!.GetValue<string>().Split('|');
            Require(h1Parts[0] == "H1" && h1Parts[1] == "" && Math.Abs(double.Parse(h1Parts[2], System.Globalization.CultureInfo.InvariantCulture) - h1Size) < 0.5,
                $"Applying Heading 1 did not override custom inline font size: {afterCustomToH1} (expected H1 {h1Size}px)");
            // Turning a line containing text + inline formula into Heading 1 scales the text, not the inline formula.
            var mathParaSize = double.Parse(Js("parseFloat(getComputedStyle(document.querySelector('.note-math-inline')).fontSize)"), System.Globalization.CultureInfo.InvariantCulture);
            Js("(()=>{const e=scriblucent.editor();const m=document.querySelector('.note-math-inline');const pos=e.view.posAtDOM(m,0);e.commands.setTextSelection(pos);})()");
            editor.WebEditor!.Command(EditorCommand.SetBlockType, new JsonObject { ["value"] = "heading1" });
            Pump(200);
            var mathInH1 = Js("(()=>{const m=document.querySelector('.note-math-inline');return [m.closest('h1')!==null,parseFloat(getComputedStyle(m).fontSize)].join('|')})()");
            var mathH1Parts = JsonNode.Parse(mathInH1)!.GetValue<string>().Split('|');
            Require(mathH1Parts[0] == "true" && Math.Abs(double.Parse(mathH1Parts[1], System.Globalization.CultureInfo.InvariantCulture) - mathParaSize) < 0.5,
                $"An inline formula inside Heading 1 changed size with the heading: {mathInH1} (expected {mathParaSize}px)");
            editor.WebEditor!.Command(EditorCommand.SetBlockType, new JsonObject { ["value"] = "paragraph" });
            Pump(200);
            Pass("switching between heading levels updates the rendered heading tag, toolbar size, and overrides custom font size without scaling inline formulas");

            // A formula typed as $...$ and one edited in place.
            Js("(()=>{const e=scriblucent.editor();e.commands.focus('end');for(const ch of '$a^2$'){const v=e.view,{from,to}=v.state.selection;if(!v.someProp('handleTextInput',f=>f(v,from,to,ch,()=>v.state.tr.insertText(ch,from,to))))v.dispatch(v.state.tr.insertText(ch,from,to));}})()");
            Pump(300);
            Js("(()=>{const m=document.querySelector('.note-math-inline');m.dispatchEvent(new MouseEvent('dblclick',{bubbles:true}));const i=m.querySelector('input');i.value='e^{i\\\\tau} = 1';i.dispatchEvent(new KeyboardEvent('keydown',{key:'Enter',bubbles:true}));})()");
            Pump(500);
            Require(window.SaveSession(session, false), "The note did not save.");
            var saved = note.Document.Content;
            Require(ScribDoc.TryParse(saved, out var stored), "The saved note is not a document the app accepts.");
            var formulas = ScribDocImagesTexts(stored!, "mathInline");
            Require(formulas.Contains("a^2") && formulas.Contains("e^{i\\tau} = 1"), $"The typed and edited formulas were not kept: {string.Join(" | ", formulas)}");
            Require(Js("document.querySelectorAll('.katex').length") == "3", "The typed formula was not drawn.");
            Pass("a typed $a^2$ and an edited formula save, and the note stays a valid document");

            // The card preview and the note's text.
            var flow = ScribDocFlowBuilder.Build(stored!, new System.Windows.Media.FontFamily("Calibri"), 14);
            Require(flow.Blocks.Count > 0, "The card preview did not build.");
            var plain = ScribDocText.Plain(stored!);
            Require(plain.Contains("Mind the step") && plain.Contains("Tip") && plain.Contains("$$\\int_0^1"), "The note's text lacks a callout title or a formula: " + plain);
            Pass("the card preview builds and the note's text keeps callout titles and formulas");

            // A formula copied from a KaTeX page: pasted into the note, it is one formula.
            static string Katex(string latex, string shown) =>
                "<span class=\"katex\"><span class=\"katex-mathml\"><math xmlns=\"http://www.w3.org/1998/Math/MathML\"><semantics><mrow><mi>" + shown + "</mi></mrow>"
                + "<annotation encoding=\"application/x-tex\">" + latex + "</annotation></semantics></math></span><span class=\"katex-html\" aria-hidden=\"true\">" + shown + "</span></span>";
            void Copy(string html, string text)
            {
                var data = new DataObject();
                data.SetData(DataFormats.Html, ClipboardHtml.Wrap(html));
                data.SetText(text);
                Clipboard.SetDataObject(data, true);
            }
            Copy("<p>Area " + Katex("\\pi r^2", "πr2") + " here</p>", "Area πr2\\pi r^2 here");
            Js("scriblucent.editor().commands.focus('end')");
            typeof(NoteEditorWindow).GetMethod("PasteIntoWebEditor", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(editor, [null]);
            Pump(900);
            JsonObject PageDoc() => JsonNode.Parse(JsonNode.Parse(Js("JSON.stringify(scriblucent.editor().getJSON())"))!.GetValue<string>())!.AsObject();
            Require(ScribDocImagesTexts(PageDoc(), "mathInline").Contains("\\pi r^2"), "A formula pasted from a KaTeX page did not become a formula.");
            Require(!Js("scriblucent.editor().getText()").Contains("πr2"), "The pasted formula's drawing came along as text.");
            Pass("a formula copied from a KaTeX page pastes into the note as one formula");

            // Ctrl+V in a formula's source pastes the copied formula's LaTeX there, not into the note.
            Copy(Katex("\\sqrt{2}", "√2"), "√2\\sqrt{2}");
            Js("document.querySelector('.note-math-block').dispatchEvent(new MouseEvent('dblclick',{bubbles:true}))");
            Pump(300);
            // The source field shows its caret, at the end, with nothing selected.
            var field = Js("(()=>{const t=document.querySelector('.note-math-source');const c=getComputedStyle(t).caretColor;return [c, t.selectionStart===t.value.length&&t.selectionEnd===t.value.length, document.activeElement===t].join('|')})()");
            Require(!field.Contains("rgba(0, 0, 0, 0)") && field.Contains("|true|true"), "The formula's source shows no caret, or opens selected: " + field);
            Js("(()=>{const t=document.querySelector('.note-math-source');t.value='';t.focus();})()");
            void Key(string type, int modifiers, string key, string code, int vk, string? commands = null) =>
                Wait(core.CallDevToolsProtocolMethodAsync("Input.dispatchKeyEvent",
                    $"{{\"type\":\"{type}\",\"modifiers\":{modifiers},\"key\":\"{key}\",\"code\":\"{code}\",\"windowsVirtualKeyCode\":{vk}{(commands is null ? "" : $",\"commands\":[\"{commands}\"]")}}}"));
            Key("rawKeyDown", 2, "v", "KeyV", 86, "paste"); Key("keyUp", 2, "v", "KeyV", 86);
            Pump(400);
            var source = JsonNode.Parse(Js("document.querySelector('.note-math-source')?.value ?? null"))?.GetValue<string>();
            Require(source == "\\sqrt{2}", $"Ctrl+V in a formula's source pasted \"{source}\".");
            Require(ScribDocImagesTexts(PageDoc(), "mathBlock").Count == 1, "Ctrl+V in a formula's source changed the note.");
            Key("rawKeyDown", 2, "Enter", "Enter", 13); Key("keyUp", 2, "Enter", "Enter", 13);
            Pump(400);
            Require(ScribDocImagesTexts(PageDoc(), "mathBlock").SequenceEqual(["\\sqrt{2}"]), "The pasted formula was not kept.");
            Pass("Ctrl+V in a formula's source pastes the copied formula's LaTeX there, and the note keeps it");

            NoteMotionNative.BringToForeground(window); Pump(900);
            NoteMotionNative.GetWindowRect(new System.Windows.Interop.WindowInteropHelper(window).Handle, out var r);
            NoteMotionNative.Capture(new Rect(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top), Path.Combine(_output, $"editor-blocks-{theme.ToLowerInvariant()}.png"));
            // The menu arrives as the app's popups do: it starts faded out, growing, and settles.
            var opening = Js("(()=>{document.querySelector('.note-callout-icon').dispatchEvent(new MouseEvent('mousedown',{bubbles:true}));const m=document.querySelector('.note-callout-menu');const s=getComputedStyle(m);return [s.animationName,Number(s.opacity)<0.5].join('|')})()");
            Require(opening.Contains("note-menu-fade") && opening.Contains("note-menu-rise") && opening.EndsWith("true\""), "The callout menu does not arrive with the app's popup motion: " + opening);
            Pump(400);
            var settled = Js("(()=>{const m=document.querySelector('.note-callout-menu');return [m.classList.contains('menu-opening'),getComputedStyle(m).opacity,getComputedStyle(m).transform].join('|')})()");
            Require(settled == "\"false|1|none\"", "The callout menu did not settle after its arrival: " + settled);
            Pass("the callout menu arrives with the app's popup motion (fade, rise, grow) and settles");
            NoteMotionNative.Capture(new Rect(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top), Path.Combine(_output, $"editor-blocks-menu-{theme.ToLowerInvariant()}.png"));
            var closing = Js("(()=>{const row=document.querySelector('.note-callout-menu [data-callout=\"info\"]');row.click();const m=document.querySelector('.note-callout-menu');if(!m)return 'removed-immediately';const s=getComputedStyle(m);return [m.classList.contains('menu-closing'),s.animationName].join('|')})()");
            Require(closing.Contains("true|") && closing.Contains("note-menu-close-fade") && closing.Contains("note-menu-close-fall"),
                "Choosing a callout menu entry did not play the menu close animation: " + closing);
            Pump(240);
            Require(Js("!document.querySelector('.note-callout-menu')") == "true", "The callout menu stayed in the DOM after its close animation.");
            Pass("the callout menu closes smoothly after choosing an entry and removes itself");

            // Title color tints the callout icon, title text, and untitled placeholder alike.
            var tipPos = int.Parse(Js("(()=>{const e=scriblucent.editor();const c=document.querySelectorAll('.note-callout')[1];return e.view.posAtDOM(c,0)-1})()"));
            var beforeTitleColor = Js("(()=>{const c=document.querySelectorAll('.note-callout')[1];return [getComputedStyle(c.querySelector('.note-callout-icon')).color,getComputedStyle(c.querySelector('.note-callout-heading')).color,getComputedStyle(c.querySelector('.note-callout-heading'),'::placeholder').color].join('|')})()");
            editor.WebEditor!.Command(EditorCommand.CalloutStyle, new JsonObject { ["pos"] = tipPos, ["attribute"] = "titleColor", ["value"] = "#E1343C" });
            Pump(200);
            var afterTitleColor = Js("(()=>{const c=document.querySelectorAll('.note-callout')[1];return [getComputedStyle(c.querySelector('.note-callout-icon')).color,getComputedStyle(c.querySelector('.note-callout-heading')).color,getComputedStyle(c.querySelector('.note-callout-heading'),'::placeholder').color].join('|')})()");
            Require(afterTitleColor != beforeTitleColor, $"Setting titleColor on an untitled callout did not change its computed colors: {beforeTitleColor} -> {afterTitleColor}");
            var parts = JsonNode.Parse(afterTitleColor)!.GetValue<string>().Split('|');
            Require(parts.Length == 3 && parts[0] == parts[1] && parts[1] == parts[2], $"Callout icon, heading, and placeholder colors diverged after titleColor: {afterTitleColor}");
            editor.WebEditor!.Command(EditorCommand.CalloutStyle, new JsonObject { ["pos"] = tipPos, ["attribute"] = "titleColor", ["value"] = null });
            Pump(150);
            var resetTitleColor = Js("(()=>{const c=document.querySelectorAll('.note-callout')[1];return [getComputedStyle(c.querySelector('.note-callout-icon')).color,getComputedStyle(c.querySelector('.note-callout-heading')).color,getComputedStyle(c.querySelector('.note-callout-heading'),'::placeholder').color].join('|')})()");
            Require(resetTitleColor == beforeTitleColor, $"Resetting titleColor did not restore the kind's title color: {resetTitleColor} vs {beforeTitleColor}");
            Pass("callout titleColor tints icon, title, and placeholder together and resets cleanly");

            // Near the note area's bottom edge the menus still open whole, inside it.
            const string Inside = "(s=>{const m=document.querySelector(s);if(!m||m.hidden)return 'missing';const b=m.getBoundingClientRect();return b.top>=0&&b.bottom<=document.documentElement.clientHeight&&b.left>=0&&b.right<=document.documentElement.clientWidth?'inside':`${b.top},${b.bottom} of ${document.documentElement.clientHeight}`})";
            window.Height = 560; Pump(600);
            Js("(()=>{const c=document.querySelectorAll('.note-callout')[1];const s=document.getElementById('editor');s.scrollTop+=c.getBoundingClientRect().bottom-s.clientHeight+4;})()");
            Pump(300);
            Js("document.querySelectorAll('.note-callout-icon')[1].dispatchEvent(new MouseEvent('mousedown',{bubbles:true}))");
            Pump(300);
            var calloutMenu = JsonNode.Parse(Js(Inside + "('.note-callout-menu')"))!.GetValue<string>();
            NoteMotionNative.GetWindowRect(new System.Windows.Interop.WindowInteropHelper(window).Handle, out var small);
            NoteMotionNative.Capture(new Rect(small.Left, small.Top, small.Right - small.Left, small.Bottom - small.Top), Path.Combine(_output, $"editor-blocks-edge-{theme.ToLowerInvariant()}.png"));
            Require(calloutMenu == "inside", "The callout menu near the bottom edge is cut off: " + calloutMenu);
            // The mouse wheel over the menu scrolls the menu, not the note.
            var center = JsonNode.Parse(JsonNode.Parse(Js("JSON.stringify((()=>{const b=document.querySelector('.note-callout-menu').getBoundingClientRect();return {x:b.left+b.width/2,y:b.top+b.height/2,scrolls:document.querySelector('.note-callout-menu').scrollHeight>document.querySelector('.note-callout-menu').clientHeight}})())"))!.GetValue<string>())!;
            if ((bool)center["scrolls"]!)
            {
                var noteScroll = Js("document.getElementById('editor').scrollTop");
                Js("document.querySelector('.note-callout-menu').scrollTop=0");
                Wait(core.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent",
                    $"{{\"type\":\"mouseWheel\",\"x\":{(double)center["x"]!:0},\"y\":{(double)center["y"]!:0},\"deltaX\":0,\"deltaY\":120}}"));
                Pump(300);
                Require(double.Parse(Js("document.querySelector('.note-callout-menu').scrollTop"), System.Globalization.CultureInfo.InvariantCulture) > 0, "The mouse wheel did not scroll the callout menu.");
                Require(Js("document.getElementById('editor').scrollTop") == noteScroll, "The mouse wheel over the menu scrolled the note.");
                Pump(200);
                NoteMotionNative.Capture(new Rect(small.Left, small.Top, small.Right - small.Left, small.Bottom - small.Top), Path.Combine(_output, $"editor-blocks-scrolled-{theme.ToLowerInvariant()}.png"));
            }
            Js("document.body.dispatchEvent(new MouseEvent('mousedown',{bubbles:true}))");
            Js("(()=>{const e=scriblucent.editor();const c=document.querySelectorAll('.note-callout')[1];const pos=e.view.posAtDOM(c.querySelector('.note-callout-body p'),0);e.commands.setTextSelection(pos);e.commands.splitBlock();const v=e.view,{from,to}=v.state.selection;v.someProp('handleTextInput',f=>f(v,from,to,'/',()=>v.state.tr.insertText('/',from,to)));})()");
            Pump(300);
            var slashMenu = JsonNode.Parse(Js(Inside + "('.slash-menu:not(.note-callout-menu)')"))!.GetValue<string>();
            Require(slashMenu == "inside", "The / menu near the bottom edge is cut off: " + slashMenu);
            Pass("the callout and / menus open whole inside the note area, near its bottom edge too");
        }
        finally
        {
            RespondToWorkspaceDialogs(ModernDialogResult.Primary, ModernDialogResult.Primary);
            service.Window?.Close(); Pump(300);
            WindowCloseCascade.TryCloseOwnedWindows(dashboard); dashboard.Close(); Pump(100);
        }
    }

    private static List<string> ScribDocImagesTexts(JsonObject doc, string type)
    {
        var found = new List<string>();
        void Visit(JsonNode? node)
        {
            if (node is not JsonObject obj) return;
            if (ScribDoc.Text(obj["type"]) == type && ScribDoc.Text(obj["attrs"]?["latex"]) is { } latex) found.Add(latex);
            foreach (var child in obj["content"] as JsonArray ?? []) Visit(child);
        }
        Visit(doc);
        return found;
    }
}
