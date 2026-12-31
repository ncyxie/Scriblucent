using System.IO;
using System.Reflection;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using Scriblucent.Animations;
using Scriblucent.Localization;
using Scriblucent.Models;
using Scriblucent.Services;
using Scriblucent.Services.WebEditor;
using Scriblucent.ViewModels;

internal static partial class Program
{
    /// <summary>The space beside a note's text, its line heights and the size it is typed in follow the letters
    /// one sees, whatever size the note began with; a formula's frame goes round all of it.</summary>
    private static void ProbeNoteSpace(string theme, bool formulas)
    {
        const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
        var settings = new AppSettings { EnableAiFeatures = false, EnableSpellCheck = false, NewNoteFontSize = 36 };
        typeof(AppSettingsService).GetField("_cachedSettings", BindingFlags.Static | BindingFlags.NonPublic)!.SetValue(null, settings);
        LoadNativeControlResources(theme); LocalizationService.SetCulture("en");
        MotionPolicy.Configure(MotionPreference.Full, false);
        var store = Path.Combine(_output, "store"); Directory.CreateDirectory(store);
        var vm = new MainViewModel(settings, loadPersistedContent: false, applyThemeAndCulture: false) { PersistenceDirectoryOverride = store };
        Require(vm.Notes.TrySave(), "Could not initialize the isolated note store.");
        vm.EnsureEditorStoreLoaded(EditorDocumentKind.Note);
        var startup = System.Diagnostics.Stopwatch.StartNew();
        while (!vm.Notes.IsReady && startup.ElapsedMilliseconds < 5000) Pump(25);
        var dashboard = new Window { DataContext = vm, Content = new TextBlock { Text = "Dashboard" }, Width = 800, Height = 600, ShowActivated = false, ShowInTaskbar = false };
        _app.MainWindow = dashboard; dashboard.Show(); Pump(50);
        var service = new EditorWorkspaceService(dashboard, vm);
        var bad = 0;
        Scriblucent.NoteEditorWindow Front() => (Scriblucent.NoteEditorWindow)service.Window!.Sessions.Single(s => s.Content.IsVisible).Editor;
        string Js(string script) => Wait(Front().WebEditor!.Core!.ExecuteScriptAsync(script));
        void Call(string method, params object[] arguments) { typeof(Scriblucent.NoteEditorWindow).GetMethod(method, Hidden)!.Invoke(Front(), arguments); Pump(400); }
        double Own() => (double)typeof(Scriblucent.NoteEditorWindow).GetField("_editorFontSize", Hidden)!.GetValue(Front())!;
        void Type(string text) { Js($"document.execCommand('insertText', false, {JsonValue.Create(text)!.ToJsonString()})"); Pump(150); }
        void Enter() { Js("document.querySelector('.note-surface').dispatchEvent(new KeyboardEvent('keydown', { key: 'Enter', bubbles: true, cancelable: true }))"); Pump(120); }
        // A new note's lines stand one and a half apart, in Calibri.
        const double Line = 1.2207 * 1.5;
        void Select(string what) { Js($"document.querySelector('.note-surface').editor.commands.{what}"); Pump(300); }
        void Shot(string name) => File.WriteAllBytes(Path.Combine(_output, $"{theme}-{name}.png"), Convert.FromBase64String(JsonNode.Parse(Wait(Front().WebEditor!.Core!.CallDevToolsProtocolMethodAsync("Page.captureScreenshot", "{}")))!["data"]!.ToString()));
        void Check(bool good, string what) { if (!good) bad++; Console.WriteLine($"{(good ? "  ok " : "WRONG")} {what}"); }
        // What the page shows: its width, the space left and right of the text, the note's size, each line's height.
        JsonNode Page() => JsonNode.Parse(Js("""
            (() => { const s = document.querySelector('.note-surface'), c = getComputedStyle(s);
              return { w: innerWidth - 8, left: parseFloat(c.paddingLeft), right: parseFloat(c.paddingRight), size: parseFloat(getComputedStyle(document.documentElement).getPropertyValue('--note-size')),
                lines: [...s.querySelectorAll('p')].map(p => Math.round(p.getBoundingClientRect().height * 10) / 10) }; })()
            """))!;
        void Space(string step, bool full = false)
        {
            var page = Page(); var (w, left, right, size) = ((double)page["w"]!, (double)page["left"]!, (double)page["right"]!, (double)page["size"]!);
            var expected = full ? 17.8 : Math.Max(w / 12, (w - 40 * size) / 2);
            Check(Math.Abs(left - expected) < 1.5 && Math.Abs(left - right) < 0.1, $"{step}: page {w:0}, size {size:0}, space {left:0} on both sides, expected {expected:0}");
        }
        void Wide(double width) { service.Window!.Width = width; Pump(500); }
        void Open() { service.Create(EditorDocumentKind.Note); Pump(300); service.Window!.ShowInTaskbar = false; service.Window.Height = 780; Wide(1070);
            var clock = System.Diagnostics.Stopwatch.StartNew(); while (!Front().WebEditorDocumentReady && clock.ElapsedMilliseconds < 15000) Pump(20); Pump(400); }

        if (formulas) { SelectFormulas(); return; }
        // The mouse carried over formulas: what is chosen grows with the pointer and never loses the whole formula.
        void SelectFormulas()
        {
            Open(); Select("selectAll()"); Call("ApplyWebFontSize", 20d);
            Js("""
              (() => { const e = document.querySelector('.note-surface').editor, f = latex => ({ type: 'mathInline', attrs: { latex } }), t = text => ({ type: 'text', text });
              e.commands.setContent({ type: 'doc', content: [
                { type: 'paragraph', content: [t('Words before it '), f('f(x) = \\frac{3x^4 - 7x^2 + 12}{\\sqrt{x^2 + 5}} + \\int_0^x e^{-t^2} dt'), t(' and words after it.')] },
                { type: 'paragraph', content: [t('A line between.')] },
                { type: 'mathBlock', attrs: { latex: 'E = \\frac{mc^2}{\\sqrt{1 - v^2}}' } },
                { type: 'paragraph', content: [t('The line under the big one.')] },
                { type: 'paragraph', content: [f('a^2 + b^2 = c^2')] }] }); })()
              """); Pump(900);
            void Mouse(string type, double x, double y, int buttons, int clicks = 1) => Wait(Front().WebEditor!.Core!.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent",
                new JsonObject { ["type"] = type, ["x"] = x, ["y"] = y, ["button"] = type == "mouseMoved" && buttons == 0 ? "none" : "left", ["buttons"] = buttons, ["clickCount"] = clicks }.ToJsonString()));
            JsonNode Box(string selector) => JsonNode.Parse(Js($"(() => {{ const r = document.querySelectorAll('{selector.Split('@')[0]}')[{selector.Split('@')[1]}].getBoundingClientRect(); return {{ l: r.left, r: r.right, t: r.top, b: r.bottom }}; }})()"))!;
            string Chosen() => Js("(() => { const s = document.querySelector('.note-surface').editor.state, q = s.selection; return `${q.from}-${q.to}${q.node ? ' ' + q.node.type.name : ''}`; })()").Trim('"');
            (double X, double Y) At(string selector, double across, double down) { var b = Box(selector); return ((double)b["l"]! + across * ((double)b["r"]! - (double)b["l"]!), (double)b["t"]! + down * ((double)b["b"]! - (double)b["t"]!)); }
            void Drag(string what, (double X, double Y) from, (double X, double Y) to, string expected)
            {
                Select("setTextSelection(1)"); Mouse("mouseMoved", from.X, from.Y, 0); Mouse("mousePressed", from.X, from.Y, 1); var seen = new List<string>();
                for (var i = 1; i <= 24; i++) { Mouse("mouseMoved", from.X + (to.X - from.X) * i / 24, from.Y + (to.Y - from.Y) * i / 24, 1); Pump(25); var now = Chosen(); if (seen.LastOrDefault() != now) seen.Add(now); }
                Shot("7-" + what.Replace(' ', '-')); Mouse("mouseReleased", to.X, to.Y, 0); Pump(150);
                // Every step takes in more, or the same; nothing chosen on the way is lost again.
                var taken = seen.Select(s => { var ends = s.Split(' ')[0].Split('-'); return int.Parse(ends[1]) - int.Parse(ends[0]); }).ToArray();
                Check(Chosen() == expected && taken.Zip(taken.Skip(1)).All(p => p.Second >= p.First), $"{what}: {Chosen()}, expected {expected}; on the way {string.Join("  ", seen)}");
            }
            // The formula stands at 17, the big one at 56, the last one at 87.
            var formula = ".note-math .katex@0"; var line = "p@0";
            Drag("from words over it", At(line, 0.02, 0.5), (At(formula, 1, 0.5).X + 60, At(line, 0, 0.5).Y), "2-25");
            Drag("from words back over it", (At(formula, 1, 0.5).X + 60, At(line, 0, 0.5).Y), At(line, 0.02, 0.5), "2-25");
            Drag("from words to its middle", At(line, 0.02, 0.5), At(formula, 0.7, 0.5), "2-18");
            Drag("from it to words after", At(formula, 0.4, 0.5), (At(formula, 1, 0.5).X + 60, At(line, 0, 0.5).Y), "17-25");
            Drag("from it to words before", At(formula, 0.4, 0.5), At(line, 0.02, 0.5), "2-18");
            Drag("inside it", At(formula, 0.2, 0.5), At(formula, 0.8, 0.5), "17-18 mathInline");
            Drag("over the big one", At("p@1", 0.05, 0.5), At("p@2", 0.05, 0.5), "45-63");
            Drag("from the big one down", (At("p@2", 0.1, 0.5).X, At(".note-math-block .katex@0", 0, 0.5).Y), At("p@2", 0.1, 0.5), "55-68");
            Drag("from beside the last one over it", (At(".note-math .katex@2", 1, 0.5).X + 200, At(".note-math .katex@2", 0, 0.5).Y), (At(".note-math .katex@2", 0, 0.5).X - 30, At(".note-math .katex@2", 0, 0.5).Y), "87-88");
            // A click chooses the formula, a second one opens it, and what is chosen can be typed over.
            var middle = At(formula, 0.5, 0.5); Mouse("mousePressed", middle.X, middle.Y, 1); Mouse("mouseReleased", middle.X, middle.Y, 0); Pump(200);
            Check(Chosen() == "17-18 mathInline", $"a click on it: {Chosen()}");
            Mouse("mousePressed", middle.X, middle.Y, 1); Mouse("mouseReleased", middle.X, middle.Y, 0); Mouse("mousePressed", middle.X, middle.Y, 1, 2); Mouse("mouseReleased", middle.X, middle.Y, 0, 2); Pump(300);
            Check((bool)JsonNode.Parse(Js("!!document.querySelector('.note-math-source')"))!, "two clicks open it"); Js("document.querySelector('.note-math-source').blur()"); Pump(300);
            Drag("again over it", At(line, 0.02, 0.5), (At(formula, 1, 0.5).X + 60, At(line, 0, 0.5).Y), "2-25"); Type("X");
            Check(Js("document.querySelector('p').textContent").Trim('"').StartsWith("WX") && Js("document.querySelectorAll('p')[0].querySelectorAll('.note-math').length") == "0", "typing replaces words and formula together");
            // Formulas in a table: one cell's words as anywhere, from one cell into the next whole cells.
            Js("""
              (() => { const e = document.querySelector('.note-surface').editor, f = latex => ({ type: 'mathInline', attrs: { latex } }), c = (...x) => ({ type: 'tableCell', content: [{ type: 'paragraph', content: x }] });
              e.commands.setContent({ type: 'doc', content: [{ type: 'table', content: [{ type: 'tableRow', content: [c({ type: 'text', text: 'Area ' }, f('\\pi r^2')), c(f('\\frac{a}{b}'), { type: 'text', text: ' half' })] }] },
                ...Array.from({ length: 60 }, (_, i) => ({ type: 'paragraph', content: [{ type: 'text', text: 'Line ' + i + ' ' }, f('x_{' + i + '}^2')] }))] }); })()
              """); Pump(900);
            Drag("in one cell", At("td p@0", 0.02, 0.5), At("td .katex@0", 0.9, 0.5), "4-10");
            Drag("from a cell to the next", At("td .katex@0", 0.5, 0.5), At("td .katex@1", 0.8, 0.5), "13-21");
            Check(Js("document.querySelectorAll('.selectedCell').length") == "2", "both cells are chosen whole");
            // Held under the page, it goes on down.
            var first = At(".note-surface > p .katex@0", 0.5, 0.5); Mouse("mousePressed", first.X, first.Y, 1); Mouse("mouseMoved", first.X, first.Y + 60, 1); Mouse("mouseMoved", first.X, 900, 1); Pump(900);
            var reached = double.Parse(Js("document.querySelector('#editor').scrollTop"), System.Globalization.CultureInfo.InvariantCulture); Mouse("mouseReleased", first.X, 900, 0);
            Check(reached > 200, $"held under the page, the page goes on ({reached:0} px) and so does what is chosen ({Chosen()})");
            Require(bad == 0, $"{bad} things are not as they should be.");
        }

