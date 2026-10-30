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
    /// Find and replace in the web editor through the real find bar: Ctrl+F from the page seeded
    /// with the selected word, the live count and highlights, next with wrap, Replace (only on a
    /// selected match), Replace all as one undo step, and F3 with the bar closed.
    /// </summary>
    private static void ProbeWebEditorFind()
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
        var note = vm.AddNoteFromDocument(new NoteDocument { Title = "Find", Content = "alpha beta Alpha\ngamma alpha" });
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
            string Text() => JsonNode.Parse(Js("scriblucent.editor().getText({ blockSeparator: '|' })"))!.GetValue<string>().Replace('|', '\n');
            void Key(string key, string code, int vk, int modifiers = 0)
            {
                Wait(core.CallDevToolsProtocolMethodAsync("Input.dispatchKeyEvent", $"{{\"type\":\"rawKeyDown\",\"modifiers\":{modifiers},\"key\":\"{key}\",\"code\":\"{code}\",\"windowsVirtualKeyCode\":{vk}}}"));
                Wait(core.CallDevToolsProtocolMethodAsync("Input.dispatchKeyEvent", $"{{\"type\":\"keyUp\",\"modifiers\":{modifiers},\"key\":\"{key}\",\"code\":\"{code}\",\"windowsVirtualKeyCode\":{vk}}}"));
                Pump(300);
            }
            T Find<T>(string name) where T : class => (T)editor.FindName(name);
            string Status() => Find<TextBlock>("FindStatusText").Text;
            void Click(string name) { Find<ButtonBase>(name).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)); Pump(400); }
            string Selected() => JsonNode.Parse(Js("JSON.stringify((() => { const s = scriblucent.editor().state.selection; return [s.from, s.to]; })())"))!.GetValue<string>();
            int Highlights() => int.Parse(Js("document.querySelectorAll('.find-layer > div').length"), System.Globalization.CultureInfo.InvariantCulture);

            editor.WebEditor.Focus(); Pump(150);
            Js("scriblucent.editor().commands.setTextSelection({ from: 1, to: 6 })"); Pump(300);
            Key("f", "KeyF", 70, modifiers: 2);
            Pump(400);
            Require(Find<TextBox>("FindQueryBox").Text == "alpha", $"Ctrl+F did not take the selected word: '{Find<TextBox>("FindQueryBox").Text}'.");
            Require(Status() == string.Format(LocalizationService.GetString("FindReplaceMatchesFormat"), 3), $"The live count is wrong: '{Status()}'.");
            Require(Highlights() >= 2, $"The matches are not highlighted: {Highlights()}.");
            // The first tile sits exactly under the first match's text.
            var offset = Js("(() => { const v = scriblucent.editor().view; const a = v.domAtPos(1), b = v.domAtPos(6); const r = document.createRange(); r.setStart(a.node, a.offset); r.setEnd(b.node, b.offset); const t = r.getBoundingClientRect(), d = document.querySelector('.find-layer > div').getBoundingClientRect(); return Math.max(Math.abs(t.left - d.left), Math.abs(t.top - d.top), Math.abs(t.width - d.width), Math.abs(t.height - d.height)); })()");
            Require(double.Parse(offset, System.Globalization.CultureInfo.InvariantCulture) < 1, $"The highlight is off its match by {offset} px.");
            pass("Ctrl+F in the page opens the bar with the selected word, counts and highlights");

            Click("FindNextButton");
            Require(Status() == string.Format(LocalizationService.GetString("FindReplaceResultFormat"), 2, 3) && Selected() == "[12,17]",
                $"Next did not go to the second match: '{Status()}', {Selected()}.");
            Click("FindNextButton");
            Click("FindNextButton");
            Require(Status() == string.Format(LocalizationService.GetString("FindReplaceWrappedResultFormat"), 1, 3), $"Next did not wrap: '{Status()}'.");
            pass("next and wrap-around, with the old status texts");

            Find<ToggleButton>("FindMatchCaseToggle").IsChecked = true; Pump(400);
            Require(Status() == string.Format(LocalizationService.GetString("FindReplaceMatchesFormat"), 2), $"Match case did not narrow the count: '{Status()}'.");
            Find<ToggleButton>("FindMatchCaseToggle").IsChecked = false; Pump(400);

            Find<ToggleButton>("FindReplaceToggle").IsChecked = true; Pump(200);
            Find<TextBox>("FindReplacementBox").Text = "omega";
            Js("scriblucent.editor().commands.setTextSelection(3)"); Pump(150);
            Click("ReplaceButton");
            Require(Text() == "alpha beta Alpha\ngamma alpha", "Replace changed text that was not a selected match.");
            Js("scriblucent.editor().commands.setTextSelection({ from: 1, to: 6 })"); Pump(150);
            Click("ReplaceButton");
            Require(Text() == "omega beta Alpha\ngamma alpha", $"Replace did not replace the selected match: '{Text()}'.");
            Require(Status().StartsWith(string.Format(LocalizationService.GetString("FindReplaceReplacedCountFormat"), 1), StringComparison.Ordinal), $"Replace status: '{Status()}'.");
            pass("Replace acts only on a selected match");

            Click("ReplaceAllButton");
            Require(Text() == "omega beta omega\ngamma omega", $"Replace all missed matches: '{Text()}'.");
            Require(Status() == string.Format(LocalizationService.GetString("FindReplaceReplacedCountFormat"), 2), $"Replace all status: '{Status()}'.");
            Key("z", "KeyZ", 90, modifiers: 2);
            Require(Text() == "omega beta Alpha\ngamma alpha", $"One undo did not take back the whole Replace all: '{Text()}'.");
            pass("Replace all, undone in one step");

            Key("Escape", "Escape", 27);
            Require(!(bool)typeof(NoteEditorWindow).GetField("_findBarOpen", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(editor)!, "Escape did not close the bar.");
            Require(Highlights() == 0, "Closing the bar left highlights.");
            Js("scriblucent.editor().commands.setTextSelection(1)"); Pump(150);
            Key("F3", "F3", 114);
            Require(Selected() == "[12,17]", $"F3 with the bar closed did not find the next match: {Selected()}.");
            pass("Escape closes the bar and clears highlights; F3 works with the bar closed");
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
            File.WriteAllLines(Path.Combine(_output, "web-editor-find.txt"), checks);
        }

        void pass(string text) => Pass(text);
    }
}
