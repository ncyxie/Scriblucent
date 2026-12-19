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
    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "GetWindow")] private static extern IntPtr ProbeWindow(IntPtr window, uint which);

    /// <summary>Quick edits in one of the side panel's other lists, by its menus, keys and dragging, each
    /// undone: `--part=edits --kind=Flashcards|Quiz|MindMap`, `--floating` for the floating card,
    /// `--dashboard` for the steps its dashboard shares with it, alone.</summary>
    private static void ProbePageTreeEdits(string theme)
    {
        var args = Environment.GetCommandLineArgs();
        var kind = Enum.Parse<EditorDocumentKind>(args.First(a => a.StartsWith("--kind="))["--kind=".Length..]); var floating = args.Contains("--floating");
        var store = Path.Combine(_output, "edits-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(store);
        var biology = Guid.NewGuid(); var exams = Guid.NewGuid();
        (string Title, Guid? Group, bool Pinned)[] items = [("Alpha", biology, false), ("Beta", biology, false), ("Delta", null, false), ("Epsilon", null, false),
            ("Gamma", null, true), ("Yota", exams, false), ("Zeta", exams, false)];
        var cards = new FlashcardSetStoreData { Groups = [new() { GroupId = biology, Name = "Biology", NameVersion = 1, SortOrder = 0 }, new() { GroupId = exams, Name = "Exams", NameVersion = 1, SortOrder = 1 }],
            Sets = [.. items.Select(i => new FlashcardSetDocument { Title = i.Title, GroupId = i.Group, IsPinned = i.Pinned, Cards = [new FlashcardItem { Question = "What?", Answer = "That." }] })] };
        var quizzes = new QuizStoreData { Groups = [new() { GroupId = biology, Name = "Biology", NameVersion = 1, SortOrder = 0 }, new() { GroupId = exams, Name = "Exams", NameVersion = 1, SortOrder = 1 }],
            Quizzes = [.. items.Select(i => new QuizDocument { Title = i.Title, GroupId = i.Group, IsPinned = i.Pinned })] };
        var maps = new MindMapStoreData { Groups = [new() { GroupId = biology, Name = "Biology", NameVersion = 1, SortOrder = 0 }, new() { GroupId = exams, Name = "Exams", NameVersion = 1, SortOrder = 1 }],
            Maps = [.. items.Select(i => new MindMapDocument { Title = i.Title, GroupId = i.Group, IsPinned = i.Pinned })] };
        var page = new NoteDocument { Title = "Journal", Content = "<p>Text.</p>" };
        File.WriteAllText(Path.Combine(store, "notes.json"), JsonSerializer.Serialize(new NotesStoreData { Notes = [page] }));
        File.WriteAllText(Path.Combine(store, "flashcard-sets.json"), JsonSerializer.Serialize(cards));
        File.WriteAllText(Path.Combine(store, "quizzes.json"), JsonSerializer.Serialize(quizzes));
        File.WriteAllText(Path.Combine(store, "mind-maps.json"), JsonSerializer.Serialize(maps));
        var settings = new AppSettings { Theme = theme, LastView = "Notes", EnableAutoSave = false, EnableAiFeatures = false, EnableSpellCheck = false, NoteNavigatorPinned = false, IsCalendarSectionVisible = false,
            FlashcardSortOptionKey = "title-asc", QuizSortOptionKey = "title-asc", MindMapSortOptionKey = "title-asc", PagesPanelKind = kind.ToString(),
            PagesPanelLists = new() { [kind.ToString()] = new PagesPanelList { FoldedGroups = [exams] } } };
        AppSettingsService.SettingsDirectoryOverride = store;
        typeof(AppSettingsService).GetField("_cachedSettings", BindingFlags.NonPublic | BindingFlags.Static)!.SetValue(null, settings);
        ThemeManager.SetTheme(theme); LoadNativeControlResources(theme); LocalizationService.SetCulture("en"); MotionPolicy.Configure(MotionPreference.Full, false);
        var main = new MainWindow(settings) { Width = 900, Height = 700, Left = 900, Top = 20, WindowStartupLocation = WindowStartupLocation.Manual };
        _app.MainWindow = main;
        var vm = (MainViewModel)main.DataContext; vm.PersistenceDirectoryOverride = store;
        var failures = new List<string>();
        void Check(bool ok, string what) { Console.WriteLine((ok ? "  ok   " : "  FAIL ") + what); Console.Out.Flush(); if (!ok) failures.Add(what); }
        main.Show();
        var loading = (FrameworkElement)main.FindName("DashboardLoadingLayer");
        WaitLoading(() => vm.IsActiveDashboardReady && loading.Visibility == Visibility.Collapsed, 30000); Pump(400);
        main.EditorWorkspace.ShowPageNavigator(); Pump(900);
        var window = main.EditorWorkspace.Window ?? throw new Exception("No editor window.");
        window.WindowStartupLocation = WindowStartupLocation.Manual; window.Left = 10; window.Top = 10; window.Width = floating ? 1000 : 1400; window.Height = 820; Pump(900);
        var input = new PostedInput(Pump);
        T Field<T>(string name) => (T)typeof(EditorWorkspaceWindow).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
        T Named<T>(string name) => (T)window.FindName(name);
        void Shown() { if (!Field<bool>("_pagesOpen")) { window.ShowPageNavigator(); Pump(700); } }
        Shown(); Check(Field<bool>("_pagesSheet") == floating, floating ? "the panel floats" : "the panel is docked");
        var tree = Named<PageTreeView>("PagesTree"); var list = (ListBox)tree.FindName("List");
        WaitLoading(() => vm.TreeSource(kind).State == TreeSourceState.Listed, 15000); Pump(500);
        static Point Middle(FrameworkElement e) => new(e.ActualWidth / 2, e.ActualHeight / 2);
        PageRow Row(string title, PageRowKind row = PageRowKind.Page) => tree.Model!.Rows.First(r => r.Kind == row && r.Title == title);
        FrameworkElement Face(PageRow row)
        {
            list.ScrollIntoView(row); list.UpdateLayout();
            return (FrameworkElement)VisualTreeHelper.GetChild((ContentPresenter)((ListBoxItem)list.ItemContainerGenerator.ContainerFromItem(row)).Template.FindName("Body", (ListBoxItem)list.ItemContainerGenerator.ContainerFromItem(row)), 0);
        }
        Point At(PageRow row, double x = 120, double y = .5) { var face = Face(row); return face.TranslatePoint(new Point(x < 0 ? face.ActualWidth + x : x, face.ActualHeight * y), list); }
        string Shape() => string.Join(" | ", tree.Model!.Rows.Select(r => (r.IsHeader ? "#" : "") + r.Title));
        static IEnumerable<DependencyObject> Below(DependencyObject root)
        {
            yield return root;
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++) foreach (var child in Below(VisualTreeHelper.GetChild(root, i))) yield return child;
        }
        ContextMenu? Menu() => PresentationSource.CurrentSources.OfType<HwndSource>().Select(s => s.RootVisual).OfType<FrameworkElement>().SelectMany(Below).OfType<ContextMenu>().FirstOrDefault(m => m.IsOpen);
        var shots = 0;
        void Shot(string name, Window? front = null)
        {
            NoteMotionNative.BringToForeground(front ?? window); Pump(350);
            NoteMotionNative.GetWindowRect(new WindowInteropHelper(window).Handle, out var r);
            NoteMotionNative.Capture(new Rect(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top), Path.Combine(_output, $"edits-{kind}-{++shots:D2}-{name}-{theme.ToLowerInvariant()}.png"));
        }
        /// The next dialog, answered once it has arrived: what it said is kept.
        string said = ""; Window? owner = null; var answered = false;
        void OnDialog<T>(Action<T> answer, string? shot = null) where T : Window
        {
            said = ""; owner = null; answered = false; var since = 0;
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
            timer.Tick += (_, _) =>
            {
                if (Application.Current.Windows.OfType<T>().FirstOrDefault(w => w.IsVisible) is not { } dialog) { if (++since > 60) timer.Stop(); return; }
                if (++since < 6 || (dialog is PageMoveDialog && since < 50 && (dialog.FindName("SearchBox") as TextBox)?.IsKeyboardFocused != true)) return;
                timer.Stop(); owner = dialog.Owner; answered = true; if (!Field<bool>("_pagesOpen")) Check(false, "the list goes while a question is asked");
                said = string.Join(" / ", Below(dialog).OfType<TextBlock>().Where(t => t.IsVisible && t.Text.Length > 0).Select(t => t.Text));
                if (shot is not null) Shot(shot, dialog);
                answer(dialog);
            };
            timer.Start();
        }
        // A dialog nobody expected would wait for ever: it is said, and closed.
        var waiting = new Dictionary<Window, int>();
        var watch = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        watch.Tick += (_, _) =>
        {
            foreach (var dialog in Application.Current.Windows.OfType<Window>().Where(w => w.IsVisible && w.Owner is not null && !ReferenceEquals(w, window)).ToList())
                if ((waiting[dialog] = waiting.GetValueOrDefault(dialog) + 1) == 12)
                { Check(false, $"a {dialog.GetType().Name} waits: {string.Join(" / ", Below(dialog).OfType<TextBlock>().Where(t => t.IsVisible && t.Text.Length > 0).Select(t => t.Text))}"); dialog.Close(); }
        };
        watch.Start();
        static void Press(DependencyObject button) => ((Button)button).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        void Answer(string name, string? shot = null) => OnDialog<ModernMessageDialog>(d => Press((Button)d.FindName(name)), shot);
        void Pick(string header, params string[] path)
        {
            var menu = Menu() ?? throw new Exception("No menu to pick " + header + " from.");
            var item = menu.Items.OfType<MenuItem>().First(i => (string)i.Header == header);
            foreach (var next in path) { input.Move(item, new Point(30, 10)); Pump(100); input.Click(item, new Point(30, 10), 500); item = item.Items.OfType<MenuItem>().First(i => (string)i.Header == next); }
            input.Move(item, new Point(30, 10)); Pump(60); input.Click(item, new Point(30, 10), 600);
        }
        void OpenMenu(PageRow row) { input.RightClick(list, At(row)); Pump(300); }
        void Ctrl(Key key, bool shift = false) { input.Modifiers = ModifierKeys.Control | (shift ? ModifierKeys.Shift : 0); input.Key(list, key); input.Modifiers = ModifierKeys.None; Pump(300); }
        object Item(string title) => vm.DashboardOrderItems(MainViewModel.ScopeOf(kind)).First(i => i switch { FlashcardSetViewModel s => s.Title, QuizViewModel q => q.Title, MindMapViewModel m => m.Title, _ => "" } == title);
        string Trashed() => string.Join(",", vm.DashboardOrderItems(MainViewModel.ScopeOf(kind), trash: true).Select(i => i switch { FlashcardSetViewModel s => s.Title, QuizViewModel q => q.Title, MindMapViewModel m => m.Title, _ => "" }).Where(title => !title.Contains("opy")));
        var start = Shape();
        /// The floating card is in front of its window, not left open behind it.
        bool InFront()
        {
            if (!floating) return true;
            var card = ((HwndSource)PresentationSource.FromVisual(list)).Handle; var mine = new WindowInteropHelper(window).Handle;
            for (var at = card; at != IntPtr.Zero; at = ProbeWindow(at, 2)) if (at == mine) return true;
            return false;
        }
        /// What was just done shows, is undone to what it was, done again, and undone once more.
        void Undone(string what, string? expected = null)
        {
            if (!Field<bool>("_pagesOpen")) { Check(false, what + ": the list is gone"); Shown(); }
            if (!InFront()) Check(false, what + ": the card is behind its window");
            var done = Shape();
            Check(done != start && (expected is null || done == expected), what + (expected is null || done == expected ? "" : $": {done}"));
            Ctrl(Key.Z); Check(Shape() == start, "  Ctrl+Z puts it back" + (Shape() == start ? "" : ": " + Shape()));
            Ctrl(Key.Z, shift: true); Check(Shape() == done, "  Ctrl+Shift+Z does it again" + (Shape() == done ? "" : ": " + Shape()));
            Ctrl(Key.Z); Check(Shape() == start, "  and back");
        }
        Check(start == "#Favorites | Gamma | #Biology | Alpha | Beta | #Exams | #Ungrouped | Gamma | Delta | Epsilon", "as listed: " + start);

        // The list changes under a still pointer: the highlight, with its buttons, is never left on
        // a place another row has taken (its + would make the new one in the wrong group).
        static T? Up<T>(DependencyObject? from) where T : DependencyObject { while (from is not null and not T) from = VisualTreeHelper.GetParent(from); return from as T; }
        string Lit()
        {
            const BindingFlags Any = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
            if (typeof(PageTreeView).GetField("_hover", Any)!.GetValue(tree) is not { } slot) return "none";
            var row = (PageRow)slot.GetType().GetField("Row", Any)!.GetValue(slot)!; var face = (FrameworkElement)slot.GetType().GetField("Face", Any)!.GetValue(slot)!;
            var place = (Rect?)typeof(PageTreeView).GetMethod("Bounds", Any)!.Invoke(tree, [row]);
            return place is { } at && Math.Abs(at.Top - face.TranslatePoint(new Point(), list).Y) < 1 ? "in place" : "left behind by " + row.Title;
        }
        var resting = Row("Exams", PageRowKind.Group);
        input.Move(list, At(resting)); Pump(400); input.Move(list, At(resting, -28)); Pump(300); Check(Lit() == "in place", "a group under the pointer is lit: " + Lit());
        Check(Mouse.DirectlyOver is DependencyObject on && Up<Button>(on)?.ToolTip is string tip && tip.StartsWith("New"), "(resting on its +)");
        vm.DuplicateLibraryItems(kind, [vm.DashboardOrderItems(MainViewModel.ScopeOf(kind)).Select(i => (ITreeItem)((dynamic)i).Document).First(d => d.Title == "Alpha").Id]); Pump(900);
        Check(Shape() != start && Lit() is "in place" or "none", "a row arriving above it leaves no highlight behind: " + Lit());
        Ctrl(Key.Z); Pump(600); Check(Shape() == start && Lit() is "in place" or "none", "nor does it going again: " + Lit());

        if (args.Contains("--dashboard")) { Dashboard(); Done(); return; }

        // ---- The row's menu: a grouped one and one on its own
        var delete = kind == EditorDocumentKind.Flashcards ? LocalizationService.GetString("DeleteFlashcardSet") : "Delete";
        string schedule = LocalizationService.GetString("CalendarAssignMenu"), select = LocalizationService.GetString("SelectMultiple");
        string Offered() { var menu = Menu(); var text = menu is null ? "none" : string.Join(",", menu.Items.OfType<object>().Select(i => i is MenuItem m ? (string)m.Header : "|")); if (menu is not null) menu.IsOpen = false; Pump(250); return text; }
        OpenMenu(Row("Alpha")); Shot("menu");
        Check(Offered() == $"Open,Open in new tab,|,Add to favorites,Rename,Move to…,Remove from group,Duplicate,|,Info,{schedule},|,{select},|,{delete}", "a grouped row's menu");
        // The ⋯ itself.
        input.Move(list, At(Row("Gamma")), settle: 300); input.Click(list, At(Row("Gamma"), -27)); Pump(400);
        var own = Offered(); Check(own.Contains("Remove from favorites,Rename,Move to…,Duplicate,|"), "the ⋯ of an ungrouped favorite: " + own);

        // ---- Rename, with its tab open
        input.Click(list, At(Row("Alpha"))); Pump(1300); Shown();
        var session = Field<EditorSession?>("_activeSession"); Check(session?.Key.Kind == kind && Row("Alpha").IsCurrent, "opened");
        string TabTitle() => ((TextBox)session!.Content.FindName("TitleTextBox")).Text;
        tree.FocusRow(Row("Alpha").Id); Pump(150); input.Key(list, Key.F2); Pump(300);
        var box = Keyboard.FocusedElement as TextBox; Check(box?.Text == "Alpha", "F2 renames in place");
        if (box is not null) { Shot("rename"); input.Type(box, "Aorta"); input.Key(box, Key.Enter); Pump(400); }
        Check(TabTitle() == "Aorta" && !session!.Editor.WorkspaceDirty, "its open tab follows: " + TabTitle());
        Undone("renamed"); Check(TabTitle() == "Alpha" && !session!.Editor.WorkspaceDirty, "and follows back: " + TabTitle());

        // ---- The menu's actions
        OpenMenu(Row("Delta")); Pick("Add to favorites"); Undone("a favorite");
        OnDialog<PageMoveDialog>(d => input.Key((TextBox)d.FindName("SearchBox"), Key.Enter), "move-to");
        OpenMenu(Row("Delta")); Pick("Move to…"); Pump(500);
        Check(answered && ReferenceEquals(owner, window) && said.Contains("Move “Delta” to…") && said.Contains("Biology") && said.Contains("Exams") && !said.Contains("Ungrouped"), "Move to offers the other groups: " + said);
        Undone("moved to a group", "#Favorites | Gamma | #Biology | Alpha | Beta | Delta | #Exams | #Ungrouped | Gamma | Epsilon");
        OpenMenu(Row("Beta")); Pick("Remove from group"); Undone("out of its group (which was of two, so it is gone)", "#Favorites | Gamma | #Exams | #Ungrouped | Gamma | Alpha | Beta | Delta | Epsilon");
        OpenMenu(Row("Delta")); Pick("Duplicate"); Undone("a copy");
        OnDialog<ItemInfoDialog>(d => d.Close(), "info"); OpenMenu(Row("Delta")); Pick("Info"); Pump(300);
        Check(answered && ReferenceEquals(owner, window) && said.Contains("Delta"), "its info, over this window");
        OpenMenu(Row("Delta")); Pick(schedule); Pump(900);
        var planner = Named<NoteSchedulePanel>("SchedulePanel"); Check(planner.IsVisible, "its schedule, over this window"); Shot("schedule");
        planner.GetType().GetMethod("HideAnimated", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, [])!.Invoke(planner, null); Pump(1000);
        Check(!planner.IsVisible && Field<bool>("_pagesOpen") && tree.Kind == kind, "closed, the list is there again");

        // ---- Carried
        input.Drag(list, At(Row("Epsilon")), At(Row("Beta"), 120, .15), steps: 10, settle: 24); Pump(400);
        Undone("carried between two in a group", "#Favorites | Gamma | #Biology | Alpha | Epsilon | Beta | #Exams | #Ungrouped | Gamma | Delta");
        input.Drag(list, At(Row("Delta")), At(Row("Gamma", PageRowKind.Favorite), 120, .85), steps: 10, settle: 24, beforeRelease: () => Shot("carried")); Pump(400);
        Undone("carried onto Favorites", "#Favorites | Gamma | Delta | #Biology | Alpha | Beta | #Exams | #Ungrouped | Delta | Gamma | Epsilon");
        var trash = Named<Button>("PagesTrash");
        Answer("CancelButton"); input.Drag(list, At(Row("Delta")), trash.TranslatePoint(Middle(trash), list), steps: 10, settle: 24); Pump(900);
        Check(answered && Shape() == start, "carried onto Trash it asks, and may stay");
        Answer("PrimaryButton", "delete"); input.Drag(list, At(Row("Delta")), trash.TranslatePoint(Middle(trash), list), steps: 10, settle: 24); Pump(1200);
        Check(answered && said.Contains("Delta") && !said.Contains("undone"), "what it asks: " + said); Check(Trashed() == "Delta", "in the trash");
        Undone("trashed by carrying"); Check(Trashed() == "", "and out of the trash");
        Answer("PrimaryButton"); tree.FocusRow(Row("Epsilon").Id); Pump(150); input.Key(list, Key.Delete); Pump(1200); Undone("trashed with Delete");

        // ---- Several
        void Two() { OpenMenu(Row("Delta")); Pick(select); input.Modifiers = ModifierKeys.Shift; input.Click(list, At(Row("Epsilon"))); input.Modifiers = ModifierKeys.None; Pump(300); }
        Two();
        var bar = Named<FrameworkElement>("PagesSelectionBar"); Check(bar.IsVisible && tree.Model!.Selected.Count == 2, $"two chosen ({tree.Model!.Selected.Count})");
        var more = Named<Button>("PagesSelectionMore"); input.Click(more, Middle(more)); Pump(400); Shot("several");
        Check(Offered() == "Move to…,|," + LocalizationService.GetString("MassSelectPinSelected") + "," + LocalizationService.GetString("MassSelectUnpinSelected"), "the bar's menu");
        input.Click(more, Middle(more)); Pump(400); Pick(LocalizationService.GetString("MassSelectPinSelected"));
        while (tree.Model.IsSelecting) { input.Key(list, Key.Escape); Pump(200); }
        Undone("two favorites in one step");
        var buttons = Below(bar).OfType<Button>().ToDictionary(b => b.ToolTip as string ?? "");
        Two(); input.Click(buttons["Duplicate"], Middle(buttons["Duplicate"])); Pump(600); Undone("two copies");
        Two(); Answer("PrimaryButton"); input.Click(buttons["Delete"], Middle(buttons["Delete"])); Pump(1200); Check(said.Contains("2"), "asked about both: " + said); Undone("two trashed");
        OnDialog<PageMoveDialog>(d => input.Key((TextBox)d.FindName("SearchBox"), Key.Enter)); Two(); input.Click(more, Middle(more)); Pump(400); Pick("Move to…"); Pump(700);
        Check(said.Contains("Move 2 items to…") && !tree.Model.IsSelecting, "both moved, and done with: " + said); Undone("two moved");

        // ---- A group
        void GroupMenu() { input.RightClick(list, At(Row("Biology", PageRowKind.Group))); Pump(300); }
        input.Move(list, At(Row("Biology", PageRowKind.Group)), settle: 400); Shot("group");
        GroupMenu(); Pick(LocalizationService.GetString("GroupBackgroundColor"), LocalizationService.GetString("GroupColorMint"));
        string Colour() => vm.TreeSource(kind).PageGroups()[0].Color ?? ""; Check(Colour() == "#ECFDF3", "a group's colour"); Ctrl(Key.Z); Check(Colour() != "#ECFDF3", "  undone");
        OnDialog<SimpleInputDialog>(d => { ((TextBox)d.FindName("InputBox")).Text = "Cells"; Press((Button)d.FindName("ConfirmButton")); });
        GroupMenu(); Pick(LocalizationService.GetString("RenameGroup")); Pump(600); Undone("a group renamed", start.Replace("#Biology", "#Cells"));
        Answer("NoButton"); GroupMenu(); Pick(LocalizationService.GetString("DisbandGroup")); Pump(700); Check(Trashed() == "", "kept ungrouped: " + said); Undone("a group disbanded");
        Answer("PrimaryButton"); GroupMenu(); Pick(LocalizationService.GetString("DisbandGroup")); Pump(900);
        if (Trashed() == "") { Console.WriteLine("  (an open one asked)"); Pump(800); }
        Undone("a group deleted with what it holds");

        // ---- Restored from this window's trash, it opens
        Shown(); Answer("PrimaryButton"); OpenMenu(Row("Delta")); Pick(delete); Pump(1000); Check(Trashed() == "Delta", "Delta in the trash");
        input.Click(trash, Middle(trash)); Pump(1200);
        var panel = Named<TrashPanel>("PagesTrashPanel"); var restore = Below(panel).OfType<Button>().FirstOrDefault(b => b.IsVisible && b.Tag is TrashItemViewModel && b.Content as string == LocalizationService.GetString("TrashRestore"));
        Shot("trash"); Check(restore is not null, "the trash lists it");
        if (restore is not null) { input.Click(restore, Middle(restore)); Pump(2200); }
        var front = Field<EditorSession?>("_activeSession"); Check(!panel.IsVisible && front?.Key.Kind == kind && Trashed() == "" && ((TextBox)front.Content.FindName("TitleTextBox")).Text == "Delta", "restored, it opens");
        Shown(); Check(Shape() == start, "and is where it was");

        Done();

        // ---- Its dashboard: the same steps, the same keys
        void Dashboard()
        {
        window.Left = 1000; main.Left = 10; main.Height = 820; Pump(300); NoteMotionNative.BringToForeground(main); typeof(MainViewModel).GetMethod("SetActiveDashboard", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(vm, [MainViewModel.ScopeOf(kind).ToString()]); Pump(1800);
        Check(vm.RenameLibraryItem(kind, Row("Epsilon").Id, "Eclipse"), "renamed in the panel");  Pump(400);
        // Once the cards stand still: its content shows, and may still be arriving.
        Scriblucent.Controls.CollectionSelectionFrame? Card(string title)
        {
            var last = new Point(double.NaN, double.NaN);
            for (var tries = 0; tries < 40; tries++, Pump(100))
            {
                var found = Below(main).OfType<Scriblucent.Controls.CollectionSelectionFrame>().FirstOrDefault(c => c.IsVisible && c.ActualWidth > 0 && ReferenceEquals(c.DataContext, Item(title)));
                if (found is null) continue;
                var at = found.TranslatePoint(Middle(found), main); var reached = main.InputHitTest(at) is Visual hit && (ReferenceEquals(hit, found) || found.IsAncestorOf(hit));
                if (reached && (at - last).Length < .5) return found;
                if (!reached) found.BringIntoView(); last = at;
            }
            return null;
        }
        void MainShot(string name)
        {
            NoteMotionNative.BringToForeground(main); Pump(350); NoteMotionNative.GetWindowRect(new WindowInteropHelper(main).Handle, out var r);
            NoteMotionNative.Capture(new Rect(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top), Path.Combine(_output, $"edits-{kind}-dashboard-{name}-{theme.ToLowerInvariant()}.png"));
        }
        MainShot("renamed");
        void Keys(string title) { var on = Card(title); if (on is null) return; Keyboard.Focus(on); input.Modifiers = ModifierKeys.Control; input.Key(on, Key.Z); input.Modifiers = ModifierKeys.None; Pump(600); }
        Check(Card("Eclipse") is not null, "its card has the name");
        Keys("Eclipse"); Check(Shape() == start, "Ctrl+Z on the dashboard undoes it in both");
        if (Card("Epsilon") is { } card)
        {
            OnDialog<PageMoveDialog>(d => input.Key((TextBox)d.FindName("SearchBox"), Key.Enter));
            input.RightClick(card, Middle(card), 500); MainShot("menu"); for (var waited = 0; Menu() is null && waited < 3000; waited += 100) Pump(100);
            Pick("Move to…"); Pump(900);
            Check(ReferenceEquals(owner, main) && said.Contains("Move “Epsilon” to…"), "the card's Move to: " + said);
            Check(Shape() == "#Favorites | Gamma | #Biology | Alpha | Beta | Epsilon | #Exams | #Ungrouped | Gamma | Delta", "moves it in both: " + Shape());
            Keys("Delta"); Check(Shape() == start, "and Ctrl+Z there puts it back");
        }
        else Check(false, "(Epsilon's card)");
        }
        void Done()
        {
            Check(vm.Notes.Count == 1 && vm.Notes[0].Title == "Journal", "the notes were never touched");
            if (failures.Count > 0) throw new Exception($"{failures.Count} side panel edits failed ({kind}).");
        }
    }
}
