using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Scriblucent;
using Scriblucent.Animations;
using Scriblucent.Behaviors;
using Scriblucent.Controls;
using Scriblucent.Controls.PageTree;
using Scriblucent.Localization;
using Scriblucent.Models;
using Scriblucent.Services;
using Scriblucent.ViewModels;

internal static partial class Program
{
    /// <summary>
    /// The dashboard and the page tree as one tool: the same page, asked the same thing in either,
    /// does the same. The same menu (names, order, groups), the same clicks (Ctrl and middle open
    /// behind, Shift picks a range), the same keys, one meaning for a drop onto a page, one undo
    /// for both, one name for favourites. Posted input where Windows lets it be posted; the
    /// dashboard's drag is the system's own loop, so its drop is raised as the probe of manual
    /// order raises it. `--dark` for the dark theme.
    /// </summary>
    private static void ProbeConsistency()
    {
        var theme = Environment.GetCommandLineArgs().Contains("--dark") ? "Dark" : "Light";
        var store = Path.Combine(_output, "consistency-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(store);
        var biology = Guid.NewGuid();
        var notes = new List<NoteDocument>();
        NoteDocument Page(string title, NoteDocument? parent = null, Guid? group = null)
        {
            var note = new NoteDocument { Title = title, ParentNoteId = parent?.Id, GroupId = parent?.GroupId ?? group, Content = "<p>A few lines.</p>" };
            notes.Add(note); return note;
        }
        var cell = Page("Cell biology", group: biology); Page("Organelles", cell);
        var genetics = Page("Genetics", group: biology);
        var reading = Page("Reading list"); var journal = Page("Journal"); Page("November", journal); var ideas = Page("Ideas");
        File.WriteAllText(Path.Combine(store, "notes.json"), JsonSerializer.Serialize(new NotesStoreData
        {
            Notes = notes,
            Groups = [new NoteGroupData { GroupId = biology, Name = "Biology", NameVersion = 1, SortOrder = 0, BackgroundColor = "#FF4F8A6B" }]
        }));
        var settings = new AppSettings { Theme = theme, LastView = "Notes", EnableAutoSave = false, EnableAiFeatures = false, EnableSpellCheck = false, NoteNavigatorPinned = true };
        AppSettingsService.SettingsDirectoryOverride = store;
        typeof(AppSettingsService).GetField("_cachedSettings", BindingFlags.NonPublic | BindingFlags.Static)!.SetValue(null, settings);
        ThemeManager.SetTheme(theme); LoadNativeControlResources(theme); LocalizationService.SetCulture("en"); MotionPolicy.Configure(MotionPreference.Full, false);
        var main = new MainWindow(settings) { Width = 900, Height = 760, Left = 980, Top = 20, WindowStartupLocation = WindowStartupLocation.Manual };
        _app.MainWindow = main;
        var vm = (MainViewModel)main.DataContext; vm.PersistenceDirectoryOverride = store;
        var failures = new List<string>();
        void Check(bool ok, string what) { Console.WriteLine((ok ? "  ok   " : "  FAIL ") + what); if (!ok) failures.Add(what); }
        string L(string key) => LocalizationService.GetString(key);

        main.Show();
        var loading = (FrameworkElement)main.FindName("DashboardLoadingLayer");
        WaitLoading(() => vm.IsActiveDashboardReady && loading.Visibility == Visibility.Collapsed, 30000); Pump(800);
        vm.SelectedSortOptionKey = "title-asc"; Pump(400);

        // The editor beside it, its pages panel docked, one page open.
        main.OpenNoteEditor(vm.FindNoteById(cell.Id)!); Pump(1500);
        var window = main.EditorWorkspace.Window ?? throw new Exception("No editor window.");
        window.WindowStartupLocation = WindowStartupLocation.Manual; window.Left = 10; window.Top = 10; window.Width = 1300; window.Height = 800; Pump(600);
        window.ShowPageNavigator(); Pump(1000);
        var input = new PostedInput(Pump);
        var tree = (PageTreeView)window.FindName("PagesTree");
        var model = tree.Model!;
        var tabs = (TabControl)window.FindName("EditorTabs");
        ListBox List() => (ListBox)tree.FindName("List");
        int Tabs() => window.Sessions.Count;
        string FrontTab() => tabs.SelectedItem is TabItem { ToolTip: string tip } ? tip : "";
        bool HasTab(Guid id) => window.Sessions.Any(s => s.Key.Id == id);

        // ---- Finding things -------------------------------------------------------------------
        FrameworkElement Dashboard() => (FrameworkElement)main.FindName(vm.ActiveDashboard + "DashboardView");
        CollectionSelectionFrame? CardOf(Guid id)
        {
            Dashboard().UpdateLayout();
            return ControlTree(Dashboard()).OfType<CollectionSelectionFrame>().FirstOrDefault(f => f.IsVisible && f.ItemId == id);
        }
        // A card in reach, as a person scrolls to it before pointing at it.
        CollectionSelectionFrame Card(Guid id)
        {
            var card = CardOf(id) ?? throw new Exception($"No card on the dashboard for {vm.FindNoteById(id)?.Document.Title ?? id.ToString()}.");
            var top = card.TranslatePoint(new Point(), main).Y;
            if (top < 60 || top + card.ActualHeight > main.ActualHeight - 40) { card.BringIntoView(); Pump(700); card = CardOf(id) ?? card; }
            return card;
        }
        static Point Middle(FrameworkElement e) => new(e.ActualWidth / 2, e.ActualHeight / 2);
        PageRow Row(string title, PageRowKind kind = PageRowKind.Page) => model.Rows.First(r => r.Kind == kind && r.Title == title);
        Point At(PageRow row, double x = 120)
        {
            var list = List(); list.ScrollIntoView(row); list.UpdateLayout();
            var item = (ListBoxItem)list.ItemContainerGenerator.ContainerFromItem(row);
            return item.TranslatePoint(new Point(x, item.ActualHeight / 2), list);
        }
        ContextMenu? OpenMenu() => PresentationSource.CurrentSources.OfType<HwndSource>().Select(s => s.RootVisual).Where(v => v is not null)
            .SelectMany(v => CollectionSelectionFrame.Descendants(v!)).OfType<ContextMenu>().FirstOrDefault(m => m.IsOpen);
        // The menu as a person reads it: its items, "|" between groups (the reorder actions the
        // dashboard's lists add are their own, apart from the page's).
        var reorderTag = typeof(ItemReorderBehavior).GetField("MenuTag", BindingFlags.NonPublic | BindingFlags.Static)?.GetValue(null);
        string Read(ContextMenu? menu)
        {
            if (menu is null) return "(no menu)";
            var parts = new List<string>();
            foreach (var entry in menu.Items.OfType<FrameworkElement>())
            {
                if (entry.Visibility != Visibility.Visible || (reorderTag is not null && ReferenceEquals(entry.Tag, reorderTag))) continue;
                var part = entry is Separator ? "|" : (entry as MenuItem)?.Header as string ?? "?";
                if (part == "|" && (parts.Count == 0 || parts[^1] == "|")) continue;
                parts.Add(part);
            }
            if (parts.Count > 0 && parts[^1] == "|") parts.RemoveAt(parts.Count - 1);
            return string.Join(", ", parts);
        }
        void CloseMenu() { if (OpenMenu() is { } open) { open.IsOpen = false; Pump(300); } }
        string Expected(bool dashboard, bool grouped) => string.Join(", ", new[]
        {
            L("Open"), L("OpenInNewTab"), L("NewSubpage"), "|",
            L("AddToFavorites"), L("PageIconMenu"), L("RenameApply"), L("MoveTo"), grouped ? L("RemoveFromGroup") : null, L("Duplicate"), "|",
            L("ExportWithSubpages"), L("Info"), L("CalendarAssignMenu"), dashboard ? L("ReplaceFromFile") : null, "|",
            L("SelectMultiple"), "|", L("Delete")
        }.Where(part => part is not null));

        // A modal dialog: a timer running inside its loop notes it and answers (primary or close).
        var answered = new HashSet<Window>();
        Func<bool> AnswerNextDialog(bool primary)
        {
            Window? dialog = null;
            var answer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
            var waited = 0;
            answer.Tick += (_, _) =>
            {
                waited += 100;
                dialog ??= Application.Current.Windows.OfType<Window>().FirstOrDefault(w => w.IsVisible && w != window && w != main && w.Owner is not null && !answered.Contains(w));
                if (dialog is null) { if (waited > 4000) answer.Stop(); return; }
                answer.Stop(); answered.Add(dialog);
                Pump(300);
                if (primary && dialog.FindName("PrimaryButton") is Button { IsVisible: true } yes
                    && System.Windows.Automation.Peers.UIElementAutomationPeer.CreatePeerForElement(yes)?.GetPattern(System.Windows.Automation.Peers.PatternInterface.Invoke)
                        is System.Windows.Automation.Provider.IInvokeProvider press) press.Invoke();
                else dialog.Close();
            };
            answer.Start();
            return () => dialog is not null;
        }

        try
        {
            Console.WriteLine("One menu:");
            input.RightClick(Card(reading.Id), Middle(Card(reading.Id)), 500);
            var cardMenu = Read(OpenMenu()); CloseMenu();
            Check(cardMenu == Expected(dashboard: true, grouped: false), $"a card's menu is the page menu ({cardMenu})");
            input.RightClick(List(), At(Row("Reading list")), 500);
            var rowMenu = Read(OpenMenu()); CloseMenu();
            Check(rowMenu == Expected(dashboard: false, grouped: false), $"a row's menu is the same page menu ({rowMenu})");
            input.RightClick(Card(genetics.Id), Middle(Card(genetics.Id)), 500);
            var groupedCard = Read(OpenMenu()); CloseMenu();
            input.RightClick(List(), At(Row("Genetics")), 500);
            var groupedRow = Read(OpenMenu()); CloseMenu();
            Check(groupedCard == Expected(true, true) && groupedRow == Expected(false, true), $"a grouped page offers Remove from group in both ({groupedCard} / {groupedRow})");

            Console.WriteLine("One name:");
            var words = new[] { L("Pin"), L("Unpin"), L("MassSelectPinSelected"), L("MassSelectUnpinSelected"), L("InfoLabelPinned") };
            Check(words.All(w => !w.Contains("pin", StringComparison.OrdinalIgnoreCase)), "favourites are called favourites everywhere (" + string.Join(" / ", words) + ")");

            Console.WriteLine("Clicks on the dashboard:");
            var before = Tabs(); var front = FrontTab();
            input.Modifiers = ModifierKeys.Control;
            input.Click(Card(reading.Id), Middle(Card(reading.Id)), 1500);
            input.Modifiers = ModifierKeys.None;
            Check(HasTab(reading.Id) && Tabs() == before + 1 && FrontTab() == front && !vm.DashboardSelection.IsActive,
                $"Ctrl+click on a card opens it behind (tabs {before}→{Tabs()}, front '{FrontTab()}', selecting {vm.DashboardSelection.IsActive})");
            if (vm.DashboardSelection.IsActive) { vm.DashboardSelection.End(); Pump(400); }
            before = Tabs();
            input.MiddleClick(Card(ideas.Id), Middle(Card(ideas.Id)), 1500);
            Check(HasTab(ideas.Id) && Tabs() == before + 1 && FrontTab() == front, $"a middle click on a card opens it behind (tabs {before}→{Tabs()}, front '{FrontTab()}')");
            input.Modifiers = ModifierKeys.Shift;
            input.Click(Card(ideas.Id), Middle(Card(ideas.Id)), 500);
            input.Click(Card(reading.Id), Middle(Card(reading.Id)), 500);
            input.Modifiers = ModifierKeys.None;
            var range = new[] { ideas.Id, journal.Id, reading.Id }.Where(vm.DashboardSelection.Contains).Count();
            Check(vm.DashboardSelection.IsActive && vm.DashboardSelection.Count == 3 && range == 3, $"Shift+click picks a range of cards ({vm.DashboardSelection.Count} chosen)");
            before = Tabs();
            input.Modifiers = ModifierKeys.Control;
            input.Click(Card(journal.Id), Middle(Card(journal.Id)), 600);
            input.Modifiers = ModifierKeys.None;
            Check(!vm.DashboardSelection.Contains(journal.Id) && Tabs() == before, "choosing, Ctrl+click toggles a card, as a click does");
            input.Key(Card(ideas.Id), Key.Escape, 500);
            if (vm.DashboardSelection.IsActive) { vm.DashboardSelection.End(); Pump(400); }

            Console.WriteLine("Keys on the dashboard:");
            Card(genetics.Id).Focus(); Pump(200);
            input.Key(Card(genetics.Id), Key.Enter, 1500);
            Check(FrontTab() == "Genetics", $"Enter on a card opens it (front '{FrontTab()}')");
            front = FrontTab(); before = Tabs();
            Card(journal.Id).Focus(); Pump(200);
            input.Modifiers = ModifierKeys.Control; input.Key(Card(journal.Id), Key.Enter, 1500); input.Modifiers = ModifierKeys.None;
            Check(HasTab(journal.Id) && FrontTab() == front, $"Ctrl+Enter on a card opens it behind (front '{FrontTab()}')");
            Card(ideas.Id).Focus(); Pump(200);
            var renameAsked = AnswerNextDialog(primary: false);
            input.Key(Card(ideas.Id), Key.F2, 1200);
            Check(renameAsked(), "F2 on a card renames it");
            Card(ideas.Id).Focus(); Pump(200);
            var trashAsked = AnswerNextDialog(primary: true);
            input.Key(Card(ideas.Id), Key.Delete, 1500);
            Check(trashAsked() && vm.FindNoteById(ideas.Id) is null && model.Rows.All(r => r.Title != "Ideas"), "Delete on a card asks, then trashes the page (the tree follows)");

            Console.WriteLine("One undo:");
            var trashed = vm.FindNoteById(ideas.Id) is null;
            if (!trashed) { vm.TrashPageBranch(ideas.Id); Pump(600); }
            Keyboard.Focus(List()); Pump(200);
            input.Modifiers = ModifierKeys.Control; input.Key(List(), Key.Z, 1200); input.Modifiers = ModifierKeys.None;
            Check(vm.FindNoteById(ideas.Id) is not null && CardOf(ideas.Id) is not null, "Ctrl+Z in the tree brings back a page trashed on the dashboard");
            input.RightClick(List(), At(Row("Reading list")), 500);
            if (OpenMenu()?.Items.OfType<MenuItem>().FirstOrDefault(i => i.Header as string == L("AddToFavorites")) is { } favorite)
            { input.Move(favorite, new Point(30, 10)); Pump(120); input.Click(favorite, new Point(30, 10), 600); }
            CloseMenu();
            var favored = vm.FindNoteById(reading.Id)!.Document.IsPinned;
            Card(genetics.Id).Focus(); Pump(200);
            input.Modifiers = ModifierKeys.Control; input.Key(Card(genetics.Id), Key.Z, 1200); input.Modifiers = ModifierKeys.None;
            Check(favored && !vm.FindNoteById(reading.Id)!.Document.IsPinned, "Ctrl+Z on the dashboard takes back a favourite made in the tree");

            Console.WriteLine("One meaning for a drop:");
            var readingCard = vm.FindNoteById(reading.Id)!; var journalCard = vm.FindNoteById(journal.Id)!;
            var grid = ControlTree(Dashboard()).OfType<ItemsControl>().First(l => ItemReorderBehavior.GetKind(l) == ItemReorderKind.DashboardItems && l.Items.Contains(journalCard));
            grid.UpdateLayout();
            var target = (FrameworkElement)grid.ItemContainerGenerator.ContainerFromItem(journalCard);
            var bounds = target.TransformToAncestor(grid).TransformBounds(new Rect(target.RenderSize));
            var centre = new Point(bounds.Left + bounds.Width / 2, bounds.Top + bounds.Height / 2);
            var data = ReorderData(grid, [readingCard]);
            ReorderEvent(grid, target, data, centre, DragDrop.PreviewDragOverEvent);
            var drop = ReorderEvent(grid, target, data, centre, DragDrop.PreviewDropEvent);
            if (!drop.Handled) ReorderEvent(grid, target, data, centre, DragDrop.DropEvent);
            Pump(800);
            var nested = vm.FindNoteById(reading.Id)?.Document;
            var dropped = nested?.ParentNoteId == journal.Id;
            Check(nested?.ParentNoteId == journal.Id && CardOf(reading.Id) is null && model.Rows.Any(r => r.Title == "Reading list" && r.ParentId == journal.Id),
                $"a card dropped on a card's middle becomes its subpage, as in the tree (parent {(nested?.ParentNoteId == journal.Id ? "Journal" : nested?.ParentNoteId?.ToString() ?? "none")}, group {nested?.GroupId?.ToString() ?? "none"})");
            Keyboard.Focus(List()); Pump(200);
            input.Modifiers = ModifierKeys.Control; input.Key(List(), Key.Z, 1200); input.Modifiers = ModifierKeys.None;
            Check(dropped && vm.FindNoteById(reading.Id)?.Document.ParentNoteId is null && CardOf(reading.Id) is not null, "Ctrl+Z in the tree takes back a drop made on the dashboard");
        }
        catch (Exception error) { failures.Add("stopped: " + error.Message); Console.WriteLine(error); }
        finally
        {
            Console.WriteLine(failures.Count == 0 ? "All consistency checks pass." : $"{failures.Count} differ:\n  " + string.Join("\n  ", failures));
            window.Close(); main.Close();
        }
        if (failures.Count > 0) throw new Exception($"{failures.Count} consistency checks differ.");
    }
}
