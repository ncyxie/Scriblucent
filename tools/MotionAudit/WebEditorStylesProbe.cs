using System.IO;
using System.Reflection;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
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
    /// Named styles in the web editor: the Style box, typed Markdown (## , > , **bold**), the /
    /// menu, the divider button and pasted HTML headings, quotes, code and rules; saving, the
    /// plain text and the print document keep all of them. A capture shows each style.
    /// </summary>
    private static void ProbeWebEditorStyles()
    {
        var settings = new AppSettings { EnableAutoSave = false, EnableAiFeatures = false, EnableSpellCheck = false, UseWebEditor = true, IsEditorFontPanelOpen = true, MarkdownShortcuts = true };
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
        var note = vm.AddNoteFromDocument(new NoteDocument { Title = "Styles", Content = "Title\nbody" });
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
            string Shape() => JsonNode.Parse(Js("scriblucent.editor().state.doc.content.content.map(n => n.type.name === 'heading' ? 'h' + n.attrs.level : n.type.name).join(',')"))!.GetValue<string>();
            void Key(string key, string code, int vk, int modifiers = 0)
            {
                Wait(core.CallDevToolsProtocolMethodAsync("Input.dispatchKeyEvent", $"{{\"type\":\"rawKeyDown\",\"modifiers\":{modifiers},\"key\":\"{key}\",\"code\":\"{code}\",\"windowsVirtualKeyCode\":{vk}}}"));
                Wait(core.CallDevToolsProtocolMethodAsync("Input.dispatchKeyEvent", $"{{\"type\":\"keyUp\",\"modifiers\":{modifiers},\"key\":\"{key}\",\"code\":\"{code}\",\"windowsVirtualKeyCode\":{vk}}}"));
                Pump(150);
            }
            void Type(string text)
            {
                foreach (var c in text)
                {
                    var s = JsonValue.Create(c.ToString())!.ToJsonString();
                    Wait(core.CallDevToolsProtocolMethodAsync("Input.dispatchKeyEvent", $"{{\"type\":\"keyDown\",\"key\":{s},\"text\":{s}}}"));
                    Wait(core.CallDevToolsProtocolMethodAsync("Input.dispatchKeyEvent", $"{{\"type\":\"keyUp\",\"key\":{s}}}"));
                    Pump(20);
                }
                Pump(200);
            }
            void End() { Js("(() => { const e = scriblucent.editor(); e.commands.focus(); e.commands.setTextSelection(e.state.doc.content.size - 1); })()"); Pump(150); }
            editor.WebEditor.Focus(); Pump(150);

            Js("scriblucent.editor().commands.setTextSelection(2)"); Pump(300);
            var styleBox = (ComboBox)editor.FindName("StyleBox");
            Require(((FrameworkElement)editor.FindName("StyleToolsGroup")).Visibility == Visibility.Visible, "The Style box is not shown for the web editor.");
            Require((string?)(styleBox.SelectedItem as ComboBoxItem)?.Tag == "paragraph", "The Style box does not show Normal for a paragraph.");
            styleBox.SelectedItem = styleBox.Items.OfType<ComboBoxItem>().First(item => (string)item.Tag == "heading1"); Pump(300);
            Require(Shape() == "h1,paragraph", $"The Style box did not make a heading: {Shape()}.");
            pass("the Style box makes a heading and shows the selection's style");

            End();
            Key("Enter", "Enter", 13);
            Type("## Section");
            Key("Enter", "Enter", 13);
            Type("> said **this**");
            Require(Shape() == "h1,paragraph,h2,blockquote", $"Typed Markdown did not make a heading and a quote: {Shape()}.");
            var bold = Js("JSON.stringify(scriblucent.editor().state.doc.lastChild.firstChild.lastChild.marks.map(m => m.type.name))");
            Require(bold.Contains("bold", StringComparison.Ordinal), $"**this** did not become bold: {bold}.");
            Key("z", "KeyZ", 90, modifiers: 2);
            Require(Js("scriblucent.editor().state.doc.lastChild.textContent").Contains("**this**", StringComparison.Ordinal), "The first undo did not leave the typed **this**.");
            Key("y", "KeyY", 89, modifiers: 2);
            pass("typed ## , > and **bold**; the first undo leaves the typed text");

            End();
            Key("Enter", "Enter", 13);
            Key("Enter", "Enter", 13);
            Type("/cod");
            Require(Js("!document.querySelector('.slash-menu').hidden") == "true", "The / menu did not open.");
            Require(Js("document.querySelector('.slash-item.active').textContent") == $"\"{LocalizationService.GetString("BlockStyleCode")}\"", "The / menu did not filter to the code block.");
            Key("Enter", "Enter", 13);
            Require(Shape().EndsWith(",codeBlock", StringComparison.Ordinal) && Js("document.querySelector('.slash-menu').hidden") == "true", $"The / menu did not make a code block: {Shape()}.");
            Type("x = 1");
            pass("the / menu filters and makes a code block");

            ((Button)editor.FindName("InsertDividerButton")).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)); Pump(300);
            Require(Shape().Contains("horizontalRule", StringComparison.Ordinal), $"The divider button did not add a divider: {Shape()}.");
            pass("the divider button");

            End();
            editor.WebEditor.Command("paste", new JsonObject { ["html"] = "<h5>Pasted</h5><blockquote><p>quoted</p></blockquote><pre><code>y = 2</code></pre><hr><p>tail</p>" });
            Pump(400);
            var shape = Shape();
            Require(shape.Contains("h3", StringComparison.Ordinal) && shape.Split(',').Count(part => part == "blockquote") == 2
                && shape.Split(',').Count(part => part == "codeBlock") == 2 && shape.Split(',').Count(part => part == "horizontalRule") == 2,
                $"Pasted HTML lost its headings, quotes, code or rules: {shape}.");
            pass("pasted HTML keeps headings (h5 as Heading 3), quotes, code and rules");

            window.Topmost = true; window.Activate(); Pump(400);
            CaptureScreen(window, "web-styles-Light.png");
            window.Topmost = false;

            Key("s", "KeyS", 83, modifiers: 2); Pump(600);
            var saved = ScribDoc.Parse(note.Document.Content);
            var plain = ScribDocText.Plain(saved);
            Require(plain.Contains("Section", StringComparison.Ordinal) && plain.Contains("x = 1", StringComparison.Ordinal)
                && plain.Contains("y = 2", StringComparison.Ordinal) && plain.Contains("---", StringComparison.Ordinal) && plain.Contains("quoted", StringComparison.Ordinal),
                $"The saved note's text lost a style's content: {plain.Replace('\n', '/')}");
            var flow = ScribDocFlowBuilder.Build(saved, new System.Windows.Media.FontFamily("Calibri"), 14);
            var printed = new System.Windows.Documents.TextRange(flow.ContentStart, flow.ContentEnd).Text;
            Require(printed.Contains("quoted", StringComparison.Ordinal) && printed.Contains("x = 1", StringComparison.Ordinal), "The print document lost the quote or the code.");
            pass("saving, the plain text and the print document keep every style");
        }
        catch (Exception error)
        {
            Console.WriteLine("FAIL " + error.Message);
            throw;
        }
        finally
        {
            RespondToWorkspaceDialogs(ModernDialogResult.Primary, ModernDialogResult.Primary, ModernDialogResult.Primary);
            WindowCloseCascade.TryCloseOwnedWindows(dashboard);
            dashboard.Close(); Pump(100);
            File.WriteAllLines(Path.Combine(_output, "web-editor-styles.txt"), checks);
        }

        void pass(string text) => Pass(text);
    }
}
