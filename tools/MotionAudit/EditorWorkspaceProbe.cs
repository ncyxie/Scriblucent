using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using Scriblucent;
using Scriblucent.Animations;
using Scriblucent.Controls;
using Scriblucent.Models;
using Scriblucent.Services;
using Scriblucent.ViewModels;
using Scriblucent.Views;
using Scriblucent.Localization;

internal static partial class Program
{
    private static void ProbeEditorWorkspace()
    {
        ProbeWebEditorWorkspace();
        var settings = new AppSettings { EnableAutoSave = false, EnableAiFeatures = false };
        ProbeNoteCreationBeforeLibraryReady(settings, Guid.NewGuid().ToString("N"));
    }

    private static void ProbeNoteCreationBeforeLibraryReady(AppSettings settings, string runId)
    {
        LoadNativeControlResources("Light"); LocalizationService.SetCulture("en");
        MotionPolicy.Configure(MotionPreference.Off, false);
        var store = Path.Combine(_output, "stores", runId, "pending-notes");
        Directory.CreateDirectory(store);
        var seed = new MainViewModel(settings, loadPersistedContent: false, applyThemeAndCulture: false)
            { PersistenceDirectoryOverride = store };
        var existing = new NoteDocument { Title = "Existing library note", Content = "Keep this stored content." };
        seed.AddNoteFromDocument(existing);
        Require(seed.TrySaveNotes(), "Could not initialize the pending-library fixture.");
        var vm = new MainViewModel(settings, loadPersistedContent: false, applyThemeAndCulture: false)
            { PersistenceDirectoryOverride = store };
        var dashboard = new Window { DataContext = vm, Width = 800, Height = 600,
            ShowActivated = false, ShowInTaskbar = false };
        _app.MainWindow = dashboard;
        dashboard.Show();
        var service = new EditorWorkspaceService(dashboard, vm);
        service.OpenQuiz(new QuizDocument { Title = "An editor opened before Notes" });
        var window = service.Window!;
        window.ShowInTaskbar = false;
        Require(!vm.IsNotesDashboardReady, "The fixture did not exercise the initial Notes read.");
        service.Create(EditorDocumentKind.Note);
        var timeout = System.Diagnostics.Stopwatch.StartNew();
        while (!window.Sessions.Any(session => session.Key.Kind == EditorDocumentKind.Note)
            && timeout.ElapsedMilliseconds < 5000) Pump(25);
        Require(vm.IsNotesDashboardReady, "Creating a note did not await the initial Notes read.");
        var created = window.Sessions.Single(session => session.Key.Kind == EditorDocumentKind.Note);
        var tabs = (TabControl)window.FindName("EditorTabs");
        var host = (ContentControl)tabs.Template.FindName("EditorHost", tabs);
        Require(ReferenceEquals(host.Content, created.Content) && vm.Notes.Count == 2
            && vm.Notes.Any(item => item.Document.Id == created.Key.Id)
            && vm.Notes.Any(item => item.Document.Id == existing.Id && item.Document.Content == existing.Content),
            "Creating during library loading failed to select the new note or replaced stored notes.");
        Require(WindowCloseCascade.TryCloseOwnedWindows(dashboard), "The pending-library fixture could not close cleanly.");
        dashboard.Close(); Pump(50);
        Console.WriteLine("PASS workspace note creation before library ready");
    }

    private static void RespondToWorkspaceDialogs(params ModernDialogResult[] results)
    {
        var pending = new Queue<ModernDialogResult>(results);
        var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(80) };
        timer.Tick += (_, _) =>
        {
            if (Application.Current.Windows.OfType<ModernMessageDialog>().FirstOrDefault(w => w.IsVisible) is not { } dialog) return;
            var result = pending.Dequeue();
            if (pending.Count == 0) timer.Stop();
            var name = result switch { ModernDialogResult.Primary => "PrimaryButton", ModernDialogResult.Secondary => "NoButton", _ => "CancelButton" };
            ((Button)dialog.FindName(name)).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        };
        timer.Start();
    }
}