        Open();
        Space("a new note begun in 36");
        foreach (var line in new[] { "The Simpsons is an American animated sitcom created by Matt Groening and developed by Groening, James L. Brooks and Sam Simon for the Fox Broadcasting Company.", "A second line of the note.", "", "A line after an empty one." }) { if (line.Length > 0) Type(line); Enter(); }
        Type("The last line."); Shot("1-begun-in-36");
        var big = Page()["lines"]!.AsArray().Select(n => (double)n!).ToArray();
        Select("selectAll()"); Call("ApplyWebFontSize", 20d); Front().FlushWebEditor();
        Check(Front().FontSizeBox.Text == "20" && Own() == 20, $"all of it made 20: the toolbar shows {Front().FontSizeBox.Text}, the note's own size is {Own()}");
        Space("all of it made 20");
        var small = Page()["lines"]!.AsArray().Select(n => (double)n!).ToArray();
        Check(small.Skip(1).All(h => Math.Abs(h - 20 * Line) < 1), $"its lines went from {big[1]} to {small[1]} high, the empty one too ({small[2]})");
        Select("setTextSelection(1)"); Shot("2-made-20");
        Select("undo()"); Select("setTextSelection(1)"); Front().FlushWebEditor();
        Check(Own() == 36 && (double)Page()["size"]! == 36, $"undone: the note's own size is {Own()} again");
        Select("redo()"); Front().FlushWebEditor(); Check(Own() == 20, $"redone: {Own()}");
        foreach (var width in new[] { 1500d, 820, 640, 480 }) { Wide(width); Space($"window {width}"); if (width is 1500 or 640) Shot($"3-window-{width}"); }
        Wide(1070);
        foreach (var size in new[] { 11d, 15, 48 }) { Select("selectAll()"); Call("ApplyWebFontSize", size); Space($"all of it {size}"); }
        Shot("4-made-48");
        typeof(Scriblucent.NoteEditorWindow).GetField("_isFullWidth", Hidden)!.SetValue(Front(), true); Call("PostWebEditorOptions"); Space("Full width on", full: true); Shot("5-full-width");
        typeof(Scriblucent.NoteEditorWindow).GetField("_isFullWidth", Hidden)!.SetValue(Front(), false); Call("PostWebEditorOptions"); Space("Full width off");

