using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Scriblucent;
using Scriblucent.Animations;
using Scriblucent.Controls;
using Scriblucent.Controls.PageTree;
using Scriblucent.Icons;
using Scriblucent.Localization;
using Scriblucent.Models;
using Scriblucent.Services;
using Scriblucent.ViewModels;

internal static partial class Program
{
    /// <summary>
    /// The pages panel in the real editor window, used as a person uses it (posted input): docked
    /// and floating, its width, peek, clicks beside the card, another app in front, what is
    /// remembered, a window of no documents, Escape's order, choosing with the selection bar,
    /// a new subpage's title, page icons on tabs and crumbs, delete with its dialog, and the tree
    /// asleep while the panel is away. `--dark` for the dark theme. `--part=docked`, `floating`, `long`,
    /// `types` (the panel's tabs: ProbePageTreeTypes), `edits` (quick edits there: ProbePageTreeEdits) or `features` runs that part of it on its own (a window each, so they run side by side);
    /// without it, all of them in turn.
    /// </summary>
    private static void ProbePageTreePanel()
    {
        var theme = Environment.GetCommandLineArgs().Contains("--dark") ? "Dark" : "Light";
        var part = Environment.GetCommandLineArgs().FirstOrDefault(a => a.StartsWith("--part="))?["--part=".Length..];
        if (part is not (null or "docked" or "floating" or "features" or "long" or "types" or "edits")) throw new ArgumentException("No such part: " + part);
        if (part == "types") { ProbePageTreeTypes(theme); return; }
        if (part == "edits") { ProbePageTreeEdits(theme); return; }
        bool Runs(string name) => part is null || part == name;
        var store = Path.Combine(_output, "panel-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(store);
        var biology = Guid.NewGuid(); var exams = Guid.NewGuid();
        var notes = new List<NoteDocument>();
        NoteDocument Page(string title, NoteDocument? parent = null, Guid? group = null)
        {
            var note = new NoteDocument { Title = title, ParentNoteId = parent?.Id, GroupId = parent?.GroupId ?? group, Content = "<p>A few lines.</p>" };
            notes.Add(note); return note;
        }
        var cell = Page("Cell biology", group: biology);
        var organelles = Page("Organelles", cell); var mito = Page("Mitochondria", organelles); Page("Ribosomes", organelles);
        Page("Membranes", cell);
        var genetics = Page("Genetics", group: biology); Page("Mendel's laws", genetics);
        var plan = Page("Exam plan", group: exams); Page("Week 1", plan); Page("Week 2", plan);
        var reading = Page("Reading list"); var journal = Page("Journal"); Page("November", journal); var ideas = Page("Ideas");
        File.WriteAllText(Path.Combine(store, "notes.json"), JsonSerializer.Serialize(new NotesStoreData
        {
            Notes = notes,
            Groups = [new NoteGroupData { GroupId = biology, Name = "Biology", NameVersion = 1, SortOrder = 0, BackgroundColor = "#FF4F8A6B" },
                      new NoteGroupData { GroupId = exams, Name = "Exam prep", NameVersion = 1, SortOrder = 1 }]
        }));
        var settings = new AppSettings { Theme = theme, LastView = "Notes", EnableAutoSave = false, EnableAiFeatures = false, EnableSpellCheck = false, NoteNavigatorPinned = false };
        AppSettingsService.SettingsDirectoryOverride = store;
        typeof(AppSettingsService).GetField("_cachedSettings", BindingFlags.NonPublic | BindingFlags.Static)!.SetValue(null, settings);
        ThemeManager.SetTheme(theme); LoadNativeControlResources(theme); LocalizationService.SetCulture("en"); MotionPolicy.Configure(MotionPreference.Full, false);
        var main = new MainWindow(settings) { Width = 900, Height = 700, Left = 900, Top = 20, WindowStartupLocation = WindowStartupLocation.Manual };
        _app.MainWindow = main;
        var vm = (MainViewModel)main.DataContext; vm.PersistenceDirectoryOverride = store;
        var failures = new List<string>();
        var skipped = new List<string>();
        void Check(bool ok, string what) { Console.WriteLine((ok ? "  ok   " : "  FAIL ") + what); if (!ok) failures.Add(what); }

        main.Show();
        var loading = (FrameworkElement)main.FindName("DashboardLoadingLayer");
        WaitLoading(() => vm.IsActiveDashboardReady && loading.Visibility == Visibility.Collapsed, 30000); Pump(800);
        vm.SelectedSortOptionKey = "title-asc"; Pump(300);

        main.EditorWorkspace.ShowPageNavigator(); Pump(1500);
        var window = main.EditorWorkspace.Window ?? throw new Exception("No editor window.");
        window.WindowStartupLocation = WindowStartupLocation.Manual; window.Left = 10; window.Top = 10; window.Width = 1400; window.Height = 820; Pump(900);
        var input = new PostedInput(Pump);
        T Field<T>(string name) => (T)typeof(EditorWorkspaceWindow).GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(window)!;
        bool Open() => Field<bool>("_pagesOpen"); bool Floating() => Field<bool>("_pagesSheet"); bool Peeking() => Field<bool>("_pagesPeek");
        var tree = (PageTreeView)window.FindName("PagesTree");
        var side = (Border)window.FindName("PagesSide"); var host = (Border)window.FindName("PagesHost");
        var search = (TextBox)window.FindName("PagesSearch");
        var tabs = (TabControl)window.FindName("EditorTabs");
        Button Toggle() => (Button)tabs.Template.FindName("PagesToggle", tabs);
        var model = tree.Model!;
        ListBox List() => (ListBox)tree.FindName("List");
        var shots = 0;
        void Shot(string name)
        {
            NoteMotionNative.BringToForeground(window); Pump(450);
            NoteMotionNative.GetWindowRect(new WindowInteropHelper(window).Handle, out var r);
            NoteMotionNative.Capture(new Rect(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top), Path.Combine(_output, $"panel-{++shots:D2}-{name}-{theme.ToLowerInvariant()}.png"));
        }
        PageRow Row(string title, PageRowKind kind = PageRowKind.Page) => model.Rows.First(r => r.Kind == kind && r.Title == title);
        FrameworkElement Face(PageRow row)
        {
            var list = List(); list.ScrollIntoView(row); list.UpdateLayout();
            var item = (ListBoxItem)list.ItemContainerGenerator.ContainerFromItem(row);
            var body = (ContentPresenter)item.Template.FindName("Body", item);
            return (FrameworkElement)VisualTreeHelper.GetChild(body, 0);
        }
        Point At(PageRow row, double x = 120, double fy = .5)
        {
            var face = Face(row);
            return face.TranslatePoint(new Point(x < 0 ? face.ActualWidth + x : x, face.ActualHeight * fy), List());
        }
        string FrontTab() => tabs.SelectedItem is TabItem { ToolTip: string tip } ? tip : "";
        TabItem Tab(string title) => tabs.Items.OfType<TabItem>().First(t => t.ToolTip as string == title);
        EditorSession? Session(Guid id) => window.Sessions.FirstOrDefault(s => s.Key.Id == id);
        NoteEditorWindow? Note(Guid id) => Session(id)?.Editor as NoteEditorWindow;
        static Point Middle(FrameworkElement e) => new(e.ActualWidth / 2, e.ActualHeight / 2);
        static bool IsWithin(DependencyObject node, DependencyObject ancestor)
        {
            for (DependencyObject? n = node; n is not null; n = n is Visual ? VisualTreeHelper.GetParent(n) : LogicalTreeHelper.GetParent(n))
                if (ReferenceEquals(n, ancestor)) return true;
            return false;
        }
        bool Remembered() => AppSettingsService.Load().NoteNavigatorPinned;
        UIElement Away() => (UIElement)((Grid)Field<Grid>("_pagesSheetRoot")).Children[0];
        // A click where a person would click: on whatever window is at that point on screen.
        // A modal confirmation: a timer (running inside its loop) pictures it and answers yes.
        var answered = new HashSet<Window>();
        Func<bool> AnswerNextDialog(string shot, Action<string>? asks = null)
        {
            Window? dialog = null;
            var answer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
            var waited = 0;
            answer.Tick += (_, _) =>
            {
                waited += 100;
                dialog ??= Application.Current.Windows.OfType<Window>().FirstOrDefault(w => w.IsVisible && w is not EditorWorkspaceWindow && w != main && w.Owner is not null && w.IsActive && !answered.Contains(w));
                if (dialog is null) { if (waited > 6000) answer.Stop(); return; }
                answer.Stop(); answered.Add(dialog);
                Pump(300);
                NoteMotionNative.GetWindowRect(new WindowInteropHelper(window).Handle, out var r);
                NoteMotionNative.Capture(new Rect(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top), Path.Combine(_output, $"panel-{++shots:D2}-{shot}-{theme.ToLowerInvariant()}.png"));
                asks?.Invoke(string.Join(" ", CollectionSelectionFrame.Descendants(dialog).OfType<TextBlock>().Where(t => t.IsVisible).Select(t => t.Text)));
                // Its primary choice (Delete, Save), pressed as a person's click would press it.
                if (dialog.FindName("PrimaryButton") is Button { IsVisible: true } yes
                    && System.Windows.Automation.Peers.UIElementAutomationPeer.CreatePeerForElement(yes)?.GetPattern(System.Windows.Automation.Peers.PatternInterface.Invoke)
                        is System.Windows.Automation.Provider.IInvokeProvider press) press.Invoke();
                else dialog.Close();
            };
            answer.Start();
            return () => dialog is not null;
        }
        // A modal dialog driven step by step from inside its own loop, as a person would use it.
        Func<bool> DriveNextDialog(Action<Window> drive)
        {
            Window? dialog = null;
            var wait = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
            var waited = 0;
            wait.Tick += (_, _) =>
            {
                waited += 100;
                dialog ??= Application.Current.Windows.OfType<Window>().FirstOrDefault(w => w.IsVisible && w is not EditorWorkspaceWindow && w != main && w.Owner is not null && w.IsActive && !answered.Contains(w));
                if (dialog is null) { if (waited > 6000) wait.Stop(); return; }
                wait.Stop(); answered.Add(dialog);
                Pump(600);
                try { drive(dialog); }
                catch (Exception error) { failures.Add("dialog stopped: " + error.Message); Console.WriteLine(error); }
                finally { if (dialog.IsVisible) { Pump(400); if (dialog.IsVisible) dialog.Close(); } }
            };
            wait.Start();
            return () => dialog is not null;
        }
        void DialogShot(string name)
        {
            NoteMotionNative.GetWindowRect(new WindowInteropHelper(window).Handle, out var r);
            NoteMotionNative.Capture(new Rect(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top), Path.Combine(_output, $"panel-{++shots:D2}-{name}-{theme.ToLowerInvariant()}.png"));
        }
        // A row's menu, then one of its entries, by the pointer.
        void MenuChoose(PageRow row, string key)
        {
            input.RightClick(List(), At(row), 500);
            var menu = PresentationSource.CurrentSources.OfType<HwndSource>().Select(src => src.RootVisual).Where(v => v is not null)
                .SelectMany(v => CollectionSelectionFrame.Descendants(v!)).OfType<ContextMenu>().FirstOrDefault(m => m.IsOpen);
            var item = menu?.Items.OfType<MenuItem>().FirstOrDefault(i => i.Header as string == LocalizationService.GetString(key))
                ?? throw new InvalidOperationException("no menu entry " + key);
            input.Move(item, new Point(30, 10)); Pump(100); input.Click(item, new Point(30, 10), 300);
        }
        void ClickThrough(FrameworkElement target, UIElement topmost, int settle = 600)
        {
            var screen = target.PointToScreen(Middle(target));
            input.Click(topmost, topmost.PointFromScreen(screen), settle);
        }

        // Never stuck: a modal window left up for 10 s is a failure, and is closed.
        var modalFor = 0;
        var watchdog = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        watchdog.Tick += (_, _) =>
        {
            modalFor = System.Windows.Interop.ComponentDispatcher.IsThreadModal ? modalFor + 500 : 0;
            if (modalFor < 10000) return;
            modalFor = 0;
            foreach (var stuck in Application.Current.Windows.OfType<Window>().Where(w => w.IsVisible && w is not EditorWorkspaceWindow && w != main && w.Owner is not null).ToList())
            { failures.Add("a dialog was left open: " + stuck.Title); stuck.Close(); }
        };
        watchdog.Start();
        try
        {
            if (Runs("docked"))
            {
            Console.WriteLine("Docked:");
            Check(Open() && !Floating() && Math.Abs(side.ActualWidth - vm.PagesPanelWidth) < 1, $"a wide window keeps the pages beside the documents ({side.ActualWidth:0} wide)");
            Check(model.IsAttached, "the open tree listens to the library");
            Check(((FrameworkElement)window.FindName("NoPageState")).Visibility == Visibility.Visible, "with no document open, the stage says to choose a page");
            Shot("docked-empty");

            input.Click(List(), At(Row("Genetics")), 1800);
            Check(tabs.Items.Count == 1 && FrontTab() == "Genetics" && Open(), $"a row opens its page beside the panel (tabs {tabs.Items.Count}, front '{FrontTab()}')");
            var tabIcon = CollectionSelectionFrame.Descendants(Tab("Genetics")).OfType<AppIcon>().First();
            Check(tabIcon.Kind == AppIconKind.Notes, $"a page without an icon of its own shows the notes icon on its tab ({tabIcon.Kind})");
            vm.SetPageIcon(genetics.Id, nameof(AppIconKind.Star)); Pump(300);
            Check(tabIcon.Kind == AppIconKind.Star, $"an icon chosen in the tree shows on the page's tab ({tabIcon.Kind})");
            vm.SetPageIcon(organelles.Id, nameof(AppIconKind.Lightbulb)); Pump(200);
            Shot("docked-open");

            Console.WriteLine("New subpage:");
            input.Move(List(), At(Row("Genetics")), steps: 3); Pump(350);
            var add = CollectionSelectionFrame.Descendants((Canvas)List().Template.FindName("Over", List())).OfType<Button>()
                .FirstOrDefault(b => b.ToolTip as string == LocalizationService.GetString("NewSubpage") && b.IsVisible);
            Check(add is not null, "a hovered row offers + for a subpage");
            if (add is not null) { input.Move(add, Middle(add), steps: 2); Pump(150); input.Click(add, Middle(add), 2200); }
            var made = vm.Notes.FirstOrDefault(n => n.Document.ParentNoteId == genetics.Id && n.Document.Title != "Mendel's laws");
            var title = made is null ? null : Note(made.Document.Id)?.FindName("TitleTextBox") as TextBox;
            Check(made is not null && Session(made.Document.Id) is not null && Equals(tabs.SelectedItem, tabs.Items.OfType<TabItem>().Last()), "+ makes a subpage and opens it in front");
            Check(title is { IsKeyboardFocused: true } && title.SelectionLength == title.Text.Length && title.Text.Length > 0,
                $"its title is chosen, ready to type over (focused {title?.IsKeyboardFocused}, chosen {title?.SelectionLength}/{title?.Text.Length})");
            Check(Row("Genetics").Expanded && made is not null && model.Rows.Any(r => r.Id == made.Document.Id && r.IsCurrent), "its parent unfolds, its row is the open one");
            if (title is not null) { input.Type(title, "Linkage", 20); Pump(400); }
            Check(made is not null && model.Rows.Any(r => r.Id == made.Document.Id && r.Title == "Linkage"), "its row reads the title as it is typed, as its tab does");
            Shot("new-subpage");

            Console.WriteLine("Crumbs:");
            input.Click(List(), At(Row("Cell biology"), 24), 500);
            input.Click(List(), At(Row("Organelles"), 16 + 24), 500);
            input.Click(List(), At(Row("Mitochondria")), 2200);
            var crumbs = Note(mito.Id)?.FindName("PageBreadcrumbs") as Panel;
            var crumbIcons = crumbs is null ? [] : CollectionSelectionFrame.Descendants(crumbs).OfType<AppIcon>().Select(i => i.Kind).ToList();
            Check(crumbIcons.Contains(AppIconKind.Lightbulb), $"a parent's own icon shows in the page's crumbs (front '{FrontTab()}', editor {Note(mito.Id) is not null}, crumbs {crumbs?.Children.Count}, visible {crumbs?.IsVisible}, icons {string.Join(", ", crumbIcons)})");
            Shot("crumbs");

            Console.WriteLine("Search:");
            input.Click(search, new Point(30, search.ActualHeight / 2), 200);
            input.Type(search, "mito", 20); Pump(60);
            var during = model.Rows.Count;
            Pump(400);
            Check(model.Rows.All(r => r.IsHeader || r.Title is "Cell biology" or "Organelles" or "Mitochondria") && model.Rows.Any(r => r.Title == "Mitochondria"),
                $"typing narrows the tree to matches and their way down ({string.Join(", ", model.Rows.Select(r => r.Title))})");
            Shot("search");
            input.Key(search, Key.Escape, 300);
            Check(search.Text.Length == 0 && model.Rows.Any(r => r.Title == "Reading list") && Open(), "Escape in the search clears it first, the panel stays");
            input.Type(search, "week", 20); Pump(400);

            Console.WriteLine("Width:");
            var grip = CollectionSelectionFrame.Descendants(host).OfType<Border>().First(b => b.Cursor == Cursors.SizeWE);
            var before = side.ActualWidth;
            input.Move(grip, Middle(grip), steps: 2); Pump(250);
            var line = CollectionSelectionFrame.Descendants(host).OfType<Border>().First(b => b.Width == 2 && !b.IsHitTestVisible);
            Check(line.Opacity > .5, "the panel's edge shows a line under the pointer");
            input.Drag(grip, Middle(grip), new Point(grip.ActualWidth / 2 + 60, grip.ActualHeight / 2), steps: 10, settle: 30); Pump(500);
            Check(Math.Abs(side.ActualWidth - (before + 60)) < 2 && Math.Abs(vm.PagesPanelWidth - (before + 60)) < 2, $"dragging the edge widens the panel ({before:0} → {side.ActualWidth:0})");
            Check(Math.Abs(AppSettingsService.Load().PagesPanelWidth - (before + 60)) < 2, "the width is remembered");
            input.Drag(grip, Middle(grip), new Point(grip.ActualWidth / 2 + 400, grip.ActualHeight / 2), steps: 10, settle: 30); Pump(500);
            Check(Math.Abs(side.ActualWidth - 420) < 1, $"no wider than 420 ({side.ActualWidth:0})");
            input.Drag(grip, Middle(grip), new Point(grip.ActualWidth / 2 - 600, grip.ActualHeight / 2), steps: 10, settle: 30); Pump(500);
            Check(Math.Abs(side.ActualWidth - 220) < 1, $"no narrower than 220 ({side.ActualWidth:0})");
            Shot("narrow");
            input.Drag(grip, Middle(grip), new Point(grip.ActualWidth / 2 + 52, grip.ActualHeight / 2), steps: 10, settle: 30); Pump(500);
            input.Move(List(), new Point(120, 200), steps: 3); Pump(300);
            Check(line.Opacity < .1, "the line goes with the pointer");

            Console.WriteLine("Choosing:");
            search.Clear(); Pump(300);
            input.Modifiers = ModifierKeys.Shift; input.Click(List(), At(Row("Ideas")), 500); input.Modifiers = ModifierKeys.None;
            var bar = (FrameworkElement)window.FindName("PagesSelectionBar");
            var count = (TextBlock)window.FindName("PagesSelectionCount");
            Check(model.IsSelecting && bar.IsVisible && count.Text.Contains(model.Selected.Count.ToString()), $"Shift+click chooses a range and the bar shows its count ('{count.Text}')");
            Shot("choosing");
            var copies = vm.Notes.Count;
            Button BarButton(string key) => CollectionSelectionFrame.Descendants(bar).OfType<Button>().First(b => b.ToolTip as string == LocalizationService.GetString(key));
            var duplicate = BarButton("Duplicate");
            input.Click(duplicate, Middle(duplicate), 800);
            Check(vm.Notes.Count > copies && !model.IsSelecting && !bar.IsVisible, $"the bar's Duplicate copies the chosen pages and choosing ends ({copies} → {vm.Notes.Count})");
            var copyRows = model.Rows.Where(r => r.IsPage && r.Title.EndsWith(LocalizationService.GetString("PageCopySuffix"))).ToList();
            Check(copyRows.Count > 0, $"the copies are in the tree ({copyRows.Count})");
            if (copyRows.Count > 0)
            {
                // Exactly the copies: the menu's Select on the first, then a click on each of the rest.
                input.RightClick(List(), At(copyRows[0]), 500);
                var menu = PresentationSource.CurrentSources.OfType<HwndSource>().Select(src => src.RootVisual).Where(v => v is not null)
                    .SelectMany(v => CollectionSelectionFrame.Descendants(v!)).OfType<ContextMenu>().FirstOrDefault(m => m.IsOpen);
                var select = menu?.Items.OfType<MenuItem>().FirstOrDefault(i => i.Header as string == LocalizationService.GetString("SelectMultiple"));
                if (select is not null) { input.Move(select, new Point(30, 10)); Pump(100); input.Click(select, new Point(30, 10), 500); }
                foreach (var copy in copyRows.Skip(1)) input.Click(List(), At(copy), 250);
                var trashed = model.Selected.ToList();
                Check(trashed.Count == copyRows.Count && copyRows.All(r => model.Selected.Contains(r.Id)), $"the menu's Select, then clicks, choose exactly those pages ({trashed.Count} of {copyRows.Count})");
                var asked = AnswerNextDialog("bar-delete-dialog");
                // One of them is open with a title typed and not saved: the app asks about that too.
                if (trashed.Any(id => Session(id)?.IsDirty == true))
                    window.Dispatcher.BeginInvoke(() => AnswerNextDialog("bar-delete-unsaved"), System.Windows.Threading.DispatcherPriority.Background);
                var delete = BarButton("Delete");
                input.Click(delete, Middle(delete), 1200);
                Check(asked() && trashed.All(id => vm.FindNoteById(id) is null) && !model.IsSelecting, $"the bar's Delete asks, then trashes the chosen pages ({trashed.Count})");
            }
            input.Modifiers = ModifierKeys.Shift; input.Click(List(), At(Row("Reading list")), 500); input.Modifiers = ModifierKeys.None;
            Check(model.IsSelecting, "choosing again");

            Console.WriteLine("Away and back:");
            input.Click(Toggle(), Middle(Toggle()), 900);
            Check(!Open() && side.ActualWidth < 1 && !Remembered(), "the toggle puts the docked panel away, and that is remembered");
            Check(!model.IsSelecting, "putting it away ends choosing");
            Check(!model.IsAttached && host.Visibility != Visibility.Visible, "away, the tree stops listening");
            var rowsAway = model.Rows.Count;
            vm.CreateSubpage(reading.Id); Pump(300);
            Check(model.Rows.Count == rowsAway, "a change in the library while it is away costs the tree nothing");
            input.Click(Toggle(), Middle(Toggle()), 900);
            Check(Open() && Remembered() && model.Rows.Any(r => r.Title == "Reading list" && r.ChildCount == 1), "opened again it is up to date, and that is remembered");

            Console.WriteLine("Escape:");
            input.Modifiers = ModifierKeys.Shift; input.Click(List(), At(Row("Ideas")), 500); input.Modifiers = ModifierKeys.None;
            Keyboard.Focus(List()); input.Key(List(), Key.F2, 400);
            input.Key(List(), Key.Escape, 300);
            Check(model.IsSelecting && Open(), "Escape first gives up a rename, nothing more");
            input.Key(List(), Key.Escape, 300);
            Check(!model.IsSelecting && Open(), "then choosing");
            input.Key(List(), Key.Escape, 300);
            Check(Open() && !Floating(), "docked, Escape leaves the panel be");

            Console.WriteLine("Delete:");
            input.Key(List(), Key.Home, 200);
            tree.FocusRow(ideas.Id); Pump(300);
            var dialogShown = AnswerNextDialog("delete-dialog");
            input.Key(List(), Key.Delete, 900);
            Check(dialogShown(), "Delete asks first");
            Check(vm.FindNoteById(ideas.Id) is null && model.Rows.All(r => r.Title != "Ideas"), "confirmed, the page goes to the trash");
            Keyboard.Focus(List());
            input.Modifiers = ModifierKeys.Control; input.Key(List(), Key.Z, 800); input.Modifiers = ModifierKeys.None;
            Check(vm.FindNoteById(ideas.Id) is not null && model.Rows.Any(r => r.Title == "Ideas"), "Ctrl+Z brings it back");

            Console.WriteLine("Move:");
            {
                var biologyGroup = vm.NoteGroups.First(g => g.Name == "Biology").GroupId;
                var moveSearch = (TextBox?)null; var moveList = (ListBox?)null;
                IReadOnlyList<PageMoveDestination> Places() => moveList!.Items.OfType<PageMoveDestination>().ToList();
                var asked = DriveNextDialog(dialog =>
                {
                    moveSearch = (TextBox)dialog.FindName("SearchBox"); moveList = (ListBox)dialog.FindName("Places");
                    Check(moveSearch.IsKeyboardFocused, "the Move dialog opens with its search ready");
                    Check(Places().Count > 0 && Places()[0].IsGroup && Places().All(p => p.Parent != ideas.Id), $"it lists the places (first a group's top level), never the page itself ({Places().Count})");
                    Check(!Places().Any(p => p.IsGroup && p.Group is null), "and not where the page already is (Ungrouped's top level)");
                    DialogShot("move");
                    input.Type(moveSearch, "jour", 60); Pump(400);
                    Check(Places().Count == 2 && Places()[0].Title == "Journal" && Places()[1].Title == "November" && moveList.SelectedIndex == 0,
                        $"typing narrows it to matches, titles first: {string.Join(", ", Places().Select(p => p.FullPath))}");
                    DialogShot("move-search");
                    input.Key(moveSearch, Key.Down, 150); Check(moveList.SelectedIndex == 1, "Down reaches the next place");
                    input.Key(moveSearch, Key.Up, 150); Check(moveList.SelectedIndex == 0, "Up comes back");
                    input.Key(moveSearch, Key.Enter, 900);
                });
                MenuChoose(Row("Ideas"), "MoveTo");
                Pump(900);
                Check(asked(), "the row's menu Move to… asks where");
                Check(vm.FindNoteById(ideas.Id)?.Document.ParentNoteId == journal.Id, "Enter moves the page under the place reached");
                var ideasRow = model.Rows.FirstOrDefault(r => r.Kind == PageRowKind.Page && r.Title == "Ideas");
                Check(ideasRow is not null && ideasRow.Depth == Row("Journal").Depth + 1, "its new parent unfolds: the page shows where it went");
                Keyboard.Focus(List());
                input.Modifiers = ModifierKeys.Control; input.Key(List(), Key.Z, 800); input.Modifiers = ModifierKeys.None;
                Check(vm.FindNoteById(ideas.Id)?.Document.ParentNoteId is null, "Ctrl+Z puts it back");

                asked = DriveNextDialog(dialog =>
                {
                    moveSearch = (TextBox)dialog.FindName("SearchBox"); moveList = (ListBox)dialog.FindName("Places");
                    input.Type(moveSearch, "zzzz", 40); Pump(400);
                    Check(Places().Count == 0 && ((FrameworkElement)dialog.FindName("NothingFound")).IsVisible, "a search that finds nothing says so");
                    input.Key(moveSearch, Key.Enter, 300);
                    Check(dialog.IsVisible, "and Enter then does nothing");
                    input.Key(moveSearch, Key.Escape, 700);
                    Check(!dialog.IsVisible, "Escape closes it");
                });
                MenuChoose(Row("Ideas"), "MoveTo"); Pump(900);
                Check(asked() && vm.FindNoteById(ideas.Id)?.Document.ParentNoteId is null && vm.FindNoteById(ideas.Id)?.Document.GroupId is null, "closed, nothing moved");

                asked = DriveNextDialog(dialog =>
                {
                    moveSearch = (TextBox)dialog.FindName("SearchBox"); moveList = (ListBox)dialog.FindName("Places");
                    input.Type(moveSearch, "biology", 40); Pump(400);
                    var top = Places().FirstOrDefault(p => p.IsGroup && p.Title == "Biology");
                    Check(top is not null, "a group's top level is found by its name");
                    if (top is null) return;
                    var container = (FrameworkElement)moveList.ItemContainerGenerator.ContainerFromItem(top);
                    input.Move(container, Middle(container), steps: 3); Pump(150);
                    input.Click(container, Middle(container), 900);
                });
                MenuChoose(Row("Ideas"), "MoveTo"); Pump(900);
                var moved = vm.FindNoteById(ideas.Id)?.Document;
                Check(asked() && moved?.ParentNoteId is null && moved?.GroupId == biologyGroup, "a click on a place moves the page there (Biology's top level)");
                Keyboard.Focus(List());
                input.Modifiers = ModifierKeys.Control; input.Key(List(), Key.Z, 800); input.Modifiers = ModifierKeys.None;
                Check(vm.FindNoteById(ideas.Id)?.Document.GroupId is null, "and Ctrl+Z puts it back");
            }

            }
            else
            {
                // What the docked part leaves behind: pages with icons open, branches unfolded, the panel remembered.
                vm.SetPageIcon(genetics.Id, nameof(AppIconKind.Star)); vm.SetPageIcon(organelles.Id, nameof(AppIconKind.Lightbulb)); Pump(200);
                input.Click(List(), At(Row("Genetics")), 1500);
                input.Click(List(), At(Row("Cell biology"), 24), 500);
                input.Click(List(), At(Row("Organelles"), 16 + 24), 500);
                input.Click(List(), At(Row("Mitochondria")), 1800);
                input.Click(Toggle(), Middle(Toggle()), 900); input.Click(Toggle(), Middle(Toggle()), 900);
                Check(tabs.Items.Count == 2 && Open() && !Floating() && Remembered(), $"(two pages open beside the docked panel: tabs {tabs.Items.Count})");
            }

            if (Runs("floating"))
            {
            Console.WriteLine("Floating:");
            window.Width = 1080; Pump(900);
            Check(Open() && Floating(), "a narrow window floats the panel as a card");
            Check(Remembered(), "floating changes nothing remembered");
            Check(tree.IsKeyboardFocusWithin || Keyboard.FocusedElement is null || !Note(mito.Id)!.IsKeyboardFocusWithin, "the card has the keyboard");
            Shot("floating");
            var hide = (Button)window.FindName("PagesHide");
            input.Click(hide, Middle(hide), 900);
            Check(!Open() && Remembered(), $"the card's own Pages button puts it away and leaves the docked choice remembered (open {Open()}, remembered {Remembered()})");
            window.ShowPageNavigator(); Pump(900);
            Check(ReferenceEquals(tree.Model, model), "moving between the side and the card keeps the same tree (no rebuild)");
            Check(Open() && Floating() && List().IsVisible && host.IsVisible && model.IsAttached,
                $"shown again, the card holds the tree (open {Open()}, floating {Floating()}, list {List().IsVisible}, host {host.Visibility}/{host.IsVisible}, attached {model.IsAttached}, rows {model.Rows.Count})");
            Shot("floating-again");
            input.Click(List(), At(Row("Journal"), 120), 50);
            Pump(1800);
            Check(!Open() && FrontTab() == "Journal", $"a page chosen in the card opens and the card goes (front '{FrontTab()}')");

            window.ShowPageNavigator(); Pump(900);
            Check(Open() && Floating(), $"(shown again after a page was chosen: open {Open()}, floating {Floating()}, active {window.IsActive}, tabs {tabs.Items.Count})");
            // A tab the card does not cover (one under it is the card's to click).
            var cardFace = Field<Grid>("_pagesSheetCard")!;
            var beside = tabs.Items.OfType<TabItem>().Where(t => !ReferenceEquals(t, tabs.SelectedItem))
                .FirstOrDefault(t => !new Rect(cardFace.RenderSize).Contains(cardFace.PointFromScreen(t.PointToScreen(Middle(t)))));
            if (beside is null) Check(false, "(a tab beside the card to click)");
            else
            {
                var besideTitle = beside.ToolTip as string;
                ClickThrough(beside, Away(), 900);
                Check(!Open() && FrontTab() == besideTitle, $"a click on a tab beside the card goes to the tab and puts the card away (open {Open()}, front '{FrontTab()}', clicked '{besideTitle}')");
            }

            window.ShowPageNavigator(); Pump(900);
            Keyboard.Focus(List());
            input.Key(List(), Key.F2, 400); input.Key(List(), Key.Escape, 300);
            Check(Open(), "floating, Escape first gives up a rename");
            input.Key(List(), Key.Escape, 600);
            Check(!Open(), "then puts the card away");

            Console.WriteLine("A page's schedule, from the floating card:");
            window.ShowPageNavigator(); Pump(900);
            var scheduled = model.Rows.First(r => r.Kind == PageRowKind.Page);
            MenuChoose(scheduled, "CalendarAssignMenu"); Pump(900);
            var schedulePanel = (Scriblucent.Views.NoteSchedulePanel)window.FindName("SchedulePanel");
            var dashboardPanel = (FrameworkElement)Application.Current.Windows.OfType<MainWindow>().First().FindName("NoteSchedulePanelControl");
            Check(schedulePanel.IsVisible && !dashboardPanel.IsVisible && !Open(), $"it opens over this window, in front, the card stepping aside (shown {schedulePanel.IsVisible}, card {Open()})");
            DialogShot("schedule-from-card");
            schedulePanel.HideAnimated(); Pump(1200);
            Check(!schedulePanel.IsVisible && Open() && Floating(), $"closed, the card comes back (card {Open()}, floating {Floating()})");

            Console.WriteLine("Put away with its own button:");
            // Its icon, at the card's top left: the Pages button is under it once the card goes.
            var onIcon = new Point(20, hide.ActualHeight / 2);
            input.Move(hide, onIcon, steps: 3); Pump(150); input.Click(hide, onIcon, 700);
            Check(!Open(), "the card's own button puts it away");
            input.Move(Toggle(), Middle(Toggle()) + new Vector(1, 1), steps: 2); Pump(1000);
            Check(!Open(), $"and resting there, over the Pages button, does not bring it back (open {Open()})");

            Console.WriteLine("Another app:");
            window.ShowPageNavigator(); Pump(900);
            Check(Open() && Floating(), $"(shown: open {Open()}, floating {Floating()}, active {window.IsActive})");
            Process? other = null;
            try
            {
                // A small window of another app, on this (private) desktop only: started directly,
                // so it inherits this desktop, and used only once found here.
                other = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "winver.exe")) { UseShellExecute = false });
                var found = IntPtr.Zero;
                for (var i = 0; i < 40 && found == IntPtr.Zero; i++) { Pump(100); found = WindowOnThisDesktop(other!.Id); }
                if (found == IntPtr.Zero) Check(true, "(no other app window appeared here: skipped)");
                else
                {
                    var moved = BringOtherToFront(found); Pump(900);
                    if (!moved && window.IsActive) { Console.WriteLine("  SKIP another app could not come in front on this private desktop: not checked here"); skipped.Add("another app in front"); }
                    else Check(!Open(), $"another app in front puts the card away (window active {window.IsActive})");
                }
            }
            finally { try { other?.Kill(); } catch (InvalidOperationException) { } other?.Dispose(); }
            NoteMotionNative.BringToForeground(window); Pump(400);
            window.ShowPageNavigator(); Pump(900);
            // The pointer off the windows first: WPF's tooltip service, tracking a tooltip under a real
            // pointer, throws (Invalid window handle) when the window it measures against closes.
            input.Leave();
            var own = new Window { Width = 300, Height = 200, Left = 400, Top = 300, ShowInTaskbar = false, Owner = window, WindowStartupLocation = WindowStartupLocation.Manual };
            own.Show(); own.Activate(); Pump(700);
            Check(Open(), "a window of this app's own in front leaves it");
            own.Close(); Pump(400);
            bool Above() { for (var at = ((HwndSource)PresentationSource.FromVisual(List())).Handle; at != IntPtr.Zero; at = ProbeWindow(at, 2)) if (at == new WindowInteropHelper(window).Handle) return true; return false; }
            Check(Above(), "and once that window closes, the card is still in front of its own");
            NoteMotionNative.BringToForeground(window); Pump(200); Check(Above(), "and when its window is brought up");
            window.Width = 1400; Pump(900);
            Check(Open() && !Floating(), "widened again, it docks");

            Console.WriteLine("Put away docked, with the panel's own button:");
            var dockedIcon = new Point(20, hide.ActualHeight / 2);
            input.Move(hide, dockedIcon, steps: 3); Pump(150); input.Click(hide, dockedIcon, 900);
            input.Move(hide.IsVisible ? hide : Toggle(), hide.IsVisible ? dockedIcon + new Vector(1, 1) : Middle(Toggle()), steps: 1); Pump(1000);
            Check(!Open(), $"resting where it was clicked does not bring it back (open {Open()})");
            window.ShowPageNavigator(); Pump(900);
            Check(Open() && !Floating(), "(docked again)");

            Console.WriteLine("Peek:");
            input.Click(Toggle(), Middle(Toggle()), 900);
            Check(!Open() && !Remembered(), "(put away)");
            var focusBefore = Keyboard.FocusedElement;
            input.Move(Toggle(), Middle(Toggle()) + new Vector(1, 0), steps: 3); Pump(900);
            Check(!Open(), "resting on the Pages button does nothing: it is pressed, not rested on");
            // The strip just right of the closed panel's edge, beside the stage.
            var edgeAt = side.TranslatePoint(new Point(side.ActualWidth, 0), window).X;
            // Straight there and looked at well inside the 250 ms rest (a path through the strip, on a
            // real screen, could already have rested that long).
            // A computer busy with other probes can take longer than the rest itself over it: looked at again then.
            for (var attempt = 0; attempt < 5; attempt++)
            {
                var passing = System.Diagnostics.Stopwatch.StartNew();
                input.Move(window, new Point(edgeAt + 4, window.ActualHeight / 2)); Pump(100);
                var (early, took) = (Open(), passing.ElapsedMilliseconds);
                Console.WriteLine($"  (looked at after {took} ms: {(early ? "open" : "closed")})");
                if (early && took >= 250 && attempt < 4) { window.PagesShortcut("ctrl+\\"); window.PagesShortcut("ctrl+\\"); input.Leave(); Pump(1200); continue; }
                Check(!early, "a pointer passing the window's left edge does nothing yet"); break;
            }
            Pump(350);
            Check(Open() && Peeking() && Floating(), "resting at the window's left edge, the card peeks out");
            Pump(200);
            Check(!tree.IsKeyboardFocusWithin && ReferenceEquals(Keyboard.FocusedElement, focusBefore), $"a peek leaves the keyboard where it was (before {focusBefore?.GetType().Name}, now {Keyboard.FocusedElement?.GetType().Name})");
            Shot("peek");
            input.Move(List(), new Point(120, 120), steps: 6); Pump(300);
            Check(Open() && Peeking(), "the pointer on the card keeps it");
            // It is taken once the window is idle: later under load, so it is waited for (and timed).
            var reached = System.Diagnostics.Stopwatch.StartNew();
            while (!tree.IsKeyboardFocusWithin && reached.ElapsedMilliseconds < 1500) Pump(50);
            Check(tree.IsKeyboardFocusWithin, $"and the card takes the keyboard once the pointer is on it (keyboard on {Keyboard.FocusedElement?.GetType().Name ?? "nothing"}, {reached.ElapsedMilliseconds} ms more)");
            var stage = (FrameworkElement)window.FindName("WorkspaceGrid");
            input.Move(stage, new Point(stage.ActualWidth - 100, stage.ActualHeight / 2)); Pump(100);
            Check(Open(), "leaving, it waits a moment");
            Pump(500);
            Check(!Open() && !Remembered(), "then it goes, nothing remembered");
            input.Move(window, new Point(edgeAt + 4, window.ActualHeight / 2), steps: 6); Pump(500);
            Check(Open() && Peeking(), "(peeking again, from the edge)");
            // Over the toggle the peek's card lies, its own Pages button in the toggle's place:
            // that is what a click there meets.
            var peekCard = Field<Grid>("_pagesSheetCard")!;
            var toggleOnCard = peekCard.PointFromScreen(Toggle().PointToScreen(Middle(Toggle())));
            input.Move(peekCard, toggleOnCard, steps: 4); Pump(150);
            Check(peekCard.InputHitTest(toggleOnCard) is DependencyObject onCard && IsWithin(onCard, (Button)window.FindName("PagesHide")), "the peek's card has its Pages button where the toggle is");
            input.Click(peekCard, toggleOnCard, 900);
            Check(!Open() && !Remembered(), "pressing the peek's Pages button puts it away, at the first press");
            window.ShowPageNavigator(); Pump(900);
            Check(Open() && !Floating(), "(docked again)");

            }

