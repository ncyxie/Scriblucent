using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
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
    /// <summary>
    /// Pictures of the app's screens as a person sees them, menus included, to look at after a change
    /// of looks: --look [--dark] [--lt] [--screens=bell,note,flashcards,quiz,mindmap,dashboard,windows,panels,dialogs,marks] [--size=1100x760] [--middle, each list also half scrolled].
    /// </summary>
    private static void ProbeLook()
    {
        var args = Environment.GetCommandLineArgs();
        string? Option(string name) => args.FirstOrDefault(a => a.StartsWith(name + "="))?[(name.Length + 1)..];
        var theme = args.Contains("--dark") ? "Dark" : "Light"; var language = args.Contains("--lt") ? "lt" : "en";
        var screens = Option("--screens")?.Split(','); bool Wanted(string screen) => screens is null || screens.Contains(screen);
        var size = (Option("--size") ?? "1100x760").Split('x').Select(double.Parse).ToArray();
        var store = Path.Combine(_output, "store-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(store);

        var genetics = Guid.NewGuid(); var exams = Guid.NewGuid();
        NoteDocument Note(string title, string text, Guid? group = null, params string[] tags) => new()
        {
            Title = title, GroupId = group, Tags = [.. tags], Content = ScribDoc.Serialize(ScribDoc.FromPlainText(text)), ContentFormat = ScribDoc.Format,
            FontFamily = "Calibri", FontSize = 15, LineSpacing = 1.5
        };
        const string cell = "The cell cycle is the series of events that take place in a cell as it grows and divides. A cell spends most of its time in what is called interphase, and during this time it grows, replicates its chromosomes, and prepares for cell division.\n\nThe cell then leaves interphase, undergoes mitosis, and completes its division. The resulting cells, known as daughter cells, each enter their own interphase and begin a new round of the cell cycle.\n\nCheckpoints\nG1: is the cell big enough, and is its DNA undamaged?\nG2: was all of the DNA copied, and copied without mistakes?\nM: is every chromosome attached to the spindle?";
        var opened = Note("The cell cycle", cell, genetics, "biology", "exam"); var page = Note("Checkpoints", "What stops a cell from dividing."); page.ParentNoteId = opened.Id; page.GroupId = genetics;
        opened.IsPinned = true; opened.Schedules = [new NoteScheduleEntry { ScheduledAt = DateTime.Today.AddHours(18), Note = "Read the chapter" }, new NoteScheduleEntry { ScheduledAt = DateTime.Today.AddDays(2).AddHours(9), Note = "Repeat" }];
        var gone = Note("Old seminar notes", "Kept only until the exam."); gone.IsDeleted = true; gone.DeletedAt = DateTime.UtcNow.AddDays(-3);
        File.WriteAllText(Path.Combine(store, "notes.json"), JsonSerializer.Serialize(new NotesStoreData
        {
            Notes = [opened, page, Note("Genetics", "Mendel's laws of inheritance, dominant and recessive traits.", genetics, "biology"), Note("Exam plan", "Week 1: cells. Week 2: genetics. Week 3: past papers.", exams, "exam"), Note("Past papers", "2024 and 2025, with the answers.", exams), Note("Reading list", "Campbell Biology, chapters 9 to 12."), Note("Ideas", "A mind map of the whole course."), gone],
            Groups = [new LibraryGroupData { GroupId = genetics, Name = "Genetics", NameVersion = 1, SortOrder = 0 }, new LibraryGroupData { GroupId = exams, Name = "Exam prep", NameVersion = 1, SortOrder = 1 }]
        }));
        var settings = new AppSettings { Theme = theme, LastView = "Notes", EnableSpellCheck = false, NoteNavigatorPinned = false };
        AppSettingsService.SettingsDirectoryOverride = store;
        typeof(AppSettingsService).GetField("_cachedSettings", BindingFlags.NonPublic | BindingFlags.Static)!.SetValue(null, settings);
        ThemeManager.SetTheme(theme); LoadNativeControlResources(theme); LocalizationService.SetCulture(language); MotionPolicy.Configure(MotionPreference.Full, false);
        var main = new MainWindow(settings) { Width = size[0], Height = size[1], Left = 10, Top = 10, WindowStartupLocation = WindowStartupLocation.Manual };
        _app.MainWindow = main; var vm = (MainViewModel)main.DataContext; vm.PersistenceDirectoryOverride = store;
        var input = new PostedInput(Pump);
        void Shot(Window target, string name)
        {
            NoteMotionNative.BringToForeground(target); Pump(350);
            NoteMotionNative.GetWindowRect(new WindowInteropHelper(target).Handle, out var r);
            void Take(string shown) => NoteMotionNative.Capture(new Rect(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top), Path.Combine(_output, $"{shown}-{theme.ToLowerInvariant()}-{language}.png"));
            Take(name);
            if (!args.Contains("--middle")) return;
            var lists = ControlTree(target).OfType<ScrollViewer>().Where(v => v is { IsVisible: true, ScrollableHeight: > 40, ActualHeight: > 100, HorizontalScrollBarVisibility: ScrollBarVisibility.Disabled } and not { TemplatedParent: TextBoxBase }).Select(v => (List: v, At: v.VerticalOffset)).ToArray();
            if (lists.Length == 0) return;
            foreach (var (list, _) in lists) list.ScrollToVerticalOffset(Math.Min(list.ScrollableHeight / 2, 230));
            Pump(500); Take(name + "-middle");
            foreach (var (list, at) in lists) list.ScrollToVerticalOffset(at);
            Pump(200);
        }
        // A menu is its own window: the picture is taken from the screen while it is open.
        void Menu(Window target, FrameworkElement content, string button, string name)
        {
            if (content.FindName(button) is not Button { IsVisible: true } opener) { Console.WriteLine($"FAIL no button {button} for {name}"); return; }
            opener.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)); Pump(500);
            NoteMotionNative.GetWindowRect(new WindowInteropHelper(target).Handle, out var r);
            NoteMotionNative.Capture(new Rect(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top), Path.Combine(_output, $"{name}-{theme.ToLowerInvariant()}-{language}.png"));
            if (opener.ContextMenu is { } menu) menu.IsOpen = false;
            Pump(350);
        }
        try
        {
            main.Show();
            var layer = (FrameworkElement)main.FindName("DashboardLoadingLayer");
            WaitLoading(() => vm.IsActiveDashboardReady && layer.Visibility == Visibility.Collapsed, 30000); Pump(1000);
            foreach (var kind in Enum.GetValues<EditorDocumentKind>()) vm.EnsureEditorStoreLoaded(kind);
            Until(() => new[] { EditorDocumentKind.Flashcards, EditorDocumentKind.Quiz, EditorDocumentKind.MindMap }.All(k => vm.LibraryOf(k)!.IsReady), "The libraries did not load.");
            var service = main.EditorWorkspace;
            EditorWorkspaceWindow Editor() { var w = service.Window!; w.Width = size[0]; w.Height = size[1]; w.Left = 10; w.Top = 10; Pump(700); return w; }
            FrameworkElement Content(Guid id) => service.Window!.Sessions.Single(s => s.Key.Id == id).Content;
            // The pointer's light on the corner of the sheet.
            void Corner(Window window, FrameworkElement content, string name)
            { input.Move(ControlTree(content).OfType<Scriblucent.Controls.DocumentBar>().Single(), new Point(34, 8)); Pump(500); Shot(window, name + "-corner"); }
            T Kept<T>(EditorDocumentKind kind, T document) where T : class, Scriblucent.Library.ILibraryDocument
            {
                bool? saved = null; vm.LibraryOf(kind)!.CommitFromEditor(document, r => saved = r); vm.LibraryOf(kind)!.FinishSaving(TimeSpan.FromSeconds(10)); Require(saved == true, "fixture"); return document;
            }
            // What floats over the page: what went to the trash, over the selection's bar.
            if (Wanted("floating"))
            {
                SelectLoadingDashboard(vm, EditorDocumentKind.Note); WaitLoading(() => vm.IsActiveDashboardReady && layer.Visibility == Visibility.Collapsed && !main.IsDashboardTransitionActive); Pump(900);
                vm.Notes.TrashItems([vm.Notes.Items.First(n => n.Title == "Ideas").Document.Id]); vm.DashboardSelection.Toggle(vm.Notes.Items[0].Document.Id); Pump(600);
                Shot(main, "floating"); vm.DashboardSelection.End(); vm.LibraryOf(EditorDocumentKind.Note).Undo(); Pump(600);
            }
            if (Wanted("dashboard"))
            {
                Button Of(FrameworkElement shown, string heading) => ControlTree((FrameworkElement)shown.FindName(heading)).OfType<Scriblucent.Controls.CardActions>().First().Children.OfType<Button>().First();
                void Opened(Button opener, string name) { opener.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)); Pump(500); Shot(main, name); if (opener.ContextMenu is { } menu) menu.IsOpen = false; Pump(300); }
                for (var i = 0; i < 7; i++)
                {
                    Kept(EditorDocumentKind.Flashcards, new FlashcardSetDocument { Title = new[] { "Genetics cards", "Cell parts", "French verbs", "Dates of the war", "Bones", "Capitals", "Formulas" }[i], Tags = i % 3 == 0 ? ["biology"] : [], Cards = [.. Enumerable.Range(0, 3 + i * 4).Select(n => new FlashcardItem { Question = $"What is term {n + 1}?", Answer = "An answer" })] });
                    Kept(EditorDocumentKind.Quiz, new QuizDocument { Title = new[] { "Genetics quiz", "Cells", "Verbs", "War", "Bones", "Capitals", "Formulas" }[i], Tags = i % 3 == 0 ? ["exam"] : [], Questions = [.. Enumerable.Range(0, 2 + i).Select(n => new QuizQuestion { Question = $"Question {n + 1}: which of these is a base found in DNA?" })] });
                    Kept(EditorDocumentKind.MindMap, new MindMapDocument { Title = new[] { "Genetics map", "Cell map", "Verbs", "War", "Bones", "Capitals", "Formulas" }[i], Root = new() { Text = "Genetics", Children = [.. Enumerable.Range(0, 2 + i).Select(n => new MindMapNode { Text = new[] { "DNA", "Traits", "Mendel", "Cells", "Crosses", "Genes", "RNA", "Alleles" }[n] })] } });
                }
                foreach (var kind in Enum.GetValues<EditorDocumentKind>())
                {
                    SelectLoadingDashboard(vm, kind); WaitLoading(() => vm.IsActiveDashboardReady && layer.Visibility == Visibility.Collapsed && !main.IsDashboardTransitionActive); Pump(600);
                    var shown = (FrameworkElement)main.FindName(vm.ActiveDashboard + "DashboardView"); var name = "dashboard-" + kind.ToString().ToLowerInvariant();
                    var card = ControlTree(shown).OfType<Scriblucent.Controls.CollectionSelectionFrame>().First(frame => frame.IsVisible);
                    input.Move(card, new Point(60, 60)); Pump(500); Shot(main, name);
                    var list = (ScrollViewer)shown.FindName("DashboardScrollViewer"); list.ScrollToVerticalOffset(70); Pump(500); Shot(main, name + "-scrolled"); list.ScrollToVerticalOffset(165); Pump(500); Shot(main, name + "-scrolled-far");
                    var edges = ControlTree(shown).OfType<Scriblucent.Controls.PinnedEdge>().ToArray(); var edge = edges.Single(e => e.List == list); var side = edges.Single(e => e != edge);
                    Require(edge.Shown == 1 && side.Shown == 0, name + ": the pinned part has no whole edge over a scrolled list, or the calendar's column has one.");
                    if (kind == EditorDocumentKind.Quiz)
                    {
                        CheckRecentRow(input, main, shown, part => Shot(main, name + part));
                        vm.IsRecentSectionExpanded = false; Pump(700); list.ScrollToVerticalOffset(70); Pump(500); Shot(main, name + "-scrolled-recent-folded");
                        vm.IsRecentSectionVisible = false; Pump(700); list.ScrollToVerticalOffset(70); Pump(500); Shot(main, name + "-scrolled-recent-hidden");
                        vm.IsRecentSectionVisible = vm.IsRecentSectionExpanded = true; Pump(700);
                        if (side.List is { IsVisible: true, ScrollableHeight: > 40 } column)
                        {
                            column.ScrollToVerticalOffset(40); Pump(500); Shot(main, name + "-calendar-scrolled");
                            Require(side.Shown == 1, name + ": no edge over the scrolled calendar column."); column.ScrollToVerticalOffset(0);
                        }
                    }
                    list.ScrollToVerticalOffset(0); Pump(300); Require(edge.Shown == 0, name + ": the edge stayed at the top of the page.");
                    if (kind == EditorDocumentKind.Note)
                    {
                        SelectionEnterFromCard(card); Pump(500); Shot(main, name + "-chosen"); ((Button)((Scriblucent.Controls.CollectionSelectionDock)main.FindName("DashboardSelectionDock")).FindName("DoneButton")).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)); Pump(500);
                        Opened(ControlTree(card).OfType<Scriblucent.Controls.CardActions>().First().Children.OfType<Button>().Last(button => button.IsVisible), name + "-card-menu");
                        Opened(ControlTree((FrameworkElement)shown.FindName("GroupsItemsControl")).OfType<Scriblucent.Controls.CardActions>().First(actions => actions.StartsWithMore).Children.OfType<Button>().First(), name + "-group-menu");
                        Opened((Button)main.FindName("DashboardSectionsButton"), name + "-sections"); Opened(ControlTree(main).OfType<Button>().First(button => button.IsVisible && Equals(button.ToolTip, vm.ActiveSortButtonText)), name + "-sort");
                        vm.ActiveTagFilters.First().IsSelected = true; Pump(500); Opened((Button)main.FindName("TagsFilterButton"), name + "-tags"); Shot(main, name + "-tagged"); vm.ClearTagFiltersCommand.Execute(null); Pump(500);
                        input.Move(ControlTree((FrameworkElement)shown.FindName("RecentSectionBody")).OfType<Button>().ElementAt(1), new Point(60, 30)); Pump(500); Shot(main, name + "-recent-hover");
                        Opened(Of(shown, "RecentHeading"), name + "-recent-menu"); Opened(Of(shown, "CalendarHeading"), name + "-calendar-menu");
                        ((Button)shown.FindName("CalendarShapeButton")).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)); Pump(700); Shot(main, name + "-month");
                        ((Button)shown.FindName("CalendarShapeButton")).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)); Pump(700);
                    }
                }
            }
            // The bell with everything in it, its card in both windows, and the choice where a reminder is set.
            if (Wanted("bell"))
            {
                SelectLoadingDashboard(vm, EditorDocumentKind.Note); WaitLoading(() => vm.IsActiveDashboardReady && layer.Visibility == Visibility.Collapsed && !main.IsDashboardTransitionActive); Pump(900);
                var bell = (Scriblucent.Controls.ReminderBellButton)main.FindName("BellButton"); var opener = (Button)bell.FindName("Opener"); var popup = (Popup)bell.FindName("ListPopup"); var card = (FrameworkElement)main.FindName("ReminderCard");
                void Click(FrameworkElement part) { input.Move(part, new Point(3, 3)); input.Click(part, new Point(part.ActualWidth / 2, part.ActualHeight / 2)); }
                // As if the bell had last looked then: what the calendar has since comes now.
                void LookedAt(DateTime at) { vm.RefreshCalendarPlanner(); AppSettingsService.Load().Bell.CheckedUntil = at; vm.RefreshCalendarPlanner(); Pump(700); }
                void Open() { Click(opener); Pump(500); Require(popup.IsOpen, "A click on the bell did not open its list."); }
                Open(); Shot(main, "bell-empty"); var root = (UIElement)System.Windows.Media.VisualTreeHelper.GetParent(System.Windows.Media.VisualTreeHelper.GetParent(System.Windows.Media.VisualTreeHelper.GetParent(popup.Child)));
                var seen = new List<double>(); EventHandler sample = (_, _) => { if (!popup.IsOpen && PresentationSource.FromVisual(popup.Child) is not null) seen.Add(((UIElement)root).Opacity); };
                System.Windows.Media.CompositionTarget.Rendering += sample; Click(opener); Pump(500); System.Windows.Media.CompositionTarget.Rendering -= sample; Require(!popup.IsOpen, "A second click on the bell did not close its list.");
                Console.WriteLine("closing: " + string.Join(" ", seen.Select(o => o.ToString("0.00"))));
                Require(seen.Count(o => o is > 0 and < 1) >= 3 && seen.SequenceEqual(seen.OrderDescending()), "The list does not fade as it closes.");
                var now = DateTime.Now; var minute = now.Date.AddHours(now.Hour).AddMinutes(now.Minute);
                void Set(string title, int minutes, string words, ReminderUrgency urgency) => vm.Notes.Items.First(n => n.Title == title).Document.Schedules.Add(new() { ScheduledAt = minute.AddMinutes(minutes), Note = words, Urgency = urgency });
                Set("Genetics", -60 * 24 * 3, "Solve the family trees", ReminderUrgency.Normal); Set("Exam plan", -60 * 24, "Send the plan to the group", ReminderUrgency.Normal); Set("Genetics", -90, "Never told", ReminderUrgency.Silent);
                LookedAt(now.AddDays(-9)); Open(); Click(opener); Pump(400);
                Set("Exam plan", -2, "Past papers", ReminderUrgency.Normal); Set("Genetics", -1, "Bring the lab report, signed on both pages by everybody who was there", ReminderUrgency.Important);
                LookedAt(now.AddMinutes(-5)); Require(card.IsVisible && vm.Bell.Count == 2, $"The card or the number did not come: {vm.Bell.Count}."); Shot(main, "bell-card"); input.Move((FrameworkElement)card.FindName("OpenButton"), new Point(30, 16)); Pump(600); Shot(main, "bell-card-hover");
                // On its lowest line the button must not rise out from under the pointer.
                var open = (Button)card.FindName("OpenButton"); var lost = 0; open.MouseLeave += (_, _) => lost++;
                for (var i = 0; i < 40; i++) { input.Move(open, new Point(30 + i % 2, open.ActualHeight - .5)); Pump(20); }
                Console.WriteLine($"lowest line: hover lost {lost} times"); Require(lost == 0 && open.IsMouseOver, "The hover of a rising button flickers.");
                service.OpenNote(vm.Notes.Items.Single(n => n.Document.Id == opened.Id)); var editor = Editor();
                Until(() => ((NoteEditorWindow)editor.Sessions.Single(s => s.Key.Id == opened.Id).Editor).WebEditorDocumentReady, "The note did not open."); Pump(900);
                Require(((FrameworkElement)editor.FindName("ReminderCard")).IsVisible, "The editors' window shows no card."); Shot(editor, "bell-card-editors");
                editor.WindowState = WindowState.Minimized; main.Activate(); Pump(600); Open(); Require(!card.IsVisible, "The card stands over the list."); Shot(main, "bell-list");
                input.Move(ControlTree((FrameworkElement)popup.Child).OfType<Button>().First(b => b.Tag is BellRow), new Point(60, 20)); Pump(600); Shot(main, "bell-list-hover");
                Click((FrameworkElement)bell.FindName("QuietToggle")); Pump(500); Require(vm.Bell.DoNotDisturb, "Do not disturb did not turn on."); Shot(main, "bell-quiet"); Click(opener); Pump(500); Shot(main, "bell-quiet-closed"); Require(!card.IsVisible, "A card came while not to be disturbed.");
                vm.Bell.DoNotDisturb = false; Pump(500); Require(card.IsVisible, "The unanswered card did not come back."); Click((FrameworkElement)((FrameworkElement)card).FindName("OpenButton")); Pump(900);
                Require(!card.IsVisible && service.Window!.Sessions.Any(s => s.Key.Id == vm.Notes.Items.First(n => n.Title == "Genetics").Document.Id), "Open did not answer the card and open its note.");
                service.Window!.WindowState = WindowState.Minimized; main.Activate(); Pump(600); Open(); Click((FrameworkElement)bell.FindName("ClearButton")); Pump(500); Require(!vm.Bell.HasRows && popup.IsOpen, "Clear left rows."); Click(opener); Pump(400);
                var set = main.NoteSchedulePanelControl; MainWindow.ShowItemSchedule(set, vm, vm.Notes.Items.Single(n => n.Title == "Genetics")); Pump(1200); Shot(main, "bell-choice");
                Click((FrameworkElement)set.FindName("UrgencyImportant")); Pump(400); Shot(main, "bell-choice-important"); set.HideAnimated(); Pump(600);
            }
            if (Wanted("panels"))
            {
                var panel = main.SettingsPanelControl; panel.DataContext = vm; panel.ShowAnimated(); Pump(1200);
                foreach (var tab in new[] { "Appearance", "NoteEditor", "AiTools", "Workspace", "Flashcards", "Activity", "Data" })
                {
                    ((RadioButton)panel.FindName(tab + "Tab")).IsChecked = true; Pump(500); Shot(main, "settings-" + tab.ToLowerInvariant());
                    foreach (var row in ControlTree((FrameworkElement)panel.FindName(tab + "Section")).OfType<Scriblucent.Controls.SettingRow>().Where(row => row.IsVisible && row.Details is not null).ToArray())
                    { row.IsOpen = true; Pump(700); Shot(main, $"settings-{tab.ToLowerInvariant()}-open"); }
                }
                panel.HideAnimated(); Pump(600);
                main.TrashPanelControl.DataContext = vm; main.TrashPanelControl.ShowAnimated(); Pump(1200); Shot(main, "trash"); main.TrashPanelControl.HideAnimated(); Pump(600);
                MainWindow.ShowItemSchedule(main.NoteSchedulePanelControl, vm, vm.Notes.Items.Single(n => n.Document.Id == opened.Id)); Pump(1200); Shot(main, "reminders"); main.NoteSchedulePanelControl.HideAnimated(); Pump(600);
                main.AboutPanelControl.ShowAnimated(); Pump(1200); Shot(main, "about"); main.AboutPanelControl.HideAnimated(); Pump(600);
            }
            // What is chosen, what takes a drop and what is only today, each beside plain ones.
            if (Wanted("marks"))
            {
                SelectLoadingDashboard(vm, EditorDocumentKind.Note); WaitLoading(() => vm.IsActiveDashboardReady && layer.Visibility == Visibility.Collapsed && !main.IsDashboardTransitionActive); Pump(900);
                var shown = (FrameworkElement)main.FindName("NotesDashboardView");
                var days = ControlTree(shown).OfType<Scriblucent.Controls.CalendarWeekDay>().Where(d => d.IsVisible).ToList(); var other = days[(days.FindIndex(d => d.IsToday) + 2) % days.Count];
                input.Click(other, new Point(other.ActualWidth / 2, other.ActualHeight - 18), 600); input.Move(main, new Point(500, 8)); Pump(400); Shot(main, "marks-week");
                ((Button)shown.FindName("CalendarShapeButton")).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)); Pump(900); Shot(main, "marks-month");
                vm.Notes.TrashItems([.. vm.Notes.Items.Where(n => n.Title is "Ideas" or "Past papers" or "Exam plan").Select(n => n.Document.Id)]); Pump(900);
                main.TrashPanelControl.DataContext = vm; main.TrashPanelControl.ShowAnimated(); Pump(1200); var rows = (ListBox)main.TrashPanelControl.FindName("TrashedItemsListBox");
                rows.SelectedItems.Add(rows.Items[1]); rows.SelectedItems.Add(rows.Items[2]); Pump(700); Shot(main, "marks-trash"); main.TrashPanelControl.HideAnimated(); Pump(600);
                vm.Notes.History.Undo(); Pump(900);
                var history = new EditHistoryWindow([.. Enumerable.Range(0, 6).Select(n => new DocumentVersion { Timestamp = DateTime.UtcNow.AddHours(-n * 5), Content = cell })], version => Task.FromResult(version.Content)) { Left = 10, Top = 10, WindowStartupLocation = WindowStartupLocation.Manual };
                history.Show(); Pump(700); ((ListBox)history.FindName("HistoryListBox")).SelectedIndex = 1; Pump(500); Shot(history, "marks-history"); history.Close(); Pump(200);
                var chooser = (Window)Activator.CreateInstance(typeof(PageSearchDialog), BindingFlags.NonPublic | BindingFlags.Instance, null, [LocalizationService.GetString("LinkedNoteChooseTitle"), PageMoveDestinations.Notes(vm.Notes, null), (Func<PageSearchDialog, PageMoveDestination, bool>)((_, _) => true)], null)!;
                chooser.Owner = main; chooser.Show(); Pump(900); Shot(chooser, "marks-choose"); var third = (FrameworkElement)((ListBox)chooser.FindName("Places")).ItemContainerGenerator.ContainerFromIndex(2);
                input.Move(third, new Point(120, 20)); Pump(500); Shot(chooser, "marks-choose-pointer"); chooser.Close(); Pump(300);
                var drop = new ComboBox { Width = 220, ItemsSource = new[] { "Biology", "Chemistry", "Physics" }, SelectedIndex = 1, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(20) };
                var holder = new Window { Content = drop, Width = 300, Height = 260, Left = 10, Top = 10, Background = (System.Windows.Media.Brush)_app.FindResource("WindowBackground") }; holder.Show(); Pump(400);
                drop.IsDropDownOpen = true; Pump(600); Shot(holder, "marks-dropdown"); holder.Close(); Pump(200);
                main.EditorWorkspace.ShowPageNavigator(); Pump(1500); var pages = main.EditorWorkspace.Window!; pages.Left = 10; pages.Top = 10; pages.Width = 1200; pages.Height = 760; Pump(900);
                var tree = (Scriblucent.Controls.PageTree.PageTreeView)pages.FindName("PagesTree"); var list = (ListBox)tree.FindName("List"); Point At(string title) => list.PointOn(tree.Model!.Row(title, PageRowKind.Page), 120, .5);
                input.Drag(list, At("Ideas"), At("Genetics"), 14, 30, () => { Pump(400); input.Move(list, At("Genetics"), 3); Pump(400); Shot(pages, "marks-panel"); input.Key(pages, System.Windows.Input.Key.Escape, 200); }); Pump(500);
                var bin = tree.TrashTarget!; input.Drag(list, At("Ideas"), bin.TranslatePoint(new Point(bin.ActualWidth / 2, bin.ActualHeight / 2), list), 14, 30, () => { Pump(400); Shot(pages, "marks-panel-trash"); input.Key(pages, System.Windows.Input.Key.Escape, 200); }); Pump(500);
            }
            if (Wanted("dialogs"))
            {
                string Word(string key) => LocalizationService.GetString(key);
                var paper = new NotePdfOptionsDialog("A4", false);
                foreach (var (name, make) in new (string, Func<Window>)[]
                {
                    ("ask", () => new ModernMessageDialog(Word("AiToolsDeleteTitle"), Word("AiToolsRemoveDownloadedModelsPrompt"), ModernDialogTone.Danger, Word("Delete"), Word("Cancel"))),
                    ("ask-three", () => new ModernMessageDialog(Word("QuizResumePromptTitle"), Word("QuizResumePromptMessage"), ModernDialogTone.Question, Word("QuizResumePromptResume"), Word("Cancel"), Word("QuizResumePromptStartOver"))),
                    ("say", () => new ModernMessageDialog(Word("Success"), Word("FlashcardExportComplete"), ModernDialogTone.Info, Word("Close"))),
                    ("name", () => new SimpleInputDialog(Word("RenameGroup"), Word("RenameGroupPrompt"), "Genetics", Word("Rename"))),
                    ("name-empty", () => new SimpleInputDialog(Word("MassSelectAddTagsTitle"), Word("MassSelectAddTagsPrompt"), "", Word("Add"))),
                    ("rename-many", () => new BulkRenameDialog([.. vm.Notes.Items.Take(4).Select(n => new RenameTarget(n.Document.Id, n.Title))])),
                    ("table", () => new InsertTableDialog(3, 3)),
                    ("ai-model", () => (Window)Activator.CreateInstance(typeof(AiModelDialog), BindingFlags.NonPublic | BindingFlags.Instance, null, [Scriblucent.Services.AI.AiModel.Suggested(Scriblucent.Services.AI.AiComputer.Here)], null)!),
                    ("caption", () => new InsertCaptionDialog("Table", "Cell phases", CaptionNumbering.Arabic, ": ", CaptionPosition.Above, false, ["Table", "Figure"], ["Table", "Figure"], _ => 1, true)),
                    ("link", () => new InsertHyperlinkDialog("cell cycle", vm.Notes.Items.ToList())),
                    ("quiz-options", () => new QuizStartOptionsDialog(420, 60, true, false, true, false)),
                    ("import", () => new NoteImportDialog(vm)),
                    ("info", () => new ItemInfoDialog("The cell cycle", [("Type", "Note"), ("Words", "134"), ("Created", "2026-12-01 09:12"), ("Group", "Genetics")], [("Id", Guid.Empty.ToString()), ("Characters", "812")])),
                    ("update", () => new UpdateCheckDialog(new GitHubUpdateResult { CurrentVersion = "1.0.0", IsUpdateAvailable = true, HasComparableVersions = true, LatestRelease = new() { Name = "Scriblucent 1.1", TagName = "v1.1.0", HtmlUrl = "https://example.invalid", Body = "## New\n- A calmer look\n- Notes save themselves\n\n## Fixed\n- Scrolling long notes", PublishedAt = DateTimeOffset.Now } })),
                    ("words", () => new SpellCheckWordsDialog(["interphase", "mitosis", "spindle"])),
                    ("pdf", () => paper),
                    ("page-search", () => (Window)Activator.CreateInstance(typeof(PageSearchDialog), BindingFlags.NonPublic | BindingFlags.Instance, null, [Word("LinkedNoteChooseTitle"), PageMoveDestinations.Notes(vm.Notes, null), (Func<PageSearchDialog, PageMoveDestination, bool>)((_, _) => true)], null)!),
                    ("sketch", () => new SketchDialog()),
                    ("colour", () => new ColorPickerDialog()),
                    ("info-long", () => new ItemInfoDialog("The cell cycle", [.. Enumerable.Range(1, 14).Select(i => ($"Detail {i}", $"{i * 37}"))], [("Id", Guid.Empty.ToString()), ("Characters", "812")])),
                    ("card", () => new EditFlashcardDialog(true, ["Terms", "Dates"])),
                    ("node", () => { var node = new StyleNodeDialog(); node.LoadFromNode(new MindMapNode { Text = "DNA", BackgroundColor = "#DBEAFE", Icons = ["star"] }); return node; })
                })
                {
                    try { var window = make(); window.Owner = main; window.Show(); Pump(700); Shot(window, "dialog-" + name);
                        if (name == "card")
                        {
                            var attach = ControlTree(window).OfType<Button>().First(button => button.IsVisible && button.TransformToAncestor(window).Transform(new Point()).X < window.ActualWidth / 2);
                            input.Move(attach, new Point(attach.ActualWidth / 2, attach.ActualHeight / 2)); Pump(500); Shot(window, "dialog-card-hover");
                        }
                        if (name == "info") { var more = ControlTree(window).OfType<Scriblucent.Controls.SettingRow>().Single(row => row.Details is not null); var arrow = ControlTree(more).OfType<ToggleButton>().First(); input.Move(arrow, new Point(14, 14)); Pump(500); Shot(window, "dialog-info-hover"); more.IsOpen = true; Pump(700); Shot(window, "dialog-info-open"); }
                        if (window is NoteImportDialog import)
                        {
                            typeof(NoteImportDialog).GetField("_files", BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(import, new[] { "Lecture 4.docx", "Reading list.md" });
                            ((ListBox)import.FindName("FilesList")).ItemsSource = new[] { new { Name = "Lecture 4.docx", FullPath = "" }, new { Name = "Reading list.md", FullPath = "" } };
                            RemainingCall(import, "ShowNextStep"); Pump(300); Shot(window, "dialog-import-files");
                            ((RadioButton)import.FindName("VaultMode")).IsChecked = true; Pump(700); Shot(window, "dialog-import-vault");
                        }
                        window.Close(); Pump(150); }
                    catch (Exception error) { Console.WriteLine($"FAIL dialog {name}: {error}"); }
                }
            }
            if (Wanted("note"))
            {
                service.OpenNote(vm.Notes.Items.Single(n => n.Document.Id == opened.Id)); var window = Editor();
                Until(() => ((NoteEditorWindow)window.Sessions.Single(s => s.Key.Id == opened.Id).Editor).WebEditorDocumentReady, "The note did not open."); Pump(900);
                var content = Content(opened.Id); Shot(window, "note"); Corner(window, content, "note");
                Menu(window, content, "MoreMenuButton", "note-more"); Menu(window, content, "MoreFormattingButton", "note-formatting"); Menu(window, content, "ConvertMenuButton", "note-convert"); Menu(window, content, "InsertMenuButton", "note-insert");
                ((ComboBox)content.FindName("StyleBox")).IsDropDownOpen = true; Pump(700); Shot(window, "note-styles"); ((ComboBox)content.FindName("StyleBox")).IsDropDownOpen = false; Pump(400);
                ((Button)content.FindName("SearchButton")).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)); Pump(700); Shot(window, "note-search");
            }
            if (Wanted("flashcards"))
            {
                var set = Kept(EditorDocumentKind.Flashcards, new FlashcardSetDocument { Title = "Genetics cards", SourceNoteId = opened.Id, Cards = [new() { Question = "What is a gene?", Answer = "A stretch of DNA that codes for one product" }, new() { Question = "What does DNA stand for?", Answer = "Deoxyribonucleic acid" }, new() { Question = "How many chromosomes does a human cell hold?", Answer = "46, in 23 pairs" }, new() { Question = "What is an allele?", Answer = "One of the forms of a gene" }, new() { Question = "What is a phenotype?", Answer = "The traits that can be seen" }] });
                service.OpenFlashcards(set); var window = Editor(); var content = Content(set.Id); Shot(window, "flashcards"); Corner(window, content, "flashcards");
                Menu(window, content, "MoreMenuButton", "flashcards-more");
                { var filters = (ButtonBase)content.FindName("FiltersButton"); void Press() { if (filters is ToggleButton toggle) toggle.IsChecked = toggle.IsChecked != true; filters.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)); Pump(600); } Press(); Shot(window, "flashcards-filter"); Press(); }
                var find = (TextBox)content.FindName("FlashcardSearchTextBox"); find.Text = "zebra"; Pump(1200); Shot(window, "flashcards-nothing"); find.Clear(); Pump(900);
                ((Button)content.FindName("StartStudyModeButton")).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)); Pump(1200); Shot(window, "flashcards-study");
                Menu(window, content, "MoreMenuButton", "flashcards-study-more");
                RemainingCall(window.Sessions.Single(s => s.Key.Id == set.Id).Editor, "FlipCurrentStudyCard"); Pump(1200); Shot(window, "flashcards-answer");
            }
            if (Wanted("quiz"))
            {
                var quiz = Kept(EditorDocumentKind.Quiz, new QuizDocument { Title = "Genetics quiz", SourceNoteId = opened.Id, Questions = [new() { Question = "Which of these is a base found in DNA?", Type = QuizQuestionType.SingleChoice, Options = [new() { Text = "Thymine", IsCorrect = true }, new() { Text = "Uracil" }, new() { Text = "Ribose" }] }, new() { Question = "Which of these can be passed on to children?", Type = QuizQuestionType.MultipleChoice, Options = [new() { Text = "Eye colour", IsCorrect = true }, new() { Text = "Blood type", IsCorrect = true }, new() { Text = "A scar" }] }, new() { Question = "Name the shape of a DNA molecule.", Type = QuizQuestionType.PlainText, PlainTextAnswer = "Double helix", Hint = "Think of a ladder that has been twisted.", Explanation = "Two strands wind around each other." }] });
                service.OpenQuiz(quiz); var window = Editor(); var content = Content(quiz.Id); Shot(window, "quiz"); Corner(window, content, "quiz");
                Menu(window, content, "MoreMenuButton", "quiz-more");
                // A right answer, a wrong one and none, checked where the quiz is read.
                foreach (var answers in ControlTree(content).OfType<Button>().Where(b => b.IsVisible && b.DataContext?.GetType().Name == "QuizPreviewOption").GroupBy(b => ((dynamic)b.DataContext).Parent).Take(2).Select((list, at) => (list, at)).ToList())
                { answers.list.First(b => ((dynamic)b.DataContext).IsCorrect == (answers.at == 0)).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)); Pump(300); }
                ((Button)content.FindName("CheckAnswersButton")).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)); Pump(700); Shot(window, "quiz-checked");
                ((Button)content.FindName("ResetAnswersButton")).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)); Pump(500);
                ((QuizPreviewWindow)window.Sessions.Single(s => s.Key.Id == quiz.Id).Editor).IsEditMode = true; Pump(600); Shot(window, "quiz-edit");
                Button Of(FrameworkElement part, string name) => (Button)part.FindName(name);
                void Click(Button button) { button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)); Pump(500); }
                Click(Of(content, "StartQuizButton"));
                var taking = (QuizTaking)((Border)content.FindName("TakingHost")).Child;
                IEnumerable<Button> Options() => ControlTree((ItemsControl)taking.FindName("OptionsList")).OfType<Button>();
                Click(Options().First()); Shot(window, "quiz-taking"); Click(Of(taking, "NextButton"));
                Click(Options().First()); Click(Of(taking, "FlagQuestionButton")); Shot(window, "quiz-taking-several"); Click(Of(taking, "NextButton"));
                Click(Of(taking, "ShowHintButton")); ((TextBox)taking.FindName("OwnWordsBox")).Text = "Double hel"; Pump(300); Shot(window, "quiz-taking-words");
                RemainingCall(taking, "ShowResults"); Pump(3500); Shot(window, "quiz-results");
                Click(Of(content, "ExitQuizButton")); Pump(600); Shot(window, "quiz-left");
            }
            if (Wanted("windows"))
            {
                var viewer = new FlashcardImageViewerWindow(PhotoFixture()) { Owner = main }; viewer.Show(); Pump(900); Shot(viewer, "image-viewer"); viewer.Close(); Pump(300);
                var today = DateTime.Today;
                FlashcardItem Studied(string question, int since, int ahead, double ease = 2.5, bool missed = false) => new() { Question = question, Answer = "An answer", EaseFactor = ease, IsUnknown = missed, IsKnown = !missed, Repetitions = 2, LastReviewedAt = today.AddDays(-since), DueDate = today.AddDays(ahead) };
                var cards = new List<FlashcardItem> { Studied("How many copies of most genes do we have?", 1, 0, 1.7, true), Studied("What does a dominant copy do?", 1, 0, 1.9, true), Studied("Where in the cell is DNA kept?", 3, 1, 2.0) };
                foreach (var (ahead, count) in new[] { (0, 1), (1, 1), (3, 4), (4, 1), (6, 3), (7, 1), (10, 2), (52, 6) }) for (var n = 0; n < count; n++) cards.Add(Studied($"What is term {cards.Count}?", n % 2 == 0 ? 25 : 2, ahead));
                for (var n = 0; n < 5; n++) cards.Add(new() { Question = $"What does the next generation look like, {n + 1}?", Answer = "Alike", SetIndex = 2 });
                var set = Kept(EditorDocumentKind.Flashcards, new FlashcardSetDocument { Title = "Cell flashcards", Cards = cards, SetNames = new() { [1] = "Genes", [2] = "Generations" } });
                Kept(EditorDocumentKind.Flashcards, new FlashcardSetDocument { Title = "Chemistry terms", Cards = [.. Enumerable.Range(0, 30).Select(n => new FlashcardItem { Question = $"Term {n}", Answer = "Meaning" })] });
                Kept(EditorDocumentKind.Flashcards, new FlashcardSetDocument { Title = "Capitals of Europe", Cards = [.. Enumerable.Range(0, 45).Select(n => Studied($"Capital {n}", 10, 20 + n))] });
                var quiz = Kept(EditorDocumentKind.Quiz, new QuizDocument { Title = "Genetics quiz", Attempts = [.. Enumerable.Range(0, 9).Select(n => new QuizAttempt { Date = today.AddDays(-n * 9).AddHours(9 + n), CorrectCount = 10 - n, TotalQuestions = 10, EarnedPoints = 10 - n, TimeTaken = TimeSpan.FromSeconds(95 + n * 41), PassingScorePercent = 60 })] });
                Kept(EditorDocumentKind.Quiz, new QuizDocument { Title = "Cells", Tags = ["exam", "biology"], Questions = [new() { Question = "Which?", Options = [new() { Text = "This", IsCorrect = true }, new() { Text = "That" }] }] });
                for (var ago = 20; ago >= 0; ago--) for (var n = 0; n < (ago is 9 or 5 ? 0 : 4 + ago * 7 % 13); n++)
                    vm.StudyLog.Add(DateTimeOffset.Now.AddDays(-ago), set.Id, cards[(n + ago) % cards.Count].Id, n % 4 == 3 ? StudiedAs.First : StudiedAs.Repeat, (n + ago) % 6 == 0 ? FlashcardReviewGrade.Again : FlashcardReviewGrade.Good);
                service.OpenFlashcards(set); Editor(); var editor = (FlashcardsPreviewWindow)service.Window!.Sessions.Single(s => s.Key.Id == set.Id).Editor;
                foreach (var (name, make) in new (string, Func<Window>)[] { ("statistics", () => new FlashcardStatisticsWindow(editor, () => set, 0)), ("statistics-all", () => new FlashcardStatisticsWindow(vm)), ("statistics-none", () => new FlashcardStatisticsWindow(editor, () => new FlashcardSetDocument { Title = "Empty" }, 0)),
                    ("attempts", () => new QuizAttemptHistoryWindow(quiz)), ("attempts-all", () => new QuizAttemptHistoryWindow(vm)), ("combine", () => new QuizLibraryWindow(vm)), ("combine-narrow", () => new QuizLibraryWindow(vm) { Width = 680, Height = 480 }),
                    ("history", () => new EditHistoryWindow([.. Enumerable.Range(0, 6).Select(n => new DocumentVersion { Timestamp = DateTime.UtcNow.AddHours(-n * 5), Content = cell })], version => Task.FromResult(version.Content))) })
                {
                    var window = make(); window.Left = 10; window.Top = 10; window.WindowStartupLocation = WindowStartupLocation.Manual; window.Show(); Pump(700);
                    if (name == "statistics") { var day = ControlTree(window).OfType<ItemsControl>().First(list => list.Items.Count == 14 && list.IsVisible); input.Move((FrameworkElement)day.ItemContainerGenerator.ContainerFromIndex(3), new Point(20, 90)); Pump(500); }
                    Shot(window, name); input.Move((FrameworkElement)window.Content, new Point(4, 4)); Pump(250); window.Close(); Pump(200);
                }
            }
            if (Wanted("mindmap"))
            {
                var map = Kept(EditorDocumentKind.MindMap, new MindMapDocument { Title = "Genetics map", SourceNoteId = opened.Id, Root = new() { Text = "Genetics", Children = [new() { Text = "DNA", Children = [new() { Text = "Bases" }, new() { Text = "Double helix" }] }, new() { Text = "Inheritance", Children = [new() { Text = "Dominant" }, new() { Text = "Recessive" }] }, new() { Text = "Mutations" }] } });
                service.OpenMindMap(map); var window = Editor(); var content = Content(map.Id); Shot(window, "mindmap"); Corner(window, content, "mindmap");
                Menu(window, content, "MoreMenuButton", "mindmap-more"); Menu(window, content, "ArrangeMenuButton", "mindmap-arrange");
                void Toggle(string name, string shot) { ((Button)content.FindName(name)).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)); Pump(700); Shot(window, shot); }
                Toggle("SearchPanelToggleButton", "mindmap-search"); Toggle("FontPanelToggleButton", "mindmap-font");
            }
        }
        finally { foreach (Window window in _app.Windows.Cast<Window>().ToList()) window.Close(); }
    }
}
