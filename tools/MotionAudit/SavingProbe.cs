using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Scriblucent;
using Scriblucent.Animations;
using Scriblucent.Controls;
using Scriblucent.Library;
using Scriblucent.Localization;
using Scriblucent.Models;
using Scriblucent.Services;
using Scriblucent.Services.WebEditor;
using Scriblucent.ViewModels;
using Scriblucent.Views;

internal static partial class Program
{
    /// <summary>
    /// A document that saves itself, as a person meets it: typing and pausing, going on typing, another
    /// tab, another window, a disk that does not answer or refuses, closing at any of these moments, and
    /// the way back to an earlier version. One kind of document a run (--saving --kind=Quiz).
    /// </summary>
    private static void ProbeSavingByItself(EditorDocumentKind kind, string theme)
    {
        var settings = new AppSettings { EnableAiFeatures = false, EnableSpellCheck = false };
        typeof(AppSettingsService).GetField("_cachedSettings", BindingFlags.Static | BindingFlags.NonPublic)!.SetValue(null, settings);
        LoadNativeControlResources(theme); LocalizationService.SetCulture("en"); MotionPolicy.Configure(MotionPreference.Full, false);
        var store = Path.Combine(_output, "store-" + kind + theme); if (Directory.Exists(store)) Directory.Delete(store, true);
        Directory.CreateDirectory(store); File.WriteAllText(Path.Combine(store, "blocked"), "in the way of a folder");
        var vm = new MainViewModel(settings, false, false) { PersistenceDirectoryOverride = store };
        Require(vm.Notes.TrySave(), "Could not initialize the isolated library.");
        foreach (var each in Enum.GetValues<EditorDocumentKind>()) vm.EnsureEditorStoreLoaded(each);
        Until(() => vm.Notes.IsReady && new[] { vm.LibraryOf(EditorDocumentKind.Flashcards), vm.LibraryOf(EditorDocumentKind.Quiz), vm.LibraryOf(EditorDocumentKind.MindMap) }.All(l => l!.IsReady), "The libraries did not load.");
        var dashboard = new Window { DataContext = vm, Content = new TextBlock { Text = "Saving" }, Width = 700, Height = 500, ShowInTaskbar = false };
        _app.MainWindow = dashboard; dashboard.Show();
        var service = new EditorWorkspaceService(dashboard, vm); var input = new PostedInput(Pump);
        var failed = 0; var lines = new List<string>();
        void Check(bool ok, string what) { if (!ok) failed++; lines.Add((ok ? "PASS " : "FAIL ") + what); Console.WriteLine(lines[^1]); }
        bool Soon(Func<bool> met, int ms) { var wait = Stopwatch.StartNew(); while (!met() && wait.ElapsedMilliseconds < ms) Pump(15); return met(); }
        string Text(string key) => LocalizationService.GetString(key);
        int Dialogs() => _app.Windows.OfType<ModernMessageDialog>().Count(w => w.IsVisible);

        var library = vm.LibraryOf(kind); var isNote = kind == EditorDocumentKind.Note;
        string Disk() { try { return string.Concat(Directory.GetFiles(store, "*.json", SearchOption.AllDirectories).Where(f => !f.Contains("-history")).Select(File.ReadAllText)); } catch (IOException) { return ""; } }
        ILibraryDocument? Known(Guid id) => library?.Find(id)?.Document;
        string Title(Guid id) => isNote ? vm.Notes.Items.First(n => n.Document.Id == id).Document.Title : Known(id)!.Title;

        ILibraryDocument Made(string title) => kind switch
        {
            EditorDocumentKind.Flashcards => new FlashcardSetDocument { Title = title, Cards = [new() { Question = "What is a cell?", Answer = "The smallest unit of life" }, new() { Question = "What is tissue?", Answer = "Cells of one kind" }] },
            EditorDocumentKind.Quiz => new QuizDocument { Title = title, Questions = [new() { Question = "What is a cell?", Type = QuizQuestionType.SingleChoice, Options = [new() { Text = "A unit of life", IsCorrect = true }, new() { Text = "A phone" }] }] },
            _ => new MindMapDocument { Title = title, Root = new() { Text = "Cells", Children = [new() { Text = "Nucleus" }, new() { Text = "Membrane" }] } }
        };
        EditorSession Session(Guid id) => service.Window!.Sessions.Single(s => s.Key.Id == id);
        EditorSession Open(string title, bool draft = false)
        {
            Guid id;
            if (isNote)
            {
                var note = vm.Notes.AddFromFile(new NoteDocument { Title = title, Content = ScribDoc.Serialize(ScribDoc.FromPlainText("A cell is the smallest unit of life.")), ContentFormat = ScribDoc.Format });
                Require(vm.Notes.TrySave(), "fixture"); id = note.Document.Id; service.OpenNote(note);
                Until(() => ((NoteEditorWindow)Session(id).Editor).WebEditorDocumentReady, "The note did not open.");
            }
            else
            {
                var document = Made(title); id = document.Id;
                if (!draft) { bool? saved = null; library!.CommitFromEditor(document, r => saved = r); library.FinishSaving(TimeSpan.FromSeconds(10)); Require(saved == true, "fixture"); document = Known(id)!; }
                if (document is FlashcardSetDocument set) service.OpenFlashcards(set, draft); else if (document is QuizDocument quiz) service.OpenQuiz(quiz, draft); else service.OpenMindMap((MindMapDocument)document, draft);
            }
            service.Window!.ShowInTaskbar = false; Pump(700);
            EditMode(Session(id));
            return Session(id);
        }
        // A quiz with questions opens to be taken.
        void EditMode(EditorSession s) { if (s.Editor is QuizPreviewWindow { IsEditMode: false } quiz) { quiz.IsEditMode = true; Pump(400); } }
        TextBox Field(EditorSession s, string name = "TitleTextBox") => (TextBox)s.Content.FindName(name);
        void Focus(EditorSession s) { var title = Field(s); service.Window!.Activate(); title.Focus(); Keyboard.Focus(title); title.CaretIndex = title.Text.Length; Pump(60); }
        void Type(EditorSession s, string what) { var title = Field(s); if (!title.IsKeyboardFocused) Focus(s); input.Type(title, what); if (!title.Text.EndsWith(what)) Console.WriteLine($"  typed '{what}' into {Keyboard.FocusedElement}, window active {service.Window!.IsActive}, title '{title.Text}', enabled {title.IsEnabled}, read-only {title.IsReadOnly}, visible {title.IsVisible}"); }
        string Header(EditorSession s) { var tabs = (TabControl)service.Window!.FindName("EditorTabs"); return string.Join("", ControlTree(tabs.Items.OfType<TabItem>().Single(t => Contains(t, s))).OfType<TextBlock>().Select(t => t.Text)); }
        bool Contains(TabItem tab, EditorSession s) => Tab(s) == tab;
        TabItem Tab(EditorSession s) { var map = (System.Collections.IDictionary)typeof(EditorWorkspaceWindow).GetField("_tabsByDocumentId", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(service.Window)!; var state = map[s.Key]!; return (TabItem)state.GetType().GetProperty("TabItem")!.GetValue(state)!; }
        void Picture(EditorSession s, string name) { service.Window!.UpdateLayout(); SaveControlCapture((FrameworkElement)service.Window.Content, $"{kind}-{theme}-{name}"); }

        EditorWorkspaceWindow.SavesByItself = true;
        try
        {
            // 1. A pause in the typing.
            var a = Open("Biology"); var b = Open("Chemistry"); var window = service.Window!;
            Check(!a.IsDirty && !b.IsDirty, "opening changes nothing");
            window.FocusDocument(a.Key); Pump(500); var title = Field(a);
            var asked = Stopwatch.StartNew(); Type(a, " one"); var typed = asked.ElapsedMilliseconds;
            Check(a.IsDirty && !Disk().Contains("Biology one"), "typing is not written at once");
            Check(Soon(() => !a.IsDirty && Disk().Contains("Biology one"), 6000), $"saved by itself {asked.ElapsedMilliseconds - typed} ms after the last key");
            Check(asked.ElapsedMilliseconds - typed is > 1700 and < 3500, "about two seconds after it");
            Pump(400);
            Check(a.Status!.Feedback == EditorSaveFeedback.Saved && a.Status.IsVisible && a.Status.Text == Text("Saved"), "says Saved");
            Pump(2500); Check(a.Status.Feedback == EditorSaveFeedback.Saved && a.Status.IsVisible, "and goes on saying it"); Picture(a, "saved");
            Check(!Header(a).Contains('•') && Dialogs() == 0, "no dot on the tab, no question");

            // 2. Where the caret is, and a space just typed.
            Type(a, " two "); var caret = title.CaretIndex; Soon(() => !a.IsDirty && !a.IsSaving, 5000); Pump(200);
            Check(!a.IsDirty && title.Text.EndsWith("one two ") && title.CaretIndex == caret && title.IsKeyboardFocused, "a save leaves the space under the caret, the caret and the keyboard alone");
            Type(a, "three"); Check(title.Text.EndsWith("one two three"), "typing goes on after it");
            if (Field(a, "TagsTextBox") is { } tags)
            {
                tags.Text = "exam, bio "; if (tags.IsVisible) { tags.Focus(); tags.CaretIndex = tags.Text.Length; }
                Soon(() => !a.IsDirty && !a.IsSaving, 6000); Check(!a.IsDirty && tags.Text == "exam, bio " && Disk().Contains("\"bio\""), "tags are saved and their field is left as typed");
            }

            // 3. Typing without a pause: not at every key.
            var file = Stopwatch.StartNew(); var writes = 0; var saving = false;
            while (file.ElapsedMilliseconds < 4500) { Type(a, "x"); Pump(150); if (a.IsSaving && !saving) writes++; saving = a.IsSaving; }
            Check(writes == 0 && a.IsDirty, "typing without a pause is not interrupted");

            // 4. Another tab, another window.
            asked.Restart(); window.FocusDocument(b.Key); Check(Soon(() => !a.IsDirty, 1700), $"leaving the tab saves it ({asked.ElapsedMilliseconds} ms)");
            Type(b, " left"); asked.Restart(); dashboard.Activate(); Pump(30);
            // A browser page in the window keeps a private desktop from bringing another one forward.
            if (window.IsActive && !PostedInput.RealPointer) typeof(Window).GetMethod("OnDeactivated", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, [EventArgs.Empty]);
            Check(Soon(() => !b.IsDirty, 1500), $"leaving the window saves it ({asked.ElapsedMilliseconds} ms)");
            window.Activate(); Pump(300);

            // 5. A disk that does not answer.
            var target = Directory.GetFiles(store, "*.json", SearchOption.AllDirectories).Single(f => File.ReadAllText(f).Contains("Chemistry left"));
            var stop = 0d; var beat = Stopwatch.StartNew(); var last = 0d;
            var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(15), DispatcherPriority.Render, (_, _) => { var now = beat.Elapsed.TotalMilliseconds; stop = Math.Max(stop, now - last); last = now; }, _app.Dispatcher);
            using (var held = new HeldFile(target))
            {
                Type(b, " silent"); Pump(100); stop = 0;
                Check(Soon(() => b.IsSaving, 4000), "a save begins"); Pump(1300);
                Check(b.Status!.Feedback == EditorSaveFeedback.Saving && b.Status.IsVisible, "a slow one says Saving"); var before = stop; Picture(b, "saving"); Pump(50); stop = before;
                Type(b, " more"); Check(b.Status.Feedback != EditorSaveFeedback.Saved && b.IsDirty, "what is typed meanwhile is unsaved"); Pump(900);
                Check(stop < 120, $"the window goes on while the disk does not answer (longest stand {stop:0} ms)");
            }
            timer.Stop();
            Check(Soon(() => !b.IsDirty && Disk().Contains("silent more"), 6000), "all of it is saved when it answers");

            // 6. Closing in the middle of a save, with more typed since.
            using (var held = new HeldFile(target))
            {
                Type(b, " closing"); Soon(() => b.IsSaving, 4000); Type(b, " now"); using var free = new Timer(_ => held.Release(), null, 700, Timeout.Infinite);
                asked.Restart(); window.CloseDocument(b.Key); Pump(100);
            }
            Check(b.IsDisposed && Dialogs() == 0 && Disk().Contains("closing now"), $"closing in the middle of a save asks nothing and loses nothing ({asked.ElapsedMilliseconds} ms)");

            // 7. A disk that refuses: told, tried again, never in the way.
            vm.PersistenceDirectoryOverride = Path.Combine(store, "blocked"); Type(a, " refused");
            Check(Soon(() => a.SaveFailed, 9000) && a.Status!.Feedback == EditorSaveFeedback.Failed && Dialogs() == 0, "a refused save is told beside the title, with no dialog"); Pump(400);
            Check(Header(a).Contains('•') && a.IsDirty, "and by a dot on its tab"); Picture(a, "failed");
            Type(a, "!"); Check(a.Status.Feedback == EditorSaveFeedback.Failed, "typing does not hide it");
            RespondToWorkspaceDialogs(ModernDialogResult.Cancel); window.CloseDocument(a.Key); Pump(300); Check(!a.IsDisposed && Dialogs() == 0, "closing it asks, and Cancel leaves it open");
            vm.PersistenceDirectoryOverride = store; asked.Restart();
            Check(Soon(() => !a.IsDirty && !a.SaveFailed, 14000) && Disk().Contains("refused!"), $"it is tried again by itself ({asked.ElapsedMilliseconds} ms)"); Pump(300);
            Check(!Header(a).Contains('•') && a.Status.Feedback == EditorSaveFeedback.Saved, "and the dot is gone");

            // 8. Closing what cannot be saved.
            vm.PersistenceDirectoryOverride = Path.Combine(store, "blocked"); Type(a, " again");
            var picture = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(60) };
            var step = 0; picture.Tick += (_, _) =>
            {
                if (_app.Windows.OfType<ModernMessageDialog>().FirstOrDefault(w => w.IsVisible && w.IsLoaded) is not { } dialog) return;
                step++; if (step == 5) { dialog.UpdateLayout(); SaveControlCapture((FrameworkElement)dialog.Content, $"{kind}-{theme}-close"); vm.PersistenceDirectoryOverride = store; ((Button)dialog.FindName("PrimaryButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); picture.Stop(); }
            };
            picture.Start(); window.CloseDocument(a.Key); picture.Stop(); Pump(200);
            Check(a.IsDisposed && step == 5 && Disk().Contains("refused! again"), "Try again saves and closes");
            var c = Open("Physics"); window = service.Window!; vm.PersistenceDirectoryOverride = Path.Combine(store, "blocked"); Type(c, " lost");
            RespondToWorkspaceDialogs(ModernDialogResult.Secondary); window.CloseDocument(c.Key); Pump(200); vm.PersistenceDirectoryOverride = store;
            Check(c.IsDisposed && Title(c.Key.Id) == "Physics", "Close anyway closes without it");

            // 9. Closing right after typing.
            var d = Open("Geology"); window = service.Window!; Type(d, " quick"); window.CloseDocument(d.Key); Pump(100);
            Check(d.IsDisposed && Dialogs() == 0 && Disk().Contains("Geology quick"), "closing at once after typing saves without a question");

            // 10. Something only the kind's own fields hold.
            var e = Open("Deeper"); window = service.Window!;
            if (e.Editor is MindMapPreviewWindow)
            {
                var root = (MindMapNode)typeof(MindMapPreviewWindow).GetField("_root", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(e.Editor)!; root.IsBold = true; root.Note = "Remember";
                window.CloseDocument(e.Key); var stored = ((MindMapDocument)Known(e.Key.Id)!).Root; Check(stored is { IsBold: true, Note: "Remember" }, "bold and a node's note survive closing");
            }
            else if (e.Editor is NoteEditorWindow note)
            {
                note.WebEditor!.Command(EditorCommand.Paste, new JsonObject { ["text"] = "Pasted words " }); asked.Restart();
                Check(Soon(() => !e.IsDirty && vm.Notes.Items.First(n => n.Document.Id == e.Key.Id).Document.Content.Contains("Pasted words"), 7000), $"text typed in the page is saved by itself ({asked.ElapsedMilliseconds} ms)");
                note.WebEditor.Command(EditorCommand.Paste, new JsonObject { ["text"] = "Last words " }); window.CloseDocument(e.Key);
                Check(vm.Notes.Items.First(n => n.Document.Id == e.Key.Id).Document.Content.Contains("Last words"), "and the last words before closing are too");
            }
            else window.CloseDocument(e.Key);
            Pump(200);

            // 11. New ones: untouched, and made by AI.
            if (!isNote)
            {
                var count = library!.Items.Count(); service.Create(kind); Pump(2600); var fresh = service.Window!.Sessions.Last(); service.Window.CloseDocument(fresh.Key); Pump(200);
                Check(fresh.IsDisposed && Dialogs() == 0 && library.Items.Count() == count, "an untouched new one is gone without a trace");
                var made = Open("Made by AI", draft: true); Check(Soon(() => !made.IsDirty && Disk().Contains("Made by AI"), 5000), "one made by AI is saved as it is"); service.Window!.CloseDocument(made.Key); Pump(200);
            }

            // 12. History: the version it was opened in, back in the same place.
            var first = Open("Left"); var h = Open("History"); var right = Open("Right"); window = service.Window!; window.FocusDocument(h.Key); Pump(300);
            Type(h, " changed"); Soon(() => !h.IsDirty, 5000); Type(h, " twice"); Soon(() => !h.IsDirty, 5000);
            var versions = isNote ? vm.Notes.Items.First(n => n.Document.Id == h.Key.Id).Document.EditHistory : library!.Versions(h.Key.Id);
            Check(versions.Count == 1 && versions[0].Title == "History", $"two saves, one version: the one it was opened in ({versions.Count})");
            var tabs = (TabControl)window.FindName("EditorTabs"); var place = tabs.Items.IndexOf(Tab(h));
            var more = (Button)h.Content.FindName("MoreMenuButton");
            var turn = 0; var choose = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
            choose.Tick += (_, _) =>
            {
                if (_app.Windows.OfType<EditHistoryWindow>().FirstOrDefault(w => w.IsVisible) is not { } history) return;
                if (++turn < 8) return;
                choose.Stop(); history.UpdateLayout(); SaveControlCapture((FrameworkElement)history.Content, $"{kind}-{theme}-history");
                var words = string.Join("|", ControlTree(history).OfType<TextBlock>().Where(t => t.IsVisible).Select(t => new System.Windows.Documents.TextRange(t.ContentStart, t.ContentEnd).Text));
                Check(words.Contains(Text("EditHistoryOpened")) && words.Contains(isNote ? "smallest unit" : "Cell", StringComparison.OrdinalIgnoreCase), "it tells which version was opened and what is in it");
                history.GetType().GetMethod("RestoreButton_Click", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(history, [history, new RoutedEventArgs()]);
            };
            choose.Start(); input.Click(more, new Point(more.ActualWidth / 2, more.ActualHeight / 2), 450); Check(ChooseInMenu(input, Text("History")), "the menu offers its history"); Soon(() => turn >= 8 && Title(h.Key.Id) == "History", 6000); choose.Stop(); Pump(700);
            var back = Session(h.Key.Id);
            Check(Title(h.Key.Id) == "History" && Field(back).Text == "History" && !back.IsDirty, "the version is back, in the editor and in the library");
            Check(tabs.Items.IndexOf(Tab(back)) == place && tabs.SelectedItem == Tab(back), "in the same tab");
            versions = isNote ? vm.Notes.Items.First(n => n.Document.Id == h.Key.Id).Document.EditHistory : library!.Versions(h.Key.Id);
            Check(versions.Count == 2 && versions[^1].Title == "History changed twice", "and what it replaced can be brought back too"); Picture(back, "restored");
            EditMode(back); Focus(back); Type(back, " after"); Check(Soon(() => !back.IsDirty && Disk().Contains("History after"), 6000), "editing goes on and is saved");

            // 13. The whole window.
            foreach (var each in Scriblucent.Library.DocumentKinds.All) vm.EnsureEditorStoreLoaded(each);
            var backup = Path.Combine(_output, "backup.zip"); Type(back, " end"); Check(back.IsDirty && service.SaveOpen(), "what is typed is saved for a backup");
            var written = vm.BackUpAsync(backup); Soon(() => written.IsCompleted, 10000);
            using (var zip = System.IO.Compression.ZipFile.OpenRead(backup)) Check(written.IsCompletedSuccessfully && zip.Entries.Where(e => !e.FullName.Contains("istory")).Any(e => { using var reader = new StreamReader(e.Open()); return reader.ReadToEnd().Contains("History after end"); }), "and the last key is in it");
            Type(back, " too"); window.Close(); Pump(300); Check(!window.IsVisible && Dialogs() == 0 && Disk().Contains("History after end too"), "closing the window saves without a question");
        }
        finally
        {
            EditorWorkspaceWindow.SavesByItself = false; vm.PersistenceDirectoryOverride = store;
            service.Window?.CloseAfterPreflight(); dashboard.Close(); File.WriteAllLines(Path.Combine(_output, "saving.txt"), lines);
        }
        Require(failed == 0, $"{failed} checks failed.");
    }
}
