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
    private static void ProbeNoteSpace(string theme, bool formulas, bool bigFormulas)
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
            var expected = full ? 17.8 : Math.Max(w / 12, (w - 708) / 2);
            Check(Math.Abs(left - expected) < 1.5 && Math.Abs(left - right) < 0.1, $"{step}: page {w:0}, size {size:0}, space {left:0} on both sides, expected {expected:0}");
        }
        void Wide(double width) { service.Window!.Width = width; Pump(500); }
        void Open() { service.Create(EditorDocumentKind.Note); Pump(300); service.Window!.ShowInTaskbar = false; service.Window.Height = 780; Wide(1070);
            var clock = System.Diagnostics.Stopwatch.StartNew(); while (!Front().WebEditorDocumentReady && clock.ElapsedMilliseconds < 15000) Pump(20); Pump(400); }

        if (formulas || bigFormulas) { SelectFormulas(); return; }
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
            if (bigFormulas) { SelectBigFormulas(); Require(bad == 0, $"{bad} things are not as they should be."); return; }
            // The formula stands at 17, the big one at 56, the last one at 87.
            var formula = ".note-math .katex@0"; var line = "p@0";
            Drag("from words over it", At(line, 0.02, 0.5), (At(formula, 1, 0.5).X + 60, At(line, 0, 0.5).Y), "2-25");
            Drag("from words back over it", (At(formula, 1, 0.5).X + 60, At(line, 0, 0.5).Y), At(line, 0.02, 0.5), "2-25");
            Drag("from words to its middle", At(line, 0.02, 0.5), At(formula, 0.7, 0.5), "2-18");
            Drag("from it to words after", At(formula, 0.4, 0.5), (At(formula, 1, 0.5).X + 60, At(line, 0, 0.5).Y), "17-25");
            Drag("from it to words before", At(formula, 0.4, 0.5), At(line, 0.02, 0.5), "2-18");
            Drag("inside it", At(formula, 0.2, 0.5), At(formula, 0.8, 0.5), "17-18 mathInline");
            Drag("over the big one", At("p@1", 0.05, 0.5), At("p@2", 0.05, 0.5), "45-62");
            Drag("from the big one down", (At("p@2", 0.1, 0.5).X, At(".note-math-block .katex@0", 0, 0.5).Y), At("p@2", 0.1, 0.5), "55-67");
            Drag("from beside the last one over it", (At(".note-math .katex@2", 1, 0.5).X + 200, At(".note-math .katex@2", 0, 0.5).Y), (At(".note-math .katex@2", 0, 0.5).X - 30, At(".note-math .katex@2", 0, 0.5).Y), "87-88");
            // A click chooses the formula, a second one opens it, and what is chosen can be typed over.
            var middle = At(formula, 0.5, 0.5); Mouse("mousePressed", middle.X, middle.Y, 1); Mouse("mouseReleased", middle.X, middle.Y, 0); Pump(200);
            Check(Chosen() == "17-18 mathInline", $"a click on it: {Chosen()}");
            Mouse("mousePressed", middle.X, middle.Y, 1); Mouse("mouseReleased", middle.X, middle.Y, 0); Mouse("mousePressed", middle.X, middle.Y, 1, 2); Mouse("mouseReleased", middle.X, middle.Y, 0, 2); Pump(300);
            Check((bool)JsonNode.Parse(Js("!!document.querySelector('.note-math-source')"))!, "two clicks open it"); Shot("14-latex-in-line"); Js("document.querySelector('.note-math-source').blur()"); Pump(300);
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
            // Big ones on lines of their own, one first and one last in the note: taken as soon as they are touched.
            void SelectBigFormulas()
            {
            Js("""
                  (() => { const e = document.querySelector('.note-surface').editor, t = text => ({ type: 'paragraph', content: [{ type: 'text', text }] }), f = latex => ({ type: 'mathBlock', attrs: { latex } });
                  const big = 'A = \\begin{pmatrix} ' + [0, 1, 2, 3, 4].map(r => [1, 2, 3, 4].map(c => r * 4 + c).join(' & ')).join(' \\\\ ') + ' \\end{pmatrix} + \\sum_{i=1}^{n} \\frac{x_i^2 + y_i^2}{\\sqrt{z_i}} + \\int_0^\\infty \\frac{\\sin(\\alpha x) \\cos(\\beta x)}{x^2 + \\gamma^2} dx';
                  const wide = 'S = ' + Array.from({ length: 30 }, (_, i) => `\\frac{a_{${i}}^2}{b_{${i}}}`).join(' + ');
                  e.commands.setContent({ type: 'doc', content: [f(big), t('Words one.'), f(wide), t('Words two.'), f('E = \\frac{mc^2}{\\sqrt{1 - v^2}}')] });
                  window.carried = 0; document.addEventListener('dragstart', event => { if (!event.defaultPrevented) window.carried++; }); })()
              """); Pump(900);
                string Carried() => Js("window.carried + ' carried, ' + document.querySelectorAll('.note-math-block').length + ' formulas'").Trim('"');
                string first = ".note-math-block .katex@0", wide = ".note-math-block@1", last = ".note-math-block .katex@2";
                Drag("from words up into the first", At("p@0", 0.9, 0.5), At(first, 0.5, 0.95), "0-12");
                Drag("from words down into the wide one", At("p@0", 0.001, 0.5), At(wide, 0.5, 0.25), "2-15");
                Drag("from words down into the last", At("p@1", 0.001, 0.5), At(last, 0.5, 0.2), "15-27");
                string Colour(string of) => Js($"(() => {{ const p = document.createElement('i'); p.style.background = 'var(--selection)'; document.body.append(p); const want = getComputedStyle(p).backgroundColor, got = {of}; p.remove(); return got === want ? 'as chosen words' : got + ' instead of ' + want; }})()").Trim('"');
                Check(Colour("getComputedStyle(document.querySelectorAll('.note-math-block')[2]).backgroundColor") == "as chosen words", "coloured, with the pointer on it: " + Colour("getComputedStyle(document.querySelectorAll('.note-math-block')[2]).backgroundColor"));
                Drag("from the first down", At(first, 0.5, 0.5), At("p@0", 0.9, 0.5), "0-12");
                void Click((double X, double Y) at, int count) { for (var i = 1; i <= count; i++) { Mouse("mousePressed", at.X, at.Y, 1, i); Mouse("mouseReleased", at.X, at.Y, 0, i); } Pump(300); }
                Click(At(wide, 0.5, 0.5), 1); var held = At(wide, 0.5, 0.5); var under = At("p@1", 0.9, 0.5);
                Mouse("mousePressed", held.X, held.Y, 1); for (var i = 1; i <= 12; i++) { Mouse("mouseMoved", held.X + (under.X - held.X) * i / 12, held.Y + (under.Y - held.Y) * i / 12, 1); Pump(25); } Mouse("mouseReleased", under.X, under.Y, 0); Pump(200);
                Check(Chosen() == "12-25" && Carried() == "0 carried, 3 formulas", $"pressed again when chosen, and pulled down: {Chosen()}, {Carried()}");
                // Its LaTeX: seen whole, chosen by the mouse however often, with a menu of its own.
                var source = ".note-math-source@0"; string Field() => Js("(() => { const i = document.querySelector('.note-math-source'); return i ? `${i.selectionStart}-${i.selectionEnd} of ${i.value.length}${i.scrollHeight > i.clientHeight + 1 || i.scrollWidth > i.clientWidth + 1 ? ', part hidden' : ''}` : 'closed'; })()").Trim('"');
                void Key(string key, int code, int with = 0) { foreach (var type in new[] { "rawKeyDown", "keyUp" }) Wait(Front().WebEditor!.Core!.CallDevToolsProtocolMethodAsync("Input.dispatchKeyEvent", new JsonObject { ["type"] = type, ["modifiers"] = with, ["key"] = key, ["code"] = key.Length == 1 ? "Key" + key.ToUpper() : key, ["windowsVirtualKeyCode"] = code }.ToJsonString())); Pump(250); }
                void Pull((double X, double Y) from, (double X, double Y) to) { Mouse("mouseMoved", from.X, from.Y, 0); Mouse("mousePressed", from.X, from.Y, 1); for (var i = 1; i <= 10; i++) { Mouse("mouseMoved", from.X + (to.X - from.X) * i / 10, from.Y + (to.Y - from.Y) * i / 10, 1); Pump(20); } Mouse("mouseReleased", to.X, to.Y, 0); Pump(150); }
                Click(At(first, 0.5, 0.5), 2); var length = int.Parse(Js("document.querySelector('.note-math-source').value.length")); Check(Field() == $"{length}-{length} of {length}", $"its LaTeX opens whole: {Field()}"); Check(Js("getComputedStyle(document.querySelector('.note-math-source')).fontSize").Trim('"') == "13px", "its LaTeX field stays a consistent 13px"); Shot("11-latex"); var around = Js("(() => { const c = getComputedStyle(document.querySelector('.note-math.editing')); return c.boxShadow + ' ' + c.backgroundColor; })()").Trim('"'); Check(around == "none rgba(0, 0, 0, 0)", $"only the field is framed: {around}");
                Key("a", 65, 2); Check(Field() == $"0-{length} of {length}", $"Ctrl+A in it: {Field()}"); var shown = Js("getComputedStyle(document.querySelector('.note-math-source'), '::selection').backgroundColor").Trim('"'); Check(shown != "rgba(0, 0, 0, 0)" && shown != "transparent", $"and it is seen: {shown}"); Shot("15-latex-all");
                Pull(At(source, 0.3, 0.2), At(source, 0.6, 0.2)); var part = Field(); Check(part != $"0-{length} of {length}" && !part.StartsWith("closed") && part.Split(' ')[0].Split('-') is [var f0, var f1] && f0 != f1, $"pulled over a part of what is chosen: {part}");
                Pull(At(source, 0.002, 0.1), (At(source, 0.5, 1).X, At(source, 0.5, 1).Y + 60)); Check(Field() == $"0-{length} of {length}" || Field().StartsWith("0-"), $"pulled from its start out at the bottom: {Field()}"); Shot("12-latex-chosen");
                Pull(At(source, 0.3, 0.2), (At(source, 0.3, 1).X, At("p@0", 0.3, 0.5).Y)); Check(Carried() == "0 carried, 3 formulas" && Js("document.querySelector('p').textContent").Trim('"') == "Words one.", $"nothing of it lands in the note: {Carried()}");
                // The menu takes the keyboard meanwhile; the field stays.
                ContextMenu Menu() { var at = At(source, 0.2, 0.3); Click(at, 1); Wait(Front().WebEditor!.Core!.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent", new JsonObject { ["type"] = "mousePressed", ["x"] = at.X, ["y"] = at.Y, ["button"] = "right", ["buttons"] = 2, ["clickCount"] = 1 }.ToJsonString()));
                    Wait(Front().WebEditor!.Core!.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent", new JsonObject { ["type"] = "mouseReleased", ["x"] = at.X, ["y"] = at.Y, ["button"] = "right", ["buttons"] = 0, ["clickCount"] = 1 }.ToJsonString())); Pump(500);
                    Shot("13-menu"); return PresentationSource.CurrentSources.OfType<System.Windows.Interop.HwndSource>().Select(s => s.RootVisual).Where(v => v is not null).SelectMany(v => Scriblucent.Controls.CollectionSelectionFrame.Descendants(v!)).OfType<ContextMenu>().LastOrDefault(m => m.IsOpen) ?? throw new InvalidOperationException($"No menu opened on the field: {Field()}, the keyboard is with {System.Windows.Input.Keyboard.FocusedElement}."); }
                void Choose(ContextMenu menu, string key) { var item = menu.Items.OfType<MenuItem>().Single(i => Equals(i.Header, LocalizationService.GetString(key))); Require(item.IsEnabled, key + " is off."); item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, item)); menu.IsOpen = false; Pump(400); }
                var menu = Menu(); Check(menu.Items.OfType<MenuItem>().Count() == 5, $"its menu: {string.Join(", ", menu.Items.OfType<MenuItem>().Select(i => i.Header))}");
                Choose(menu, "SelectAll"); Check(Field() == $"0-{length} of {length}", $"Select all in the menu: {Field()}");
                Call("SendWebEditorCommand", "fieldPaste", new JsonObject { ["text"] = "$x^2$" }); Check(Field() == "3-3 of 3", $"pasted over it from the menu: {Field()}");
                Menu().IsOpen = false; Pump(400); var kept = Js("document.querySelector('.note-surface').editor.state.doc.child(0).attrs.latex").Trim('"'); Check(kept == "x^2" && Field().EndsWith("of 3"), $"the note holds it while a menu is open: {kept}, {Field()}");
                Key("Escape", 27); Check(Field() == "closed" && Js("document.querySelector('.note-surface').editor.state.doc.child(0).attrs.latex.length") == length.ToString(), "Esc brings back what stood there");
                // The first and the last of the note, with words: typed over, deleted, and brought back.
                string Doc() => Js("(() => { const d = document.querySelector('.note-surface').editor.state.doc, o = []; d.forEach(n => o.push(n.type.name === 'mathBlock' ? '[formula]' : n.textContent)); return o.join(' / '); })()").Trim('"'); var whole = Doc();
                foreach (var (what, from, to, expected, over, gone) in new[] {
                    ("over the first", At("p@0", 0.9, 0.5), At(first, 0.5, 0.5), "0-12", "x / [formula] / Words two. / [formula]", "[formula] / Words two. / [formula]"),
                    ("over the last", At("p@1", 0.001, 0.5), At(last, 0.5, 0.5), "15-27", "[formula] / Words one. / [formula] / x", "[formula] / Words one. / [formula]") })
                {
                    Drag(what, from, to, expected); Wait(Front().WebEditor!.Core!.CallDevToolsProtocolMethodAsync("Input.dispatchKeyEvent", "{\"type\":\"keyDown\",\"key\":\"x\",\"code\":\"KeyX\",\"text\":\"x\",\"windowsVirtualKeyCode\":88}")); Pump(300);
                    Check(Doc() == over, $"typed {what}: {Doc()}"); Call("SendWebEditorCommand", "undo", new JsonObject()); Check(Doc() == whole, $"undone: {Doc()}");
                    Drag(what + " again", from, to, expected); Key("Delete", 46); Check(Doc().Replace(" / ", "").Replace("x", "") == gone.Replace(" / ", ""), $"deleted {what}: {Doc()}"); Call("SendWebEditorCommand", "undo", new JsonObject()); Check(Doc() == whole, "and undone");
                }
                // Dragging around a display formula alone (from side margins, top padding, or the gap below): selects it without moving words.
                var wb = Box(wide); double wl = (double)wb["l"]!, wr = (double)wb["r"]!, wt = (double)wb["t"]!, wbot = (double)wb["b"]!, wmid = (wt + wbot) / 2;
                Drag("from left margin across display formula", (wl - 60, wmid), (wr + 60, wmid), "12-15");
                Check(Carried() == "0 carried, 3 formulas" && Doc() == whole && !Front().FontFamilyBox.IsEnabled, $"margin drag alone: {Carried()}, font box enabled={Front().FontFamilyBox.IsEnabled}");
                Drag("from gap below up into display formula", (wl + 40, wbot + 4), (wl + 120, wmid), "12-19");
                Check(Carried() == "0 carried, 3 formulas" && Doc() == whole && Front().FontFamilyBox.IsEnabled, $"gap drag with words: {Carried()}, font box enabled={Front().FontFamilyBox.IsEnabled}");
                Drag("from words into top padding of display formula", (wl + 300, At("p@0", 0.5, 0.5).Y), (wl + 300, wt + 2), "12-15");
                // A display formula changes its own font size, keeps it across inline/display switches, undoes, and greys out the font family box.
                Front().FontPanel.Visibility = Visibility.Visible; Pump(200);
                Click(At(last, 0.5, 0.5), 1);
                Check(Chosen() == "26-27 mathBlock" && Front().FontSizeBox.Text == "20" && !Front().FontFamilyBox.IsEnabled && !Front().StyleBox.IsEnabled && !Front().TextToolsGroup.IsEnabled && !Front().ListCreationToolsGroup.IsEnabled,
                    $"display formula chosen: {Chosen()}, size {Front().FontSizeBox.Text}, font={Front().FontFamilyBox.IsEnabled}, style={Front().StyleBox.IsEnabled}, text={Front().TextToolsGroup.IsEnabled}, lists={Front().ListCreationToolsGroup.IsEnabled}");
                Call("ApplyWebFontSize", 36d);
                var lastSize = Js("getComputedStyle(document.querySelectorAll('.note-math-block')[2]).fontSize").Trim('"');
                var wordSize = Js("getComputedStyle(document.querySelectorAll('p')[0]).fontSize").Trim('"');
                Check(lastSize == "36px" && wordSize == "20px" && Front().FontSizeBox.Text == "36" && Own() == 20 && !Front().FontFamilyBox.IsEnabled,
                    $"display formula made 36: formula {lastSize}, words {wordSize}, toolbar {Front().FontSizeBox.Text}, note {Own()}, font box enabled={Front().FontFamilyBox.IsEnabled}");
                Shot("16-display-formula-36");
                var barEncoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
                barEncoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(Snapshot(Front().FontPanel, 1)));
                using (var barFile = File.Create(Path.Combine(_output, $"{theme}-17-toolbar-formula.png"))) barEncoder.Save(barFile);
                Call("SendWebEditorCommand", "undo", new JsonObject());
                Check(Js("getComputedStyle(document.querySelectorAll('.note-math-block')[2]).fontSize").Trim('"') == "20px" && Front().FontSizeBox.Text == "20", "display formula size undone");
                Call("SendWebEditorCommand", "redo", new JsonObject());
                Check(Js("getComputedStyle(document.querySelectorAll('.note-math-block')[2]).fontSize").Trim('"') == "36px", "display formula size redone");
                Call("SendWebEditorCommand", "switchFormula", new JsonObject());
                Check(Js("getComputedStyle(document.querySelector('.note-math-inline')).fontSize").Trim('"') == "36px", "switched to inline, keeps 36px");
                Js("(() => { const e = document.querySelector('.note-surface').editor; let at = -1; e.state.doc.descendants((n, p) => { if (n.type.name === 'mathInline') at = p; }); e.commands.setNodeSelection(at); })()"); Pump(250);
                Check(!Front().FontFamilyBox.IsEnabled && !Front().StyleBox.IsEnabled && !Front().BoldButton.IsEnabled && !Front().ItalicButton.IsEnabled && !Front().UnderlineButton.IsEnabled && Front().TextToolsGroup.IsEnabled && Front().TextColorButton.IsEnabled && Front().HighlightButton.IsEnabled && Front().ListCreationToolsGroup.IsEnabled,
                    $"inline formula chosen: font={Front().FontFamilyBox.IsEnabled}, style={Front().StyleBox.IsEnabled}, bold={Front().BoldButton.IsEnabled}, color={Front().TextColorButton.IsEnabled}, lists={Front().ListCreationToolsGroup.IsEnabled}");
                var inlineBarEncoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
                inlineBarEncoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(Snapshot(Front().FontPanel, 1)));
                using (var barFile = File.Create(Path.Combine(_output, $"{theme}-19-toolbar-inline-formula.png"))) inlineBarEncoder.Save(barFile);
                Shot("19b-inline-formula-handle");
                // Dragging the inline formula's grip handle moves it into the paragraph above, keeping its 36px mark, and undoes cleanly.
                var inlineHandle = At(".note-math-inline .math-drag-handle@0", 0.5, 0.5);
                var intoWords = At("p@1", 0.05, 0.5);
                Mouse("mouseMoved", inlineHandle.X, inlineHandle.Y, 0); Pump(100);
                Mouse("mousePressed", inlineHandle.X, inlineHandle.Y, 1); Pump(60);
                for (var i = 1; i <= 12; i++) { Mouse("mouseMoved", inlineHandle.X + (intoWords.X - inlineHandle.X) * i / 12, inlineHandle.Y + (intoWords.Y - inlineHandle.Y) * i / 12, 1); Pump(20); }
                Mouse("mouseReleased", intoWords.X, intoWords.Y, 0); Pump(250);
                Check(Js("document.querySelectorAll('p')[1].querySelectorAll('.note-math-inline').length") == "1"
                    && Js("getComputedStyle(document.querySelector('.note-math-inline')).fontSize").Trim('"') == "36px", "inline formula dragged via handle into words above, keeping 36px");
                Call("SendWebEditorCommand", "undo", new JsonObject());
                Check(Js("document.querySelectorAll('p')[1].querySelectorAll('.note-math-inline').length") == "0", "inline handle move undone");
                Call("SendWebEditorCommand", "switchFormula", new JsonObject());
                Check(Js("getComputedStyle(document.querySelectorAll('.note-math-block')[2]).fontSize").Trim('"') == "36px", "switched back to display, keeps 36px");
                // Dragging the quiet grip handle moves the display formula cleanly to the top, keeping its size, and undoes in one step.
                var handlePos = At(".math-drag-handle@2", 0.5, 0.5);
                var topTarget = At(first, 0.5, 0.1);
                Mouse("mouseMoved", handlePos.X, handlePos.Y, 0); Pump(150);
                Mouse("mousePressed", handlePos.X, handlePos.Y, 1); Pump(60);
                for (var i = 1; i <= 14; i++) { Mouse("mouseMoved", handlePos.X + (topTarget.X - handlePos.X) * i / 14, handlePos.Y + (topTarget.Y - handlePos.Y) * i / 14, 1); Pump(20); }
                Shot("21-formula-handle-dragging");
                Mouse("mouseReleased", topTarget.X, topTarget.Y, 0); Pump(250);
                var movedFirstLatex = Js("document.querySelector('.note-surface').editor.state.doc.child(0).attrs.latex").Trim('"');
                var movedFirstSize = Js("getComputedStyle(document.querySelectorAll('.note-math-block')[0]).fontSize").Trim('"');
                Check(movedFirstLatex.StartsWith("E =") && movedFirstSize == "36px", $"dragged via handle to top: latex='{movedFirstLatex}', size={movedFirstSize}");
                Call("SendWebEditorCommand", "undo", new JsonObject());
                var restoredFirstLatex = Js("document.querySelector('.note-surface').editor.state.doc.child(0).attrs.latex").Trim('"');
                Check(restoredFirstLatex.StartsWith("A ="), $"handle move undone: first='{restoredFirstLatex[..Math.Min(12, restoredFirstLatex.Length)]}'");
                // A tall matrix formula stays compact and legible inside its lifted drag card.
                var tallHandle = At(".math-drag-handle@0", 0.5, 0.5);
                var midTarget = At("p@1", 0.5, 0.8);
                Mouse("mouseMoved", tallHandle.X, tallHandle.Y, 0); Pump(120);
                Mouse("mousePressed", tallHandle.X, tallHandle.Y, 1); Pump(60);
                for (var i = 1; i <= 10; i++) { Mouse("mouseMoved", tallHandle.X + (midTarget.X - tallHandle.X) * i / 10, tallHandle.Y + (midTarget.Y - tallHandle.Y) * i / 10, 1); Pump(20); }
                var tallGhost = JsonNode.Parse(Js("(() => { const g = document.querySelector('.math-drag-ghost').getBoundingClientRect(); return { w: Math.round(g.width), h: Math.round(g.height) }; })()"))!;
                Check((double)tallGhost["h"]! <= 112 && (double)tallGhost["w"]! <= 300, $"tall formula drag card stays compact: {tallGhost.ToJsonString()}");
                Shot("21b-tall-formula-dragging");
                Key("Escape", 27); Pump(150);
                Mouse("mouseReleased", midTarget.X, midTarget.Y, 0); Pump(150);
                Click(At("p@0", 0.3, 0.5), 1);
                Check(Front().FontFamilyBox.IsEnabled && Front().StyleBox.IsEnabled && Front().TextToolsGroup.IsEnabled && Front().ListCreationToolsGroup.IsEnabled && Front().BoldButton.IsEnabled && Front().FontSizeBox.Text == "20",
                    $"back on words: font={Front().FontFamilyBox.IsEnabled}, style={Front().StyleBox.IsEnabled}, text={Front().TextToolsGroup.IsEnabled}, lists={Front().ListCreationToolsGroup.IsEnabled}, bold={Front().BoldButton.IsEnabled}, size {Front().FontSizeBox.Text}");
                var barEnabledEncoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
                barEnabledEncoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(Snapshot(Front().FontPanel, 1)));
                using (var barFile = File.Create(Path.Combine(_output, $"{theme}-18-toolbar-words.png"))) barEnabledEncoder.Save(barFile);
                // A non-wide inline formula at the left edge in Full width keeps its drag handle inside the viewport,
                // and a very large inline formula stays inside the 708 px column when switching from Full width back to regular width.
                Js("""
                  (() => { const e = document.querySelector('.note-surface').editor;
                  e.commands.setContent({ type: 'doc', content: [
                    { type: 'paragraph', content: [{ type: 'text', text: 'Wide formula below:' }] },
                    { type: 'paragraph', content: [{ type: 'mathInline', attrs: { latex: '\\boxed{E = \\frac{mc^2}{\\sqrt{1 - v^2}}}' }, marks: [{ type: 'textStyle', attrs: { fontSize: '28px' } }] }, { type: 'text', text: ' right beside it.' }] },
                    { type: 'paragraph', content: [{ type: 'mathInline', attrs: { latex: '\\boxed{f(x) = \\frac{3x^4 - 7x^2 + 5}{\\sqrt{x^2 + 9}} + \\int_0^x e^{-t^2} \\sin(2t)\\,dt}' }, marks: [{ type: 'textStyle', attrs: { fontSize: '48px' } }] }] }
                  ] }); })()
                  """); Pump(700);
                // Drag the wide boxed formula and verify the preview card fits all of its ink cleanly inside the 300 px card.
                var boxedHandle = At(".note-math-inline .math-drag-handle@1", 0.5, 0.5);
                var boxedTarget = At("p@0", 0.5, 0.5);
                Mouse("mouseMoved", boxedHandle.X, boxedHandle.Y, 0); Pump(120);
                Mouse("mousePressed", boxedHandle.X, boxedHandle.Y, 1); Pump(60);
                for (var i = 1; i <= 10; i++) { Mouse("mouseMoved", boxedHandle.X + (boxedTarget.X - boxedHandle.X) * i / 10, boxedHandle.Y + (boxedTarget.Y - boxedHandle.Y) * i / 10, 1); Pump(20); }
                var boxedGhost = JsonNode.Parse(Js("(() => { const g = document.querySelector('.math-drag-ghost').getBoundingClientRect(), k = document.querySelector('.math-drag-ghost .fbox, .math-drag-ghost .katex').getBoundingClientRect(); return { w: Math.round(g.width), h: Math.round(g.height), fitR: Math.round(g.right - k.right), fitB: Math.round(g.bottom - k.bottom) }; })()"))!;
                Check((double)boxedGhost["w"]! <= 300 && (double)boxedGhost["fitR"]! >= 0 && (double)boxedGhost["fitB"]! >= 0, $"boxed formula preview fits without clipping: {boxedGhost.ToJsonString()}");
                Shot("21c-boxed-formula-dragging");
                Key("Escape", 27); Pump(150);
                Mouse("mouseReleased", boxedTarget.X, boxedTarget.Y, 0); Pump(150);
                typeof(Scriblucent.NoteEditorWindow).GetField("_isFullWidth", Hidden)!.SetValue(Front(), true); Call("PostWebEditorOptions"); Pump(400);
                Click(At(".note-math-inline .katex@0", 0.5, 0.5), 1); Pump(200);
                var edgeHandle = JsonNode.Parse(Js("""
                  (() => { const f = document.querySelectorAll('.note-math-inline')[0], h = f.querySelector('.math-drag-handle');
                    const hr = h.getBoundingClientRect(), ed = document.getElementById('editor').getBoundingClientRect();
                    return { tight: f.classList.contains('math-handle-tight'), inside: f.classList.contains('math-handle-inside'), wide: f.classList.contains('math-wide'), left: Math.round(hr.left - ed.left), width: Math.round(hr.width) }; })()
                  """))!;
                Check((bool)edgeHandle["tight"]! && !(bool)edgeHandle["wide"]! && (double)edgeHandle["left"]! >= 1 && (double)edgeHandle["width"]! >= 14,
                    $"Full width inline formula drag handle is not clipped at the left edge: {edgeHandle.ToJsonString()}");
                Shot("20a-fullwidth-inline-handle");
                typeof(Scriblucent.NoteEditorWindow).GetField("_isFullWidth", Hidden)!.SetValue(Front(), false); Call("PostWebEditorOptions"); Pump(400);
                var fit = JsonNode.Parse(Js("""
                  (() => { const p = document.querySelectorAll('.note-surface p')[2], f = p.querySelector('.note-math-inline');
                    const pr = p.getBoundingClientRect(), fr = f.getBoundingClientRect(), ed = document.getElementById('editor');
                    return { wide: f.classList.contains('math-wide'), rightGap: Math.round(fr.right - pr.right), pageOverflow: ed.scrollWidth - ed.clientWidth, scroll: f.scrollWidth - f.clientWidth }; })()
                  """))!;
                Check((bool)fit["wide"]! && (double)fit["rightGap"]! <= 1 && (double)fit["pageOverflow"]! <= 1 && (double)fit["scroll"]! > 20,
                    $"huge inline formula stays inside column after Full width off: {fit.ToJsonString()}");
                Shot("20-wide-inline-formula");
            }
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
        foreach (var size in new[] { 11d, 12, 15, 48 }) { Select("selectAll()"); Call("ApplyWebFontSize", size); Space($"all of it {size}"); if (size == 12) Shot("4a-made-12"); }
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
        Check(Math.Abs(broken.Document.PreviewLayoutWidth!.Value - 708) < 1, $"its card breaks lines at {broken.Document.PreviewLayoutWidth:0}, as the page does");
        Require(bad == 0, $"{bad} things are not as they should be.");
    }
}