            if (Runs("long"))
            {
            // A list too long to show whole: a new page, last in it, is brought into view.
            var (tall, order) = (window.Height, vm.SelectedSortOptionKey);
            vm.SelectedSortOptionKey = "manual"; window.Height = 560; Pump(900);
            var makePage = (Button)window.FindName("PagesNew");
            input.Click(makePage, Middle(makePage), 2200);
            bool InSight(Guid id) => List().ItemContainerGenerator.ContainerFromItem(model.Rows.FirstOrDefault(r => r.Kind == PageRowKind.Page && r.Id == id)) is ListBoxItem { IsVisible: true } item
                && item.TranslatePoint(new Point(0, item.ActualHeight / 2), List()).Y is var y && y > 0 && y < List().ActualHeight;
            var madeLast = model.CurrentId;
            var scroller = CollectionSelectionFrame.Descendants(List()).OfType<ScrollViewer>().First();
            Check(scroller.ScrollableHeight > 0 && madeLast is Guid last1 && InSight(last1), $"a new page at the end of a long list is scrolled into sight (list runs on {scroller.ScrollableHeight:F0}, at {scroller.VerticalOffset:F0})");
            var find = (TextBox)window.FindName("PagesSearch");
            input.Click(find, new Point(30, find.ActualHeight / 2), 200); input.Type(find, "Cell", 600); input.Key(find, Key.Escape, 900);
            Check(madeLast is Guid last2 && InSight(last2), "the search given up, the open page is in sight again");
            vm.SelectedSortOptionKey = order; window.Height = tall; Pump(900);
            }
            if (Runs("features"))
            {
            Console.WriteLine("Notion features:");
            ContextMenu? OpenMenu() => PresentationSource.CurrentSources.OfType<HwndSource>().Select(s => s.RootVisual).Where(v => v is not null)
                .SelectMany(v => CollectionSelectionFrame.Descendants(v!)).OfType<ContextMenu>().FirstOrDefault(m => m.IsOpen);
            ToolTip? OpenTip() => PresentationSource.CurrentSources.OfType<HwndSource>().Select(s => s.RootVisual).Where(v => v is not null)
                .SelectMany(v => CollectionSelectionFrame.Descendants(v!)).OfType<ToolTip>().FirstOrDefault(t => t.IsOpen);
            Button? OverButton(string tip) => CollectionSelectionFrame.Descendants((Canvas)List().Template.FindName("Over", List())).OfType<Button>()
                .FirstOrDefault(b => b.ToolTip as string == tip && b.IsVisible);
            NoteEditorWindow? Ready(Guid id)
            {
                var clock = Stopwatch.StartNew();
                while (Note(id)?.WebEditor is not { IsReady: true } && clock.ElapsedMilliseconds < 15000) Pump(25);
                return Note(id);
            }
            string Js(NoteEditorWindow page, string script) => Wait(page.WebEditor!.Core!.ExecuteScriptAsync(script));
            // Ctrl and a key in the page's text. On the real desktop, the real keyboard; on a private
            // one no key reaches a browser, so the page is given the event a key would raise.
            void PressInPage(NoteEditorWindow page, Key key, string name, string? first = null)
            {
                if (PostedInput.RealPointer)
                {
                    NoteMotionNative.BringToForeground(window); page.FocusText(); Pump(250);
                    if (first is not null) { Js(page, first); Pump(150); }
                    if (!input.RealCtrl(new WindowInteropHelper(window).Handle, key)) failures.Add($"Ctrl+{key} not pressed: the window is not in front");
                }
                else Js(page, (first is null ? "" : first + "; ") + $"window.dispatchEvent(new KeyboardEvent('keydown', {{ key: '{name}', ctrlKey: true, bubbles: true }}))");
            }

            // The page header's star.
            main.EditorWorkspace.OpenNote(vm.FindNoteById(genetics.Id)!); var geneticsPage = Ready(genetics.Id); Pump(400);
            var star = geneticsPage?.FindName("FavoriteButton") as Button;
            Check(star is { IsVisible: true } && star.ToolTip as string == "Add to favorites", $"the page header has a star to add the page to Favorites ({star?.ToolTip})");
            if (star is not null) { input.Move(star, Middle(star), steps: 2); input.Click(star, Middle(star), 700); }
            for (var waited = 0; !model.Rows.Any(r => r.Kind == PageRowKind.Favorite && r.Id == genetics.Id) && waited < 3000; waited += 100) Pump(100);
            Check(vm.FindNoteById(genetics.Id)!.Document.IsPinned && model.Rows.Any(r => r.Kind == PageRowKind.Favorite && r.Id == genetics.Id)
                && star?.ToolTip as string == "Remove from favorites", "pressed, the page is in Favorites, the tree shows it, the star offers to take it out");
            Shot("header-star");
            vm.SetFavorite(genetics.Id, false); Pump(400);
            Check(star?.ToolTip as string == "Add to favorites", "taken out elsewhere, the star follows");

            // Copy link, pasted into another page as the page's titled link.
            var kept = new KeptClipboard();
            try
            {
            input.RightClick(List(), At(Row("Genetics")), 500);
            if (OpenMenu()?.Items.OfType<MenuItem>().FirstOrDefault(i => i.Header as string == "Copy link") is { } copyItem)
            { input.Move(copyItem, new Point(30, 10)); Pump(120); input.Click(copyItem, new Point(30, 10), 400); }
            Check(Clipboard.GetText() == $"scriblucent-note://{genetics.Id}", $"Copy link puts the page's link on the clipboard ({Clipboard.GetText()})");
            Check(OpenTip()?.Content as string == "Link copied", "and says so where it was asked");
            Shot("link-copied");
            main.EditorWorkspace.OpenNote(vm.FindNoteById(mito.Id)!); var pasteInto = Ready(mito.Id); Pump(400);
            if (pasteInto is not null)
            {
                Js(pasteInto, "scriblucent.editor().commands.focus('end')"); Pump(150);
                PressInPage(pasteInto, Key.V, "v"); Pump(900);
                var json = Js(pasteInto, "JSON.stringify(scriblucent.editor().getJSON())");
                Check(json.Contains($"scriblucent-note://{genetics.Id}") && json.Contains("Genetics"), "pasted into a page, it is a link titled with the page's name");
                Shot("link-pasted");
            }
            }
            finally { kept.Dispose(); }
            if (Note(mito.Id) is { } mitoPage)
            {

                // Notion's keys, pressed in the page's text.
                PressInPage(mitoPage, Key.P, "p"); Pump(600);
                Check(Open() && search.IsKeyboardFocused, $"Ctrl+P in a page goes to the pages' search (open {Open()}, keyboard on {Keyboard.FocusedElement?.GetType().Name})");
                input.Key(search, Key.Escape, 400);
                Check(!search.IsKeyboardFocused && Open(), "Escape from the empty search goes back to the page, the panel stays");
                PressInPage(mitoPage, Key.Oem5, "\\\\"); Pump(900);
                Check(!Open(), "Ctrl+\\ in a page puts the pages away");
                PressInPage(mitoPage, Key.Oem5, "\\\\"); Pump(900);
                Check(Open(), "and brings them back");
                // The dialog is modal: seen (and closed) from a timer running inside its loop.
                var askedForLink = false;
                var lookForDialog = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
                lookForDialog.Tick += (_, _) =>
                {
                    if (Application.Current.Windows.OfType<Scriblucent.Views.InsertHyperlinkDialog>().FirstOrDefault(w => w.IsVisible) is not { } dialog) return;
                    lookForDialog.Stop(); askedForLink = true; Pump(300); Shot("link-dialog"); dialog.Close();
                };
                lookForDialog.Start();
                PressInPage(mitoPage, Key.K, "k", first: "scriblucent.editor().commands.setTextSelection({ from: 1, to: 4 })"); Pump(1500); lookForDialog.Stop();
                Check(askedForLink, $"Ctrl+K over chosen text asks for a link (nothing chosen now: {Js(mitoPage, "scriblucent.editor().state.selection.empty")}, keyboard on the search: {search.IsKeyboardFocused})");
                PressInPage(mitoPage, Key.K, "k", first: "scriblucent.editor().commands.setTextSelection(1)"); Pump(700);
                Check(Open() && search.IsKeyboardFocused, "Ctrl+K with nothing chosen goes to the pages' search");
                input.Key(search, Key.Escape, 400);
                var notesBefore = vm.Notes.Count;
                PressInPage(mitoPage, Key.N, "n"); Pump(2200);
                var madePage = vm.Notes.Count == notesBefore + 1 ? vm.Notes.OrderByDescending(n => n.Document.CreatedAt).First() : null;
                var madeTitle = madePage is null ? null : Note(madePage.Document.Id)?.FindName("TitleTextBox") as TextBox;
                Check(madePage is not null && madeTitle is { IsKeyboardFocused: true }, "Ctrl+N in a page makes a new page, its title ready to type");
            }
            else skipped.Add("the page did not load: paste and the keys inside a page");

            // The same keys outside the page's text.
            Keyboard.Focus(List());
            input.Modifiers = ModifierKeys.Control; input.Key(List(), Key.P, 500); input.Modifiers = ModifierKeys.None;
            Check(search.IsKeyboardFocused, "Ctrl+P in the window goes to the pages' search");
            input.Modifiers = ModifierKeys.Control; input.Key(search, Key.Oem5, 900); input.Modifiers = ModifierKeys.None;
            Check(!Open(), "Ctrl+\\ in the window puts the pages away");
            window.ShowPageNavigator(); Pump(900);

            // A group header's + and ⋯.
            input.Move(List(), At(Row("Biology", PageRowKind.Group)), steps: 3); Pump(350);
            var groupAdd = OverButton("New page"); var groupMore = OverButton("Group options");
            Check(groupAdd is not null && groupMore is not null, "a hovered group shows + and ⋯, as a page does");
            Shot("group-tools");
            if (groupMore is not null)
            {
                input.Move(groupMore, Middle(groupMore), steps: 2); Pump(120); input.Click(groupMore, Middle(groupMore), 500);
                var items = OpenMenu()?.Items.OfType<MenuItem>().Select(i => i.Header as string).ToList() ?? [];
                Check(items.SequenceEqual(["Group colour", "Rename Group", "Disband Group"]), $"⋯ offers the dashboard's group actions ({string.Join(", ", items)})");
                Shot("group-menu");
                if (OpenMenu() is { } groupMenu) { groupMenu.IsOpen = false; Pump(300); }
            }
            input.Move(List(), At(Row("Biology", PageRowKind.Group)), steps: 3); Pump(350);
            groupAdd = OverButton("New page");
            var notesNow = vm.Notes.Count;
            if (groupAdd is not null) { input.Move(groupAdd, Middle(groupAdd), steps: 2); Pump(120); input.Click(groupAdd, Middle(groupAdd), 2200); }
            var inGroup = vm.Notes.Count == notesNow + 1 ? vm.Notes.OrderByDescending(n => n.Document.CreatedAt).First() : null;
            Check(inGroup is { Document.GroupId: var g, Document.ParentNoteId: null } && g == biology && Session(inGroup.Document.Id) is not null,
                "a group's + makes a page in that group and opens it");
            Check(inGroup is not null && (Note(inGroup.Document.Id)?.FindName("TitleTextBox") as TextBox) is { IsKeyboardFocused: true }, "its title ready to type");

            // Its menu's actions, each chosen and taken back as a person would.
            MenuItem? Offered(string header) => PresentationSource.CurrentSources.OfType<HwndSource>().Select(s => s.RootVisual).Where(v => v is not null)
                .SelectMany(v => CollectionSelectionFrame.Descendants(v!)).OfType<MenuItem>().FirstOrDefault(i => i.IsVisible && i.Header as string == header);
            void ChooseGroup(string group, string header)
            {
                input.RightClick(List(), At(Row(group, PageRowKind.Group)), 500);
                if (Offered(header) is not { } item) { Check(false, $"a right click on {group} offers {header} (mouse held by {Mouse.Captured?.GetType().Name ?? "nothing"}, over {Mouse.DirectlyOver?.GetType().Name ?? "nothing"}, menu {OpenMenu() is not null}, window enabled {window.IsEnabled}, active {window.IsActive}, modal {ComponentDispatcher.IsThreadModal}, row at {At(Row(group, PageRowKind.Group))} in {List().RenderSize})"); return; }
                input.Move(item, new Point(30, 10)); Pump(120); input.Click(item, new Point(30, 10), 900);
            }
            NoteGroupViewModel? Group(Guid id) => vm.NoteGroups.FirstOrDefault(g => g.GroupId == id);
            void Undo() { Keyboard.Focus(List()); input.Modifiers = ModifierKeys.Control; input.Key(List(), Key.Z, 800); input.Modifiers = ModifierKeys.None; }
            var oldColor = Group(biology)?.BackgroundColor;
            ChooseGroup("Biology", "Group colour");
            if (Offered("Mint") is { } mint) { input.Move(mint, new Point(20, 10), steps: 2); Pump(120); input.Click(mint, new Point(20, 10), 700); }
            Check(Group(biology)?.BackgroundColor is { } color && color != oldColor && color.EndsWith("ECFDF3", StringComparison.OrdinalIgnoreCase), $"Group colour sets the colour chosen ({oldColor} to {Group(biology)?.BackgroundColor})");
            var groupAsked = DriveNextDialog(dialog =>
            {
                var box = (TextBox)dialog.FindName("InputBox"); box.SelectAll(); Keyboard.Focus(box); input.Type(box, "Life", 200);
                var ok = (Button)dialog.FindName("ConfirmButton"); input.Click(ok, Middle(ok), 500);
            });
            ChooseGroup("Biology", "Rename Group"); Pump(500);
            Check(groupAsked() && Group(biology)?.Name == "Life" && model.Rows.Any(r => r.Kind == PageRowKind.Group && r.Title == "Life"), $"Rename Group names it, the tree's header too ({Group(biology)?.Name})");
            groupAsked = DriveNextDialog(dialog => { if (dialog.FindName("NoButton") is Button keep) input.Click(keep, Middle(keep), 500); });
            ChooseGroup("Exam prep", "Disband Group"); Pump(500);
            Check(groupAsked() && Group(exams) is null && vm.FindNoteById(plan.Id)?.Document.GroupId is null, "Disband Group, keeping its pages, leaves them ungrouped");
            Undo();
            Check(Group(exams)?.Name == "Exam prep" && vm.FindNoteById(plan.Id)?.Document.GroupId == exams, "Ctrl+Z brings the group back with its pages");

            // Trash, from the panel.
            void Lose() { input.RightClick(List(), At(Row("Journal")), 500); AnswerNextDialog("trash-confirm"); if (Offered("Delete") is { } item) { input.Move(item, new Point(30, 10)); Pump(120); input.Click(item, new Point(30, 10), 1200); } }
            Lose();
            Check(vm.FindNoteById(journal.Id) is null, "(a page with a subpage deleted from its menu)");
            var trashRow = (Button)window.FindName("PagesTrash");
            input.Click(trashRow, Middle(trashRow), 1200);
            var trashPanel = (Scriblucent.Views.TrashPanel)window.FindName("PagesTrashPanel");
            Check(trashPanel.IsVisible && ((RadioButton)trashPanel.FindName("FilterNotesRadio")).IsChecked == true, "the panel's Trash opens the trash over the window, showing pages");
            Shot("trash");
            Button? InTrash(string title, string action)
            {
                var found = (ListBox)trashPanel.FindName("TrashedItemsListBox");
                return CollectionSelectionFrame.Descendants(found).OfType<ListBoxItem>().Where(i => i.DataContext is TrashItemViewModel entry && entry.Title == title)
                    .SelectMany(i => CollectionSelectionFrame.Descendants(i)).OfType<Button>().FirstOrDefault(b => b.IsVisible && b.Content as string == LocalizationService.GetString(action));
            }
            var trashSearch = (TextBox)trashPanel.FindName("TrashSearchBox");
            input.Click(trashSearch, new Point(40, trashSearch.ActualHeight / 2), 200); input.Type(trashSearch, "Journal", 700);
            var listedInTrash = ((ListBox)trashPanel.FindName("TrashedItemsListBox")).Items.OfType<TrashItemViewModel>().First(i => i.Title == "Journal");
            Check(listedInTrash.Subpages == 1 && listedInTrash.SubpagesDisplay == "+1 subpage", $"the trash says the page has its subpage with it ('{listedInTrash.SubpagesDisplay}', '{listedInTrash.WhereDisplay}')");
            if (InTrash("Journal", "TrashRestore") is { } restore) input.Click(restore, Middle(restore), 2500);
            Check(vm.FindNoteById(journal.Id) is not null && vm.Notes.Any(n => n.Document.Title == "November" && n.Document.ParentNoteId == journal.Id), "Restore brings the page back with its subpage in place");
            Check(!trashPanel.IsVisible && window.Sessions.Any(s => s.Key.Id == journal.Id) && model.CurrentId == journal.Id && Open(), $"the trash closes and the page is opened, shown in the tree (trash {trashPanel.IsVisible}, current {model.CurrentId == journal.Id})");
            Undo();
            Check(vm.FindNoteById(journal.Id) is null && vm.TrashedNotes.Any(n => n.Document.Title == "November"), "Ctrl+Z puts it back in the trash, its subpage too");
            input.Modifiers = ModifierKeys.Control | ModifierKeys.Shift; Keyboard.Focus(List()); input.Key(List(), Key.Z, 1000); input.Modifiers = ModifierKeys.None;
            Check(vm.FindNoteById(journal.Id) is not null, "Ctrl+Shift+Z takes it out again");

            // Carried onto Trash.
            Point OnTrash() => List().PointFromScreen(trashRow.PointToScreen(Middle(trashRow)));
            AnswerNextDialog("drop-trash-confirm", question => Check(question.Contains("2"), $"a page dropped on Trash asks first, as Delete does ('{question}')"));
            input.Drag(List(), At(Row("Journal")), OnTrash(), steps: 14, settle: 30, beforeRelease: () => { Pump(300); Shot("drag-to-trash"); }); Pump(1500);
            Check(vm.FindNoteById(journal.Id) is null && vm.TrashedNotes.Any(n => n.Document.Title == "November"), "and goes to the trash with its subpage");
            Undo();
            Check(vm.FindNoteById(journal.Id) is not null, "Ctrl+Z brings it back");
            input.Drag(List(), At(Row("Journal")), new Point(OnTrash().X, OnTrash().Y + 60), steps: 14, settle: 30); Pump(700);
            Check(vm.FindNoteById(journal.Id) is not null, "let go past Trash, it stays in the library");
            input.Click(trashRow, Middle(trashRow), 1200); input.Click(trashSearch, new Point(40, trashSearch.ActualHeight / 2), 200); input.Type(trashSearch, "Jou", 700);
            input.Key(trashSearch, Key.Escape, 400);
            Check(trashPanel.IsVisible && trashSearch.Text.Length == 0, "Escape clears the trash's search first");
            input.Key(trashSearch, Key.Escape, 900);
            Check(!trashPanel.IsVisible && window.IsVisible && Open(), "then closes the trash, the pages still there");
            Check(model.Rows.Any(r => r.Kind == PageRowKind.Page && r.Id == journal.Id), "and the restored page is in the tree");
            Lose(); input.Click(trashRow, Middle(trashRow), 1200);
            input.Click(trashSearch, new Point(40, trashSearch.ActualHeight / 2), 200); input.Type(trashSearch, "Journal", 700);
            AnswerNextDialog("purge-confirm", question => Check(question.Contains("(2 pages)"), $"Delete permanently asks once, saying how many pages go ('{question}')"));
            if (InTrash("Journal", "TrashDeletePermanently") is { } purge) input.Click(purge, Middle(purge), 1500);
            if (vm.TrashedNotes.Any(n => n.Document.Id == journal.Id)) { Pump(1500); }
            Check(vm.TrashedNotes.All(n => n.Document.Id != journal.Id && n.Document.Title != "November") && vm.FindNoteById(journal.Id) is null, "Delete permanently, confirmed, removes the page and its subpage for good");
            input.Key(trashSearch, Key.Escape, 400); input.Key(trashSearch, Key.Escape, 900);

            Console.WriteLine("No documents:");
            foreach (var key in window.Sessions.Select(s => s.Key).ToList()) { AnswerNextDialog("unsaved"); window.CloseDocument(key); Pump(200); }
            Pump(900);
            Check(window.IsVisible && tabs.Items.Count == 0 && ((FrameworkElement)window.FindName("NoPageState")).IsVisible, "closing every tab keeps the window for its pages");
            Check(model.CurrentId is null && !model.Rows.Any(r => r.IsCurrent), "with no page open, no row shows as open");
            window.Width = 1080; Pump(900);
            Check(Open() && Floating(), "(narrow: the card floats)");
            var stageEmpty = (FrameworkElement)window.FindName("WorkspaceGrid");
            var awayLayer = Away();
            input.Click(awayLayer, awayLayer.PointFromScreen(stageEmpty.PointToScreen(new Point(stageEmpty.ActualWidth - 120, stageEmpty.ActualHeight / 2))), 700);
            Check(Open() && window.IsVisible, "with no documents, a click beside the card leaves it (it is all the window holds)");
            Shot("no-documents-floating");
            var floatingTrash = (Button)window.FindName("PagesTrash");
            input.Click(floatingTrash, Middle(floatingTrash), 1300);
            Check(window.IsVisible && trashPanel.IsVisible && !Open(), $"with no documents, the floating card's Trash opens over the window, which stays (window {window.IsVisible}, trash {trashPanel.IsVisible}, pages {Open()})");
            Shot("no-documents-trash");
            input.Key(trashPanel, Key.Escape, 1300);
            Check(window.IsVisible && !trashPanel.IsVisible && Open() && Floating(), "the trash closed, the floating pages are back");
            var newPage = (Button)window.FindName("PagesNew");
            input.Click(newPage, Middle(newPage), 2200);
            var fresh = window.Sessions.FirstOrDefault();
            var freshTitle = (fresh?.Editor as NoteEditorWindow)?.FindName("TitleTextBox") as TextBox;
            Check(window.IsVisible && tabs.Items.Count == 1 && !Open(), $"the panel's New page opens a page in this window and the card goes (tabs {tabs.Items.Count}, open {Open()})");
            Check(freshTitle is { IsKeyboardFocused: true } && freshTitle.SelectionLength == freshTitle.Text.Length, "its title is ready to type over");
            window.Width = 1400; Pump(900);
            window.ShowPageNavigator(); Pump(900);
            foreach (var key in window.Sessions.Select(s => s.Key).ToList()) { AnswerNextDialog("unsaved"); window.CloseDocument(key); Pump(200); }
            Pump(700);
            Check(window.IsVisible && tabs.Items.Count == 0, "(no documents again, pages open)");
            input.Click(Toggle(), Middle(Toggle()), 900);
            Check(!window.IsVisible, "putting the pages away then closes the window");
            Pump(500);
            var listeners = (System.ComponentModel.PropertyChangedEventHandler?)typeof(ViewModelBase).GetField("PropertyChanged", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(vm);
            Check(listeners?.GetInvocationList().All(l => !ReferenceEquals(l.Target, trashPanel)) ?? true, "the closed window's trash no longer listens to the library");
            // The window's own close button, with no documents and the card floating.
            input.Leave(); main.EditorWorkspace.ShowPageNavigator(); Pump(1500);
            var last = main.EditorWorkspace.Window!; last.Width = 1080; Pump(900);
            var floats = (bool)typeof(EditorWorkspaceWindow).GetField("_pagesSheet", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(last)!;
            Exception? closing = null; try { last.Close(); Pump(600); } catch (Exception error) { closing = error; }
            Check(floats && closing is null && !last.IsVisible, $"closed itself with its pages floating and no documents, the window goes without a fault (floating {floats}, {closing?.Message ?? "no error"})");
            }
        }
        catch (Exception error) { failures.Add("stopped: " + error.Message); Console.WriteLine(error); }
        finally
        {
            Console.WriteLine(failures.Count == 0 ? "All panel scenarios pass." : $"{failures.Count} failed:\n  " + string.Join("\n  ", failures));
            if (skipped.Count > 0) Console.WriteLine("Not checked here: " + string.Join(", ", skipped));
            Console.Out.Flush();
            // Whatever the window asks as it closes (unsaved changes), it is told to go on.
            if (window.IsVisible) { AnswerNextDialog("closing"); window.Close(); Pump(500); }
            watchdog.Stop();
        }
        if (failures.Count > 0) throw new Exception($"{failures.Count} page panel scenarios failed.");
    }

