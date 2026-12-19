using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Scriblucent;
using Scriblucent.Animations;
using Scriblucent.Controls.PageTree;
using Scriblucent.Localization;
using Scriblucent.Models;
using Scriblucent.Services;
using Scriblucent.ViewModels;

internal static partial class Program
{
    /// <summary>The side panel's tabs in the real editor window: each kind listed, opened, made,
    /// found and remembered, docked and floating, with a thousand quizzes in the library.</summary>
    private static void ProbePageTreeTypes(string theme)
    {
        var store = Path.Combine(_output, "types-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(store);
        var biology = Guid.NewGuid(); var history = Guid.NewGuid(); var exams = Guid.NewGuid();
        var note = new NoteDocument { Title = "Cell biology", Content = "<p>A few lines.</p>" };
        var cells = new FlashcardSetDocument { Title = "Cell flashcards", GroupId = biology, Cards = [new FlashcardItem { Question = "What is a cell?", Answer = "The unit of life." }] };
        FlashcardSetDocument[] sets = [cells, new() { Title = "Genetics flashcards", GroupId = biology }, new() { Title = "Dates", IsPinned = true }, new() { Title = "Verbs" }];
        var quizzes = Enumerable.Range(0, 1000).Select(i => new QuizDocument { Title = $"Quiz {i:0000}", GroupId = i < 40 ? history : i < 80 ? exams : null, IsPinned = i is 3 or 500 }).ToList();
        File.WriteAllText(Path.Combine(store, "notes.json"), JsonSerializer.Serialize(new NotesStoreData { Notes = [note, new NoteDocument { Title = "Journal", Content = "<p>Text.</p>" }] }));
        File.WriteAllText(Path.Combine(store, "flashcard-sets.json"), JsonSerializer.Serialize(new FlashcardSetStoreData
        { Sets = [.. sets], Groups = [new FlashcardSetGroupData { GroupId = biology, Name = "Biology", NameVersion = 1, SortOrder = 0, BackgroundColor = "#ECFDF3" }] }));
        File.WriteAllText(Path.Combine(store, "quizzes.json"), JsonSerializer.Serialize(new QuizStoreData
        { Quizzes = quizzes, Groups = [new QuizGroupData { GroupId = history, Name = "History", NameVersion = 1, SortOrder = 0 }, new QuizGroupData { GroupId = exams, Name = "Exams", NameVersion = 1, SortOrder = 1 }] }));
        var settings = new AppSettings { Theme = theme, LastView = "Notes", EnableAutoSave = false, EnableAiFeatures = false, EnableSpellCheck = false, NoteNavigatorPinned = false,
            FlashcardSortOptionKey = "title-asc", QuizSortOptionKey = "title-asc", MindMapSortOptionKey = "title-asc" };
        AppSettingsService.SettingsDirectoryOverride = store;
        typeof(AppSettingsService).GetField("_cachedSettings", BindingFlags.NonPublic | BindingFlags.Static)!.SetValue(null, settings);
        ThemeManager.SetTheme(theme); LoadNativeControlResources(theme); LocalizationService.SetCulture("en"); MotionPolicy.Configure(MotionPreference.Full, false);
        var main = new MainWindow(settings) { Width = 900, Height = 700, Left = 900, Top = 20, WindowStartupLocation = WindowStartupLocation.Manual };
        _app.MainWindow = main;
        var vm = (MainViewModel)main.DataContext; vm.PersistenceDirectoryOverride = store;
        var failures = new List<string>();
        void Check(bool ok, string what) { Console.WriteLine((ok ? "  ok   " : "  FAIL ") + what); if (!ok) failures.Add(what); }
        main.Show();
        var loading = (FrameworkElement)main.FindName("DashboardLoadingLayer");
        WaitLoading(() => vm.IsActiveDashboardReady && loading.Visibility == Visibility.Collapsed, 30000); Pump(600);
        main.EditorWorkspace.ShowPageNavigator(); Pump(1200);
        var window = main.EditorWorkspace.Window ?? throw new Exception("No editor window.");
        window.WindowStartupLocation = WindowStartupLocation.Manual; window.Left = 10; window.Top = 10; window.Width = 1400; window.Height = 820; Pump(900);
        var input = new PostedInput(Pump);
        T Field<T>(string name) => (T)typeof(EditorWorkspaceWindow).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
        T Named<T>(string name) => (T)window.FindName(name);
        var tree = Named<PageTreeView>("PagesTree"); var search = Named<TextBox>("PagesSearch"); var tabs = Named<TabControl>("EditorTabs");
        var list = (ListBox)tree.FindName("List"); var status = (TextBlock)tree.FindName("Status");
        ScrollViewer Viewer() => (ScrollViewer)list.Template.FindName("Viewer", list);
        RadioButton Tab(EditorDocumentKind kind) => Named<RadioButton>(kind switch { EditorDocumentKind.Note => "PagesTabNotes", EditorDocumentKind.Flashcards => "PagesTabFlashcards", EditorDocumentKind.Quiz => "PagesTabQuizzes", _ => "PagesTabMindMaps" });
        static Point Middle(FrameworkElement e) => new(e.ActualWidth / 2, e.ActualHeight / 2);
        void Choose(EditorDocumentKind kind) { input.Click(Tab(kind), Middle(Tab(kind))); Pump(500); }
        PageRow Row(string title, PageRowKind kind = PageRowKind.Page) => tree.Model!.Rows.First(r => r.Kind == kind && r.Title == title);
        FrameworkElement Face(PageRow row)
        {
            list.ScrollIntoView(row); list.UpdateLayout();
            var item = (ListBoxItem)list.ItemContainerGenerator.ContainerFromItem(row);
            return (FrameworkElement)VisualTreeHelper.GetChild((ContentPresenter)item.Template.FindName("Body", item), 0);
        }
        Point At(PageRow row, double x = 120) { var face = Face(row); return face.TranslatePoint(new Point(x < 0 ? face.ActualWidth + x : x, face.ActualHeight / 2), list); }
        string Shape(int count = 12) => string.Join(" | ", tree.Model!.Rows.Take(count).Select(r => (r.IsHeader ? "#" : "") + r.Title));
        bool Front(EditorDocumentKind kind, Guid? id = null) => Field<EditorSession?>("_activeSession") is { } active && active.Key.Kind == kind && (id is null || active.Key.Id == id);
        var shots = 0;
        void Shot(string name)
        {
            NoteMotionNative.BringToForeground(window); Pump(450);
            NoteMotionNative.GetWindowRect(new WindowInteropHelper(window).Handle, out var r);
            NoteMotionNative.Capture(new Rect(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top), Path.Combine(_output, $"types-{++shots:D2}-{name}-{theme.ToLowerInvariant()}.png"));
        }
        ContextMenu? Menu() => PresentationSource.CurrentSources.OfType<HwndSource>().Select(s => s.RootVisual).OfType<FrameworkElement>()
            .SelectMany(root => Below(root)).OfType<ContextMenu>().FirstOrDefault(m => m.IsOpen);
        static IEnumerable<DependencyObject> Below(DependencyObject root)
        {
            yield return root;
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++) foreach (var child in Below(VisualTreeHelper.GetChild(root, i))) yield return child;
        }

        // ---- Notes first, as ever
        Check(tree.Kind == EditorDocumentKind.Note && Tab(EditorDocumentKind.Note).IsChecked == true && Named<TextBlock>("PagesTitle").Text == "Pages", "a panel never used before opens on the notes");
        Check(status.Visibility == Visibility.Collapsed, "the notes list says nothing of itself");
        input.Click(list, At(Row("Cell biology"))); Pump(1500);
        Shot("notes");

        // ---- Flashcards
        Choose(EditorDocumentKind.Flashcards);
        WaitLoading(() => vm.TreeSource(EditorDocumentKind.Flashcards).State == TreeSourceState.Listed, 15000); Pump(500);
        Check(Shape() == "#Favorites | Dates | #Biology | Cell flashcards | Genetics flashcards | #Ungrouped | Dates | Verbs", "flashcards are read when first shown, in their groups: " + Shape());
        // Looked at as they are: asking the list to lay itself out would mend what is being checked.
        bool LinesRight() => tree.Model!.Rows.All(r => list.ItemContainerGenerator.ContainerFromItem(r) is ListBoxItem item
            && item.Template.FindName("SectionLine", item) is FrameworkElement line && (line.IsVisible && line.ActualHeight > 0) == r.SeparatorBefore
            && Math.Abs(item.ActualHeight - (r.SeparatorBefore ? 32 + 20 : 32)) < 2);
        bool InSight(Guid id) => tree.Model!.RowOf(PageRowKind.Page, id) is { } row && list.ItemContainerGenerator.ContainerFromItem(row) is ListBoxItem item
            && item.TranslatePoint(new Point(), list).Y is var y && y > -6 && y + item.ActualHeight < list.ActualHeight + 12;
        string TopOf() { var (row, at) = ((PageRow, double))typeof(PageTreeView).GetMethod("TopRow", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(tree, null)!; return $"{row.Title} at {at:0}"; }
        Check(LinesRight(), "each section after the first has its line, at its full height");
        Check(Named<TextBlock>("PagesTitle").Text == "Flashcards" && Named<TextBlock>("PagesNewLabel").Text == "New flashcard set", "the panel and its New are named for the tab");
        Check(tree.Model!.CurrentId is null && Front(EditorDocumentKind.Note), "the note in front stays, and shows in no other list");
        var plate = Named<FrameworkElement>("PagesTabPlate");
        Check(Math.Abs(plate.TranslatePoint(new Point(), window).X - Tab(EditorDocumentKind.Flashcards).TranslatePoint(new Point(), window).X) < 1, "the plate stands behind the tab shown");
        input.Move(list, At(Row("Cell flashcards")), settle: 400);
        Shot("flashcards-hover");
        input.Click(list, At(Row("Cell flashcards"))); Pump(1500);
        Check(Front(EditorDocumentKind.Flashcards, cells.Id) && Row("Cell flashcards").IsCurrent, "a click opens flashcards, shown as the one open");
        Shot("flashcards-open");
        input.Modifiers = ModifierKeys.Control; input.Click(list, At(Row("Verbs"))); input.Modifiers = ModifierKeys.None; Pump(1200);
        Check(tabs.Items.Count == 3 && Front(EditorDocumentKind.Flashcards, cells.Id), "Ctrl+click opens behind");
        input.MiddleClick(list, At(Row("Dates"))); Pump(1200);
        Check(tabs.Items.Count == 4 && Front(EditorDocumentKind.Flashcards, cells.Id), "so does the middle button");

        // The row's menu, and what is not offered yet does nothing.
        input.RightClick(list, At(Row("Genetics flashcards"))); Pump(500);
        var menu = Menu(); Check(menu?.Items.OfType<MenuItem>().Select(i => i.Header as string).SequenceEqual(["Open", "Open in new tab"]) == true, "the row's menu opens it");
        Shot("row-menu"); if (menu is not null) menu.IsOpen = false; Pump(300);
        foreach (var key in new[] { Key.F2, Key.Delete, Key.Space }) { input.Key(list, key); Pump(150); }
        input.Modifiers = ModifierKeys.Shift; input.Click(list, At(Row("Cell flashcards"))); input.Modifiers = ModifierKeys.None; Pump(300);
        input.Drag(list, At(Row("Verbs")), At(Row("Cell flashcards")), steps: 8); Pump(400);
        Check(!tree.Model!.IsSelecting && vm.FlashcardSets.Count == 4 && vm.FlashcardSets.First(s => s.Title == "Verbs").Document.GroupId is null && vm.TrashedFlashcardSets.Count == 0, "keys, choosing and carrying change nothing yet");

        // Favorites fold; a search; its Esc.
        input.Click(list, At(Row("Favorites", PageRowKind.FavoritesHeader))); Pump(500);
        Check(Shape(2) == "#Favorites | #Biology", "its Favorites fold");
        input.Click(search, Middle(search)); input.Type(search, "gen"); Pump(600);
        Check(Shape() == "#Biology | Genetics flashcards", "its search: " + Shape());

        // ---- Mind maps: none; the search was the flashcards' own
        Choose(EditorDocumentKind.MindMap);
        WaitLoading(() => vm.TreeSource(EditorDocumentKind.MindMap).State == TreeSourceState.Empty, 15000); Pump(400);
        Check(search.Text.Length == 0 && status.Visibility == Visibility.Visible && status.Text == "No mind maps yet" && list.Items.Count == 0, "an empty library says so, and the search is cleared");
        Shot("mind-maps-empty");
        input.Click(Named<Button>("PagesNew"), Middle(Named<Button>("PagesNew"))); Pump(2000);
        Check(Front(EditorDocumentKind.MindMap) && vm.MindMaps.Count == 0, "New makes a mind map, listed once saved");
        Check(window.SaveSession(Field<EditorSession>("_activeSession"), manual: true), "saved"); Pump(700);
        Check(vm.MindMaps.Count == 1 && tree.Model!.Rows.Count == 2 && tree.Model.Rows[1].IsCurrent && status.Visibility == Visibility.Collapsed, "then it is listed, as the one open");

        // ---- Quizzes: a thousand
        Choose(EditorDocumentKind.Quiz);
        WaitLoading(() => vm.TreeSource(EditorDocumentKind.Quiz).State == TreeSourceState.Listed, 15000); Pump(500);
        Check(Shape(4) == "#Favorites | Quiz 0003 | Quiz 0500 | #History", "quizzes: " + Shape(4));
        input.Move(list, At(Row("History", PageRowKind.Group)), settle: 400); Shot("quizzes-group");
        // A group's +, the last of its hovered header's buttons.
        var face = Face(Row("History", PageRowKind.Group));
        input.Click(list, face.TranslatePoint(new Point(face.ActualWidth - 26, 16), list)); Pump(2000);
        Check(Front(EditorDocumentKind.Quiz), "a group's + makes a quiz");
        if (Front(EditorDocumentKind.Quiz))
        {
            var made = Field<EditorSession>("_activeSession");
            Check(window.SaveSession(made, manual: true), "saved"); Pump(700);
            Check(InSight(made.Key.Id), "its row comes into sight");
            Check(vm.Quizzes.FirstOrDefault(q => q.Document.Id == made.Key.Id)?.Document.GroupId == history, "and it is saved in that group");
        }
        Viewer().ScrollToVerticalOffset(9000); Pump(500);
        var place = TopOf();
        Choose(EditorDocumentKind.Flashcards);
        Check(Shape(2) == "#Favorites | #Biology", "the flashcards come back with their folds, whole again");
        Choose(EditorDocumentKind.Quiz);
        Check(TopOf() == place, $"the quizzes come back at their place ({place} → {TopOf()})");

        Choose(EditorDocumentKind.Flashcards); main.EditorWorkspace.OpenItem(vm.Quizzes.First(q => q.Title == "Quiz 0900")); Pump(1500);
        Choose(EditorDocumentKind.Quiz); Check(InSight(quizzes[900].Id) && Row("Quiz 0900").IsCurrent, "opened meanwhile from elsewhere, a quiz is in sight when its tab is chosen");

        // How long a tab takes to show a thousand quizzes, laid out and drawn.
        var times = new List<double>();
        for (var i = 0; i < 12; i++)
        {
            window.ShowPagesTab(EditorDocumentKind.Flashcards, animate: true); Pump(350);
            var clock = Stopwatch.StartNew(); var drawn = false;
            window.ShowPagesTab(EditorDocumentKind.Quiz, animate: true);
            window.Dispatcher.BeginInvoke(() => drawn = true, System.Windows.Threading.DispatcherPriority.Loaded);
            while (!drawn) Pump(1);
            times.Add(clock.Elapsed.TotalMilliseconds); Pump(250);
        }
        times.Sort();
        Console.WriteLine($"  tab to 1,000 quizzes: median {times[times.Count / 2]:0.0} ms, slowest {times[^1]:0.0} ms");
        Check(times[times.Count / 2] <= 100, "a tab of a thousand shows within 100 ms");

        // ---- The keyboard between tabs; Ctrl+N stays a page; the trash is the tab's
        Keyboard.Focus(Tab(EditorDocumentKind.Quiz)); input.Key(Tab(EditorDocumentKind.Quiz), Key.Right); Pump(500);
        Check(tree.Kind == EditorDocumentKind.Note && Tab(EditorDocumentKind.Note).IsKeyboardFocused, "Right goes on, around to the first tab");
        input.Key(Tab(EditorDocumentKind.Note), Key.Left); Pump(500);
        Check(tree.Kind == EditorDocumentKind.Quiz && Tab(EditorDocumentKind.Quiz).IsKeyboardFocused, "Left goes back");
        Check(Tab(EditorDocumentKind.Quiz).IsTabStop && !Tab(EditorDocumentKind.Note).IsTabStop, "only the tab shown is a stop");
        var notes = vm.Notes.Count;
        Check(window.PagesShortcut("ctrl+n"), "Ctrl+N answers"); Pump(1500);
        Check(vm.Notes.Count == notes + 1 && Front(EditorDocumentKind.Note) && tree.Kind == EditorDocumentKind.Quiz, "Ctrl+N makes a page, and the quizzes stay listed");
        window.ShowTrash(); Pump(900);
        var trash = Named<Scriblucent.Views.TrashPanel>("PagesTrashPanel");
        Check((trash.FindName("FilterQuizzesRadio") as RadioButton)?.IsChecked == true, "the trash opens on quizzes");
        Shot("trash"); trash.HideAnimated(); Pump(900);

        // ---- Remembered, and a page asked for goes to the pages
        Check(AppSettingsService.Load().PagesPanelKind == "Quiz" && AppSettingsService.Load().PagesPanelLists?["Flashcards"].FavoritesFolded == true && !AppSettingsService.Load().FavoritesFolded, "the tab and each list's folds are remembered");
        window.ShowPageNavigator(note.Id); Pump(700);
        Check(tree.Kind == EditorDocumentKind.Note && Row("Cell biology").IsCurrent, "a page asked for is shown among the pages");

        // ---- Floating
        window.Width = 1000; Pump(1200);
        if (!Field<bool>("_pagesOpen")) { window.ShowPageNavigator(); Pump(900); }
        Check(Field<bool>("_pagesSheet"), "narrow, the panel floats");
        Choose(EditorDocumentKind.Flashcards); Shot("floating");
        Check(Field<bool>("_pagesOpen"), "a tab chosen leaves the card where it is");
        input.Click(list, At(Row("Genetics flashcards"))); Pump(1500);
        Check(Front(EditorDocumentKind.Flashcards) && !Field<bool>("_pagesOpen"), "flashcards chosen put the card away");
        window.ShowPageNavigator(); Pump(900);
        Check(tree.Kind == EditorDocumentKind.Flashcards && Row("Genetics flashcards").IsCurrent, "it comes back on the same tab, the open one shown");
        typeof(EditorWorkspaceWindow).GetMethod("ApplyPagesWidth", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, [220d]); Pump(500); Shot("narrow-220");
        LocalizationService.SetCulture("lt"); Pump(600); Shot("lithuanian");
        Check(Named<TextBlock>("PagesTitle").Text == LocalizationService.GetString("FlashcardsDashboard") && Named<TextBlock>("PagesNewLabel").Text == LocalizationService.GetString("NewFlashcardsAction"), "a change of language is followed");
        if (failures.Count > 0) throw new Exception($"{failures.Count} side panel tab scenarios failed.");
    }
}
