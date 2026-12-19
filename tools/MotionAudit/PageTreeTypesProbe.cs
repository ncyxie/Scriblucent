using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Scriblucent;
using Scriblucent.Animations;
using Scriblucent.Controls.PageTree;
using Scriblucent.Localization;
using Scriblucent.Models;
using Scriblucent.Services;
using Scriblucent.ViewModels;
using Scriblucent.Views;

internal static partial class Program
{
    /// <summary>The side panel's tabs in the real editor window: each kind listed, opened, made,
    /// found and remembered, docked and floating, with a thousand quizzes in the library.
    /// `--due`: instead, the marks for cards to review, the details on hover and the search's ×.
    /// `--covered`: instead, the floating card behind dialogs and panels: there, blurred, and back without a blink.</summary>
    private static void ProbePageTreeTypes(string theme)
    {
        var justDue = Environment.GetCommandLineArgs().Contains("--due");
        var store = Path.Combine(_output, "types-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(store);
        var biology = Guid.NewGuid(); var history = Guid.NewGuid(); var exams = Guid.NewGuid();
        var note = new NoteDocument { Title = "Cell biology", Content = "<p>A few lines.</p>" };
        var cells = new FlashcardSetDocument { Title = "Cell flashcards", GroupId = biology, Cards = [new FlashcardItem { Question = "What is a cell?", Answer = "The unit of life." }] };
        FlashcardSetDocument[] sets = [cells, new() { Title = "Genetics flashcards", GroupId = biology }, new() { Title = "Dates", IsPinned = true }, new() { Title = "Verbs" }];
        if (justDue)
        {
            FlashcardItem[] Cards(int due, int later) => [.. Enumerable.Range(0, due + later).Select(i => new FlashcardItem { Question = "?", Answer = "!", DueDate = i < due ? DateTime.Now.AddDays(-1) : DateTime.Now.AddDays(3) })];
            sets[1].Cards = [.. Cards(2, 1)]; sets[2].Cards = [.. Cards(12, 0)]; sets[3].Cards = [.. Cards(0, 5)];
            sets[2].LastModified = new DateTime(DateTime.Today.Year, 1, 5, 9, 30, 0);
            sets[2].Schedules = [new NoteScheduleEntry { ScheduledAt = DateTime.Today.AddDays(-2) }, new NoteScheduleEntry { ScheduledAt = DateTime.Today.AddDays(2).AddHours(9) }];
        }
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

        if (justDue)
        {
            var dot = Named<FrameworkElement>("PagesDueDot"); var clear = Named<Button>("PagesSearchClear");
            T? Mark<T>(PageRow row, string name) where T : FrameworkElement => Below(Face(row)).OfType<T>().FirstOrDefault(e => e.Name == name && e.IsVisible);
            string Badge(PageRow row) => Mark<FrameworkElement>(row, "Due") is { } due ? string.Concat(Below(due).OfType<TextBlock>().Select(t => t.Text)) is { Length: > 0 } said ? said : "dot" : "-";
            string Badges() => string.Join(" ", tree.Model!.Rows.Select(Badge));
            ToolTip? Tip() => PresentationSource.CurrentSources.OfType<HwndSource>().Select(s => s.RootVisual).Where(v => v is not null).SelectMany(v => Below(v!)).OfType<ToolTip>().FirstOrDefault(t => t.IsOpen);
            string Said() => Tip() is { } tip ? string.Join(" | ", Below(tip).OfType<TextBlock>().Select(t => t.Text)) : "none";
            string Rest(FrameworkElement on, Point at) { input.Leave(); Pump(700); input.Move(on, at, steps: 3); for (var waited = 0; Tip() is null && waited < 2500; waited += 100) Pump(100); Pump(200); return Said(); }

            // The notes are shown, the flashcards never were: the dot says cards wait all the same.
            WaitLoading(() => dot.IsVisible, 15000);
            Check(tree.Kind == EditorDocumentKind.Note && dot.IsVisible, "with the notes listed, a dot on the Flashcards tab");
            var icon = Below(Tab(EditorDocumentKind.Flashcards)).OfType<Scriblucent.Icons.AppIcon>().First(); var corner = dot.TranslatePoint(new Point(3, 3), icon);
            Check(corner.X is > 12 and < 22 && corner.Y is > -4 and < 6, $"at its icon's corner ({corner.X:0.0}, {corner.Y:0.0})");
            Check(Rest(Tab(EditorDocumentKind.Flashcards), Middle(Tab(EditorDocumentKind.Flashcards))) == "Flashcards · 15 due", "the tab says how many: " + Said());
            Shot("due-notes");
            Check(Rest(list, At(Row("Cell biology"))) == "none", "a page whose title fits still opens no card: " + Said());

            Choose(EditorDocumentKind.Flashcards); Pump(600); input.Leave(); Pump(300);
            Check(Badges() == "- 12 - 1 2 - 12 -", "each set's own number, none on one with nothing due: " + Badges()); Shot("due-rows");
            Check(Enumerable.Range(0, tree.Model!.Rows.Count).All(i => Math.Abs(Face(tree.Model.Rows[i]).ActualHeight - 32) < .5), "no row is taller for it");
            input.Move(list, At(Row("Genetics flashcards"), 150), settle: 400); var badge = Mark<FrameworkElement>(Row("Genetics flashcards"), "Due")!;
            Check(badge.Opacity < .05, "under the pointer it gives way to ⋯"); Shot("due-hover");
            input.Leave(); Pump(500); Check(badge.Opacity > .95, "and comes back");

            var year = DateTime.Today.Year; var ahead = DateTime.Today.AddDays(2).AddHours(9);
            var expected = $"12 cards · 12 due | Edited 05 Jan, 09:30 | Reminder: {ahead.ToString(ahead.Year == year ? "dd MMM, HH:mm" : "dd MMM yyyy")}";
            Check(Rest(list, At(Row("Dates"))) == expected, "resting on a set: " + Said()); Shot("due-details");
            Check(Rest(list, At(Row("Verbs"))).StartsWith("5 cards · Next review: in 3 days | Edited "), "nothing due says when the next is: " + Said());
            Check(Rest(list, At(Row("Biology", PageRowKind.Group))) == "none", "a group has no card: " + Said());

            input.Click(list, At(Row("Biology", PageRowKind.Group))); Pump(700); input.Leave(); Pump(300);
            Check(Badges() == "- 12 dot - 12 -", "folded, a group has the dot: " + Badges()); Shot("due-folded");
            input.Click(list, At(Row("Biology", PageRowKind.Group))); Pump(700);

            // The search's ×.
            Check(!clear.IsVisible, "an empty search has no ×"); Check(clear.Style is { } shared && ReferenceEquals(((Button)main.FindName("ClearSearchButton")).Style, shared), "it is the dashboard search's own");
            input.Click(search, Middle(search)); input.Type(search, "verb"); Pump(700);
            Check(clear.IsVisible && clear.Opacity > .95 && tree.Model.Rows.Count == 2, "typed into, it has one"); Shot("search-clear");
            Check(Rest(clear, Middle(clear)) == "Clear search", "which says what it does: " + Said());
            input.Click(clear, Middle(clear)); Pump(600);
            Check(search.Text == "" && search.IsKeyboardFocused && !clear.IsVisible && tree.Model.Rows.Count == 8, "pressed, everything is listed again and the field waits");
            input.Type(search, "gen"); Pump(600); Check(clear.IsVisible && tree.Model.Rows.Count == 2, "typed again, it is back");
            Choose(EditorDocumentKind.Quiz); WaitLoading(() => vm.TreeSource(EditorDocumentKind.Quiz).State == TreeSourceState.Listed, 15000); Pump(600);
            Check(search.Text == "" && !clear.IsVisible, "another tab clears the search, × and all");
            Check(Rest(list, At(Row("Quiz 0003", PageRowKind.Favorite))).StartsWith("0 questions | Edited "), "a quiz says its own: " + Said());

            // All reviewed: every mark goes, wherever people are.
            foreach (var set in vm.FlashcardSets) foreach (var card in set.Document.Cards) card.DueDate = DateTime.Now.AddDays(5);
            vm.CheckFlashcardsDue(); Pump(500); Check(!dot.IsVisible, "all reviewed, the dot goes");
            Choose(EditorDocumentKind.Flashcards); Check(Badges().All(c => c is '-' or ' '), "and the numbers: " + Badges());
            Console.WriteLine(failures.Count == 0 ? "All due marks pass." : $"{failures.Count} failed"); Console.Out.Flush();
            if (failures.Count > 0) throw new Exception($"{failures.Count} due mark checks failed.");
            return;
        }

        if (Environment.GetCommandLineArgs().Contains("--covered"))
        {
            window.Width = 1000; Pump(900);
            Choose(EditorDocumentKind.Flashcards);
            if (!Field<bool>("_pagesOpen")) { window.ShowPageNavigator(); Pump(900); }
            Check(Field<bool>("_pagesSheet"), "the panel floats");
            main.EditorWorkspace.OpenNote(vm.Notes.First(n => n.Title == "Journal")); Pump(2500);
            if (!Field<bool>("_pagesOpen")) { window.ShowPageNavigator(); Pump(900); }
            input.Leave(); Pump(400);
            var scale = VisualTreeHelper.GetDpi(window).DpiScaleX; var handle = new WindowInteropHelper(window).Handle;
            // A strip of the card no dialog reaches, in blocks of twelve: which picture a covered one resembles.
            (double[] Blocks, double Edges) Look()
            {
                NoteMotionNative.GetWindowRect(handle, out var r);
                var file = Path.Combine(_output, $"look-{Environment.CurrentManagedThreadId}.png");
                NoteMotionNative.Capture(new Rect(r.Left + 14 * scale, r.Top + 60 * scale, 90 * scale, 720 * scale), file);
                var image = new System.Windows.Media.Imaging.FormatConvertedBitmap(System.Windows.Media.Imaging.BitmapFrame.Create(new MemoryStream(File.ReadAllBytes(file)), System.Windows.Media.Imaging.BitmapCreateOptions.None, System.Windows.Media.Imaging.BitmapCacheOption.OnLoad), PixelFormats.Gray8, null, 0);
                int w = image.PixelWidth, h = image.PixelHeight; var bytes = new byte[w * h]; image.CopyPixels(bytes, w, 0);
                int across = w / 12, down = h / 12; var blocks = new double[across * down]; double edges = 0;
                for (var y = 0; y < down * 12; y++) for (var x = 0; x < across * 12; x++) { blocks[y / 12 * across + x / 12] += bytes[y * w + x] / 144d; if (x > 0) edges += Math.Abs(bytes[y * w + x] - bytes[y * w + x - 1]); }
                return (blocks, edges / (w * h));
            }
            static double Like(double[] a, double[] b)
            {
                double ma = a.Average(), mb = b.Average(); var top = a.Zip(b, (x, y) => (x - ma) * (y - mb)).Sum();
                return top / Math.Sqrt(Math.Max(1e-9, a.Sum(x => (x - ma) * (x - ma)) * b.Sum(y => (y - mb) * (y - mb))));
            }
            NoteMotionNative.BringToForeground(window); Pump(500); var with = Look(); Shot("card");
            typeof(EditorWorkspaceWindow).GetMethod("ClosePages", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(window, [false, false]); Pump(900); Check(!Field<bool>("_pagesOpen"), "put away, to compare with"); var without = Look();
            window.ShowPageNavigator(); Pump(900); input.Leave(); Pump(300);
            Console.WriteLine($"  card and no card alike {Like(with.Blocks, without.Blocks):0.00}; edges {with.Edges:0.0}, {without.Edges:0.0}");
            void Behind(string what)
            {
                var now = Look(); double card = Like(now.Blocks, with.Blocks), none = Like(now.Blocks, without.Blocks);
                Check(card > .6 && card > none + .15, $"{what}: the card is there (like it {card:0.00}, like none {none:0.00})");
                Check(now.Edges < with.Edges * .45, $"{what}: blurred with the rest (edges {now.Edges:0.00} of {with.Edges:0.00})");
            }
            /// Frame by frame until everything rests: the card is never missing in between.
            void Back(string what, Action go)
            {
                // `--beside`, on a real screen only: looked at from another thread, so that the app draws
                // undisturbed and a blink of a frame or two is seen. A dialog's coming is in it too.
                var watching = Environment.GetCommandLineArgs().Contains("--beside"); var beside = watching; var worst = 1d; var frames = 0;
                var began = System.Diagnostics.Stopwatch.StartNew(); var low = new List<string>();
                void See() { var like = Like(Look().Blocks, with.Blocks); frames++; if (like < .85) { low.Add($"{began.ElapsedMilliseconds}:{like:0.00}"); if (beside && like < worst) File.Copy(Path.Combine(_output, $"look-{Environment.CurrentManagedThreadId}.png"), Path.Combine(_output, $"low-{what.Replace(' ', '-')}.png"), true); } worst = Math.Min(worst, like); }
                var looking = Task.Run(() => { while (Volatile.Read(ref watching)) See(); });
                go(); var until = Environment.TickCount64 + 1300;
                while (Environment.TickCount64 < until) { Pump(8); if (!beside) See(); }
                Volatile.Write(ref watching, false); while (!looking.IsCompleted) Pump(10); looking.GetAwaiter().GetResult();
                var rest = Look(); input.Leave(); Pump(300);
                Check(Field<bool>("_pagesOpen") && Field<bool>("_pagesSheet") && Like(Look().Blocks, with.Blocks) > .95, $"{what}: the card is back ({Like(rest.Blocks, with.Blocks):0.00})");
                Check(worst > .8, $"{what}: and was never missing on the way ({worst:0.00} at worst, {frames} looks)"); if (low.Count > 0) Console.WriteLine($"       below .85 at (ms) {string.Join(" ", low)}");
                Check(Field<Image?>("_pagesPicture") is null && Math.Abs(Field<Grid>("_pagesSheetRoot").Opacity - 1) < .01, $"{what}: nothing of the picture is left");
            }
            void Dialog(Window over, string what, string shot)
            {
                var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1400) }; ModernMessageDialog? seen = null;
                timer.Tick += (_, _) => { timer.Stop(); seen = Application.Current.Windows.OfType<ModernMessageDialog>().First(d => d.IsVisible); Shot(shot); NoteMotionNative.BringToForeground(seen); Pump(200); Behind(what); ((Button)seen.FindName("NoButton") ?? (Button)seen.FindName("OkButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); };
                timer.Start(); Back(what, () => Scriblucent.ModernDialog.ConfirmDanger(over, "Delete set", "Move it to Trash?", "Delete"));
            }
            var floats = (IFloatsOverWindow)window; var costs = new List<double>();
            for (var i = 0; i < 12; i++) { var timer = System.Diagnostics.Stopwatch.StartNew(); floats.Covered(); costs.Add(timer.Elapsed.TotalMilliseconds); floats.Uncovered(() => { }); Pump(150); }
            costs.Sort(); Console.WriteLine($"  the picture takes {costs[6]:0.0} ms, {costs[^1]:0.0} at most");
            Dialog(window, "a question of this window", "dialog");
            Dialog(main, "a question of the main window", "dialog-main");
            Dialog(window, "and again", "dialog-again");
            MotionPolicy.Configure(MotionPreference.Off, false); Dialog(main, "without motion", "dialog-off"); MotionPolicy.Configure(MotionPreference.Full, false);

            var schedule = Named<NoteSchedulePanel>("SchedulePanel"); window.ShowSchedule(vm, vm.FlashcardSets.First()); Pump(1400); Shot("schedule"); Behind("a schedule");
            var hours = (ComboBox)schedule.FindName("HourComboBox"); var date = (DatePicker)schedule.FindName("ScheduleDatePicker");
            foreach (var (open, drop) in new (Func<bool>, Action)[] { (() => hours.IsDropDownOpen, () => hours.IsDropDownOpen = true), (() => date.IsDropDownOpen, () => date.IsDropDownOpen = true) })
            { drop(); Pump(400); var was = open(); input.Key(schedule, Key.Escape, 500); Check(was && !open() && schedule.IsVisible, "Escape closes an open list first, the schedule stays"); }
            Back("a schedule, by Escape", () => input.Key(schedule, Key.Escape)); Check(!schedule.IsVisible, "Escape closes the schedule");
            var bin = Named<TrashPanel>("PagesTrashPanel"); window.ShowTrash(); Pump(1400); Shot("trash");
            Back("the trash", bin.HideAnimated); Shot("back");
            Console.WriteLine(failures.Count == 0 ? "The card stays in the picture." : $"{failures.Count} failed"); Console.Out.Flush();
            if (failures.Count > 0) throw new Exception($"{failures.Count} covered card checks failed.");
            return;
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