    /// <summary>What people had copied, put back when a check that copies is done: a private
    /// desktop has its own windows but shares the one clipboard. One probe at a time holds it, the
    /// others wait their turn, so probes that copy can run side by side.</summary>
    private sealed class KeptClipboard : IDisposable
    {
        private readonly DataObject _kept = new(); private readonly bool _any;
        private readonly System.Threading.Mutex _turn = new(false, @"Local\Scriblucent.MotionAudit.Clipboard");
        public KeptClipboard()
        {
            try { if (!_turn.WaitOne(TimeSpan.FromSeconds(60))) throw new TimeoutException("Another probe kept the clipboard for a minute."); }
            catch (System.Threading.AbandonedMutexException) { } // Its holder was stopped: the turn is this one's.
            try
            {
                if (Clipboard.GetDataObject() is not { } now) return;
                foreach (var format in new[] { DataFormats.UnicodeText, DataFormats.Html, DataFormats.Rtf, DataFormats.FileDrop, DataFormats.Bitmap })
                    if (now.GetDataPresent(format) && now.GetData(format) is { } data) { _kept.SetData(format, data); _any = true; }
            }
            catch (COMException) { }
        }
        public void Dispose()
        {
            try { if (_any) Clipboard.SetDataObject(_kept, copy: true); else Clipboard.Clear(); }
            catch (COMException) { }
            finally { _turn.ReleaseMutex(); _turn.Dispose(); }
        }
    }

