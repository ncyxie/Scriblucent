using System.IO;
using System.Reflection;
using System.Text.Json;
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
using UglyToad.PdfPig;

internal static partial class Program
{
    /// <summary>
    /// Footnotes as a person makes them: "/footnote" typed after a word, its words, Esc back to the text;
    /// pointing at a number, clicking its card and the number at the end; copying a line with one, deleting,
    /// undo, saving, printing; and how long an edit takes in a note of 9,000 lines with 300 of them.
    /// </summary>
    private static void ProbeFootnotes()
    {
        var args = Environment.GetCommandLineArgs(); var theme = args.Contains("--dark") ? "Dark" : "Light";
        var settings = new AppSettings { EnableAiFeatures = false, EnableSpellCheck = false, Theme = theme };
        typeof(AppSettingsService).GetField("_cachedSettings", BindingFlags.Static | BindingFlags.NonPublic)!.SetValue(null, settings);
        ThemeManager.SetTheme(theme); LoadNativeControlResources(theme); LocalizationService.SetCulture(args.Contains("--lt") ? "lt" : "en"); MotionPolicy.Configure(MotionPreference.Full, false);
        var store = Path.Combine(_output, "store-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(store); WebEditorHost.MediaDirectoryOverride = Path.Combine(store, "NotesMedia");
        var vm = new MainViewModel(settings, loadPersistedContent: false, applyThemeAndCulture: false) { PersistenceDirectoryOverride = store };
        Require(vm.Notes.TrySave(), "Could not initialize the isolated note store."); vm.EnsureEditorStoreLoaded(EditorDocumentKind.Note); Until(() => vm.Notes.IsReady, "The dashboard did not get ready.");
        var dashboard = new Window { DataContext = vm, Content = new TextBlock { Text = "Footnotes probe" }, Width = 800, Height = 600, ShowInTaskbar = false };
        _app.MainWindow = dashboard; dashboard.Show();
        var service = new EditorWorkspaceService(dashboard, vm); var failures = 0;
        void Check(bool good, string text) { if (!good) failures++; Console.WriteLine((good ? "PASS " : "FAIL ") + text); }
        static JsonObject Line(string text) => new() { ["type"] = "paragraph", ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text }) };
        try
        {
            var note = vm.Notes.AddFromFile(new NoteDocument { Title = "Cell biology", ContentFormat = ScribDoc.Format,
                Content = ScribDoc.Serialize(ScribDoc.Doc([Line("Mitochondria make most of the energy a cell uses, and they carry a little DNA of their own."), Line("Muscles have many of them.")])) });
            service.OpenNote(note);
            var window = service.Window!; window.Width = 900; window.Height = 700;
            var session = window.Sessions.Single(); var editor = (NoteEditorWindow)session.Editor; Until(() => editor.WebEditorDocumentReady, "The note did not open.");
            var core = editor.WebEditor!.Core!;
            string Js(string script) => Wait(core.ExecuteScriptAsync(script));
            void Type(string text) { foreach (var letter in text) { Wait(core.CallDevToolsProtocolMethodAsync("Input.insertText", JsonSerializer.Serialize(new { text = letter.ToString() }))); Pump(12); } }
            void Key(string key, int code, int modifiers = 0) { foreach (var type in new[] { "rawKeyDown", "keyUp" }) Wait(core.CallDevToolsProtocolMethodAsync("Input.dispatchKeyEvent", JsonSerializer.Serialize(new { type, key, code = key.Length == 1 ? "Key" + key.ToUpperInvariant() : key, windowsVirtualKeyCode = code, modifiers }))); Pump(120); }
            void Mouse(string selector, bool click)
            {
                var at = JsonNode.Parse(JsonNode.Parse(Js($"(()=>{{const r=document.querySelector({JsonSerializer.Serialize(selector)}).getBoundingClientRect();return JSON.stringify([r.left+r.width/2,r.top+r.height/2])}})()"))!.GetValue<string>())!.AsArray();
                double x = at[0]!.GetValue<double>(), y = at[1]!.GetValue<double>();
                Wait(core.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent", JsonSerializer.Serialize(new { type = "mouseMoved", x, y })));
                if (click) foreach (var type in new[] { "mousePressed", "mouseReleased" }) Wait(core.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent", JsonSerializer.Serialize(new { type, x, y, button = "left", clickCount = 1 })));
                Pump(500);
            }
            void Caret(string after) { Js($"(()=>{{const e=scriblucent.editor();let at=0;e.state.doc.descendants((n,p)=>{{const i=n.isText?n.text.indexOf({JsonSerializer.Serialize(after)}):-1;if(i>=0&&!at)at=p+i+{after.Length}}});e.commands.focus(at)}})()"); Pump(80); }
            string Shown() => JsonNode.Parse(Js("(()=>{const s=document.querySelector('.note-surface').cloneNode(true);return [...s.children].map(b=>b.textContent).join(' | ')+' # '+[...document.querySelectorAll('.footnote-ref')].map(n=>n.textContent).join()})()"))!.GetValue<string>();
            bool Card() => Js("!document.querySelector('.footnote-card').hidden") == "true";
            void Shot(string name) { Pump(250); CaptureWindow(window, "footnotes-" + name + ".png"); }

            // The second one first: the one written before it takes its number.
            Caret("their own"); Type(" /" + (args.Contains("--lt") ? "išnaš" : "footn")); Pump(200); Shot("menu"); Key("Enter", 13); Type("It comes from the mother only."); Key("Escape", 27);
            Check(Js("scriblucent.editor().state.selection.$from.parent.textContent.startsWith('Mito')") == "true", "Esc goes back to the text from a footnote");
            Type(" indeed");
            Caret("cell uses"); Type(" /" + (args.Contains("--lt") ? "išnaš" : "footn")); Key("Enter", 13); Type("About 90%, in cells that use oxygen.");
            Check(Shown() == "Mitochondria make most of the energy a cell uses1, and they carry a little DNA of their own2 indeed. | Muscles have many of them. | About 90%, in cells that use oxygen.It comes from the mother only. # 1,2", "written with the / menu they stand by their words and number themselves: " + Shown());
            Js("document.activeElement.blur()"); Shot("rest");

            Mouse(".footnote-ref", click: false);
            Check(Card() && Js("document.querySelector('.footnote-card').textContent").Contains("About 90%"), "pointing at a number shows its words"); Shot("card");
            Mouse(".note-footnote:last-child > div", click: false); Check(!Card(), "moving away hides them");
            Mouse(".footnote-ref", click: true); Check(Card(), "a click shows them too");
            Mouse(".footnote-words", click: true); Check(!Card() && Js("scriblucent.editor().state.selection.$from.parent.textContent") == "\"About 90%, in cells that use oxygen.\"", "a click on the card goes to the words, to change them");
            Mouse(".footnote-number", click: true); Check(Js("scriblucent.editor().state.selection.from") == "50", "a click on the number at the end goes back to the text: " + Js("scriblucent.editor().state.selection.from"));

            // Copied with a real Ctrl+C and Ctrl+V.
            using (new KeptClipboard())
            {
                Js("scriblucent.editor().commands.setTextSelection({from:40,to:50})"); Key("c", 67, 2); Until(() => { try { return Clipboard.ContainsText(); } catch (System.Runtime.InteropServices.COMException) { return false; } }, "Nothing was copied."); Pump(300);
                Check(Clipboard.GetText() == "cell uses[1]" && (Clipboard.GetData(DataFormats.Rtf) as string)?.Contains(@"{\footnote ") == true && ((string)Clipboard.GetData(DataFormats.Html)).Contains("<sup>1</sup>"), "copied for other programs: " + Clipboard.GetText());
                Caret("many of them."); Key("v", 86, 2); Until(() => Js("document.querySelectorAll('.footnote-ref').length") == "3", "The copy did not paste."); Pump(300);
            }
            Check(Shown().EndsWith("About 90%, in cells that use oxygen.It comes from the mother only.About 90%, in cells that use oxygen. # 1,2,3", StringComparison.Ordinal), "a copy brings words of its own: " + Shown());
            Js("scriblucent.editor().commands.undo()"); Pump(150);
            Js("scriblucent.editor().commands.setTextSelection(50)"); Key("Backspace", 8); Key("Backspace", 8);
            Check(Shown().EndsWith("| It comes from the mother only. # 1", StringComparison.Ordinal), "a number deleted takes its words along: " + Shown());
            Js("scriblucent.editor().commands.undo()"); Pump(200); Check(Shown().EndsWith("# 1,2", StringComparison.Ordinal), "undo brings both back");

            Require(window.SaveSession(session, false), "The note did not save.");
            Check(ScribDoc.TryParse(note.Document.Content, out var stored) && ScribDocFootnotes.Numbers(stored!).Count == 2, "it saves as a note the app reads");
            var flow = ScribDocFlowBuilder.Build(ScribDoc.Parse(note.Document.Content)); Check(new System.Windows.Documents.TextRange(flow.ContentStart, flow.ContentEnd).Text.Contains("1 About 90%"), "a card's preview has them");

            var page = NotePage.Pdf("A4", false);
            using (var snapshot = new NoteOutputSnapshot(note.Document, new JsonObject { ["fontFamily"] = "Calibri", ["fontSize"] = 14 }, WebEditorHost.MediaDirectory))
            using (var output = Wait(NoteOutput.PrepareAsync(snapshot, page, true, CancellationToken.None)))
            {
                var path = Path.Combine(_output, "footnotes.pdf"); Wait(output.SavePdfAsync(path, page, CancellationToken.None));
                using var pdf = PdfDocument.Open(path); var text = pdf.GetPage(1).Text;
                Check(text.Contains("uses1") && text.Contains("1About 90%") && text.Contains("own2 indeed") && text.Contains("2It comes"), "printed with numbers and words: " + text);
                File.WriteAllBytes(Path.Combine(_output, "footnotes-print.png"), Convert.FromBase64String(JsonNode.Parse(Wait(output.Surface.Core!.CallDevToolsProtocolMethodAsync("Page.captureScreenshot", """{"format":"png"}""")))!["data"]!.GetValue<string>()));
            }

            // A long note: each edit in the page's own time.
            var ids = Enumerable.Range(0, 300).Select(_ => Guid.NewGuid().ToString()).ToArray();
            var lines = Enumerable.Range(0, 9000).Select(i => { var line = Line($"Line {i} of a long note, with some words in it."); if (i % 30 == 0) line["content"]!.AsArray().Add((JsonNode)new JsonObject { ["type"] = "footnoteRef", ["attrs"] = new JsonObject { ["id"] = ids[i / 30] } }); return (JsonNode)line; }).ToList();
            JsonObject Long(bool with) { var blocks = lines.Select(l => l.DeepClone()).ToList(); if (with) blocks.Add(new JsonObject { ["type"] = "footnotes", ["content"] = new JsonArray(ids.Select((id, i) => (JsonNode)new JsonObject { ["type"] = "footnote", ["attrs"] = new JsonObject { ["id"] = id }, ["content"] = new JsonArray(Line("Words of footnote " + i)) }).ToArray()) }); else foreach (var b in blocks) if (b["content"]!.AsArray().Count > 1) b["content"]!.AsArray().RemoveAt(1); return ScribDoc.Doc([.. blocks]); }
            var pages = new List<(NoteCardViewModel Note, NoteEditorWindow Editor)>();
            foreach (var with in new[] { false, true })
            {
                var big = vm.Notes.AddFromFile(new NoteDocument { Title = with ? "Long with footnotes" : "Long", ContentFormat = ScribDoc.Format, Content = ScribDoc.Serialize(Long(with)) });
                var clock = System.Diagnostics.Stopwatch.StartNew(); service.OpenNote(big); var opened = (NoteEditorWindow)window.Sessions.Single(s => s.Key.Id == big.Document.Id).Editor; Until(() => opened.WebEditorDocumentReady, "The long note did not open.");
                Console.WriteLine($"{big.Document.Title}: opened {clock.ElapsedMilliseconds} ms"); pages.Add((big, opened)); Pump(800);
            }
            // In turn, since the computer is never quite still.
            for (var round = 0; round < 10; round++)
            {
                var (big, opened) = pages[round % 2]; service.OpenNote(big); Pump(500);
                var edit = round < 8 ? "tr=>tr.insertText('x',200)" : "tr=>tr.insert(200,tr.doc.type.schema.nodes.footnoteRef.create({id:crypto.randomUUID()}))";
                Console.WriteLine($"{big.Document.Title}: {(round < 8 ? "a letter" : "a new footnote")} " + Wait(opened.WebEditor!.Core!.ExecuteScriptAsync($$"""
                    (()=>{const v=scriblucent.editor().view,edit={{edit}},times=[];for(let i=0;i<30;i++){const t=performance.now();v.dispatch(edit(v.state.tr));void v.dom.offsetHeight;times.push(performance.now()-t)}
                    times.sort((a,b)=>a-b);return times[15].toFixed(1)+' ms'})()
                    """)));
            }
            Require(failures == 0, failures + " checks failed.");
        }
        finally
        {
            RespondToWorkspaceDialogs(ModernDialogResult.Secondary, ModernDialogResult.Secondary, ModernDialogResult.Secondary); service.Window?.Close(); Pump(300);
            WindowCloseCascade.TryCloseOwnedWindows(dashboard); dashboard.Close(); Pump(100); WebEditorHost.MediaDirectoryOverride = null;
        }
    }
}