        // Big words first, smaller ones under them, and a formula after those.
        Open(); Type("Big words, as the note begins"); Enter(); Call("ApplyWebFontSize", 20d);
        for (var i = 1; i <= 3; i++) { Type($"Small line {i} under them"); if (i < 3) Enter(); }
        var mixed = Page()["lines"]!.AsArray().Select(n => (double)n!).ToArray();
        Check(mixed.Length == 4 && Math.Abs(mixed[0] - 36 * Line) < 1 && mixed.Skip(1).All(h => Math.Abs(h - 20 * Line) < 1), $"big line {mixed[0]}, small ones under it {string.Join(", ", mixed.Skip(1))}");
        Enter(); Type("/"); Type("inline"); Pump(300); Shot("6-menu"); Enter(); Pump(500);
        Check((bool)JsonNode.Parse(Js("!!document.querySelector('.note-math-source')"))!, "the menu put a formula there");
        Js("""(() => { const i = document.querySelector('.note-math-source'); i.value = 'f(x) = \\frac{3x^4 - 7x^2 + 12}{\\sqrt{x^2 + 5}} + \\int_0^x e^{-t^2} \\sin(2t)\\, dt'; i.dispatchEvent(new Event('input')); i.dispatchEvent(new KeyboardEvent('keydown', { key: 'Enter', bubbles: true, cancelable: true })); })()"""); Pump(900);
        var plain = Page()["lines"]!.ToJsonString();
        Js("(() => { const e = document.querySelector('.note-surface').editor; let at = -1; e.state.doc.descendants((n, p) => { if (n.type.name === 'mathInline') at = p; }); e.commands.setNodeSelection(at); })()"); Pump(400);
        var frame = JsonNode.Parse(Js("""
            (() => { const k = document.querySelector('.note-math.selected .katex'), f = k.getBoundingClientRect(); let t = 1e9, b = 0, r = 0;
              for (const base of k.querySelectorAll('.katex-base')) { const q = base.getBoundingClientRect(); t = Math.min(t, q.top); b = Math.max(b, q.bottom); r = Math.max(r, q.right); }
              return { size: getComputedStyle(k.closest('.note-math')).fontSize, over: t - f.top, under: f.bottom - b, right: f.right - r, light: getComputedStyle(k).boxShadow !== 'none' }; })()
            """))!;
        Check((double)frame["over"]! is >= 0 and < 4 && (double)frame["under"]! is >= 0 and < 4 && (double)frame["right"]! >= 0 && (bool)frame["light"]! && frame["size"]!.ToString() == "20px", $"the formula's frame goes round it: {frame.ToJsonString()}");
        Check(plain == Page()["lines"]!.ToJsonString(), "choosing it moves no line"); Shot("6-formula");
        Check(Front().FontSizeBox.Text == "20", $"with the formula chosen the toolbar shows {Front().FontSizeBox.Text}");
        // Part of a note made smaller, an empty line in it; then only some words of a long line.
        double[] Lines() => Page()["lines"]!.AsArray().Select(n => (double)n!).ToArray();
        bool Same(double[] lines, params double[] sizes) => lines.Length == sizes.Length && lines.Zip(sizes).All(p => Math.Abs(p.First - p.Second * Line) < 1.5);
        Open(); Type("Big"); Enter(); Type("one"); Enter(); Enter(); Type("two");
        Select("setTextSelection({ from: 6, to: 16 })"); Call("ApplyWebFontSize", 20d);
        Check(Same(Lines(), 36, 20, 20, 20), $"three lines made small under a big one, one of them empty: {string.Join(", ", Lines())}");
        Select("setTextSelection(16)"); Enter(); Enter(); Check(Same(Lines(), 36, 20, 20, 20, 20, 20), $"two more begun after them: {string.Join(", ", Lines())}"); Shot("8-part-made-small");
        Open(); Type("Big words and " + string.Concat(Enumerable.Repeat("many small ones after them ", 9)));
        Select("setTextSelection({ from: 15, to: 258 })"); Call("ApplyWebFontSize", 20d); Shot("9-some-words-made-small");
        var rows = JsonNode.Parse(Js("(() => { const p = document.querySelector('p'), r = document.createRange(); r.selectNodeContents(p); const tops = [...new Set([...r.getClientRects()].map(q => Math.round(q.bottom)))].sort((a, b) => a - b); return { height: p.getBoundingClientRect().height, big: getComputedStyle(p.querySelector('span')).fontSize, rows: tops.length }; })()"))!;
        var rest = Math.Round(((double)rows["height"]! - 36 * Line) / (20 * Line), 2);
        Check(rows["big"]!.ToString() == "36px" && Math.Abs(rest - Math.Round(rest)) < 0.08 && rest >= 2, $"big words, then small ones: the first line is big, {rest} small ones under it");