    [DllImport("user32.dll")] private static extern IntPtr GetThreadDesktop(uint thread);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] private static extern bool EnumDesktopWindows(IntPtr desktop, EnumWindowsProc callback, IntPtr data);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
    private delegate bool EnumWindowsProc(IntPtr window, IntPtr data);
    [StructLayout(LayoutKind.Sequential)] private struct NativePt { public int X, Y; }
    [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(NativePt point);
    [DllImport("user32.dll")] private static extern bool AttachThreadInput(uint attach, uint to, bool join);
    [DllImport("user32.dll")] private static extern bool BringWindowToTop(IntPtr window);

    /// <summary>Another app's window brought in front as a person's click on it would: the
    /// foreground lock is lifted by sharing input with the window in front for the moment.</summary>
    private static bool BringOtherToFront(IntPtr other)
    {
        var front = GetWindowThreadProcessId(GetForegroundWindow(), out _);
        var current = GetCurrentThreadId();
        AttachThreadInput(current, front, true);
        try { BringWindowToTop(other); SetForegroundWindow(other); }
        finally { AttachThreadInput(current, front, false); }
        return GetForegroundWindow() == other;
    }

    /// <summary>A visible top-level window of that process on this thread's desktop, if any.</summary>
    private static IntPtr WindowOnThisDesktop(int processId)
    {
        var found = IntPtr.Zero;
        EnumDesktopWindows(GetThreadDesktop(GetCurrentThreadId()), (w, _) =>
        {
            GetWindowThreadProcessId(w, out var pid);
            if (pid == processId && IsWindowVisible(w)) { found = w; return false; }
            return true;
        }, IntPtr.Zero);
        return found;
    }
}
