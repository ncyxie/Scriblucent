using System.IO;
using System.Reflection;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Interop;
using Scriblucent;
using Scriblucent.Animations;
using Scriblucent.Controls;
using Scriblucent.Localization;
using Scriblucent.Models;
using Scriblucent.Services;
using Scriblucent.Services.WebEditor;
using Scriblucent.ViewModels;

internal static partial class Program
{
    private static void ProbeWebEditorTables()
    {
        var settings = new AppSettings { EnableAutoSave = false, EnableAiFeatures = false, EnableSpellCheck = false };
        typeof(AppSettingsService).GetField("_cachedSettings", BindingFlags.Static | BindingFlags.NonPublic)!.SetValue(null, settings);
        LoadNativeControlResources("Light"); LocalizationService.SetCulture("en"); MotionPolicy.Configure(MotionPreference.Full, false);
        var store = Path.Combine(_output, "store"); Directory.CreateDirectory(store);
        var vm = new MainViewModel(settings, loadPersistedContent: false, applyThemeAndCulture: false) { PersistenceDirectoryOverride = store };
        Require(vm.TrySaveNotes(), "Could not initialize isolated table store.");
        vm.EnsureEditorStoreLoaded(EditorDocumentKind.Note);
        var loading = System.Diagnostics.Stopwatch.StartNew();
        while (!vm.IsNotesDashboardReady && loading.ElapsedMilliseconds < 5000) Pump(25);
        var dashboard = new Window { DataContext = vm, Content = new TextBlock { Text = "Table probe" }, Width = 800, Height = 600, ShowInTaskbar = false };
        _app.MainWindow = dashboard; dashboard.Show();
        var service = new EditorWorkspaceService(dashboard, vm);
        var checks = new List<string>();
        void Pass(string text) { checks.Add("PASS " + text); Console.WriteLine("PASS " + text); }
        var table = LegacyTableFixtures.Create(2, 3);
        for (var i = 0; i < 3; i++) table.Columns[i].Width = new GridLength(new[] { 300d, 260d, 240d }[i]); LegacyTableFixtures.ToggleHeader(table);
        var rows = NoteTableData.Rows(table);
        var text = new[] { "Topic", "Status", "Notes", "Native tables", "Ready", "Widths, shading and rich text" };
        for (var i = 0; i < text.Length; i++) { var p = (Paragraph)rows[i / 3].Cells[i % 3].Blocks.FirstBlock; p.Inlines.Clear(); p.Inlines.Add(new Run(text[i])); }
        var flow = new FlowDocument(table) { FontFamily = new System.Windows.Media.FontFamily("Calibri"), FontSize = 14,
            Foreground = new System.Windows.Media.SolidColorBrush(System.Windows.Media.Color.FromRgb(0x1C, 0x1C, 0x1C)) };
        using var stream = new MemoryStream(); new TextRange(flow.ContentStart, flow.ContentEnd).Save(stream, DataFormats.XamlPackage);
        var original = Convert.ToBase64String(stream.ToArray());
        var note = vm.AddNoteFromDocument(new NoteDocument { Title = "Web table parity", Content = original });
        try
        {
            service.OpenNote(note);
            var window = service.Window!; window.Width = 1100; window.Height = 760; window.Left = 30; window.Top = 30;
            var session = window.Sessions.Single(s => s.Key.Id == note.Document.Id);
            var editor = (NoteEditorWindow)session.Editor;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            while (!editor.WebEditorDocumentReady && clock.ElapsedMilliseconds < 15000) Pump(25);
            Require(editor.WebEditorDocumentReady, "Legacy table did not open in the web editor.");
            var surface = editor.WebEditor!; var core = surface.Core!;
            string Js(string script) => Wait(core.ExecuteScriptAsync(script));
            JsonObject Doc() => JsonNode.Parse(JsonNode.Parse(Js("JSON.stringify(scriblucent.editor().getJSON())"))!.GetValue<string>())!.AsObject();
            JsonObject FirstTable() => Doc()["content"]!.AsArray().First(n => (string?)n?["type"] == "table")!.AsObject();
            JsonArray Widths() => FirstTable()["content"]![0]!["content"]![0]!["attrs"]!["colwidth"]!.AsArray();
            void SelectCell() { Js("(() => { let pos=0; scriblucent.editor().state.doc.descendants((n,p)=>{if(!pos && n.isText && n.text==='Topic')pos=p;}); scriblucent.editor().commands.setTextSelection(pos); })()"); Pump(120); }
            void Key(string key, string code, int vk, int modifiers = 0)
            {
                foreach (var type in new[] { "rawKeyDown", "keyUp" }) Wait(core.CallDevToolsProtocolMethodAsync("Input.dispatchKeyEvent", new JsonObject
                { ["type"] = type, ["key"] = key, ["code"] = code, ["windowsVirtualKeyCode"] = vk, ["modifiers"] = modifiers }.ToJsonString()));
                Pump(120);
            }
            ContextMenu OpenMenu()
            {
                ((Button)editor.FindName("InsertTableButton")).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)); Pump(200);
                return PresentationSource.CurrentSources.OfType<HwndSource>().Select(source => source.RootVisual).OfType<DependencyObject>()
                    .SelectMany(ControlTree).OfType<ContextMenu>().First(m => m.IsOpen);
            }
            void ClickMenu(string key)
            {
                var menu = OpenMenu();
                IEnumerable<MenuItem> Items(ItemsControl parent) => parent.Items.OfType<MenuItem>().SelectMany(item => new[] { item }.Concat(Items(item)));
                var item = Items(menu).First(item => (string?)item.Tag == key);
                Require(item.IsEnabled, key + " is disabled.");
                item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)); menu.IsOpen = false; Pump(200);
            }
            surface.Focus(); Pump(250); SelectCell();
            Require(!session.Editor.WorkspaceDirty && window.SaveSession(session, false) && note.Document.Content == original, "Opening a table migrated or dirtied it.");
            ((TextBox)editor.FindName("TitleTextBox")).Text = "Retitled table";
            Require(window.SaveSession(session, false) && note.Document.Content == original, "Metadata-only table save migrated it.");
            Pass("legacy table opens formatted; opening and metadata saves preserve original bytes");

            SelectCell(); var baseline = Doc().ToJsonString();
            // Tables follow the page however narrow it gets, below the window's own minimum too.
            window.MinWidth = 0;
            var wide = double.Parse(Js("document.querySelector('table').getBoundingClientRect().width"), System.Globalization.CultureInfo.InvariantCulture);
            window.Width = 670; Pump(300);
            var narrow = double.Parse(Js("document.querySelector('table').getBoundingClientRect().width"), System.Globalization.CultureInfo.InvariantCulture);
            Require(narrow < wide - 40, $"Table did not shrink: {wide} / {narrow}.");
            Require(Js("document.querySelector('table').getBoundingClientRect().right <= document.querySelector('.tableWrapper').getBoundingClientRect().right + 1") == "true", "Table spills outside its viewport.");
            window.Width = 1100; Pump(300);
            Require(Math.Abs(double.Parse(Js("document.querySelector('table').getBoundingClientRect().width"), System.Globalization.CultureInfo.InvariantCulture) - wide) < 1
                && Doc().ToJsonString() == baseline && !session.Editor.WorkspaceDirty, "Viewport resizing changed preferred widths or dirty state.");
            Pass("viewport shrink/grow restores preferred widths without an edit");
            surface.Post(new JsonObject { ["type"] = "options", ["options"] = new JsonObject { ["wordWrap"] = false } });
            window.Width = 670; Pump(250);
            Require(Js("document.querySelector('table').getBoundingClientRect().width > innerWidth && document.getElementById('editor').scrollWidth > document.getElementById('editor').clientWidth") == "true", "Unwrapped tables should retain their preferred width and scroll horizontally.");
            Js("scriblucent.editor().commands.insertContent('W'.repeat(180))"); Pump(180);
            Require(Js("(() => {const c=document.querySelector('td,th'),r=document.createRange();r.selectNodeContents(c.querySelector('p'));return Array.from(r.getClientRects()).every(x=>x.right<=c.getBoundingClientRect().right+1 && x.left>=c.getBoundingClientRect().left-1);})()") == "true", "Unwrapped cell text escaped the table.");
            surface.Command("undo"); Pump(120);
            surface.Post(new JsonObject { ["type"] = "options", ["options"] = new JsonObject { ["wordWrap"] = true } });
            window.Width = 1100; Pump(180);
            Require(Doc().ToJsonString() == baseline, "Word wrap changed saved table widths.");
            Pass("tables fit with wrapping and retain their widths with horizontal scrolling without wrapping");

            ClickMenu("TableDuplicateRow");
            Require(FirstTable()["content"]!.AsArray().Count == 3, "Native duplicate menu did not add a row.");
            surface.Command("undo"); Pump(200); Require(FirstTable()["content"]!.AsArray().Count == 2, "Duplicate did not undo as one step.");
            SelectCell(); ClickMenu("TableSelectColumn"); ClickMenu("TableShadingGreen");
            Require(FirstTable()["content"]![1]!["content"]![0]!["attrs"]?["shading"] is not null, "Shading did not preserve the cell selection through native menus: " + Doc().ToJsonString() + " selection " + Js("JSON.stringify(scriblucent.editor().state.selection.toJSON())"));
            Key("c", "KeyC", 67, 2);
            var clipboard = Clipboard.GetDataObject()!;
            Require(clipboard.GetDataPresent(NoteTableData.ClipboardGridFormat) && NoteTableData.TryReadGrid(clipboard, out var copied) && copied.Length == 2 && copied[0].Length == 1, "Cell copy lost its custom grid or single-column cells.");
            Pass("native table menu, undo, cell selection, shading and Ctrl+C custom grid");
            Key("x", "KeyX", 88, 2); Pump(250);
            Require(Js("scriblucent.editor().state.doc.firstChild.child(1).firstChild.textContent") == "\"\"", "Cut did not clear selected cells.");
            surface.Command("undo"); Pump(120);
            Require(FirstTable()["content"]![1]!["content"]![0]!.ToJsonString().Contains("Native tables"), "Cell cut did not undo.");
            SelectCell();
            var pasteData = new DataObject(); pasteData.SetData(NoteTableData.ClipboardGridFormat, "Grid A\tGrid B\r\nGrid C\tGrid D");
            Clipboard.SetDataObject(pasteData, copy: true); Key("v", "KeyV", 86, 2);
            Require(Doc().ToJsonString().Contains("Grid D"), "Ctrl+V did not reach table grid paste.");
            surface.Command("undo"); Pump(120);
            Pass("native cell cut clears without removing structure; Ctrl+V fills a custom grid and both undo cleanly");

            // Joining cells from the menu, also whole rows, and saving a note that holds them.
            void Cells(int from, int to) { SelectCell(); Js($"(()=>{{const e=scriblucent.editor(),c=[];e.state.doc.descendants((n,p)=>{{if(/^table(Cell|Header)$/.test(n.type.name))c.push(p)}});e.commands.setCellSelection({{anchorCell:c[{from}],headCell:c[{to}]}})}})()"); Pump(200); }
            string Grid() => string.Join(" ", FirstTable()["content"]!.AsArray().Select(r => "|" + string.Join("|", (r!["content"] as JsonArray ?? []).Select(c => $"{c!["attrs"]!["colspan"]}x{c["attrs"]!["rowspan"]}")) + "|"));
            void Shot(string name) => File.WriteAllBytes(Path.Combine(_output, name), Convert.FromBase64String(JsonNode.Parse(Wait(core.CallDevToolsProtocolMethodAsync("Page.captureScreenshot", "{}")))!["data"]!.GetValue<string>()));
            var plain = Doc().ToJsonString(); var plainGrid = Grid();
            Cells(0, 1); ClickMenu("TableMergeCells");
            Require(Grid().StartsWith("|2x1|1x1| |1x1|1x1|1x1|", StringComparison.Ordinal), "Merge cells did not join two cells: " + Grid());
            Shot("web-table-joined.png");
            ClickMenu("TableInsertRowBelow"); Require(Grid().StartsWith("|2x1|1x1| |1x1|1x1|1x1| |1x1", StringComparison.Ordinal), "A row could not be added under a joined cell: " + Grid());
            surface.Command("undo"); Pump(150); SelectCell(); ClickMenu("TableSplitCell");
            Require(Grid() == plainGrid && Doc().ToJsonString().Contains("Topic"), "Split cell did not give the cells back: " + Grid());
            surface.Command("undo"); surface.Command("undo"); Pump(200); Require(Doc().ToJsonString() == plain, "Joining and splitting did not undo in two steps.");
            Cells(0, 5); ClickMenu("TableMergeCells"); Require(Grid().StartsWith("|3x2| ||", StringComparison.Ordinal), "Two whole rows did not join: " + Grid()); Shot("web-table-rows-joined.png");
            Require(window.SaveSession(session, false) && ScribDoc.TryParse(note.Document.Content, out var savedNote) && ScribDocTables.TryRead(savedNote!["content"]!.AsArray().First(n => ScribDoc.Text(n!["type"]) == "table")!.AsObject(), out _), "A note with whole rows joined was not saved as a note the app can read.");
            surface.Command("undo"); Pump(200); Require(Doc().ToJsonString() == plain, "Joining whole rows did not undo.");
            Pass("cells join and split from the menu, rows are added beside them, and a note with whole rows joined saves");

            // DevTools mouse input does not activate a native workspace after clipboard/menu
            // operations. Establish the same focus a real click provides before pointer capture.
            JsonObject Divider() => JsonNode.Parse(JsonNode.Parse(Js("JSON.stringify((()=>{const c=document.querySelector('tr').children[0],r=c.getBoundingClientRect();return {x:r.right+1,y:r.top+12};})())"))!.GetValue<string>())!.AsObject();
            void Mouse(string type, double x, double y, bool down) => Wait(core.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent", new JsonObject
            { ["type"] = type, ["x"] = x, ["y"] = y, ["button"] = type == "mouseMoved" ? "none" : "left", ["buttons"] = down ? 1 : 0, ["clickCount"] = type == "mouseMoved" ? 0 : 1 }.ToJsonString()));
            // Synthetic pointer input can miss while another app holds the foreground. A drag that
            // never started is retried; one that started must resize exactly.
            double beforeResize = 0, x = 0, y = 0;
            var started = false;
            for (var attempt = 0; attempt < 3 && !started; attempt++)
            {
                window.Activate(); surface.Focus(); Pump(180);
                SelectCell(); beforeResize = Widths()[0]!.GetValue<double>();
                var edge = Divider(); x = (double)edge["x"]!; y = (double)edge["y"]!;
                Mouse("mouseMoved", x, y, false); Mouse("mousePressed", x, y, true); Mouse("mouseMoved", x + 35, y, true); Pump(80);
                started = Js("document.body.classList.contains('table-resizing')") == "true";
                if (!started) { Mouse("mouseReleased", x + 35, y, false); Pump(120); }
            }
            Require(started, "The divider drag never started after three attempts.");
            Require(Widths()[0]!.GetValue<double>() == beforeResize, "Resize preview entered the saved document before release.");
            Mouse("mouseReleased", x + 35, y, false); Pump(180);
            Require(Math.Abs(Widths()[0]!.GetValue<double>() - beforeResize - 35) < 2, "Interior divider did not resize the adjacent columns: " + Widths().ToJsonString());
            surface.Command("undo"); Pump(150); Require(Math.Abs(Widths()[0]!.GetValue<double>() - beforeResize) < .1, "Resize did not undo as one step.");
            var cancelBaseline = Doc().ToJsonString(); var divider = Divider(); x = (double)divider["x"]!; y = (double)divider["y"]!;
            Mouse("mousePressed", x, y, true); Mouse("mouseMoved", x + 20, y, true); Key("Escape", "Escape", 27); Mouse("mouseReleased", x + 20, y, false);
            Require(Doc().ToJsonString() == cancelBaseline, "Escape persisted a cancelled resize.");
            Pass("real pointer divider resizing previews without editing, commits one undo step and cancels with Escape");

            Js("document.documentElement.style.setProperty('--note-zoom','1.5')"); Pump(150);
            var visibleWidth = double.Parse(Js("document.querySelector('tr').children[0].getBoundingClientRect().width / 1.5"), System.Globalization.CultureInfo.InvariantCulture);
            divider = Divider(); x = (double)divider["x"]!; y = (double)divider["y"]!;
            Mouse("mousePressed", x, y, true); Mouse("mouseMoved", x + 30, y, true); Mouse("mouseReleased", x + 30, y, false); Pump(150);
            Require(Math.Abs(Widths()[0]!.GetValue<double>() - visibleWidth - 20) < 2, "Resizing a viewport-fitted table at 150% zoom jumped or used unscaled pointer distances.");
            surface.Command("undo"); Pump(100);
            Js("document.documentElement.style.setProperty('--note-zoom','1')"); Pump(120);
            Require(Doc().ToJsonString() == cancelBaseline, "Undoing zoomed resizing did not restore the original table.");
            Pass("resizing a fitted table at 150% zoom uses visible widths and scaled pointer distances");

            SelectCell(); ClickMenu("InsertAnotherTable");
            var picker = (Popup)editor.FindName("TableSizePickerPopup"); Require(picker.IsOpen, "Native picker did not open.");
            ((TableSizePicker)editor.FindName("TableSizePickerGrid")).Select(2, 2, animate: false);
            typeof(NoteEditorWindow).GetMethod("TableSizePicker_InsertRequested", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(editor, [null, EventArgs.Empty]); Pump(200);
            Require(Doc()["content"]!.AsArray().Count(n => (string?)n?["type"] == "table") == 2, "Picker did not insert another table after the current table.");
            Require(window.SaveSession(session, false) && note.Document.ContentFormat == ScribDoc.Format && note.Document.EditHistory.Any(h => h.Content == original), "Table migration save lost the original history.");
            Pass("native picker inserts after the active table; genuine edits migrate with original history");

            window.Topmost = true; window.Activate(); Pump(200);
            foreach (var theme in new[] { "Light", "Dark" })
            {
                LoadNativeControlResources(theme);
                typeof(NoteEditorWindow).GetMethod("PostWebEditorOptions", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(editor, null); Pump(250);
                CaptureScreen(window, $"web-tables-{theme}.png");
            }
            window.Topmost = false;
            var motionBaseline = Doc().ToJsonString();
            foreach (var motion in new[] { MotionPreference.Reduced, MotionPreference.Off, MotionPreference.Full })
            { MotionPolicy.Configure(motion, false); Pump(100); Require(Doc().ToJsonString() == motionBaseline, "Changing motion settings modified table content."); }
            var saved = note.Document.Content;
            window.FocusDocument(session.Key); Pump(100);
            Require(ScribDoc.TryParse(saved, out var parsed) && ScribDocFlowBuilder.Build(parsed!).Blocks.OfType<Table>().Count() == 2, "Saved table note is not valid in native readers.");
            Pass("light/dark presentation and native reader roundtrip");
            Require(WindowCloseCascade.TryCloseOwnedWindows(dashboard), "Could not close the saved workspace."); Pump(150);
            service.OpenNote(note);
            var reopenedSession = service.Window!.Sessions.Single(s => s.Key.Id == note.Document.Id);
            var reopened = (NoteEditorWindow)reopenedSession.Editor;
            clock.Restart(); while (!reopened.WebEditorDocumentReady && clock.ElapsedMilliseconds < 15000) Pump(25);
            Require(reopened.WebEditorDocumentReady && service.Window.SaveSession(reopenedSession, false) && note.Document.Content == saved,
                "Reopening a saved table changed its content or failed to load.");
            Pass("saved tables reopen in the real workspace without another migration or content change");
            var performanceBlocks = new List<JsonNode> { parsed!["content"]![0]!.DeepClone() };
            performanceBlocks.AddRange(Enumerable.Range(0, 5000).Select(_ => (JsonNode)ScribDoc.Paragraph(string.Concat(Enumerable.Repeat("Study material. ", 8)))));
            var large = vm.AddNoteFromDocument(new NoteDocument { Title = "Large table note", ContentFormat = ScribDoc.Format, Content = ScribDoc.Serialize(ScribDoc.Doc(performanceBlocks.ToArray())) });
            service.OpenNote(large);
            var perfSession = service.Window!.Sessions.Single(s => s.Key.Id == large.Document.Id);
            var perfEditor = (NoteEditorWindow)perfSession.Editor;
            clock.Restart(); while (!perfEditor.WebEditorDocumentReady && clock.ElapsedMilliseconds < 15000) Pump(25);
            Require(perfEditor.WebEditorDocumentReady, "Large note did not open.");
            var perfCore = perfEditor.WebEditor!.Core!;
            string PerfJs(string script) => Wait(perfCore.ExecuteScriptAsync(script));
            perfEditor.WebEditor.Focus(); Pump(600);
            PerfJs("scriblucent.editor().commands.setTextSelection(4); scriblucent.perf.start()");
            for (var i = 0; i < 20; i++)
            {
                Wait(perfCore.CallDevToolsProtocolMethodAsync("Input.insertText", "{\"text\":\"x\"}")); Pump(25);
            }
            Pump(250);
            var typing = PerfJs("JSON.stringify(scriblucent.perf.stop())");
            PerfJs("scriblucent.perf.start()");
            for (var i = 0; i < 16; i++)
            {
                Wait(perfCore.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent", "{\"type\":\"mouseWheel\",\"x\":350,\"y\":250,\"deltaX\":0,\"deltaY\":120}")); Pump(40);
            }
            Pump(250);
            var scrolling = PerfJs("JSON.stringify(scriblucent.perf.stop())");
            File.WriteAllText(Path.Combine(_output, "web-table-performance.json"), new JsonObject
            {
                ["characters"] = ScribDocText.Plain(ScribDoc.Parse(large.Document.Content)).Length,
                ["typing"] = JsonNode.Parse(JsonNode.Parse(typing)!.GetValue<string>()),
                ["scrolling"] = JsonNode.Parse(JsonNode.Parse(scrolling)!.GetValue<string>())
            }.ToJsonString());
            foreach (var (name, data) in new[] { ("typing", typing), ("scrolling", scrolling) })
            {
                var report = JsonNode.Parse(JsonNode.Parse(data)!.GetValue<string>())!;
                Console.WriteLine($"600k note {name}: {report["longTasks"]!.AsArray().Count} long tasks, {report["frames"]!.AsArray().Count} frames");
            }
            Require(service.Window.SaveSession(perfSession, false), "Large note did not save.");
            Pass("large-note typing inside a table and real wheel scrolling measured");
        }
        finally
        {
            RespondToWorkspaceDialogs(ModernDialogResult.Primary, ModernDialogResult.Primary, ModernDialogResult.Primary);
            WindowCloseCascade.TryCloseOwnedWindows(dashboard); dashboard.Close(); Pump(100);
            File.WriteAllLines(Path.Combine(_output, "web-editor-tables.txt"), checks);
        }
    }
}