        // A note stored with the fault: put right as it opens, and stored right once it is changed.
        string Small(string text) => $$"""{"content":[{"marks":[{"attrs":{"fontSize":"20px"},"type":"textStyle"}],"text":"{{text}}","type":"text"}],"type":"paragraph"}""";
        var broken = vm.Notes.AddFromFile(new NoteDocument { Title = "Broken", FontFamily = "Calibri", FontSize = 36, ContentFormat = ScribDoc.Format,
            Content = $$"""{"content":[{{Small("One line")}},{"type":"paragraph"},{{Small("another")}}],"type":"doc"}""" });
        var before = broken.Document.Content;
        service.OpenNote(broken); Pump(300); var wait = System.Diagnostics.Stopwatch.StartNew(); while (!Front().WebEditorDocumentReady && wait.ElapsedMilliseconds < 15000) Pump(20); Wide(1070);
        Space("a note stored with the fault"); Check((double)Page()["size"]! == 20 && Front().FontSizeBox.Text == "20", $"its own size is {Page()["size"]}, the toolbar shows {Front().FontSizeBox.Text}"); Shot("10-broken-note-opened");
        var shownLines = Lines(); Check(shownLines.All(h => Math.Abs(h - shownLines[0]) < 0.6) && shownLines[0] < 40, $"its lines, the empty one too: {string.Join(", ", shownLines)}");
        var session = service.Window!.Sessions.Single(s => s.Key.Id == broken.Document.Id);
        Require(service.Window.SaveSession(session, false), "Could not save the note only looked at."); Check(broken.Document.FontSize == 36 && broken.Document.Content == before, $"only looked at, it stays as stored: size {broken.Document.FontSize}, {(broken.Document.Content == before ? "same text" : before + " -> " + broken.Document.Content)}");
        Select("setTextSelection(1)"); Type("X"); Require(service.Window.SaveSession(session, false), "Could not save the changed note."); Check(broken.Document.FontSize == 20, $"changed, it is stored with {broken.Document.FontSize}");
        Check(Math.Abs(broken.Document.PreviewLayoutWidth!.Value - 800) < 1, $"its card breaks lines at {broken.Document.PreviewLayoutWidth:0}, as the page does");
        Require(bad == 0, $"{bad} things are not as they should be.");
    }
}
