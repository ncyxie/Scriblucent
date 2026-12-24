using System.IO;
using System.Reflection;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media;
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
    /// <summary>
    /// Lists in the web editor through the real WPF toolbar and real page input: the bullet,
    /// number and checklist buttons and style menu, Tab and Backspace levels, Enter, typed list
    /// starts, the checkbox glyph, moving items, restart/continue numbering, and the marker
    /// placement measured on screen against the legacy document's read-only list layout.
    /// </summary>
    private static void ProbeWebEditorLists()
    {
        var settings = new AppSettings { EnableAiFeatures = false, EnableSpellCheck = false, IsEditorFontPanelOpen = true, AutoFormatLists = true };
        typeof(AppSettingsService).GetField("_cachedSettings", BindingFlags.Static | BindingFlags.NonPublic)!.SetValue(null, settings);
        LoadNativeControlResources("Light"); LocalizationService.SetCulture("en");
        MotionPolicy.Configure(MotionPreference.Full, false);
        var checks = new List<string>();
        void Pass(string text) { checks.Add("PASS " + text); Console.WriteLine("PASS " + text); }
        try
        {
            ProbeListMarkersOnScreen(Pass);
            ProbeListEditing(settings, Pass);
        }
        catch (Exception error)
        {
            Console.WriteLine("FAIL " + error.Message);
            throw;
        }
        finally
        {
            File.WriteAllLines(Path.Combine(_output, "web-editor-lists.txt"), checks);
        }
    }

    private static void ProbeListEditing(AppSettings settings, Action<string> pass)
    {
        var store = Path.Combine(_output, "store");
        Directory.CreateDirectory(store);
        var vm = new MainViewModel(settings, loadPersistedContent: false, applyThemeAndCulture: false) { PersistenceDirectoryOverride = store };
        Require(vm.TrySaveNotes(), "Could not initialize the isolated note store.");
        vm.EnsureEditorStoreLoaded(EditorDocumentKind.Note);
        var startup = System.Diagnostics.Stopwatch.StartNew();
        while (!vm.IsNotesDashboardReady && startup.ElapsedMilliseconds < 5000) Pump(25);
        var dashboard = new Window { DataContext = vm, Content = new TextBlock { Text = "Dashboard" }, Width = 800, Height = 600, ShowActivated = false, ShowInTaskbar = false };
        _app.MainWindow = dashboard;
        dashboard.Show(); Pump(50);
        var service = new EditorWorkspaceService(dashboard, vm);
        var note = vm.AddNoteFromDocument(new NoteDocument { Title = "Lists", Content = "one\ntwo\nthree" });
        try
        {
            service.OpenNote(note);
            var window = service.Window!;
            window.ShowInTaskbar = false;
            var session = window.Sessions.Single(s => s.Key.Id == note.Document.Id);
            var editor = (NoteEditorWindow)session.Editor;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            while (editor.WebEditor is not { IsReady: true, Mirror: not null } && clock.ElapsedMilliseconds < 15000) Pump(25);
            Require(editor.WebEditor is { IsReady: true, Mirror: not null }, "The web editor did not become ready.");
            var core = editor.WebEditor!.Core!;
            Pump(300);
            string Js(string script) => Wait(core.ExecuteScriptAsync(script));
            JsonObject Doc() => (JsonObject)JsonNode.Parse(JsonNode.Parse(Js("JSON.stringify(scriblucent.editor().getJSON())"))!.GetValue<string>())!;
            string Shape() => string.Join(",", Doc()["content"]!.AsArray().Select(block => (string)block!["type"]!));
            void Key(string key, string code, int vk, int modifiers = 0, string? text = null)
            {
                var textPart = text is null ? "" : $",\"text\":\"{text}\"";
                Wait(core.CallDevToolsProtocolMethodAsync("Input.dispatchKeyEvent", $"{{\"type\":\"{(text is null ? "rawKeyDown" : "keyDown")}\",\"modifiers\":{modifiers},\"key\":\"{key}\",\"code\":\"{code}\",\"windowsVirtualKeyCode\":{vk}{textPart}}}"));
                Wait(core.CallDevToolsProtocolMethodAsync("Input.dispatchKeyEvent", $"{{\"type\":\"keyUp\",\"modifiers\":{modifiers},\"key\":\"{key}\",\"code\":\"{code}\",\"windowsVirtualKeyCode\":{vk}}}"));
                Pump(120);
            }
            void Click(ButtonBase button) { button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)); Pump(250); }
            void ClickMenu(MenuItem item) { item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)); Pump(250); }
            void Caret(string text, int offset = 0) =>
                Js($"(() => {{ const e = scriblucent.editor(); let at = -1; e.state.doc.descendants((n, p) => {{ if (at < 0 && n.isTextblock && n.textContent === '{text}') at = p + 1; return at < 0; }}); e.commands.focus(); e.commands.setTextSelection(at + {offset}); }})()");
            T Find<T>(string name) where T : class => (T)editor.FindName(name);
            editor.WebEditor.Focus(); Pump(200);

            Js("scriblucent.editor().commands.selectAll()"); Pump(150);
            Click(Find<Button>("BulletListButton"));
            Require(Shape() == "bulletList", $"The bullet button did not make a list: {Shape()}.");
            Require(EditorChromeContext.GetIsActive(Find<Button>("BulletListButton")), "The bullet button does not show its active state.");
            Click(Find<Button>("BulletListButton"));
            Require(Shape() == "paragraph,paragraph,paragraph", $"The bullet button did not toggle the list off: {Shape()}.");
            pass("the bullet button toggles a list on and off and shows its state");

            Js("scriblucent.editor().commands.selectAll()"); Pump(150);
            Click(Find<Button>("NumberedListButton"));
            ClickMenu(Find<MenuItem>("ListNumberLowerLatinMenuItem"));
            var ordered = Doc()["content"]![0]!;
            Require((string)ordered["type"]! == "orderedList" && (string?)ordered["attrs"]?["listStyle"] == "lowerAlpha",
                $"The numbering style menu did not apply letters: {ordered.ToJsonString()}.");
            pass("the numbered button and its style menu");

            Caret("two");
            Key("Tab", "Tab", 9);
            var nested = Doc()["content"]![0]!["content"]![0]!["content"]![1];
            Require((string?)nested?["type"] == "orderedList", $"Tab at the item start did not nest it: {Doc().ToJsonString()}.");
            Require((string?)nested?["attrs"]?["listStyle"] == "lowerAlpha", "An explicit style was not kept for the nested list.");
            Caret("two");
            Key("Backspace", "Backspace", 8);
            Require(Doc()["content"]![0]!["content"]!.AsArray().Count == 3, "Backspace at the item start did not move it back up.");
            pass("Tab nests at the text start and Backspace moves the item back");

            Caret("three", 5);
            Key("Enter", "Enter", 13);
            Key("Enter", "Enter", 13);
            Require(Shape() == "orderedList,paragraph", $"Enter on an empty item did not leave the list: {Shape()}.");
            Key("*", "Digit8", 56, modifiers: 8, text: "*");
            Key(" ", "Space", 32, text: " ");
            Require(Shape() == "orderedList,bulletList", $"Typing \"* \" did not start a list: {Shape()}.");
            Key("z", "KeyZ", 90, modifiers: 2);
            Require(Shape() == "orderedList,paragraph" && Js("scriblucent.editor().state.doc.lastChild.textContent") == "\"* \"",
                $"The first undo did not leave the typed text: {Shape()}.");
            pass("Enter leaves the list from an empty item; typed \"* \" starts a list and undoes to the text");

            Js("scriblucent.editor().commands.selectAll()"); Pump(150);
            Click(Find<Button>("ChecklistButton"));
            Require(Shape() == "taskList", $"The checklist button did not make a checklist: {Shape()}.");
            var box = JsonNode.Parse(JsonNode.Parse(Js("JSON.stringify(document.querySelector('.note-check').getBoundingClientRect())"))!.GetValue<string>())!;
            double bx = box["x"]!.GetValue<double>() + box["width"]!.GetValue<double>() / 3, by = box["y"]!.GetValue<double>() + box["height"]!.GetValue<double>() / 2;
            Wait(core.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent", $"{{\"type\":\"mousePressed\",\"x\":{bx.ToString(System.Globalization.CultureInfo.InvariantCulture)},\"y\":{by.ToString(System.Globalization.CultureInfo.InvariantCulture)},\"button\":\"left\",\"clickCount\":1}}"));
            Wait(core.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent", $"{{\"type\":\"mouseReleased\",\"x\":{bx.ToString(System.Globalization.CultureInfo.InvariantCulture)},\"y\":{by.ToString(System.Globalization.CultureInfo.InvariantCulture)},\"button\":\"left\",\"clickCount\":1}}"));
            Pump(250);
            Require(Doc()["content"]![0]!["content"]![0]!["attrs"]?["checked"]?.GetValue<bool>() == true, "Clicking the checkbox glyph did not tick it.");
            Require(Js("document.querySelector('.note-check').textContent").StartsWith("\"☑", StringComparison.Ordinal), "The ticked glyph is not shown.");
            pass("the checklist button and ticking with the checkbox glyph");

            Caret("one");
            Key("ArrowDown", "ArrowDown", 40, modifiers: 1 | 8);
            var moved = Doc()["content"]![0]!["content"]!.AsArray().Select(item => (string)item!["content"]![0]!["content"]![0]!["text"]!).ToList();
            Require(moved.Take(2).SequenceEqual(new[] { "two", "one" }), $"Alt+Shift+Down did not move the item: {string.Join(",", moved)}.");
            pass("Alt+Shift+Down moves an item");

            // Numbering: two numbered lists, the second continued from the first through the menu.
            Js("scriblucent.editor().commands.setContent({type:'doc',content:[{type:'paragraph',content:[{type:'text',text:'a'}]},{type:'paragraph',content:[{type:'text',text:'b'}]},{type:'paragraph',content:[{type:'text',text:'gap'}]},{type:'paragraph',content:[{type:'text',text:'c'}]}]})");
            Pump(150);
            Js("(() => { const e = scriblucent.editor(); e.commands.setTextSelection({ from: 1, to: 5 }); })()"); Pump(150);
            Click(Find<Button>("NumberedListButton"));
            Caret("c");
            Click(Find<Button>("NumberedListButton"));
            Pump(200);
            Require(Find<MenuItem>("ListContinueMenuItem").IsEnabled, "Continue numbering is not offered for a later list.");
            ClickMenu(Find<MenuItem>("ListContinueMenuItem"));
            var lists = Doc()["content"]!.AsArray().Where(block => (string)block!["type"]! == "orderedList").ToList();
            Require(lists.Count == 2 && lists[1]!["attrs"]?["start"]?.GetValue<int>() == 3, $"Continue numbering did not number on: {Doc().ToJsonString()}.");
            Caret("c");
            Pump(200);
            ClickMenu(Find<MenuItem>("ListRestartMenuItem"));
            lists = Doc()["content"]!.AsArray().Where(block => (string)block!["type"]! == "orderedList").ToList();
            Require(lists[1]!["attrs"]?["start"]?.GetValue<int>() is null or 1, "Restart did not number from 1.");
            pass("continue and restart numbering from the menu");

            // Saved straight after the last edit: Ctrl+S must wait for the page's latest document.
            Key("s", "KeyS", 83, modifiers: 2); Pump(600);
            var saved = ScribDocText.Plain(ScribDoc.Parse(note.Document.Content));
            // The numbered button keeps the letters chosen from its menu earlier, as before.
            Require(saved.Contains("a. a", StringComparison.Ordinal) && saved.Contains("b. b", StringComparison.Ordinal) && saved.Contains("a. c", StringComparison.Ordinal),
                $"The saved note lost its lists: {saved.Replace('\n', '/')}");
            pass("lists are saved");
        }
        finally
        {
            RespondToWorkspaceDialogs(ModernDialogResult.Primary, ModernDialogResult.Primary, ModernDialogResult.Primary);
            WindowCloseCascade.TryCloseOwnedWindows(dashboard);
            dashboard.Close(); Pump(100);
        }
    }

    /// <summary>
    /// The legacy list shape and the web editor's list, side by side in
    /// one window: for each style the marker's ink and the text's start are measured in the
    /// screen pixels of the first line, and must match within a pixel.
    /// </summary>
    private static void ProbeListMarkersOnScreen(Action<string> pass)
    {
        const double fontSize = 14;
        var family = new FontFamily("Calibri");
        var window = new Window { Width = 760, Height = 260, WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, Background = Brushes.White, Left = 40, Top = 40, Topmost = true };
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        var rich = new RichTextBox { FontFamily = family, FontSize = fontSize, BorderThickness = new Thickness(0), Background = Brushes.White, Foreground = Brushes.Black, Padding = new Thickness(0) };
        var surface = new WebEditorSurface();
        Grid.SetColumn(surface, 1);
        grid.Children.Add(rich); grid.Children.Add(surface);
        window.Content = grid;
        window.Show(); Pump(200);
        try
        {
            Wait(surface.InitializeAsync(Colors.White));
            foreach (var (style, label) in new[] { (TextMarkerStyle.Disc, "disc"), (TextMarkerStyle.Decimal, "decimal"), (TextMarkerStyle.None, "check") })
            {
                var listType = style == TextMarkerStyle.None ? "taskList" : style == TextMarkerStyle.Decimal ? "orderedList" : "bulletList";
                var itemType = style == TextMarkerStyle.None ? "taskItem" : "listItem";
                JsonNode Item(string text) => new JsonObject { ["type"] = itemType, ["content"] = new JsonArray(ScribDoc.Paragraph(text)) };
                var doc = ScribDoc.Doc([
                    new JsonObject { ["type"] = listType, ["attrs"] = new JsonObject { ["listStyle"] = style == TextMarkerStyle.None ? null : label }, ["content"] = new JsonArray(Item("Alpha"), Item("Beta")) },
                    ScribDoc.Paragraph("Gamma")]);
                // A fixed document fixture reproduces the old stored shape, without its editor engine.
                var legacyList = new System.Windows.Documents.List { MarkerStyle = style, Margin = new Thickness(0), Padding = new Thickness(48, 0, 0, 0) };
                foreach (var text in new[] { "Alpha", "Beta" })
                {
                    var paragraph = new Paragraph(new Run((style == TextMarkerStyle.None ? LegacyDocument.UncheckedPrefix : "") + text)) { Margin = new Thickness(0) };
                    if (style == TextMarkerStyle.None)
                        paragraph.TextIndent = -new FormattedText(LegacyDocument.UncheckedPrefix, System.Globalization.CultureInfo.CurrentUICulture,
                            FlowDirection.LeftToRight, new Typeface(family, FontStyles.Normal, FontWeights.Normal, FontStretches.Normal), fontSize,
                            Brushes.Black, VisualTreeHelper.GetDpi(rich).PixelsPerDip).WidthIncludingTrailingWhitespace;
                    legacyList.ListItems.Add(new ListItem(paragraph));
                }
                rich.Document = new FlowDocument(legacyList) { FontFamily = family, FontSize = fontSize, PagePadding = new Thickness(0) };
                rich.Document.Blocks.Add(new Paragraph(new Run("Gamma")) { Margin = new Thickness(0) });
                rich.IsReadOnly = true;
                Wait(surface.LoadAsync(doc, new JsonObject
                {
                    ["fontFamily"] = "Calibri", ["fontSize"] = fontSize, ["indentSize"] = 48, ["lineSpacing"] = family.LineSpacing, ["fullWidth"] = true,
                    ["theme"] = new JsonObject { ["padding-x"] = "0px", ["padding-y"] = "0px", ["background"] = "#FFFFFF", ["foreground"] = "#000000" },
                }));
                Pump(400);
                CaptureScreen(window, $"web-lists-{label}.png");
                var image = new System.Windows.Media.Imaging.BitmapImage(new Uri(Path.Combine(_output, $"web-lists-{label}.png")));
                var half = image.PixelWidth / 2;
                var old = LinesInk(image, 0, half);
                var web = LinesInk(image, half, image.PixelWidth);
                // Relative to the plain paragraph under the list, which starts at each editor's text column.
                int oldText = old[0].TextLeft - old[2].MarkerLeft, webText = web[0].TextLeft - web[2].MarkerLeft;
                int oldMarker = old[0].MarkerLeft - old[2].MarkerLeft, webMarker = web[0].MarkerLeft - web[2].MarkerLeft;
                int oldMarkerEnd = old[0].MarkerRight - old[2].MarkerLeft, webMarkerEnd = web[0].MarkerRight - web[2].MarkerLeft;
                Console.WriteLine($"{label}: old marker {oldMarker}..{oldMarkerEnd}, text {oldText}; web marker {webMarker}..{webMarkerEnd}, text {webText}");
                Require(Math.Abs(oldText - webText) <= 1 && Math.Abs(oldMarker - webMarker) <= 1 && Math.Abs(oldMarkerEnd - webMarkerEnd) <= 1,
                    $"The {label} marker or text is placed differently from the old editor: old marker {oldMarker}..{oldMarkerEnd} text {oldText}, web marker {webMarker}..{webMarkerEnd} text {webText}.");
            }
            pass("bullet, number and checkbox markers sit where the old editor drew them (within a pixel)");
        }
        finally { window.Close(); Pump(50); }
    }

    private readonly record struct LineInk(int MarkerLeft, int MarkerRight, int TextLeft);

    /// <summary>Each line of ink in a column range: its first group of ink columns (a marker)
    /// and the start of the next group after a gap of 3 pixels or more (the text).</summary>
    private static List<LineInk> LinesInk(System.Windows.Media.Imaging.BitmapSource image, int left, int right)
    {
        var width = image.PixelWidth;
        var height = image.PixelHeight;
        var pixels = new byte[width * height * 4];
        new System.Windows.Media.Imaging.FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0).CopyPixels(pixels, width * 4, 0);
        bool Ink(int x, int y) { var i = (y * width + x) * 4; return pixels[i] + pixels[i + 1] + pixels[i + 2] < 3 * 150; }
        bool RowInk(int y) => Enumerable.Range(left, right - left).Any(x => Ink(x, y));
        var lines = new List<LineInk>();
        for (var y = 0; y < height; y++)
        {
            if (!RowInk(y)) continue;
            var top = y;
            while (y < height && RowInk(y)) y++;
            var bottom = y;
            var columns = Enumerable.Range(left, right - left).Where(x => Enumerable.Range(top, bottom - top).Any(row => Ink(x, row))).ToList();
            var markerRight = columns[0];
            var i = 1;
            while (i < columns.Count && columns[i] - columns[i - 1] < 3) markerRight = columns[i++];
            lines.Add(new LineInk(columns[0], markerRight, i < columns.Count ? columns[i] : markerRight));
        }
        return lines;
    }
}
