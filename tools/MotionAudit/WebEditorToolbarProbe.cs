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
        var settings = new AppSettings { EnableAutoSave = false, EnableAiFeatures = false, EnableSpellCheck = false, UseWebEditor = true, IsEditorFontPanelOpen = true };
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
