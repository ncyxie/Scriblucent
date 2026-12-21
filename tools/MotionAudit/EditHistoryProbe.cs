using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using Scriblucent;
using Scriblucent.Animations;
using Scriblucent.Localization;
using Scriblucent.Models;
using Scriblucent.Services;
using Scriblucent.Services.WebEditor;
using Scriblucent.ViewModels;
using Scriblucent.Views;

internal static partial class Program
{
    /// <summary>A note's earlier versions live in files of their own: an old library moves over without
    /// losing a letter, saves no longer carry them, and the history window restores them.
    /// `--library-source=` also moves a copy of that library.</summary>
    private static void ProbeEditHistory(string? source)
    {
        var settings = new AppSettings { EnableAutoSave = false, EnableAiFeatures = false, EnableSpellCheck = false };
        typeof(AppSettingsService).GetField("_cachedSettings", BindingFlags.Static | BindingFlags.NonPublic)!.SetValue(null, settings);
        LoadNativeControlResources("Light"); LocalizationService.SetCulture("en"); MotionPolicy.Configure(MotionPreference.Full, false);
        var checks = new List<string>();
        void Pass(string text) { checks.Add("PASS " + text); Console.WriteLine(checks[^1]); }
        static string Store(string folder) => Path.Combine(folder, "notes.json");
        static string History(string folder) => Path.Combine(folder, "NotesHistory");
        string Folder(string name) => Directory.CreateDirectory(Path.Combine(_output, name)).FullName;

        JsonObject Line(string text) => new() { ["type"] = "paragraph", ["attrs"] = new JsonObject { ["lineHeight"] = 1.5 },
            ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text,
                ["marks"] = new JsonArray(new JsonObject { ["type"] = "textStyle", ["attrs"] = new JsonObject { ["fontFamily"] = "Calibri", ["fontSize"] = "14" } }) }) };
        var random = new Random(7);
        string Text(string name, int lines) => ScribDoc.Serialize(ScribDoc.Doc(Enumerable.Range(0, lines)
            .Select(i => Line($"{name} line {i} " + string.Join(' ', Enumerable.Range(0, 6).Select(_ => random.Next(1_000_000).ToString("x"))))).ToArray()));
        NoteDocument Note(string title, int lines, int versions) => new()
        {
            Title = title, Content = Text(title + " now", lines), ContentFormat = ScribDoc.Format, FontFamily = "Calibri", FontSize = 14,
            EditHistory = Enumerable.Range(0, versions).Select(i => new NoteEditHistoryEntry
            {
                Timestamp = DateTime.UtcNow.AddHours(i - versions), Format = ScribDoc.Format, Content = Text($"{title} version {i}", lines)
            }).Prepend(new NoteEditHistoryEntry { Timestamp = DateTime.UtcNow.AddDays(-30), Content = "Plain " + title }).Take(Math.Max(versions, 0)).ToList()
        };
        // As the app before this one wrote it.
        void WriteOld(string folder, params NoteDocument[] notes) => File.WriteAllText(Store(folder), JsonSerializer.Serialize(new NotesStoreData { Notes = [.. notes] }));
        static List<(Guid, string?, string?)> Texts(IEnumerable<NoteDocument> notes)
            => notes.OrderBy(n => n.Id).SelectMany(n => n.EditHistory.Select(v => (n.Id, v.Content, v.Format)).Prepend((n.Id, n.Content, n.ContentFormat))).ToList()!;
        static List<NoteDocument> OnDisk(string folder)
        {
            var store = JsonSerializer.Deserialize<NotesStoreData>(File.ReadAllText(Store(folder)))!;
            var notes = store.Notes.Concat(store.TrashedNotes).ToList();
            foreach (var note in notes)
            {
                note.Text.Folder = Path.Combine(folder, NoteTextStore.TextFolderName);
                foreach (var version in note.EditHistory) version.Text.Folder = History(folder);
            }
            return notes;
        }
        static bool Inside(string folder) => OnDisk(folder).SelectMany(n => n.EditHistory.Select(v => v.Text).Prepend(n.Text)).Any(text => text.Inside is { Length: > 0 });
        MainViewModel Open(string folder)
        {
            var vm = new MainViewModel(settings, loadPersistedContent: false, applyThemeAndCulture: false) { PersistenceDirectoryOverride = folder };
            vm.EnsureEditorStoreLoaded(EditorDocumentKind.Note);
            Until(() => vm.IsNotesDashboardReady, "The library did not load.");
            return vm;
        }
        static bool Writing(MainViewModel vm) => new[] { "_notesWriteInFlight", "_notesWritePending", "_saveNotesQueued" }
            .Any(name => (bool)typeof(MainViewModel).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(vm)!);
        static bool Waiting(MainViewModel vm) => vm.Notes.Concat(vm.TrashedNotes).SelectMany(n => n.Document.EditHistory.Select(v => v.Text).Prepend(n.Document.Text)).Any(text => text.Inside is { Length: > 0 });
        void Settle(MainViewModel vm)
        {
            Pump(50);
            for (var turn = 0; turn < 200 && (Writing(vm) || Waiting(vm)); turn++) { Until(() => !Writing(vm), "The library was not written."); if (Waiting(vm)) Pump(300); }
            Until(() => !Writing(vm) && !Waiting(vm), "The versions did not all move.");
        }
        double Time(Action action) { var timer = System.Diagnostics.Stopwatch.StartNew(); action(); return timer.Elapsed.TotalMilliseconds; }

        MainViewModel? main = null; Window? dashboard = null;
        try
        {
            var moved = Folder("moved");
            WriteOld(moved, Note("Long", 4000, 12), Note("Short", 3, 5), Note("New", 3, 0));
            var before = Texts(OnDisk(moved)); var size = new FileInfo(Store(moved)).Length;
            var vm = Open(moved); Settle(vm);
            Require(!Inside(moved), "The versions stayed in notes.json.");
            Require(Texts(OnDisk(moved)).SequenceEqual(before), "Moving the versions changed a text.");
            Require(new FileInfo(Path.Combine(moved, "notes.before-history.json")).Length == size, "The old library was not kept.");
            Require(Directory.GetFiles(History(moved)).Length == 17, "Not every version has its file.");
            Pass($"an old library moves over by itself, letter for letter: notes.json {size / 1048576.0:F1} MB -> {new FileInfo(Store(moved)).Length / 1048576.0:F1} MB");
            var stamps = Directory.GetFiles(History(moved)).Select(File.GetLastWriteTimeUtc).ToList();
            var bytes = File.ReadAllBytes(Store(moved));
            vm = Open(moved); Settle(vm); Pump(300);
            Require(File.ReadAllBytes(Store(moved)).SequenceEqual(bytes) && Directory.GetFiles(History(moved)).Select(File.GetLastWriteTimeUtc).SequenceEqual(stamps), "The next start wrote the library again.");
            Pass("the next start has nothing left to do");

            // Files nothing names go, an hour after they were written, but not when the library itself is gone.
            var stray = Path.Combine(History(moved), new string('a', 40) + ".gz"); File.WriteAllText(stray, "x"); File.SetLastWriteTimeUtc(stray, DateTime.UtcNow.AddHours(-2));
            Open(moved); Until(() => !File.Exists(stray), "An unused version file was not cleaned up.");
            Require(Texts(OnDisk(moved)).SequenceEqual(before), "Cleaning up took a version that is used.");
            var lost = Folder("lost"); Directory.CreateDirectory(History(lost)); stray = Path.Combine(History(lost), Path.GetFileName(stray)); File.WriteAllText(stray, "x"); File.SetLastWriteTimeUtc(stray, DateTime.UtcNow.AddHours(-2));
            Settle(Open(lost)); Pump(500);
            Require(File.Exists(stray), "With notes.json gone, the versions were deleted too.");
            var bad = Folder("bad"); Directory.CreateDirectory(History(bad)); File.WriteAllText(Store(bad), "{ broken"); File.Copy(stray, Path.Combine(History(bad), "a.gz")); File.SetLastWriteTimeUtc(Path.Combine(History(bad), "a.gz"), DateTime.UtcNow.AddHours(-2));
            vm = new MainViewModel(settings, loadPersistedContent: false, applyThemeAndCulture: false) { PersistenceDirectoryOverride = bad };
            vm.EnsureEditorStoreLoaded(EditorDocumentKind.Note); Until(() => vm.NotesEditorLoadFailed, "A broken library was not reported."); Pump(300);
            Require(File.Exists(Path.Combine(History(bad), "a.gz")), "With a broken library, the versions were deleted.");
            Pass("clean-up removes only what nothing names, and nothing when the library is missing or broken");

            // Hundreds of small versions: a save asked at once does not wait for them all.
            var many = Folder("many");
            WriteOld(many, [.. Enumerable.Range(0, 10).Select(i => Note("Many " + i, 3, 99))]); before = Texts(OnDisk(many));
            vm = Open(many); Pump(20);
            vm.Notes[0].Document.Title = "Renamed"; vm.Notes[0].Document.LastModified = DateTime.Now;
            var waited = Time(() => Require(vm.TrySaveNotes(), "A save during the move failed."));
            Require(OnDisk(many).Any(n => n.Title == "Renamed"), "The save during the move is not on the disk.");
            var all = Time(() => Settle(vm));
            Require(Texts(OnDisk(many)).SequenceEqual(before) && !Inside(many), "Moving many versions changed a text.");
            Console.WriteLine($"INFO 990 small versions: a save meanwhile took {waited:F0} ms, all moved {all:F0} ms later");
            Pass("a save asked while hundreds of versions move is done in between");

            if (source is not null)
            {
                var own = Folder("own"); File.Copy(Store(source), Store(own)); before = Texts(OnDisk(own)); size = new FileInfo(Store(own)).Length;
                vm = Open(own); Settle(vm);
                Require(!Inside(own) && Texts(OnDisk(own)).SequenceEqual(before), "Moving the given library changed a text.");
                Pass($"the given library: {before.Count} texts unchanged, {size / 1048576.0:F1} MB -> {new FileInfo(Store(own)).Length / 1048576.0:F1} MB");
            }

            // The editor, its history window, and a hundred versions of a long note.
            var edited = Folder("edited");
            WriteOld(edited, Note("Long", 16000, 99), Note("Small", 3, 0));
            size = new FileInfo(Store(edited)).Length;
            main = vm = Open(edited);
            var moving = Time(() => Settle(vm));
            Console.WriteLine($"INFO 99 versions of a long note moved in {moving:F0} ms: {size / 1048576.0:F1} MB -> {new FileInfo(Store(edited)).Length / 1048576.0:F1} MB, files {Directory.GetFiles(History(edited)).Sum(f => new FileInfo(f).Length) / 1048576.0:F1} MB");
            dashboard = new Window { DataContext = vm, Content = new TextBlock { Text = "Edit history probe" }, Width = 800, Height = 600, ShowInTaskbar = false };
            _app.MainWindow = dashboard; dashboard.Show();
            var service = new EditorWorkspaceService(dashboard, vm);
            (EditorSession Session, NoteEditorWindow Editor, NoteDocument Note) Edit(string title)
            {
                var card = vm.Notes.Single(n => n.Document.Title == title); service.OpenNote(card);
                var session = service.Window!.Sessions.Single(s => s.Key.Id == card.Document.Id); var editor = (NoteEditorWindow)session.Editor;
                Until(() => editor.WebEditorDocumentReady, "The note did not load.");
                return (session, editor, card.Document);
            }
            void Type(NoteEditorWindow editor, string text) => editor.WebEditor!.Command(EditorCommand.Paste, new JsonObject { ["text"] = text });
            var (session, editor, small) = Edit("Small"); var first = small.Content;
            Type(editor, "FIRST ");
            var saving = Time(() => Require(service.Window!.SaveSession(session, false), "The small note did not save."));
            Type(editor, "SECOND ");
            var again = Time(() => Require(service.Window!.SaveSession(session, false), "The small note did not save again."));
            Require(small.EditHistory.Count == 2 && small.EditHistory[0].Content == first && small.EditHistory.All(v => v.Text.Inside is null), "A save did not keep the earlier text in a file.");
            Require(Texts(OnDisk(edited)).SequenceEqual(Texts(vm.Notes.Select(n => n.Document))), "The library on the disk differs from the open one.");
            var (longSession, longEditor, long_) = Edit("Long"); var current = long_.Content;
            Type(longEditor, "FIRST ");
            var savingLong = Time(() => Require(service.Window!.SaveSession(longSession, false), "The long note did not save."));
            Require(long_.EditHistory.Count == 100 && long_.EditHistory[^1].Content == current, "The long note's earlier text was not kept.");
            Console.WriteLine($"INFO saves with 99 long versions: small note {saving:F0} and {again:F0} ms, long note {savingLong:F0} ms");
            Pass("saving a note keeps its earlier text in a file, with the library whole on the disk");

            // The real button and window: the previews, then Restore.
            EditHistoryWindow Shown(NoteEditorWindow owner, Action<EditHistoryWindow> act)
            {
                EditHistoryWindow? seen = null; Exception? failure = null;
                var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(30) };
                timer.Tick += (_, _) =>
                {
                    if (Application.Current.Windows.OfType<EditHistoryWindow>().FirstOrDefault(w => w.IsVisible) is not { } window) return;
                    timer.Stop(); seen = window;
                    try { act(window); } catch (Exception error) { failure = error; if (window.IsVisible) window.Close(); }
                };
                timer.Start();
                typeof(NoteEditorWindow).GetMethod("EditHistoryButton_Click", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(owner, [owner, new RoutedEventArgs()]);
                if (failure is not null) throw failure;
                return seen ?? throw new InvalidOperationException("The history window did not open.");
            }
            static string Preview(EditHistoryWindow window, int row) => (string)((ListBox)window.FindName("HistoryListBox")).Items[row].GetType().GetProperty("PreviewText")!.GetValue(((ListBox)window.FindName("HistoryListBox")).Items[row])!;
            static void Click(EditHistoryWindow window, int row)
            {
                ((ListBox)window.FindName("HistoryListBox")).SelectedIndex = row;
                typeof(EditHistoryWindow).GetMethod("RestoreButton_Click", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, [window, new RoutedEventArgs()]);
            }
            var opened = System.Diagnostics.Stopwatch.StartNew(); double rows = 0, previews = 0;
            Shown(longEditor, window =>
            {
                rows = opened.Elapsed.TotalMilliseconds;
                Until(() => Preview(window, 0).StartsWith("Long now line 0", StringComparison.Ordinal) && Preview(window, 1).Length > 0 && Preview(window, 4).Length > 0, "The previews did not appear: " + Preview(window, 0));
                previews = opened.Elapsed.TotalMilliseconds;
                Pump(400); SaveControlCapture((FrameworkElement)window.Content, "history-window");
                Click(window, 0);
            });
            Console.WriteLine($"INFO history window: open after {rows:F0} ms, first previews after {previews:F0} ms");
            Until(() => long_.Content == current, "Restoring did not bring the version back.");
            longEditor.WebEditor!.Command(EditorCommand.Undo); Wait(longEditor.WebEditor.FlushAsync());
            Require(ScribDocText.Plain(ScribDoc.Parse(longEditor.WebEditor.Mirror!.Content)).StartsWith("FIRST Long now", StringComparison.Ordinal), "Undo did not take the restored version back.");
            Require(service.Window!.SaveSession(longSession, false) && long_.EditHistory.Count == 100, "Saving after the undo failed.");
            Pass("the history window shows the versions, restores one, and undo takes it back");

            File.Delete(Path.Combine(History(edited), small.EditHistory[0].Text.File!)); var kept = small.Content; var count = small.EditHistory.Count;
            service.Window.FocusDocument(session.Key); Pump(400);
            Shown(editor, window =>
            {
                var last = ((ListBox)window.FindName("HistoryListBox")).Items.Count - 1;
                Until(() => Preview(window, last) == LocalizationService.GetString("EditHistoryUnreadablePreview"), "A lost version is not marked: " + Preview(window, last));
                Click(window, last);
            });
            Pump(300);
            Require(small.Content == kept && small.EditHistory.Count == count && editor.WebEditor!.Mirror!.Content == kept, "Restoring a lost version touched the note.");
            Pass("a version whose file is lost is marked, and restoring it leaves the note alone");

            var texts = Texts(OnDisk(edited));
            RespondToWorkspaceDialogs(Enumerable.Repeat(ModernDialogResult.Primary, 4).ToArray());
            WindowCloseCascade.TryCloseOwnedWindows(dashboard);
            main = vm = Open(edited); Settle(vm);
            Require(Texts(vm.Notes.Select(n => n.Document)).SequenceEqual(texts), "Closed and opened again, the library differs.");
            Pass("closed and opened again, every version is as it was");
        }
        finally
        {
            RespondToWorkspaceDialogs(Enumerable.Repeat(ModernDialogResult.Primary, 12).ToArray());
            if (dashboard is not null) { WindowCloseCascade.TryCloseOwnedWindows(dashboard); dashboard.Close(); }
            File.WriteAllLines(Path.Combine(_output, "edit-history.txt"), checks);
        }
    }
}
