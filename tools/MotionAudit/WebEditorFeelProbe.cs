using System.IO;
using System.Reflection;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using Scriblucent;
using Scriblucent.Animations;
using Scriblucent.Localization;
using Scriblucent.Models;
using Scriblucent.Services;
using Scriblucent.ViewModels;

internal static partial class Program
{
    /// <summary>
    /// The old editor's feel in the web editor: the caret glides on Right and not on Down, a wheel
    /// notch moves about 0.23 of the viewport, the scrollbar stays while the note has focus and
    /// fades without it, Insert types over, the selection has the old opacity, and turning motion
    /// off reaches the page at once.
    /// </summary>
    private static void ProbeWebEditorFeel()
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
        var lines = string.Join('\n', Enumerable.Range(0, 120).Select(i => $"Line {i} with some words to read"));
        var note = vm.AddNoteFromDocument(new NoteDocument { Title = "Feel", Content = "abc def\n" + lines });
        try
        {
            service.OpenNote(note);
            var window = service.Window!;
            window.ShowInTaskbar = false;
            window.Activate();
            var session = window.Sessions.Single(s => s.Key.Id == note.Document.Id);
            var editor = (NoteEditorWindow)session.Editor;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            while (editor.WebEditor is not { IsReady: true, Mirror: not null } && clock.ElapsedMilliseconds < 15000) Pump(25);
            Require(editor.WebEditor is { IsReady: true, Mirror: not null }, "The web editor did not become ready.");
            var core = editor.WebEditor!.Core!;
            string Js(string script) => Wait(core.ExecuteScriptAsync(script));
            double Number(string script) => double.Parse(Js(script), System.Globalization.CultureInfo.InvariantCulture);
            void Key(string key, string code, int vk, int modifiers = 0, string? text = null, int after = 0)
            {
                var textPart = text is null ? "" : $",\"text\":\"{text}\"";
                Wait(core.CallDevToolsProtocolMethodAsync("Input.dispatchKeyEvent", $"{{\"type\":\"{(text is null ? "rawKeyDown" : "keyDown")}\",\"modifiers\":{modifiers},\"key\":\"{key}\",\"code\":\"{code}\",\"windowsVirtualKeyCode\":{vk}{textPart}}}"));
                Wait(core.CallDevToolsProtocolMethodAsync("Input.dispatchKeyEvent", $"{{\"type\":\"keyUp\",\"modifiers\":{modifiers},\"key\":\"{key}\",\"code\":\"{code}\",\"windowsVirtualKeyCode\":{vk}}}"));
                if (after > 0) Pump(after);
            }
            editor.WebEditor.Focus(); Pump(600);

            // The caret: Right glides (the overlay is shown mid-move), Down does not.
            Js("(() => { const e = scriblucent.editor(); e.commands.focus(); e.commands.setTextSelection(2); })()"); Pump(200);
            Js("window.__glides = 0; new MutationObserver(() => { const c = document.querySelector('.note-caret'); if (c && !c.hidden) window.__glides++; }).observe(document.querySelector('.note-caret'), { attributes: true })");
            Key("ArrowRight", "ArrowRight", 39, after: 300);
            Require(Number("window.__glides") >= 1, "The caret did not glide on Right.");
            Require(Js("document.querySelector('.note-caret').hidden") == "true", "The gliding caret did not hand back to the browser's caret.");
            Js("window.__glides = 0");
            Key("ArrowDown", "ArrowDown", 40, after: 300);
            Require(Number("window.__glides") == 0, "The caret glided on Down.");
            pass("the caret glides on Right, not on Down, and hands back to the browser's caret");

            // Overtype: Insert, then a character replaces the next one.
            Js("scriblucent.editor().commands.setTextSelection(1)"); Pump(100);
            Key("Insert", "Insert", 45, after: 100);
            Key("X", "KeyX", 88, modifiers: 8, text: "X", after: 150);
            Key("Insert", "Insert", 45, after: 100);
            Require(Js("scriblucent.editor().state.doc.firstChild.textContent") == "\"Xbc def\"", $"Insert did not type over: {Js("scriblucent.editor().state.doc.firstChild.textContent")}.");
            pass("Insert types over the next character");

            // A wheel notch moves about 0.23 of the viewport, eased.
            var height = Number("document.getElementById('editor').clientHeight");
            var before = Number("document.getElementById('editor').scrollTop");
            Wait(core.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent", "{\"type\":\"mouseWheel\",\"x\":300,\"y\":200,\"deltaX\":0,\"deltaY\":100}"));
            Pump(30);
            var early = Number("document.getElementById('editor').scrollTop") - before;
            Pump(600);
            var moved = Number("document.getElementById('editor').scrollTop") - before;
            Console.WriteLine($"wheel: {moved:0.#} px of a {height:0} px viewport ({moved / height:0.###}), {early:0.#} px after 30 ms");
            Require(Math.Abs(moved / height - 0.23) < 0.04, $"A wheel notch moved {moved / height:0.###} of the viewport, not 0.23.");
            Require(early < moved - 1, "The wheel moved at once instead of easing.");
            pass("a wheel notch moves 0.23 of the viewport, eased");

            // The scrollbar shows on scroll and stays while the note has focus; without focus it fades.
            Require(Js("document.body.classList.contains('scrollbars-shown')") == "true", "The scrollbar did not show while scrolling.");
            Pump(1600);
            Require(Js("document.body.classList.contains('scrollbars-shown')") == "true", "The scrollbar hid while the note had focus.");
            ((TextBox)editor.FindName("TitleTextBox")).Focus(); Pump(2800);
            Require(Js("document.body.classList.contains('scrollbars-shown')") == "false", "The scrollbar did not fade without focus.");
            var thumb = Js("getComputedStyle(document.querySelector('.note-scrollbar.vertical .note-scrollbar-thumb')).backgroundColor");
            Require(thumb.Contains("143, 143, 151", StringComparison.Ordinal), $"The scrollbar thumb is not the theme's colour: {thumb}.");
            pass("the scrollbar stays while focused, fades without focus, in the theme's colours");

            var selection = Js("getComputedStyle(document.documentElement).getPropertyValue('--selection').trim()");
            Require(selection.Contains("0.4", StringComparison.Ordinal), $"The selection is not at the old opacity: {selection}.");
            pass("the selection has the old 0.40 opacity");

            MotionPolicy.Configure(MotionPreference.Off, false); Pump(500);
            Require(Js("document.body.classList.contains('reduced-motion')") == "true", "Turning motion off did not reach the page.");
            MotionPolicy.Configure(MotionPreference.Full, false); Pump(500);
            Require(Js("document.body.classList.contains('reduced-motion')") == "false", "Turning motion on did not reach the page.");
            pass("the motion setting reaches the page at once");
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
            File.WriteAllLines(Path.Combine(_output, "web-editor-feel.txt"), checks);
        }

        void pass(string text) => Pass(text);
    }
}
