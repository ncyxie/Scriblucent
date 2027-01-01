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
    /// A note shown inside another as a person uses it: "/note" and the list of notes, only a part of it, the
    /// other note written in, renamed, deleted and brought back, two notes that show each other, its button,
    /// saving, printing and copying; and how long a note that shows ten others, or a very long one, takes.
    /// </summary>
    private static void ProbeShownNotes()
    {
        var args = Environment.GetCommandLineArgs(); var theme = args.Contains("--dark") ? "Dark" : "Light"; var lt = args.Contains("--lt");
        var settings = new AppSettings { EnableAiFeatures = false, EnableSpellCheck = false, Theme = theme };
        typeof(AppSettingsService).GetField("_cachedSettings", BindingFlags.Static | BindingFlags.NonPublic)!.SetValue(null, settings);
        ThemeManager.SetTheme(theme); LoadNativeControlResources(theme); LocalizationService.SetCulture(lt ? "lt" : "en"); MotionPolicy.Configure(MotionPreference.Full, false);
        var store = Path.Combine(_output, "store-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(store); WebEditorHost.MediaDirectoryOverride = Path.Combine(store, "NotesMedia"); Directory.CreateDirectory(WebEditorHost.MediaDirectory);
        var vm = new MainViewModel(settings, loadPersistedContent: false, applyThemeAndCulture: false) { PersistenceDirectoryOverride = store };
        Require(vm.Notes.TrySave(), "Could not initialize the isolated note store."); vm.EnsureEditorStoreLoaded(EditorDocumentKind.Note); Until(() => vm.Notes.IsReady, "The dashboard did not get ready.");
        var dashboard = new Window { DataContext = vm, Content = new TextBlock { Text = "Shown notes probe" }, Width = 800, Height = 600, ShowInTaskbar = false };
        _app.MainWindow = dashboard; dashboard.Show();
        EditorWorkspaceService service = null!; service = new EditorWorkspaceService(dashboard, vm, id => service.OpenNote(vm.Notes.Find(id)!)); var failures = 0;
        void Check(bool good, string text) { if (!good) failures++; Console.WriteLine((good ? "PASS " : "FAIL ") + text); }
        static JsonObject Text(string text, string? mark = null) => mark is null ? new() { ["type"] = "text", ["text"] = text } : new() { ["type"] = "text", ["text"] = text, ["marks"] = new JsonArray(new JsonObject { ["type"] = mark }) };
        static JsonObject Node(string type, JsonObject? attrs, params JsonObject[] inside) { var node = new JsonObject { ["type"] = type }; if (attrs is not null) node["attrs"] = attrs; if (inside.Length > 0) node["content"] = new JsonArray(inside); return node; }
        static JsonObject Line(params JsonObject[] inside) => Node("paragraph", null, inside);
        static JsonObject Heading(string text, int level) => Node("heading", new JsonObject { ["level"] = level }, Text(text));
        NoteCardViewModel Add(string title, params JsonObject[] blocks) => vm.Notes.AddFromFile(new NoteDocument { Title = title, ContentFormat = ScribDoc.Format, Content = ScribDoc.Serialize(ScribDoc.Doc(blocks)) });
        try
        {
            var picture = Guid.NewGuid(); var file = NoteMediaStore.Put(WebEditorHost.MediaDirectory, picture, FixturePng(System.Windows.Media.Colors.SteelBlue));
            var definitions = Add("Definitions",
                Heading("Water", 2), Line(Text("Osmosis", "bold"), Text(" is water moving through a membrane to the side with more salt or sugar. It needs no energy.")),
                Node("callout", new JsonObject { ["kind"] = "tip" }, Line(Text("Think of raisins in a glass of water."))),
                Node("taskList", null, Node("taskItem", new JsonObject { ["checked"] = true }, Line(Text("Learn it"))), Node("taskItem", new JsonObject { ["checked"] = false }, Line(Text("Explain it to somebody")))),
                Heading("Particles", 2), Line(Text("Diffusion", "bold"), Text(" is particles spreading out until they are even: "), Node("mathInline", new JsonObject { ["latex"] = "J = -D \\nabla c" })),
                Node("table", null, Node("tableRow", null, Node("tableHeader", null, Line(Text("What"))), Node("tableHeader", null, Line(Text("Energy")))), Node("tableRow", null, Node("tableCell", null, Line(Text("Diffusion"))), Node("tableCell", null, Line(Text("No"))))),
                Line(Node("image", new JsonObject { ["mediaId"] = picture.ToString(), ["src"] = file, ["width"] = 1400, ["height"] = 120, ["wrap"] = "inline" })));
            var note = Add("Cell biology", Line(Text("Plants drink with their roots:")), Line(), Line(Text("That is why too much salt dries a plant out.")));
            service.OpenNote(note);
            var window = service.Window!; window.Width = 900; window.Height = 860;
            NoteEditorWindow Editor(NoteCardViewModel of) => (NoteEditorWindow)window.Sessions.Single(s => s.Key.Id == of.Document.Id).Editor;
            Until(() => Editor(note).WebEditorDocumentReady, "The note did not open.");
            string JsIn(NoteCardViewModel of, string script) => Wait(Editor(of).WebEditor!.Core!.ExecuteScriptAsync(script));
            string Js(string script) => JsIn(note, script);
            string Read(string script) => JsonNode.Parse(Js(script))?.GetValue<string>() ?? "";
            void Send(NoteCardViewModel to, string method, object parameters) => Wait(Editor(to).WebEditor!.Core!.CallDevToolsProtocolMethodAsync(method, JsonSerializer.Serialize(parameters)));
            void Type(NoteCardViewModel to, string text) { foreach (var letter in text) { Send(to, "Input.insertText", new { text = letter.ToString() }); Pump(10); } }
            void Key(string key, int code, int modifiers = 0) { foreach (var type in new[] { "rawKeyDown", "keyUp" }) Send(note, "Input.dispatchKeyEvent", new { type, key, code = key.Length == 1 ? "Key" + key.ToUpperInvariant() : key, windowsVirtualKeyCode = code, modifiers }); Pump(120); }
            void Click(string element, bool press = true)
            {
                var at = JsonNode.Parse(Read($"(()=>{{const r=({element}).getBoundingClientRect();return JSON.stringify([r.left+r.width/2,r.top+r.height/2])}})()"))!.AsArray(); double x = at[0]!.GetValue<double>(), y = at[1]!.GetValue<double>();
                Send(note, "Input.dispatchMouseEvent", new { type = "mouseMoved", x, y });
                if (press) foreach (var type in new[] { "mousePressed", "mouseReleased" }) Send(note, "Input.dispatchMouseEvent", new { type, x, y, button = "left", clickCount = 1 });
                Pump(250);
            }
            const string Inside = "document.querySelector('.embed-page').shadowRoot";
            string Said() => Read($"[...document.querySelectorAll('.embed-page')].map(p=>p.shadowRoot.querySelector('.note-surface')?.textContent??'').join('|')");
            string Title() => Read("document.querySelector('.embed-title').textContent");
            string Why() => Read("[...document.querySelectorAll('.embed-why')].filter(w=>!w.hidden).map(w=>w.textContent).join('|')");
            void Shot(string name) { Pump(300); CaptureWindow(window, "shown-" + name + ".png"); }

            var input = new PostedInput(Pump);
            // "/note", then the list of notes.
            Js("scriblucent.editor().commands.focus(scriblucent.editor().state.doc.firstChild.nodeSize+1)"); Type(note, lt ? "/kitas" : "/another"); Pump(200); Shot("menu");
            _app.Dispatcher.BeginInvoke(new Action(async () =>
            {
                for (var i = 0; i < 200; i++)
                {
                    await Task.Delay(50);
                    if (_app.Windows.OfType<Scriblucent.Views.PageSearchDialog>().FirstOrDefault(d => d.IsLoaded) is not { } dialog) continue;
                    await Task.Delay(400); CaptureWindow(dialog, "shown-choose.png");
                    Check(!ReleaseDocumentElements<TextBlock>(dialog).Any(t => t.IsVisible && t.Text == "Cell biology"), "the note itself is not among those to choose");
                    var box = (TextBox)dialog.FindName("SearchBox"); input.Type(box, "Defin", 300); input.Key(box, System.Windows.Input.Key.Enter);
                    return;
                }
            }));
            Key("Enter", 13);
            Until(() => Js("document.querySelectorAll('.note-embed').length") == "1" && Said().Contains("Osmosis"), "The chosen note was not shown: " + Js("document.querySelector('.note-surface').innerHTML"));
            Pump(700); Js("document.activeElement.blur()"); Shot("whole");
            Check(Title() == "Definitions" && Said().Contains("Diffusion") && Js(Inside + ".querySelectorAll('.katex').length") == "1", "the whole note is shown, its formula drawn");
            Check(Js($"(()=>{{const b=document.querySelector('.embed-page').getBoundingClientRect(),i={Inside}.querySelector('img.picture-content').getBoundingClientRect();return i.width>50&&i.right<=b.right+1}})()") == "true", "a wide picture fits the box");
            Check(Js("scriblucent.editor().state.doc.childCount") == "3" && Js("scriblucent.editor().state.selection.$from.parent.textContent").StartsWith("\"That is why"), "it takes the empty line, and the caret stands after it");
            Click(Inside + ".querySelector('.note-check')"); Check(Js(Inside + ".querySelectorAll('[data-checked=true]').length") == "1" && Js("scriblucent.editor().state.doc.childCount") == "3", "a click on a box to tick changes nothing");

            // Only a part.
            Click("document.querySelector('.embed-title')", press: false); Click("document.querySelector('.note-embed .structural-menu-trigger')"); Shot("parts");
            Check(Read("[...document.querySelectorAll('.embed-parts button:not([data-embed-action])')].map(b=>b.textContent).join('|')").EndsWith("|Water|Particles", StringComparison.Ordinal)
                && Js("!!document.querySelector('.embed-parts [data-embed-action=\"delete\"]')") == "true", "its headings and Delete action are there to choose from");
            Click("document.querySelectorAll('.embed-parts button')[1]"); Until(() => Said() is { Length: > 0 } said && !said.Contains("Diffusion"), "The part was not shown: " + Said()); Js("document.activeElement.blur()"); Shot("part");
            Check(Said().StartsWith("WaterOsmosis is water", StringComparison.Ordinal), "only the part under it is shown: " + Said());

            // The other note changes: written in, renamed.
            Click("document.querySelector('.embed-open')"); Until(() => window.Sessions.Any(s => s.Key.Id == definitions.Document.Id) && Editor(definitions).WebEditorDocumentReady, "Its button did not open it."); Pump(500);
            Check(JsIn(definitions, "scriblucent.editor().state.selection.$from.parent.textContent") == "\"Water\"", "its button opens it, at that part");
            JsIn(definitions, "scriblucent.editor().commands.focus(scriblucent.editor().state.doc.firstChild.nodeSize+1)"); Type(definitions, "Now: "); JsIn(definitions, "scriblucent.editor().commands.setTextSelection(1)"); Type(definitions, "All ");
            service.OpenNote(note); Until(() => Said().Contains("Now: Osmosis"), "What was written did not arrive: " + Said());
            Check(Said().StartsWith("All WaterNow: Osmosis", StringComparison.Ordinal), "written in and its heading reworded, it is up to date on coming back: " + Said());
            Require(window.SaveSession(window.Sessions.Single(s => s.Key.Id == definitions.Document.Id), false), "The other note did not save.");
            vm.Notes.RenameItem(definitions.Document.Id, "Terms"); Pump(600);
            Check(Title() == "Terms" || Title() == "Definitions" && Editor(definitions).WorkspaceTitle == "Definitions", "renamed, its name follows: " + Title());

            // Each shows the other; and a note shows a part of itself.
            var back = Add("Back and forth", Line(Text("I show Cell biology:")), Node("noteEmbed", new JsonObject { ["note"] = note.Document.Id.ToString(), ["title"] = "Cell biology" }), Line(Text("After")));
            Js($"scriblucent.editor().commands.insertContentAt(scriblucent.editor().state.doc.content.size,{{type:'noteEmbed',attrs:{{note:'{back.Document.Id}',title:'Back and forth'}}}})");
            Until(() => Said().Contains("I show Cell biology"), "The second one was not shown."); Pump(400);
            Check(Js("document.querySelectorAll('.embed-page')[1].shadowRoot.querySelectorAll('.note-embed.name-only').length") == "1", "two notes that show each other: the second time only the name");
            Js($"scriblucent.editor().commands.insertContentAt(scriblucent.editor().state.doc.content.size,{{type:'noteEmbed',attrs:{{note:'{note.Document.Id}',title:'Cell biology'}}}})"); Pump(500);
            Check(Why().Length > 10, "all of itself is not shown, and it says so: " + Why()); Js("document.querySelector('#editor').scrollTop=9999"); Shot("each-other"); Js("(()=>{const v=scriblucent.editor().view,d=v.state.doc;v.dispatch(v.state.tr.delete(d.content.size-d.lastChild.nodeSize,d.content.size))})()"); Js("document.querySelector('#editor').scrollTop=0"); Pump(300);

            // Deleted, and brought back.
            vm.Notes.Delete(back); Until(() => Why().Length > 10, "A deleted note is still shown."); Js("document.querySelector('#editor').scrollTop=9999"); Shot("deleted"); Console.WriteLine("PASS deleted, it says so: " + Why());
            vm.Notes.Undo(); Until(() => Said().Contains("I show Cell biology"), "Brought back, it is not shown again."); Console.WriteLine("PASS brought back, it is shown again"); Js("document.querySelector('#editor').scrollTop=0");

            // Copied, saved, printed.
            using (new KeptClipboard())
            {
                Js("scriblucent.editor().commands.selectAll()"); Key("c", 67, 2); Until(() => { try { return Clipboard.ContainsText(); } catch (System.Runtime.InteropServices.COMException) { return false; } }, "Nothing was copied."); Pump(300);
                Check(Clipboard.GetText().Contains("Osmosis") && (Clipboard.GetData(DataFormats.Rtf) as string)?.Contains("Osmosis") == true && ((string)Clipboard.GetData(DataFormats.Html)).Contains("Osmosis"), "copied for other programs with its words");Js("scriblucent.editor().commands.focus('start')");
            }
            Require(window.SaveSession(window.Sessions.Single(s => s.Key.Id == note.Document.Id), false), "The note did not save.");
            Check(ScribDoc.TryParse(note.Document.Content, out var stored) && !note.Document.Content.Contains("Osmosis"), "saved, the note holds only where it comes from");
            Check(ScribDocText.Export(EmbeddedNotes.Filled(stored!)).Contains("Osmosis"), "exported as text with its words");
            var page = NotePage.Pdf("A4", false);
            using (var snapshot = new NoteOutputSnapshot(note.Document, new JsonObject { ["fontFamily"] = "Calibri", ["fontSize"] = 14 }, WebEditorHost.MediaDirectory))
            using (var output = Wait(NoteOutput.PrepareAsync(snapshot, page, true, CancellationToken.None)))
            {
                var path = Path.Combine(_output, "shown.pdf"); Wait(output.SavePdfAsync(path, page, CancellationToken.None));
                using var pdf = PdfDocument.Open(path); var text = string.Concat(pdf.GetPages().Select(p => p.Text));
                Check(text.IndexOf("Plants drink", StringComparison.Ordinal) is var first and >= 0 && text.IndexOf("Osmosis", StringComparison.Ordinal) > first && text.IndexOf("That is why", StringComparison.Ordinal) > text.IndexOf("Osmosis", StringComparison.Ordinal) && text.Contains("I show Cell biology"), "printed with its words: " + text);
                File.WriteAllBytes(Path.Combine(_output, "shown-print.png"), Convert.FromBase64String(JsonNode.Parse(Wait(output.Surface.Core!.CallDevToolsProtocolMethodAsync("Page.captureScreenshot", """{"format":"png"}""")))!["data"]!.GetValue<string>()));
            }

            // How long it takes.
            var others = Enumerable.Range(0, 10).Select(i => Add($"Part {i}", Enumerable.Range(0, 20).Select(n => Line(Text($"Line {n} of note {i}, with some words in it to read."))).ToArray())).ToList();
            var huge = Add("Huge", Enumerable.Range(0, 9000).Select(n => Line(Text($"Line {n} of a very long note, with some words in it to read."))).ToArray());
            JsonObject Shows(NoteCardViewModel of) => Node("noteEmbed", new JsonObject { ["note"] = of.Document.Id.ToString(), ["title"] = of.Title });
            foreach (var (name, shown) in new[] { ("ten notes", others), ("a note of 9,000 lines", [huge]) })
            {
                var many = Add(name, [Line(Text("Start")), .. shown.Select(Shows), Line()]);
                var clock = System.Diagnostics.Stopwatch.StartNew(); service.OpenNote(many); Until(() => window.Sessions.Any(s => s.Key.Id == many.Document.Id) && Editor(many).WebEditorDocumentReady, "It did not open."); var opened = clock.ElapsedMilliseconds;
                Until(() => JsIn(many, $"[...document.querySelectorAll('.embed-page')].filter(p=>p.shadowRoot.querySelector('.note-surface')).length=={shown.Count}") == "true", "Not all are shown."); var all = clock.ElapsedMilliseconds; Pump(500);
                Console.WriteLine($"{name}: opened {opened} ms, all shown {all} ms, " + JsIn(many, """
                    (()=>{const v=scriblucent.editor().view,times=[];for(let i=0;i<30;i++){const t=performance.now();v.dispatch(v.state.tr.insertText('x',2));void v.dom.offsetHeight;times.push(performance.now()-t)}
                    times.sort((a,b)=>a-b);const rest=document.querySelector('.embed-rest');return `a letter ${times[15].toFixed(1)} ms`+(rest.hidden?'':', '+rest.textContent)})()
                    """));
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
