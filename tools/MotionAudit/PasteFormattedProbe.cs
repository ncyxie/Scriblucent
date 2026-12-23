using System.IO;
using System.Reflection;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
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
    /// What Word, Excel and a browser copy (Scriblucent.EditorWeb/test/pasteSamples.ts, or whole
    /// captures from --from=folder: name.html, .rtf, .txt), pasted with formatting through the
    /// clipboard into the real editor: formulas are formulas, tables are tables the whole app can
    /// read. Saves a picture of each. Then where pastes land (tables, one undo) and that "Paste as
    /// text" pastes exactly the text. --part=samples or --part=places does one half.
    /// </summary>
    private static void ProbePasteFormatted()
    {
        var args = Environment.GetCommandLineArgs();
        var theme = args.Contains("--dark") ? "Dark" : "Light";
        var part = args.FirstOrDefault(a => a.StartsWith("--part=", StringComparison.Ordinal))?[7..];
        var from = args.FirstOrDefault(a => a.StartsWith("--from=", StringComparison.Ordinal))?[7..];
        var settings = new AppSettings { EnableAutoSave = false, EnableAiFeatures = false, EnableSpellCheck = false, Theme = theme };
        typeof(AppSettingsService).GetField("_cachedSettings", BindingFlags.Static | BindingFlags.NonPublic)!.SetValue(null, settings);
        ThemeManager.SetTheme(theme); LoadNativeControlResources(theme); LocalizationService.SetCulture("en"); MotionPolicy.Configure(MotionPreference.Full, false);
        var store = Path.Combine(_output, "store-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(store); WebEditorHost.MediaDirectoryOverride = Path.Combine(store, "NotesMedia");
        var vm = new MainViewModel(settings, loadPersistedContent: false, applyThemeAndCulture: false) { PersistenceDirectoryOverride = store };
        Require(vm.TrySaveNotes(), "Could not initialize the isolated note store."); vm.EnsureEditorStoreLoaded(EditorDocumentKind.Note); Until(() => vm.IsNotesDashboardReady, "The dashboard did not get ready.");
        var dashboard = new Window { DataContext = vm, Content = new TextBlock { Text = "Paste probe" }, Width = 800, Height = 600, ShowInTaskbar = false };
        _app.MainWindow = dashboard; dashboard.Show();
        var service = new EditorWorkspaceService(dashboard, vm); var failures = 0;
        void Check(bool good, string text) { if (!good) failures++; Console.WriteLine((good ? "PASS " : "FAIL ") + text); }
        try
        {
            service.OpenNote(vm.AddNoteFromDocument(new NoteDocument { Title = "Paste", Content = ScribDoc.Serialize(ScribDoc.Empty()), ContentFormat = ScribDoc.Format }));
            var window = service.Window!; window.Width = 1000; window.Height = 700;
            var editor = (NoteEditorWindow)window.Sessions.Single().Editor; Until(() => editor.WebEditorDocumentReady, "The note did not open.");
            var core = editor.WebEditor!.Core!;
            string Js(string script) => Wait(core.ExecuteScriptAsync(script));
            JsonObject Note() => JsonNode.Parse(JsonNode.Parse(Js("JSON.stringify(scriblucent.editor().getJSON())"))!.GetValue<string>())!.AsObject();
            static JsonObject Line(string text, bool bold = false) => new() { ["type"] = "paragraph", ["content"] = text.Length == 0 ? new JsonArray() : new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text, ["marks"] = bold ? new JsonArray(new JsonObject { ["type"] = "bold" }) : new JsonArray() }) };
            static JsonObject Table(params string[][] rows) => new() { ["type"] = "table", ["content"] = new JsonArray(rows.Select(row => (JsonNode)new JsonObject { ["type"] = "tableRow",
                ["content"] = new JsonArray(row.Select(text => (JsonNode)new JsonObject { ["type"] = "tableCell", ["content"] = new JsonArray(Line(text, text == "b")) }).ToArray()) }).ToArray()) };
            void Start(JsonNode? content = null)
            {
                var said = Js($"(()=>{{try{{const e=scriblucent.editor();e.commands.setContent({ScribDoc.Doc([content?.DeepClone() ?? Line("")]).ToJsonString()});e.commands.focus('end');return 'ok'}}catch(x){{return String(x&&x.stack||x)}}}})()");
                Require(said == "\"ok\"", "The note could not be set: " + said); Pump(120);
            }
            void Paste(string? html, string text, EditorPasteMode? mode, string? rtf = null)
            {
                using var kept = new KeptClipboard(); // Held for one paste at a time, so other probes get their turn.
                var data = new DataObject(); data.SetText(text);
                if (html is not null) data.SetData(DataFormats.Html, html.StartsWith("Version", StringComparison.Ordinal) ? html : "Version:0.9\r\n" + html);
                if (rtf is not null) data.SetData(DataFormats.Rtf, rtf);
                Clipboard.SetDataObject(data, true);
                var before = Js("JSON.stringify(scriblucent.editor().getJSON())");
                typeof(NoteEditorWindow).GetMethod("PasteIntoWebEditor", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(editor, [mode]);
                var clock = System.Diagnostics.Stopwatch.StartNew();
                using var dialogs = new Timer(_ => _app.Dispatcher.BeginInvoke(() => { foreach (var box in _app.Windows.OfType<Window>().Where(w => w.GetType().Name.Contains("MessageDialog")).ToList()) { Check(false, "a paste stopped with an error message"); box.Close(); } }), null, 300, 300);
                while (Js("JSON.stringify(scriblucent.editor().getJSON())") == before && clock.ElapsedMilliseconds < 5000) Pump(30);
                Pump(300);
            }
            // The note in short: |cells|, <formulas>, and how wide the columns are.
            static string Short(JsonNode node)
            {
                string Inside(string between) => string.Join(between, (node["content"] as JsonArray ?? []).Select(c => Short(c!)));
                return ScribDoc.Text(node["type"]) switch
                {
                    "text" => ScribDoc.Text(node["text"])!, "hardBreak" => "/", "image" => "[picture]",
                    "mathInline" or "mathBlock" => $"<{ScribDoc.Text(node["attrs"]?["latex"])}>",
                    "tableRow" => $"|{Inside("|")}|", "paragraph" => Inside(""), _ => Inside(" ")
                };
            }
            IEnumerable<JsonObject> Nodes(JsonNode? node, string type) => node is not JsonObject o ? [] : (ScribDoc.Text(o["type"]) == type ? new[] { o } : []).Concat((o["content"] as JsonArray ?? []).SelectMany(c => Nodes(c, type)));
            Dictionary<string, (string Html, string? Rtf, string? Text)> samples = from is null
                ? Regex.Matches(File.ReadAllText("Scriblucent.EditorWeb/test/pasteSamples.ts"), "export const (\\w+) = String\\.raw`([^`]*)`").ToDictionary(m => m.Groups[1].Value, m => (m.Groups[2].Value, (string?)null, (string?)null))
                : Directory.GetFiles(from, "*.html").ToDictionary(f => Path.GetFileNameWithoutExtension(f), f =>
                {
                    string? Beside(string extension) => File.Exists(Path.ChangeExtension(f, extension)) ? File.ReadAllText(Path.ChangeExtension(f, extension)) : null;
                    return (File.ReadAllText(f), Beside(".rtf"), Beside(".txt"));
                });
            Require(samples.Count > 5, "The paste samples were not read.");
            void Shot(string name) => File.WriteAllBytes(Path.Combine(_output, $"{name}-{theme.ToLowerInvariant()}.png"),
                Convert.FromBase64String(JsonNode.Parse(Wait(core.CallDevToolsProtocolMethodAsync("Page.captureScreenshot", "{}")))!["data"]!.GetValue<string>()));
            if (part != "places") foreach (var (name, (html, rtf, text)) in samples)
            {
                Start(); Paste(html, text ?? "plain text", null, rtf); Pump(500);
                var note = Note(); var said = Short(note);
                Console.WriteLine($"{name}: {said} widths {string.Join(' ', Nodes(note, "tableRow").Take(1).SelectMany(r => r["content"]!.AsArray()).Select(c => c!["attrs"]?["colwidth"]?.ToJsonString()))}");
                Check(Regex.IsMatch(name, "(?i)table|excelRange|excel-range|excel-plain") == Nodes(note, "table").Any() || Regex.IsMatch(name, "(?i)katex|all"), $"{name}: a table is a table");
                if (Regex.IsMatch(name, "(?i)inline|display|formula|katex|mathjax|mathml|all")) Check(said.Contains('<') && !said.Contains("[picture]") && !said.Contains('√'), $"{name}: its formula is a formula");
                Check(Nodes(note, "table").All(t => ScribDocTables.TryRead(t, out _)), $"{name}: the app can read its tables");
                Check(ScribDocFlowBuilder.Build(note, new System.Windows.Media.FontFamily("Calibri"), 14).Blocks.Count > 0, $"{name}: its card preview builds");
                Check(Js("document.querySelectorAll('.katex-error').length") == "0", $"{name}: every formula can be drawn");
                Check(Nodes(note, "table").All(t => ScribDoc.Number(t["attrs"]?["cellSpacing"]) == 2 && !Regex.IsMatch(t.ToJsonString(), "\"font(?:Family|Size)\":\"[^\"]|\"border(?:Widths|Color)\":[^n]")), $"{name}: its tables have the note's own lines, font and size");
                Shot(name);
            }
            if (part != "places")
            {
                // The same cells pasted both ways, one table under the other, to compare by eye.
                Start(); Paste(samples.First(s => Regex.IsMatch(s.Key, "excelRange|excel-range")).Value.Html, "x", null);
                Js("scriblucent.editor().commands.focus('end')"); Pump(200);
                using (new KeptClipboard())
                {
                    Clipboard.SetDataObject(new DataObject(DataFormats.UnicodeText, "Item\tCount\tPrice\r\nTea\t2\t3.50\r\n"), true);
                    typeof(NoteEditorWindow).GetMethod("PasteWebTable", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(editor, null); Pump(500);
                }
                Check(Nodes(Note(), "table").Count() == 2, "both ways of pasting made a table"); Shot("both-ways");
            }
            if (part == "samples") { if (failures > 0) throw new Exception($"{failures} paste checks failed."); return; }
            // A single undo takes a paste back.
            Start(Line("Before")); Paste(samples.First(s => s.Key.StartsWith("word", StringComparison.Ordinal)).Value.Html, "x", null); Js("scriblucent.editor().commands.undo()"); Pump(100);
            Check(Short(Note()) == "Before", "one undo takes a formatted paste back: " + Short(Note()));
            // The same text: a formula with the default paste, exactly itself as text.
            const string Written = "The area is $\\pi r^2$.";
            Start(); Paste(null, Written, null); Check(Short(Note()) == "The area is <\\pi r^2>.", "a formula written between dollar signs is one by default: " + Short(Note()));
            Start(); Paste(null, Written, EditorPasteMode.TextOnly); Check(Short(Note()) == Written, "Paste as text pastes the same characters: " + Short(Note()));
            Start(); Paste("<p>x</p>", "\\frac{a}{b}", EditorPasteMode.TextOnly); Check(Short(Note()) == "\\frac{a}{b}", "Paste as text leaves a formula's source as text: " + Short(Note()));
            // A table written as text: a table by default, exactly itself as text.
            const string Drawn = "Prices:\n\n| Item | Price |\n|:-----|------:|\n| **Tea** | 3.50 |\n| $x^2$ | 4 |\n\nDone";
            Start(); Paste(null, Drawn, null); var drawn = Note(); Check(Short(drawn).Trim() == "Prices: |Item|Price| |Tea|3.50| |<x^2>|4| Done" && Nodes(drawn, "tableHeader").Count() == 2 && Nodes(drawn, "table").All(t => ScribDocTables.TryRead(t, out _)), "a table written as text is a table: " + Short(drawn)); Pump(400); Shot("text-table");
            Js("scriblucent.editor().commands.undo()"); Pump(150); Check(Short(Note()).Trim().Length == 0, "one undo takes it back: " + Short(Note()));
            Start(); Paste(null, Drawn, EditorPasteMode.TextOnly); Check(!Nodes(Note(), "table").Any() && Short(Note()).Contains("| **Tea** | 3.50 |"), "as text it stays as written: " + Short(Note()));
            Start(); Paste("<pre>| a | b |\n|---|---|\n| 1 | 2 |</pre>", "| a | b |\n|---|---|\n| 1 | 2 |", null); Check(Short(Note()).StartsWith("|a|b| |1|2|", StringComparison.Ordinal), "copied from a chat's code box it is a table: " + Short(Note()));
            Start(Table(["a", "b"], ["c", "d"])); Js("(()=>{const e=scriblucent.editor();let at=0;e.state.doc.descendants((n,p)=>{if(n.isText&&n.text==='a')at=p+1});e.commands.setTextSelection(at)})()"); Pump(250);
            Paste(null, "| x | y |\n|---|---|\n| 1 | 2 |", null); Check(Nodes(Note(), "table").Count() == 1 && Short(Note()).StartsWith("|x|y| |1|2|", StringComparison.Ordinal), "in a table it fills the cells: " + Short(Note()));
            // A formula's place, changed from the right-click menu as a user does it.
            static JsonObject Formula(string type) => new() { ["type"] = type, ["attrs"] = new JsonObject { ["latex"] = "x^2" } };
            string Places() => string.Join(" / ", Note()["content"]!.AsArray().Select(n => (ScribDoc.Text(n!["type"]) == "mathBlock" ? "own:" : "") + Short(n)));
            void Change(string header)
            {
                var at = JsonNode.Parse(JsonNode.Parse(Js("(()=>{const r=document.querySelector('.note-math-rendered').getBoundingClientRect();return JSON.stringify({x:r.x+r.width/2,y:r.y+r.height/2})})()"))!.GetValue<string>())!;
                foreach (var type in new[] { "mousePressed", "mouseReleased" })
                    Wait(core.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent", new JsonObject { ["type"] = type, ["x"] = at["x"]!.DeepClone(), ["y"] = at["y"]!.DeepClone(), ["button"] = "right", ["clickCount"] = 1 }.ToJsonString()));
                Pump(500);
                var menu = PresentationSource.CurrentSources.OfType<System.Windows.Interop.HwndSource>().Select(s => s.RootVisual).OfType<DependencyObject>().SelectMany(ControlTree).OfType<ContextMenu>().FirstOrDefault(m => m.IsOpen);
                Require(menu is not null, "A right-click on a formula opened no menu.");
                var item = menu!.Items.OfType<MenuItem>().FirstOrDefault(i => (string)i.Header == header);
                Check(item is { IsEnabled: true }, $"the menu offers '{header}': " + string.Join(" | ", menu.Items.OfType<MenuItem>().Take(3).Select(i => i.Header)));
                item?.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)); menu.IsOpen = false; Pump(400);
            }
            Start(Formula("mathBlock")); Change("Change to inline"); Check(Places().StartsWith("<x^2>", StringComparison.Ordinal), "a formula of its own goes into a line: " + Places());
            Js("scriblucent.editor().commands.undo()"); Pump(150); Check(Places().StartsWith("own:<x^2>", StringComparison.Ordinal), "one undo takes that back: " + Places());
            var sentence = Line("So "); sentence["content"]!.AsArray().Add(Formula("mathInline")); sentence["content"]!.AsArray().Add(new JsonObject { ["type"] = "text", ["text"] = " holds" });
            Start(sentence); Change("Change to display"); Check(Places().StartsWith("So / own:<x^2> / holds", StringComparison.Ordinal), "a formula in a sentence gets its own place: " + Places()); Shot("formula-display");
            Js("scriblucent.editor().commands.undo()"); Pump(150); Check(Places().StartsWith("So <x^2> holds", StringComparison.Ordinal), "one undo joins the sentence again: " + Places());
            var cells = Table(["q", "r"]); cells["content"]![0]!["content"]![0]!["content"]![0]!["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = "So " }, Formula("mathInline"));
            Start(cells); Change("Change to display"); Check(Nodes(Note(), "tableCell").First().ToJsonString().Contains("mathBlock"), "it works in a table's cell: " + Short(Note()));
            // Into a table: cells fill cells, formatted by default and as text when asked.
            var grid = Table(["a", "b"], ["c", "d"]);
            var range = samples.First(s => s.Key.Contains("ormula", StringComparison.Ordinal)).Value.Html;
            void InFirstCell() { Js("(()=>{const e=scriblucent.editor();let at=0;e.state.doc.descendants((n,p)=>{if(n.isText&&n.text==='a')at=p+1});e.commands.setTextSelection(at)})()"); Pump(250); }
            Start(grid); InFirstCell(); Paste(range, "Name\tFormula\r\nCircle\tA=πr^2\r\n", null);
            Check(Nodes(Note(), "table").Count() == 1 && Short(Note()).StartsWith("|Name|Formula| |Circle|<A = \\pi r^2>|", StringComparison.Ordinal), "a table pasted into a table fills its cells: " + Short(Note()));
            Start(grid); InFirstCell(); Paste(range, "Name\tFormula\r\nCircle\tA=πr^2\r\n", EditorPasteMode.TextOnly);
            Check(Short(Note()).StartsWith("|Name|Formula| |Circle|A=πr^2|", StringComparison.Ordinal), "as text it fills them with text: " + Short(Note()));
            // The app's own cells, copied and pasted elsewhere in the table.
            Start(grid);
            Js("(()=>{const e=scriblucent.editor();const c=[];e.state.doc.descendants((n,p)=>{if(n.type.name==='tableCell')c.push(p)});e.commands.setCellSelection({anchorCell:c[0],headCell:c[1]})})()"); Pump(250);
            using var own = new KeptClipboard();
            Wait((Task)typeof(NoteEditorWindow).GetMethod("CopyFromWebEditorAsync", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(editor, [false])!);
            // What other apps get of them, to try in Word and Excel.
            var copied = Clipboard.GetDataObject()!;
            foreach (var (format, file) in new[] { (DataFormats.Html, "own-cells.html"), (DataFormats.Rtf, "own-cells.rtf"), (DataFormats.UnicodeText, "own-cells.txt") }) File.WriteAllText(Path.Combine(_output, file), EditorPaste.Read(copied, format) as string);
            Check(File.ReadAllText(Path.Combine(_output, "own-cells.html")).Contains("<table") && File.ReadAllText(Path.Combine(_output, "own-cells.rtf")).Contains("\\trowd"), "a few copied cells are a table for other apps");
            Js("(()=>{const e=scriblucent.editor();let at=0;e.state.doc.descendants((n,p)=>{if(n.isText&&n.text==='c')at=p+1});e.commands.setTextSelection(at)})()"); Pump(250);
            typeof(NoteEditorWindow).GetMethod("PasteIntoWebEditor", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(editor, [null]); Pump(700);
            Check(Short(Note()).StartsWith("|a|b| |a|b|", StringComparison.Ordinal) && Nodes(Note(), "text").Count(t => t["marks"]?.ToJsonString().Contains("\"bold\"") == true) == 2, "the app's own cells fill cells with their formatting: " + Short(Note()));
        }
        finally
        {
            RespondToWorkspaceDialogs(ModernDialogResult.Primary, ModernDialogResult.Primary);
            service.Window?.Close(); Pump(300);
            WindowCloseCascade.TryCloseOwnedWindows(dashboard); dashboard.Close(); Pump(100);
        }
        if (failures > 0) throw new Exception($"{failures} paste checks failed.");
    }
}
