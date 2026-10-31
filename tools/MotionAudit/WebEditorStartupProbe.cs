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
    private static void ProbeWebEditorStartup(bool legacy = false)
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
        var openingObserver = typeof(NoteEditorWindow).GetProperty("OpeningStage", BindingFlags.Static | BindingFlags.NonPublic);
        var lines = new List<string>();
        // Do not write to the redirected console while timing UI work: pipe writes can block.
        void Report(string line) => lines.Add(line);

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
        prepare.Stop();
        Pump(300);
        Require(focused.IsActive && field.IsKeyboardFocused, "Making the spare view took the focus away.");
        focused.Close();
        Report($"spare: ready in {prepare.Elapsed.TotalMilliseconds:0} ms, longest UI-thread step {slowest:0} ms");
        var previousEditorMode = Environment.GetEnvironmentVariable("SCRIBLUCENT_WEB_EDITOR");
        Environment.SetEnvironmentVariable("SCRIBLUCENT_WEB_EDITOR", legacy ? "0" : "1");

        double Open(string label, string content)
        {
            var note = vm.AddNoteFromDocument(new NoteDocument { Title = label, Content = content });
            var tookSpare = WebEditorSpare.IsReady;
            var spare = typeof(WebEditorSpare).GetField("_spare", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null) as WebEditorSurface;
            if (!legacy && spare?.Core is { } preparedCore) Wait(preparedCore.ExecuteScriptAsync("window.scriblucent.perf.start()"));
            var startedAt = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var operations = new Dictionary<DispatcherOperation, long>();
            void OperationStarted(object? sender, DispatcherHookEventArgs e) => operations[e.Operation] = System.Diagnostics.Stopwatch.GetTimestamp();
            void OperationCompleted(object? sender, DispatcherHookEventArgs e)
            {
                if (!operations.Remove(e.Operation, out var start)) return;
                var elapsed = System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                if (elapsed < 25) return;
                var method = typeof(DispatcherOperation).GetField("_method", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(e.Operation) as Delegate;
                Report($"  {label}: UI operation {e.Operation.Priority}: {elapsed:0} ms: {method?.Method.DeclaringType?.FullName}.{method?.Method.Name}");
            }
            _app.Dispatcher.Hooks.OperationStarted += OperationStarted;
            _app.Dispatcher.Hooks.OperationCompleted += OperationCompleted;
            openingObserver?.SetValue(null, (Action<string>)(phase => Report($"  {label}: {clock.Elapsed.TotalMilliseconds:0} ms: {phase}")));
            service.OpenNote(note);
            var opened = clock.Elapsed.TotalMilliseconds;
            var window = service.Window!;
            window.ShowInTaskbar = false;
            var editor = (NoteEditorWindow)window.Sessions.Single(s => s.Key.Id == note.Document.Id).Editor;
            // Exit the dispatcher frame when loading completes. A polling timer at Background
            // priority waits behind entrance animation frames and overstates readiness.
            if (typeof(NoteEditorWindow).GetField("_webEditorLoad", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(editor) is Task loading)
                Wait(loading.WaitAsync(TimeSpan.FromSeconds(20)));
            _app.Dispatcher.Hooks.OperationStarted -= OperationStarted;
            _app.Dispatcher.Hooks.OperationCompleted -= OperationCompleted;
            openingObserver?.SetValue(null, null);
            var shown = clock.Elapsed.TotalMilliseconds;
            if (legacy)
            {
                var box = (RichTextBox)typeof(NoteEditorWindow).GetField("ContentTextBox", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)!.GetValue(editor)!;
                var text = new System.Windows.Documents.TextRange(box.Document.ContentStart, box.Document.ContentEnd).Text.Replace("\r\n", "\n").TrimEnd();
                Require(editor.WebEditor is null && text == content.TrimEnd(), "The legacy editor did not load the equivalent text.");
                Report($"{label} legacy note: native text ready at {shown:0} ms");
                return shown;
            }
            Require(editor.WebEditor is { IsReady: true, Mirror: not null }, $"The {label} note did not load.");
            Require(editor.WebEditor!.Mirror!.PlainText.TrimEnd() == content.TrimEnd(), $"The {label} note shows the wrong text.");
            Report($"{label} note{(tookSpare ? " (spare view)" : "")}: window opened in {opened:0} ms, text loaded at {shown:0} ms");
            var paint = editor.WebEditor.Core!.CallDevToolsProtocolMethodAsync("Runtime.evaluate", System.Text.Json.JsonSerializer.Serialize(new {
                expression = "new Promise(resolve => requestAnimationFrame(() => requestAnimationFrame(() => resolve({text:document.querySelector('.ProseMirror')?.textContent, visible:document.querySelector('.ProseMirror')?.getBoundingClientRect().height > 0}))))",
                awaitPromise = true, returnByValue = true
            }));
            Wait(paint.WaitAsync(TimeSpan.FromSeconds(20)));
            Require(paint.IsCompletedSuccessfully && paint.Result.Contains("true"), "The loaded editor did not paint.");
            Report($"  {label}: first visible frame at {clock.Elapsed.TotalMilliseconds:0} ms");
            var browserReport = System.Text.Json.Nodes.JsonNode.Parse(Wait(editor.WebEditor.Core.ExecuteScriptAsync("window.scriblucent.perf.stop()")))!;
            foreach (var mark in browserReport["marks"] as System.Text.Json.Nodes.JsonArray ?? [])
                Report($"  {label}: {mark!["time"]!.GetValue<double>() - startedAt:0} ms: {mark["name"]}");
            Report($"  {label}: browser long tasks: {browserReport["longTasks"]!.ToJsonString()}");
            // A new spare follows when the app is idle (2 s after an editor opens).
            var idle = System.Diagnostics.Stopwatch.StartNew();
            while (!WebEditorSpare.IsReady && idle.ElapsedMilliseconds < 8000) Pump(25);
            return shown;
        }
        try
        {
            // The harness itself starts at ApplicationIdle. Do not capture that priority in
            // the editor's awaits: it artificially holds their continuations behind animations.
            _app.Dispatcher.Invoke(() =>
            {
                Open("first", "hello world");
                Open("second", "second note");
                Open("third", string.Join("\n", Enumerable.Repeat("A paragraph of ordinary note text to load.", 400)));
                if (!legacy && openingObserver is not null)
                {
                    // Opening while preparation is in flight must claim that exact controller.
                    var discarded = WebEditorSpare.Take();
                    WebEditorSpare.ReleaseParking(discarded);
                    discarded.Dispose();
                    WebEditorSpare.Schedule(TimeSpan.Zero);
                    WebEditorSurface? preparing = null;
                    var waiting = System.Diagnostics.Stopwatch.StartNew();
                    while (preparing is null && waiting.ElapsedMilliseconds < 5000)
                    {
                        Pump(1);
                        preparing = typeof(WebEditorSpare).GetField("_spare", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null) as WebEditorSurface;
                    }
                    Require(preparing is not null && !WebEditorSpare.IsReady, "Could not exercise an in-flight preparation.");
                    var claimedNote = vm.AddNoteFromDocument(new NoteDocument { Title="Claim preparation", Content="Claimed text" });
                    service.OpenNote(claimedNote);
                    var claimed = (NoteEditorWindow)service.Window!.Sessions.Single(s => s.Key.Id == claimedNote.Document.Id).Editor;
                    Require(ReferenceEquals(claimed.WebEditor, preparing), "Opening during preparation created a second controller.");
                    Wait(((Task)typeof(NoteEditorWindow).GetField("_webEditorLoad", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(claimed)!).WaitAsync(TimeSpan.FromSeconds(20)));
                    Require(claimed.WebEditorDocumentReady && claimed.WebEditor!.Mirror!.PlainText.Contains("Claimed text"), "The reserved editor did not finish loading.");
                    Report("PASS: foreground opening claims in-flight preparation.");

                    var rapid = new List<NoteEditorWindow>();
                    foreach (var title in new[] { "Rapid first", "Rapid second", "Rapid third" })
                    {
                        var note = vm.AddNoteFromDocument(new NoteDocument { Title=title, Content=title });
                        service.OpenNote(note);
                        rapid.Add((NoteEditorWindow)service.Window!.Sessions.Single(s => s.Key.Id == note.Document.Id).Editor);
                    }
                    foreach (var item in rapid)
                    {
                        Wait(((Task)typeof(NoteEditorWindow).GetField("_webEditorLoad", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(item)!).WaitAsync(TimeSpan.FromSeconds(20)));
                        Require(item.WebEditorDocumentReady && item.WebEditor!.Mirror!.PlainText.Contains(item.WorkspaceTitle), "A rapid/background opening stalled or loaded another note.");
                    }
                    Report("PASS: rapid openings finish correctly, including background tabs.");
                    var legacyField = typeof(NoteEditorWindow).GetField("_legacyTextSurfaceInitialized", BindingFlags.Instance | BindingFlags.NonPublic)!;
                    Require(rapid.All(item => legacyField.GetValue(item) is false), "A web note initialized the legacy editing services.");
                    Report("PASS: ordinary web notes leave legacy services uninitialized.");

                    var families = (ComboBox)typeof(NoteEditorWindow).GetField("FontFamilyBox", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)!.GetValue(rapid[0])!;
                    var choice = families.SelectedItem;
                    var initialChoices = families.Items.Count;
                    typeof(NoteEditorWindow).GetMethod("PopulateInstalledFontFamilies", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(rapid[0], [families, EventArgs.Empty]);
                    Require(families.Items.Count >= initialChoices && ReferenceEquals(families.SelectedItem, choice) && !rapid[0].WorkspaceDirty,
                        "Loading installed fonts changed the selection or edited the note.");
                    Report("PASS: deferred installed fonts preserve selection and the clean baseline.");

                    discarded = WebEditorSpare.Take();
                    WebEditorSpare.ReleaseParking(discarded);
                    discarded.Dispose();
                    var cancelled = new NoteEditorWindow { DataContext = vm };
                    cancelled.EnableTabMode();
                    cancelled.LoadFromDocument(new NoteDocument { Title="Closed during initialization", Content="Preserve this text" });
                    var cancelledLoad = (Task)typeof(NoteEditorWindow).GetField("_webEditorLoad", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(cancelled)!;
                    cancelled.DisposeWorkspaceEditor();
                    Wait(cancelledLoad.WaitAsync(TimeSpan.FromSeconds(5)));
                    Require(cancelled.WebEditor!.IsDisposed, "Closing during initialization retained the browser view.");
                    var parked = (Grid)typeof(WebEditorSpare).GetField("_parkingRoot", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;
                    Require(parked.Children.Count <= 1, "Closed/opened tabs left additional views in the parking host.");
                    Report("PASS: closing during initialization disposes its controller; at most one spare remains.");
                }
            }, DispatcherPriority.Normal);
        }
        finally
        {
            Environment.SetEnvironmentVariable("SCRIBLUCENT_WEB_EDITOR", previousEditorMode);
            openingObserver?.SetValue(null, null);
            RespondToWorkspaceDialogs(ModernDialogResult.Primary, ModernDialogResult.Primary, ModernDialogResult.Primary);
            WindowCloseCascade.TryCloseOwnedWindows(dashboard);
            dashboard.Close(); Pump(100);
            File.WriteAllLines(Path.Combine(_output, "web-editor-startup.txt"), lines);
            Console.WriteLine(string.Join(Environment.NewLine, lines));
        }
    }
}
