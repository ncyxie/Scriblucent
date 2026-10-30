using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Scriblucent;
using Scriblucent.Animations;
using Scriblucent.Controls;
using Scriblucent.Localization;
using Scriblucent.Models;
using Scriblucent.Services;
using Scriblucent.ViewModels;

internal static partial class Program
{
    /// <summary>
    /// How long a note takes to show in the web editor. A spare view is made while the app is
    /// idle (its UI-thread steps and the frames around them are reported), then three notes open
    /// one after another, each taking the spare made after the one before.
    /// </summary>
    private static void ProbeWebEditorStartup()
    {
        var settings = new AppSettings { EnableAutoSave = false, EnableAiFeatures = false, EnableSpellCheck = false, UseWebEditor = true };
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
        var lines = new List<string>();
        void Report(string line) { Console.WriteLine(line); lines.Add(line); }

        // Whatever the user is typing in keeps the focus while the spare is made.
        var field = new TextBox();
        var focused = new Window { Content = field, Width = 300, Height = 120, ShowInTaskbar = false };
        focused.Show(); focused.Activate(); field.Focus(); Pump(200);
        Require(focused.IsActive && field.IsKeyboardFocused, "The test window did not take the focus.");

        // The spare's steps run in idle moments; none may hold the UI thread for long.
        var starts = new Dictionary<DispatcherOperation, long>();
        var slowest = 0.0;
        void Started(object? sender, DispatcherHookEventArgs e) => starts[e.Operation] = System.Diagnostics.Stopwatch.GetTimestamp();
        void Completed(object? sender, DispatcherHookEventArgs e)
        {
            if (starts.Remove(e.Operation, out var start)) slowest = Math.Max(slowest, System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds);
        }
        _app.Dispatcher.Hooks.OperationStarted += Started;
        _app.Dispatcher.Hooks.OperationCompleted += Completed;
        var prepare = System.Diagnostics.Stopwatch.StartNew();
        WebEditorSpare.Schedule(TimeSpan.Zero);
        while (!WebEditorSpare.IsReady && prepare.ElapsedMilliseconds < 10000) Pump(1);
        _app.Dispatcher.Hooks.OperationStarted -= Started;
        _app.Dispatcher.Hooks.OperationCompleted -= Completed;
        Require(WebEditorSpare.IsReady, "The spare view did not become ready.");
        Pump(300);
        Require(focused.IsActive && field.IsKeyboardFocused, "Making the spare view took the focus away.");
        focused.Close();
        Report($"spare: ready in {prepare.Elapsed.TotalMilliseconds:0} ms, longest UI-thread step {slowest:0} ms");

        double Open(string label, string content)
        {
            var note = vm.AddNoteFromDocument(new NoteDocument { Title = label, Content = content });
            var tookSpare = WebEditorSpare.IsReady;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            service.OpenNote(note);
            var opened = clock.Elapsed.TotalMilliseconds;
            var window = service.Window!;
            window.ShowInTaskbar = false;
            var editor = (NoteEditorWindow)window.Sessions.Single(s => s.Key.Id == note.Document.Id).Editor;
            while (editor.WebEditor is not { IsReady: true, Mirror: not null } && clock.ElapsedMilliseconds < 20000) Pump(5);
            var shown = clock.Elapsed.TotalMilliseconds;
            Require(editor.WebEditor is { IsReady: true, Mirror: not null }, $"The {label} note did not load.");
            Require(editor.WebEditor!.Mirror!.PlainText.TrimEnd() == content.TrimEnd(), $"The {label} note shows the wrong text.");
            Report($"{label} note{(tookSpare ? " (spare view)" : "")}: window opened in {opened:0} ms, text loaded at {shown:0} ms");
            // A new spare follows when the app is idle (2 s after an editor opens).
            var idle = System.Diagnostics.Stopwatch.StartNew();
            while (!WebEditorSpare.IsReady && idle.ElapsedMilliseconds < 8000) Pump(25);
            return shown;
        }
        try
        {
            Open("first", "hello world");
            Open("second", "second note");
            Open("third", string.Join("\n", Enumerable.Repeat("A paragraph of ordinary note text to load.", 400)));
        }
        finally
        {
            RespondToWorkspaceDialogs(ModernDialogResult.Primary, ModernDialogResult.Primary, ModernDialogResult.Primary);
            WindowCloseCascade.TryCloseOwnedWindows(dashboard);
            dashboard.Close(); Pump(100);
            File.WriteAllLines(Path.Combine(_output, "web-editor-startup.txt"), lines);
        }
    }
}
