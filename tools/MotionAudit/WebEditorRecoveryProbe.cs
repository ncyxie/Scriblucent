using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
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
    private static void ProbeWebEditorRecovery()
    {
        var settings = new AppSettings { EnableAutoSave = false, EnableAiFeatures = false, EnableSpellCheck = false };
        typeof(AppSettingsService).GetField("_cachedSettings", BindingFlags.Static | BindingFlags.NonPublic)!.SetValue(null, settings);
        LoadNativeControlResources("Light"); LocalizationService.SetCulture("en"); MotionPolicy.Configure(MotionPreference.Full, false);
        var store = Path.Combine(_output, "store"); Directory.CreateDirectory(store);
        var vm = new MainViewModel(settings, loadPersistedContent: false, applyThemeAndCulture: false) { PersistenceDirectoryOverride = store };
        Require(vm.TrySaveNotes(), "Could not initialize the isolated library.");
        vm.EnsureEditorStoreLoaded(EditorDocumentKind.Note);
        Until(() => vm.IsNotesDashboardReady, "The isolated dashboard did not load.");
        var dashboard = new Window { DataContext = vm, Content = new TextBlock { Text = "Recovery probe" }, Width = 800, Height = 600, ShowInTaskbar = false };
        _app.MainWindow = dashboard; dashboard.Show();
        var service = new EditorWorkspaceService(dashboard, vm);
        var checks = new List<string>();
        void Pass(string text) { checks.Add("PASS " + text); Console.WriteLine(checks[^1]); }
        bool Failed(NoteEditorWindow editor) => (bool)typeof(NoteEditorWindow).GetField("_webEditorFailed", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(editor)!;
        (EditorSession Session, NoteEditorWindow Editor) Open(NoteCardViewModel note)
        {
            service.OpenNote(note);
            var session = service.Window!.Sessions.Single(s => s.Key.Id == note.Document.Id);
            var editor = (NoteEditorWindow)session.Editor;
            Until(() => editor.WebEditorDocumentReady, "The note did not load.");
            return (session, editor);
        }
        try
        {
            var first = vm.AddNoteFromDocument(new NoteDocument { Title = "First", Content = "Original first" });
            var second = vm.AddNoteFromDocument(new NoteDocument { Title = "Second", Content = "Original second" });
            var a = Open(first); var b = Open(second);
            service.Window!.Activate();
            b.Editor.WebEditor!.Command("paste", new System.Text.Json.Nodes.JsonObject { ["text"] = "Confirmed edit " });
            Wait(b.Editor.WebEditor.FlushAsync()); Pump(100);
            var confirmed = b.Editor.WebEditor.Mirror!.PlainText;
            Require(b.Editor.WorkspaceDirty && first.Document.Content == "Original first" && second.Document.Content == "Original second", "The unsaved fixture was persisted unexpectedly.");
            var oldSurface = b.Editor.WebEditor;
            Require(Path.GetFullPath(oldSurface.Core!.Environment.UserDataFolder) == Path.GetFullPath(WebEditorHost.ProfileDirectory), "The browser does not belong to the isolated probe profile.");
            using (var browser = System.Diagnostics.Process.GetProcessById((int)oldSurface.Core.BrowserProcessId))
            {
                Require(browser.ProcessName == "msedgewebview2", "The isolated browser process was not found.");
                browser.Kill();
            }
            Until(() => Failed(a.Editor) && Failed(b.Editor), "A browser crash did not enter recovery for every affected tab.");
            Require(!a.Editor.FlushWebEditor() && !b.Editor.FlushWebEditor(), "A failed browser supplied a savable snapshot.");
            Require(!b.Editor.WorkspaceAutoSaveEligible && second.Document.Content == "Original second", "Recovery permitted stale autosave or changed stored content.");
            var snapshot = (NoteOutputSnapshot)typeof(NoteEditorWindow).GetField("_recoverySnapshot", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(b.Editor)!;
            var recoveryPath = Path.Combine(_output, "recovered.scribnote");
            NoteFileService.SaveNotePackage(recoveryPath, snapshot.Note, WebEditorHost.MediaDirectory);
            var recovered = NoteFileService.LoadNotePackage(recoveryPath);
            Require(ScribDocText.Plain(ScribDoc.Parse(recovered.Content)) == confirmed, "The recovery copy lost confirmed unsaved text.");
            Pass("real browser crash affects all tabs, blocks stale saves and retains an exportable snapshot");
            foreach (var theme in new[] { "Light", "Dark" })
            {
                ThemeManager.SetTheme(theme); Pump(150);
                CaptureScreen(service.Window, $"recovery-{theme}.png");
            }
            ((Button)b.Editor.FindName("RetryEditorButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Until(() => !Failed(b.Editor) && b.Editor.WebEditorDocumentReady && ((Button)b.Editor.FindName("RetryEditorButton")).IsEnabled, "Retry did not recover the editor.");
            Require(!ReferenceEquals(oldSurface, b.Editor.WebEditor) && oldSurface.IsDisposed, "Retry retained a failed browser control.");
            Require(b.Editor.WebEditor!.Mirror!.PlainText == confirmed && b.Editor.WorkspaceDirty, "Retry lost confirmed text or marked it saved.");
            Require(service.Window.SaveSession(b.Session, false) && ScribDocText.Plain(ScribDoc.Parse(second.Document.Content)) == confirmed, "The recovered editor could not save explicitly.");
            Pass("retry creates a new controller, restores confirmed edits as unsaved, then saves normally");

            // A long note: its text is laid out as far as it is read, and nothing is missing from a copy.
            var lines = string.Join("\n", Enumerable.Range(0, 6000).Select(i => $"Line {i} of a long note, with enough words to fill it"));
            var longNote = vm.AddNoteFromDocument(new NoteDocument { Title = "Long", ContentFormat = ScribDoc.Format, Content = ScribDoc.Serialize(ScribDoc.FromPlainText(lines)) });
            Require(ScribDoc.IsLong(longNote.Document), "The long fixture is not long.");
            var c = Open(longNote);
            c.Editor.WebEditor!.Command("paste", new System.Text.Json.Nodes.JsonObject { ["text"] = "Unsaved start " });
            Wait(c.Editor.WebEditor.FlushAsync()); Pump(100);
            var unsaved = c.Editor.WebEditor.Mirror!.Content;
            typeof(NoteEditorWindow).GetMethod("OnEditorFailed", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(c.Editor, [false]);
            FlowDocumentScrollViewer? Shown() => ((ContentControl)c.Editor.FindName("RecoveryPreview")).Content as FlowDocumentScrollViewer;
            string ShownText() => new System.Windows.Documents.TextRange(Shown()!.Document.ContentStart, Shown()!.Document.ContentEnd).Text;
            Until(() => Shown()?.Document.Blocks.Count > 0, "A failed long note shows no text."); Pump(600);
            var early = Shown()!.Document.Blocks.Count;
            Require(ShownText().StartsWith("Unsaved start Line 0") && early < 1000, $"A failed long note shows the wrong text, or lays all of it out at once ({early} blocks).");
            CaptureScreen(service.Window, "recovery-long.png");
            var scroll = ControlTree(Shown()!).OfType<ScrollViewer>().First();
            for (var i = 0; i < 40; i++) { scroll.ScrollToEnd(); Pump(20); }
            var later = Shown()!.Document.Blocks.Count;
            Require(later > early && later < 6000 && scroll.ExtentHeight > scroll.ViewportHeight, "Scrolling a failed long note adds no more of its text.");
            var start = Shown()!.Document.ContentStart; Shown()!.Selection.Select(start, start);
            System.Windows.Documents.EditingCommands.SelectToDocumentEnd.Execute(null, Shown()); Pump(50);
            Require(Shown()!.Selection.Text.Contains("Line 5999 of"), "Selecting to the end of a failed long note stops where it was laid out.");
            ApplicationCommands.SelectAll.Execute(null, Shown()); Pump(50);
            var copied = Shown()!.Selection.Text;
            Require(copied.StartsWith("Unsaved start Line 0") && copied.Contains("Line 5999 of") && copied == ShownText(), "Selecting all of a failed long note leaves some of it out.");
            ((Button)c.Editor.FindName("RetryEditorButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Until(() => !Failed(c.Editor) && c.Editor.WebEditorDocumentReady && ((Button)c.Editor.FindName("RetryEditorButton")).IsEnabled, "Retry did not recover the long note.");
            Require(c.Editor.WebEditor!.Mirror!.Content == unsaved && c.Editor.WorkspaceDirty && Shown() is null, "Retry lost text of the long note, marked it saved or kept the recovery text.");
            Require(service.Window.SaveSession(c.Session, false) && longNote.Document.Content == unsaved, "The recovered long note could not be saved.");
            Pass("a failed long note shows its start at once, more as it is scrolled, all of it to select all, and retries with its unsaved text");

            RespondToWorkspaceDialogs(ModernDialogResult.Primary);
            service.Window.CloseDocument(a.Session.Key);
            Require(!service.Window.Sessions.Contains(a.Session), "The other failed tab could not close safely.");
            Require(ControlTree(service.Window).OfType<System.Windows.Controls.RichTextBox>().Any() == false, "An interactive native editor is still mounted.");
            Pass("failed tabs close safely and the workspace has no native editing surface");

            // A bordered paragraph is formatting the editor cannot hold exactly.
            var framed = new System.Windows.Documents.FlowDocument(new System.Windows.Documents.Paragraph(new System.Windows.Documents.Run("Framed old note")) { BorderThickness = new Thickness(1) });
            string legacy;
            using (var stream = new MemoryStream())
            {
                new System.Windows.Documents.TextRange(framed.ContentStart, framed.ContentEnd).Save(stream, DataFormats.XamlPackage);
                legacy = Convert.ToBase64String(stream.ToArray());
            }
            var old = vm.AddNoteFromDocument(new NoteDocument { Title = "Old", Content = legacy });
            service.OpenNote(old);
            var oldSession = service.Window.Sessions.Single(s => s.Key.Id == old.Document.Id);
            var oldEditor = (NoteEditorWindow)oldSession.Editor;
            var simplify = (Button)oldEditor.FindName("SimplifyNoteButton");
            Until(() => simplify.Visibility == Visibility.Visible, "An old note with unsupported formatting did not offer simplified formatting.");
            Pump(150); CaptureScreen(service.Window, "simplify-offer.png");
            simplify.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Until(() => oldEditor.WebEditorDocumentReady, "The simplified note did not open.");
            Require(oldEditor.WebEditor!.IsVisible && oldEditor.WebEditor.Mirror!.PlainText.Contains("Framed old note"), "The simplified note lost its text or stayed hidden.");
            Require(old.Document.Content == legacy && !oldEditor.WorkspaceDirty, "Opening a simplified note changed or dirtied it.");
            oldEditor.WebEditor.Command("paste", new System.Text.Json.Nodes.JsonObject { ["text"] = "Edited " });
            Wait(oldEditor.WebEditor.FlushAsync()); Pump(100);
            Require(service.Window.SaveSession(oldSession, false) && old.Document.ContentFormat == ScribDoc.Format
                && old.Document.EditHistory?.Any(entry => entry.Content == legacy) == true, "Saving a simplified note did not keep the original in edit history.");
            Pass("an old note with unsupported formatting opens simplified, stays stored as it was until edited, then keeps its original in history");
            var previousBrowserFolder = Environment.GetEnvironmentVariable("WEBVIEW2_BROWSER_EXECUTABLE_FOLDER");
            var missingEditor = new NoteEditorWindow();
            try
            {
                var emptyRuntime = Path.Combine(_output, "missing-runtime"); Directory.CreateDirectory(emptyRuntime);
                WebEditorSpare.Discard(); WebEditorHost.ResetEnvironment();
                Environment.SetEnvironmentVariable("WEBVIEW2_BROWSER_EXECUTABLE_FOLDER", emptyRuntime);
                var original = new NoteDocument { Title = "Missing runtime", Content = "Keep original content" };
                missingEditor.LoadFromDocument(original);
                Until(() => Failed(missingEditor), "A missing runtime did not offer recovery.");
                Require(original.Content == "Keep original content" && !missingEditor.FlushWebEditor(), "A missing runtime changed content or permitted a stale save.");
                var preview = (FlowDocumentScrollViewer)((ContentControl)missingEditor.FindName("RecoveryPreview")).Content;
                Require(new System.Windows.Documents.TextRange(preview.Document.ContentStart, preview.Document.ContentEnd).Text.Contains("Keep original content"), "A missing runtime did not retain the note's readable preview.");
                Environment.SetEnvironmentVariable("WEBVIEW2_BROWSER_EXECUTABLE_FOLDER", previousBrowserFolder);
                WebEditorHost.ResetEnvironment();
                ((Button)missingEditor.FindName("RetryEditorButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Until(() => !Failed(missingEditor) && missingEditor.WebEditorDocumentReady, "Retry did not recover after the runtime became available.");
                Require(missingEditor.WebEditor!.Mirror!.PlainText == original.Content, "Runtime repair changed the note.");
                Pass("missing runtime preserves a readable original and recovers when runtime availability returns");
            }
            finally
            {
                Environment.SetEnvironmentVariable("WEBVIEW2_BROWSER_EXECUTABLE_FOLDER", previousBrowserFolder);
                missingEditor.DisposeHostedEditor();
                typeof(NoteEditorWindow).GetField("_allowCloseWithoutPrompt", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(missingEditor, true);
                missingEditor.Close();
            }
        }
        finally
        {
            RespondToWorkspaceDialogs(ModernDialogResult.Primary, ModernDialogResult.Primary, ModernDialogResult.Primary);
            WindowCloseCascade.TryCloseOwnedWindows(dashboard); dashboard.Close();
            File.WriteAllLines(Path.Combine(_output, "web-editor-recovery.txt"), checks);
        }
    }

    private static void Until(Func<bool> condition, string error)
    {
        var timer = System.Diagnostics.Stopwatch.StartNew();
        while (!condition() && timer.ElapsedMilliseconds < 20000) Pump(20);
        Require(condition(), error);
    }
}
