using System.IO;
using System.Reflection;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Interop;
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
    /// The web editor driven through the real WPF toolbar and real page input: formatting
    /// buttons and their state, font and size, colour, highlight, clear formatting, keyboard
    /// formatting, undo state, the counter, AI text, the context menu's Copy, Ctrl+V and Ctrl+S,
    /// and the text export.
    /// </summary>
    private static void ProbeWebEditorToolbar()
    {
        var settings = new AppSettings { EnableAutoSave = false, EnableAiFeatures = false, EnableSpellCheck = false, IsEditorFontPanelOpen = true };
        typeof(AppSettingsService).GetField("_cachedSettings", BindingFlags.Static | BindingFlags.NonPublic)!.SetValue(null, settings);
        LoadNativeControlResources("Light"); LocalizationService.SetCulture("en");
        MotionPolicy.Configure(MotionPreference.Full, false);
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
        var checks = new List<string>();
        void Pass(string text) { checks.Add("PASS " + text); Console.WriteLine("PASS " + text); }
        var note = vm.AddNoteFromDocument(new NoteDocument { Title = "Toolbar", Content = "First words here\nSecond line" });
        try
        {
            service.OpenNote(note);
            var window = service.Window!;
            window.ShowInTaskbar = false;
            var session = window.Sessions.Single(s => s.Key.Id == note.Document.Id);
            var editor = (NoteEditorWindow)session.Editor;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            while (editor.WebEditor is not { IsReady: true, Mirror: not null } && clock.ElapsedMilliseconds < 15000) Pump(25);
            Require(editor.WebEditor is { IsReady: true, Mirror: not null },
                $"The web editor did not become ready: surface {(editor.WebEditor is null ? "missing" : "present")}, ready {editor.WebEditor?.IsReady}.");
            var surface = editor.WebEditor!;
            var core = surface.Core!;
            Pump(300);
            T Field<T>(string name) => (T)typeof(NoteEditorWindow).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(editor)!;
            object? Call(string name, params object?[] args) => typeof(NoteEditorWindow).GetMethod(name, BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(editor, args);
            string Js(string script) => Wait(core.ExecuteScriptAsync(script));
            JsonObject Doc() => (JsonObject)JsonNode.Parse(JsonNode.Parse(Js("JSON.stringify(scriblucent.editor().getJSON())"))!.GetValue<string>())!;
            void Key(string key, string code, int vk, int modifiers = 0)
            {
                Wait(core.CallDevToolsProtocolMethodAsync("Input.dispatchKeyEvent", $"{{\"type\":\"rawKeyDown\",\"modifiers\":{modifiers},\"key\":\"{key}\",\"code\":\"{code}\",\"windowsVirtualKeyCode\":{vk}}}"));
                Wait(core.CallDevToolsProtocolMethodAsync("Input.dispatchKeyEvent", $"{{\"type\":\"keyUp\",\"modifiers\":{modifiers},\"key\":\"{key}\",\"code\":\"{code}\",\"windowsVirtualKeyCode\":{vk}}}"));
            }
            void Click(Button button) { button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)); Pump(200); }
            void SelectFirstWord() { Js("scriblucent.editor().commands.setTextSelection({from: 1, to: 6})"); Pump(150); }
            JsonArray? FirstMarks() => Doc()["content"]![0]!["content"]![0]!["marks"] as JsonArray;
            bool HasMark(string type) => FirstMarks()?.Any(mark => (string?)mark!["type"] == type) == true;
            string? TextStyle(string attribute) => FirstMarks()?.FirstOrDefault(mark => (string?)mark!["type"] == "textStyle")?["attrs"]?[attribute]?.ToString();

            surface.Focus(); Pump(200);
            SelectFirstWord();
            var bold = (Button)editor.FindName("BoldButton");
            Click(bold);
            Require(HasMark("bold"), "The Bold button did not reach the page.");
            Require(bold.BorderThickness.Left > 0, "The Bold button does not show its active state.");
            Click((Button)editor.FindName("ItalicButton"));
            Require(HasMark("italic"), "The Italic button did not reach the page.");
            Pass("bold and italic buttons format the selection and show their state");

            var fontBox = (ComboBox)editor.FindName("FontFamilyBox");
            var georgia = fontBox.Items.OfType<ComboBoxItem>().First(item => item.Content?.ToString() == "Georgia");
            fontBox.SelectedItem = georgia; Pump(200);
            Require(TextStyle("fontFamily") == "Georgia", $"The font box did not set the font: {TextStyle("fontFamily")}.");
            Call("BumpEditorFontSize", 1); Pump(200);
            Require(TextStyle("fontSize") == "16px", $"Growing the font did not step to 16: {TextStyle("fontSize")}.");
            Pass("font family and Word-size steps");

            Call("ApplySelectionColor", TextElement.ForegroundProperty, (Color?)Colors.Red); Pump(200);
            Require(TextStyle("color") == "#FF0000", $"Text colour was not applied: {TextStyle("color")}.");
            Call("ApplySelectionColor", TextElement.BackgroundProperty, (Color?)Color.FromRgb(255, 235, 59)); Pump(200);
            var highlight = FirstMarks()!.First(mark => (string?)mark!["type"] == "highlight")!["attrs"]!["color"]!.ToString();
            Require(highlight.StartsWith("rgba(255, 235, 59, 0.43", StringComparison.Ordinal), $"Highlight lost its theme translucency: {highlight}.");
            Pass("text colour and translucent highlight");

            Require(((FrameworkElement)editor.FindName("ClearFormattingSlot")).IsEnabled, "The clear-formatting slot did not appear for formatted text.");
            Call("ClearFormattingButton_Click", null, new RoutedEventArgs()); Pump(200);
            Require(FirstMarks() is null || FirstMarks()!.Count == 0, "Clear formatting left marks behind.");
            Pass("clear formatting");

            Key("e", "KeyE", 69, modifiers: 2); Pump(200);
            Require((string?)Doc()["content"]![0]!["attrs"]?["textAlign"] == "center", "Ctrl+E did not center the paragraph.");
            Require(((Button)editor.FindName("UndoButton")).IsEnabled, "Undo is not enabled after edits.");
            Pass("Ctrl+E alignment and undo state");

            Pump(400);
            var counter = ((TextBlock)editor.FindName("CounterText")).Text;
            Require(counter.Contains("Words: 5", StringComparison.Ordinal) && counter.Contains("Lines: 2", StringComparison.Ordinal),
                $"Counter is wrong: {counter}. Document: {Doc().ToJsonString()}");
            var aiText = (string)Call("GetEditorAiText")!;
            Require(aiText == "First words here\nSecond line", $"AI text is wrong: '{aiText}'.");
            var export = (string)Call("GetContentTextForFileExport")!;
            Require(export == "First words here\r\nSecond line", $"Text export is wrong: '{export}'.");
            Pass("counter, AI text and text export");

            // Right-click opens the WPF menu; its Copy puts text and HTML on the clipboard.
            SelectFirstWord();
            Wait(core.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent", "{\"type\":\"mousePressed\",\"x\":60,\"y\":24,\"button\":\"right\",\"clickCount\":1}"));
            Wait(core.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent", "{\"type\":\"mouseReleased\",\"x\":60,\"y\":24,\"button\":\"right\",\"clickCount\":1}"));
            Pump(500);
            var menu = PresentationSource.CurrentSources.OfType<HwndSource>().Select(source => source.RootVisual).OfType<DependencyObject>()
                .SelectMany(ControlTree).OfType<ContextMenu>().FirstOrDefault(m => m.IsOpen);
            Require(menu is not null, "Right-click did not open the editor's context menu.");
            var copy = menu!.Items.OfType<MenuItem>().First(item => (string)item.Header == LocalizationService.GetString("Copy"));
            Require(copy.IsEnabled, "Copy is disabled with a selection.");
            Clipboard.Clear();
            copy.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)); menu.IsOpen = false; Pump(400);
            Require(Clipboard.GetText() == "First" && Clipboard.ContainsData(DataFormats.Html), $"Menu Copy did not place text and HTML: '{Clipboard.GetText()}'.");
            Pass("context menu Copy writes text and HTML");

            Js("scriblucent.editor().commands.setTextSelection(scriblucent.editor().state.doc.content.size - 1)");
            Clipboard.SetText(" pasted");
            Key("v", "KeyV", 86, modifiers: 2); Pump(400);
            Require(Js("scriblucent.editor().state.doc.textContent").Contains("Second line pasted", StringComparison.Ordinal), "Ctrl+V did not paste through the app's paste rules.");
            Pass("Ctrl+V pastes through the app");

            // Line spacing from the box: with no selection, the whole note, in WPF's own line.
            Js("scriblucent.editor().commands.setTextSelection(3)"); Pump(150);
            var spacingBox = (ComboBox)editor.FindName("LineSpacingBox");
            spacingBox.SelectedItem = spacingBox.Items.OfType<ComboBoxItem>().First(item => (string)item.Content == "1.5"); Pump(300);
            var spacings = Doc()["content"]!.AsArray().Select(block => block!["attrs"]?["lineHeight"]?.GetValue<double>()).ToList();
            Require(spacings.All(value => value == 1.5), $"Whole-note spacing did not reach every paragraph: {string.Join(",", spacings)}.");
            var expectedLine = 1.5 * ((double)typeof(NoteEditorWindow).GetField("_editorFontSize", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(editor)!) * ((System.Windows.Media.FontFamily)typeof(NoteEditorWindow).GetField("_editorFontFamily", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(editor)!).LineSpacing;
            var renderedLine = double.Parse(Js("parseFloat(getComputedStyle(document.querySelector('.note-surface p')).lineHeight)"), System.Globalization.CultureInfo.InvariantCulture);
            Require(Math.Abs(renderedLine - expectedLine) < 0.05, $"1.5 spacing renders {renderedLine:0.###}px, WPF lays it out at {expectedLine:0.###}px.");
            Key("Enter", "Enter", 13); Pump(200);
            Require(Doc()["content"]![1]!["attrs"]?["lineHeight"]?.GetValue<double>() == 1.5, "A new paragraph did not keep the note's spacing.");
            Key("z", "KeyZ", 90, modifiers: 2); Pump(200);
            Call("FlushWebEditor");
            typeof(NoteEditorWindow).GetField("_lineSpacingMultiplier", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(editor, 1.0);
            Call("SyncWebLineSpacing", Doc());
            Require(Field<double>("_lineSpacingMultiplier") == 1.5 && (string)((ComboBoxItem)spacingBox.SelectedItem).Content == "1.5",
                $"The note's spacing was not read back: {Field<double>("_lineSpacingMultiplier")} from {surface.Mirror?.Content[..Math.Min(300, surface.Mirror.Content.Length)]}");
            Pass("line spacing for the whole note, matching WPF's line, kept by new paragraphs and read back");

            SelectFirstWord();
            spacingBox.SelectedItem = spacingBox.Items.OfType<ComboBoxItem>().First(item => (string)item.Content == "2.0"); Pump(300);
            Call("PostWebEditorOptions"); Pump(200);
            var selectedSpacings = Doc()["content"]!.AsArray().Select(block => block!["attrs"]?["lineHeight"]?.GetValue<double>()).ToList();
            Require(selectedSpacings[0] == 2 && selectedSpacings.Skip(1).All(value => value == 1.5),
                $"Spacing for a selection reached other paragraphs: {string.Join(",", selectedSpacings)}.");
            Require(Field<double>("_lineSpacingMultiplier") == 1.5 && Js("getComputedStyle(document.documentElement).getPropertyValue('--lh').trim()") == "\"1.5\"",
                $"Spacing for a selection changed the note's own spacing: field {Field<double>("_lineSpacingMultiplier")}, page {Js("getComputedStyle(document.documentElement).getPropertyValue('--lh').trim()")}, state empty {Field<System.Text.Json.Nodes.JsonObject?>("_webToolbarState")?["empty"]}.");
            Key("z", "KeyZ", 90, modifiers: 2); Pump(200);
            Pass("line spacing for a selection stays on the selected paragraphs");

            // A tab advances as far as in the old editor: one WPF tab stop for the note's font.
            var wpfTab = new RichTextBox { FontFamily = ((System.Windows.Media.FontFamily)typeof(NoteEditorWindow).GetField("_editorFontFamily", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(editor)!), FontSize = ((double)typeof(NoteEditorWindow).GetField("_editorFontSize", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(editor)!) };
            var tabParagraph = new System.Windows.Documents.Paragraph(new System.Windows.Documents.Run("\tX")) { Margin = new Thickness(0) };
            wpfTab.Document = new System.Windows.Documents.FlowDocument(tabParagraph) { PagePadding = new Thickness(0) };
            wpfTab.Measure(new Size(600, 200)); wpfTab.Arrange(new Rect(0, 0, 600, 200)); wpfTab.UpdateLayout();
            var wpfAdvance = tabParagraph.ContentStart.GetPositionAtOffset(2)!.GetCharacterRect(LogicalDirection.Forward).Left
                - tabParagraph.ContentStart.GetPositionAtOffset(1)!.GetCharacterRect(LogicalDirection.Forward).Left;
            var pageAdvance = double.Parse(Js("""
                (() => {
                  const surface = document.createElement('div');
                  surface.className = 'note-surface';
                  surface.style.cssText = 'position:absolute;visibility:hidden;left:0;top:0;width:600px';
                  const p = document.createElement('p');
                  p.textContent = '\tX';
                  surface.appendChild(p);
                  document.body.appendChild(surface);
                  const range = document.createRange();
                  range.setStart(p.firstChild, 1); range.setEnd(p.firstChild, 2);
                  const x = range.getBoundingClientRect().left - p.getBoundingClientRect().left;
                  surface.remove();
                  return x;
                })()
                """), System.Globalization.CultureInfo.InvariantCulture);
            Console.WriteLine($"tab advance: WPF {wpfAdvance:0.##} DIP, page {pageAdvance:0.##} px");
            Require(Math.Abs(pageAdvance - wpfAdvance) < 1, $"A tab advances {pageAdvance:0.##}px in the page and {wpfAdvance:0.##} DIP in the old editor.");
            Pass("tab width matches the old editor");

            // Tab: at the caret, tab characters; over whole paragraphs, a block indent that the
            // indent size rescales by level.
            Js("scriblucent.editor().commands.setTextSelection(1)"); Pump(100);
            Key("Tab", "Tab", 9); Pump(150);
            Require(Js("scriblucent.editor().state.doc.firstChild.textContent").Trim('"').StartsWith("\\t", StringComparison.Ordinal), "Tab at the caret did not insert a tab.");
            Key("Tab", "Tab", 9, modifiers: 8); Pump(150);
            Require(!Js("scriblucent.editor().state.doc.firstChild.textContent").Contains("\\t", StringComparison.Ordinal), "Shift+Tab did not remove the tab.");
            Js("scriblucent.editor().commands.selectAll()"); Pump(100);
            Key("Tab", "Tab", 9); Pump(150);
            var indentBox = (ComboBox)editor.FindName("IndentSizeBox");
            var indentStep = double.Parse(((ComboBoxItem)indentBox.SelectedItem).Tag.ToString()!, System.Globalization.CultureInfo.InvariantCulture);
            Require(Doc()["content"]!.AsArray().All(block => block!["attrs"]?["indent"]?.GetValue<double>() == indentStep), $"Tab over whole paragraphs did not indent them: {Doc().ToJsonString()}");
            indentBox.SelectedItem = indentBox.Items.OfType<ComboBoxItem>().First(item => Convert.ToDouble(item.Tag, System.Globalization.CultureInfo.InvariantCulture) != indentStep); Pump(300);
            var newStep = double.Parse(((ComboBoxItem)indentBox.SelectedItem).Tag.ToString()!, System.Globalization.CultureInfo.InvariantCulture);
            Require(Doc()["content"]![0]!["attrs"]?["indent"]?.GetValue<double>() == newStep, $"A new indent size did not keep the level: {Doc()["content"]![0]!["attrs"]?["indent"]} for {newStep}.");
            Key("Tab", "Tab", 9, modifiers: 8); Pump(150);
            Require(Doc()["content"]![0]!["attrs"]?["indent"] is null, "Shift+Tab over whole paragraphs did not outdent.");
            Pass("Tab and Shift+Tab, block indent and indent-size rescale");

            Key("s", "KeyS", 83, modifiers: 2); Pump(600);
            Require(!session.Editor.WorkspaceDirty && ScribDocText.Plain(ScribDoc.Parse(note.Document.Content)).Contains("pasted", StringComparison.Ordinal),
                "Ctrl+S in the page did not save the note.");
            Pass("Ctrl+S saves from inside the page");
        }
        catch (Exception error)
        {
            Console.WriteLine("FAIL " + error.Message);
            throw;
        }
        finally
        {
            // A failed check can leave the note edited: leave it without saving.
            RespondToWorkspaceDialogs(ModernDialogResult.Primary, ModernDialogResult.Primary, ModernDialogResult.Primary);
            WindowCloseCascade.TryCloseOwnedWindows(dashboard);
            dashboard.Close(); Pump(100);
            File.WriteAllLines(Path.Combine(_output, "web-editor-toolbar.txt"), checks);
        }
    }
}
