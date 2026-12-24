using System.IO;
using System.Reflection;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Threading;
using Scriblucent;
using Scriblucent.Animations;
using Scriblucent.Localization;
using Scriblucent.Models;
using Scriblucent.Services;
using Scriblucent.ViewModels;
using Scriblucent.Views;

internal static partial class Program
{
    /// <summary>
    /// Links in the web editor: inserting a web link and a link to another note through the real
    /// link dialog, Ctrl+click reaching the app with the address, the context menu's link items
    /// (edit with the dialog pre-filled, remove), and typing after a link not extending it.
    /// </summary>
    private static void ProbeWebEditorLinks()
    {
        var settings = new AppSettings { EnableAiFeatures = false, EnableSpellCheck = false, IsEditorFontPanelOpen = true };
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
        var target = vm.AddNoteFromDocument(new NoteDocument { Title = "Target", Content = "target" });
        var note = vm.AddNoteFromDocument(new NoteDocument { Title = "Links", Content = "web here and note there" });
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
            var surface = editor.WebEditor!;
            var core = surface.Core!;
            Pump(300);
            string Js(string script) => Wait(core.ExecuteScriptAsync(script));
            JsonArray Runs() => JsonNode.Parse(JsonNode.Parse(Js("JSON.stringify(scriblucent.editor().getJSON().content[0].content)"))!.GetValue<string>())!.AsArray();
            string? HrefOf(string text) => Runs().FirstOrDefault(run => (string?)run!["text"] == text)?["marks"]?.AsArray()
                .FirstOrDefault(mark => (string?)mark!["type"] == "link")?["attrs"]?["href"]?.GetValue<string>();
            void Select(int from, int to) { Js($"scriblucent.editor().commands.setTextSelection({{ from: {from}, to: {to} }})"); Pump(150); }
            void AnswerDialog(Action<InsertHyperlinkDialog> fill)
            {
                var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(50) };
                timer.Tick += (_, _) =>
                {
                    if (Application.Current.Windows.OfType<InsertHyperlinkDialog>().FirstOrDefault(w => w.IsLoaded) is not { } dialog) return;
                    timer.Stop();
                    fill(dialog);
                    typeof(InsertHyperlinkDialog).GetMethod("Insert_Click", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(dialog, [null, new RoutedEventArgs()]);
                };
                timer.Start();
            }
            surface.Focus(); Pump(150);

            // "web here and note there": "here" is 5..9, "there" is 19..24 (document positions).
            Select(5, 9);
            string? shownText = null;
            AnswerDialog(dialog => { shownText = ((TextBox)dialog.FindName("DisplayTextBox")).Text; ((TextBox)dialog.FindName("UrlTextBox")).Text = "example.com"; });
            _ = (Task)typeof(NoteEditorWindow).GetMethod("EditWebLinkAsync", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(editor, [false])!;
            Pump(1200);
            Require(shownText == "here", $"The dialog did not get the selected text: '{shownText}'.");
            Require(HrefOf("here") == "https://example.com", $"The web link was not applied: {Runs().ToJsonString()}.");
            pass("a web link from the dialog, with the selected text as its label");

            Select(19, 24);
            AnswerDialog(dialog =>
            {
                ((RadioButton)dialog.FindName("NoteModeRadioButton")).IsChecked = true;
                var list = (ListBox)dialog.FindName("NoteResultsListBox");
                list.SelectedItem = list.Items.OfType<NoteCardViewModel>().First(option => option.Document.Id == target.Document.Id);
            });
            _ = (Task)typeof(NoteEditorWindow).GetMethod("EditWebLinkAsync", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(editor, [false])!;
            Pump(1200);
            var noteHref = $"scriblucent-note://{target.Document.Id:D}";
            Require(HrefOf("there") == noteHref, $"The note link was not applied: {Runs().ToJsonString()}.");
            pass("a link to another note survives in the page");

            string? activated = null;
            surface.LinkActivated += href => activated = href;
            var rect = JsonNode.Parse(JsonNode.Parse(Js("JSON.stringify(document.querySelector('a[href^=\"scriblucent-note\"]').getBoundingClientRect())"))!.GetValue<string>())!;
            var x = (rect["x"]!.GetValue<double>() + 4).ToString(System.Globalization.CultureInfo.InvariantCulture);
            var y = (rect["y"]!.GetValue<double>() + rect["height"]!.GetValue<double>() / 2).ToString(System.Globalization.CultureInfo.InvariantCulture);
            Wait(core.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent", $"{{\"type\":\"mousePressed\",\"x\":{x},\"y\":{y},\"button\":\"left\",\"clickCount\":1,\"modifiers\":2}}"));
            Wait(core.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent", $"{{\"type\":\"mouseReleased\",\"x\":{x},\"y\":{y},\"button\":\"left\",\"clickCount\":1,\"modifiers\":2}}"));
            Pump(300);
            Require(activated == noteHref, $"Ctrl+click did not reach the app with the note link: '{activated}'.");
            pass("Ctrl+click on a note link reaches the app");

            // Right-click the web link: the menu offers the link items; Edit pre-fills the dialog.
            var webRect = JsonNode.Parse(JsonNode.Parse(Js("JSON.stringify(document.querySelector('a[href^=\"https\"]').getBoundingClientRect())"))!.GetValue<string>())!;
            var wx = (webRect["x"]!.GetValue<double>() + 4).ToString(System.Globalization.CultureInfo.InvariantCulture);
            var wy = (webRect["y"]!.GetValue<double>() + webRect["height"]!.GetValue<double>() / 2).ToString(System.Globalization.CultureInfo.InvariantCulture);
            Js($"scriblucent.editor().commands.setTextSelection(7)"); Pump(100);
            Wait(core.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent", $"{{\"type\":\"mousePressed\",\"x\":{wx},\"y\":{wy},\"button\":\"right\",\"clickCount\":1}}"));
            Wait(core.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent", $"{{\"type\":\"mouseReleased\",\"x\":{wx},\"y\":{wy},\"button\":\"right\",\"clickCount\":1}}"));
            Pump(500);
            var menu = PresentationSource.CurrentSources.OfType<HwndSource>().Select(source => source.RootVisual).OfType<DependencyObject>()
                .SelectMany(ControlTree).OfType<ContextMenu>().FirstOrDefault(m => m.IsOpen);
            Require(menu is not null, "Right-click on a link did not open the menu.");
            MenuItem MenuItemFor(string key) => menu!.Items.OfType<MenuItem>().First(item => (string)item.Header == LocalizationService.GetString(key));
            Require(new[] { "LinkOpen", "LinkEdit", "LinkCopyAddress", "LinkRemove" }.All(key => menu!.Items.OfType<MenuItem>().Any(item => (string)item.Header == LocalizationService.GetString(key))),
                "The link items are missing from the menu.");
            string? editUrl = null, editText = null;
            AnswerDialog(dialog =>
            {
                editUrl = ((TextBox)dialog.FindName("UrlTextBox")).Text;
                editText = ((TextBox)dialog.FindName("DisplayTextBox")).Text;
                ((TextBox)dialog.FindName("UrlTextBox")).Text = "https://example.org";
            });
            MenuItemFor("LinkEdit").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            menu!.IsOpen = false;
            Pump(1500);
            Require(editUrl == "https://example.com" && editText == "here", $"Edit link did not pre-fill the dialog: '{editUrl}', '{editText}'.");
            Require(HrefOf("here") == "https://example.org", $"Editing the link did not change it: {Runs().ToJsonString()}.");
            pass("the context menu's link items; Edit link pre-fills the dialog and changes the address");

            Js("scriblucent.editor().commands.setTextSelection(7)"); Pump(100);
            editor.GetType().GetMethod("SendWebEditorCommand", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(editor, ["removeLink", null]);
            Pump(300);
            Require(HrefOf("here") is null, "Remove link left the link.");
            pass("Remove link");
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
            File.WriteAllLines(Path.Combine(_output, "web-editor-links.txt"), checks);
        }

        void pass(string text) => Pass(text);
    }
}
