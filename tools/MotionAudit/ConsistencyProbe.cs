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
using System.Windows.Media.Imaging;
using Scriblucent;
using Scriblucent.Animations;
using Scriblucent.Behaviors;
using Scriblucent.Controls;
using Scriblucent.Controls.PageTree;
using Scriblucent.Localization;
using Scriblucent.Models;
using Scriblucent.Services;
using Scriblucent.ViewModels;
using static PageTreeHands;

internal static partial class Program
{
    /// <summary>
    /// The dashboard and the page tree as one tool: the same page, asked the same thing in either,
    /// does the same. The same menu (names, order, groups), the same clicks (Ctrl and middle open
    /// behind, Shift picks a range), the same keys, one meaning for a drop onto a page, one undo
    /// for both, one name for favourites. Posted input where Windows lets it be posted; the
    /// dashboard's drag is the system's own loop, so its drop is raised as the probe of manual
    /// order raises it. `--dark` for the dark theme; `--pages` and `--kinds` for half of it each.
    /// </summary>
    private static void ProbeConsistency()
    {
        static string Over(Point screen)
        {
            var handle = WindowFromPoint(new CursorPoint { X = (int)screen.X, Y = (int)screen.Y });
            var root = HwndSource.FromHwnd(handle)?.RootVisual as FrameworkElement;
            return $"window {(root as Window)?.Title ?? root?.GetType().Name ?? handle.ToString()} of {(root?.Parent as FrameworkElement)?.GetType().Name ?? "no one"}, {(root is null ? "" : string.Join('/', ControlTree(root).Skip(1).Take(4).Select(v => v.GetType().Name)))}";
        }
        static bool Uncovered(Window window, Point screen)
            => WindowFromPoint(new CursorPoint { X = (int)screen.X, Y = (int)screen.Y }) == new WindowInteropHelper(window).Handle;
        var theme = Environment.GetCommandLineArgs().Contains("--dark") ? "Dark" : "Light";
        var store = Path.Combine(_output, "consistency-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(store);
        var biology = Guid.NewGuid();
        var notes = new List<NoteDocument>();
        NoteDocument Page(string title, NoteDocument? parent = null, Guid? group = null) => notes.AddPage(title, parent, group);
        var cell = Page("Cell biology", group: biology); Page("Organelles", cell);
        var genetics = Page("Genetics", group: biology);
        var reading = Page("Reading list"); var journal = Page("Journal"); Page("November", journal); var ideas = Page("Ideas");
        // Pages for the menu's actions, apart from the ones the other checks count on.
        var errands = Page("Errands"); var plans = Page("Plans", group: biology); var recipes = Page("Recipes");
        File.WriteAllText(Path.Combine(store, "notes.json"), JsonSerializer.Serialize(new NotesStoreData
        {
            Notes = notes,
            Groups = [new LibraryGroupData { GroupId = biology, Name = "Biology", NameVersion = 1, SortOrder = 0, BackgroundColor = "#FF4F8A6B" }]
        }));
        var settings = new AppSettings { Theme = theme, LastView = "Notes", EnableAiFeatures = false, EnableSpellCheck = false, NoteNavigatorPinned = true };
        AppSettingsService.SettingsDirectoryOverride = store;
        typeof(AppSettingsService).GetField("_cachedSettings", BindingFlags.NonPublic | BindingFlags.Static)!.SetValue(null, settings);
        ThemeManager.SetTheme(theme); LoadNativeControlResources(theme); LocalizationService.SetCulture("en"); MotionPolicy.Configure(MotionPreference.Full, false);
        var main = new MainWindow(settings) { Width = 725, Height = 860, Left = 1192, Top = 10, WindowStartupLocation = WindowStartupLocation.Manual };
        _app.MainWindow = main;
        var vm = (MainViewModel)main.DataContext; vm.PersistenceDirectoryOverride = store;
        var failures = new List<string>();
        long turned = Environment.TickCount64, progressed = turned;
        void Check(bool ok, string what) { System.Threading.Volatile.Write(ref progressed, Environment.TickCount64); Console.WriteLine((ok ? "  ok   " : "  FAIL ") + what); if (!ok) failures.Add(what); }
        string L(string key) => LocalizationService.GetString(key);

        main.Show();
        var loading = (FrameworkElement)main.FindName("DashboardLoadingLayer");
        WaitLoading(() => vm.IsActiveDashboardReady && loading.Visibility == Visibility.Collapsed, 30000); Pump(800);
        vm.Notes.SortKey = "title-asc"; Pump(400);

        // The editor beside it (never over it: a covered card takes no clicks), its pages panel
        // docked, one page open.
        main.OpenNoteEditor(vm.Notes.Find(cell.Id)!); Pump(1500);
        var window = main.EditorWorkspace.Window ?? throw new Exception("No editor window.");
        window.WindowStartupLocation = WindowStartupLocation.Manual; window.Left = 5; window.Top = 10; window.Width = 1182; window.Height = 860; Pump(600);
        window.ShowPageNavigator(); Pump(1000);
        var input = new PostedInput(Pump); PostedInput.EndSystemDragsAtOnce();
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
        ScrollViewer Scroller() => ControlTree(Dashboard()).OfType<ScrollViewer>().First(v => v.IsVisible && v.ViewportHeight > 200);
        // Cards far from view are not built: looked for from the top down, as a person would.
        CollectionSelectionFrame? Find(Guid id)
        {
            if (CardOf(id) is { } near) return near;
            var scroller = Scroller();
            for (var offset = 0d; ; offset += scroller.ViewportHeight * 0.6)
            {
                scroller.ScrollToVerticalOffset(offset); Pump(300);
                if (CardOf(id) is { } found) return found;
                if (offset >= scroller.ScrollableHeight) return null;
            }
        }
        // A card in reach, as a person scrolls to it and waits for the list to stop before pointing
        // at it: still, and what the pointer would meet at its middle.
        CollectionSelectionFrame Card(Guid id)
        {
            var name = vm.Notes.Find(id)?.Document.Title ?? id.ToString();
            var last = new Point(double.NaN, double.NaN); object? over = null;
            for (var tries = 0; tries < 40; tries++)
            {
                var card = Find(id) ?? throw new Exception($"No card on the dashboard for {name}.");
                var at = card.TranslatePoint(Middle(card), main);
                over = main.InputHitTest(at);
                var reached = over is Visual hit && (ReferenceEquals(hit, card) || card.IsAncestorOf(hit)) && Uncovered(main, main.PointToScreen(at));
                if (reached && (at - last).Length < 0.5) return card;
                if (!reached && tries % 8 == 0) card.BringIntoView();
                last = at; Pump(100);
            }
            throw new Exception($"{name}'s card never came in reach (its middle at {last}, over it {over?.GetType().Name ?? "nothing"} {(over as FrameworkElement)?.Name}, {Over(main.PointToScreen(last))}).");
        }
        // How far the outline (chosen, or reached by keyboard) is from the card's own edge.
        double OutlineOff(CollectionSelectionFrame frame)
        {
            var face = ControlTree(frame).OfType<Border>().Where(b => b.Name == frame.FaceName).OrderByDescending(b => b.IsVisible).First();
            var edge = face.TransformToAncestor(frame.CardVisual).TransformBounds(new Rect(face.RenderSize)); var drawn = frame.FaceMargin;
            return new[] { drawn.Left - edge.Left, drawn.Top - edge.Top, frame.ActualWidth - drawn.Right - edge.Right, frame.ActualHeight - drawn.Bottom - edge.Bottom }.Max(Math.Abs);
        }
        CollectionSelectionFrame[] Shown() => ControlTree(Dashboard()).OfType<CollectionSelectionFrame>().Where(f => f.IsVisible && f.ItemId != Guid.Empty).ToArray();
        PageRow Row(string title, PageRowKind kind = PageRowKind.Page) => model.Row(title, kind);
        Point At(PageRow row, double x = 120)
        {
            var list = List(); list.ScrollIntoView(row); list.UpdateLayout();
            var item = (ListBoxItem)list.ItemContainerGenerator.ContainerFromItem(row);
            return item.TranslatePoint(new Point(x, item.ActualHeight / 2), list);
        }
        ContextMenu? OpenMenu() => OpenedMenu();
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
        // The two halves can run side by side: `--pages` (cards and rows of pages), `--kinds` (the other dashboards).
        bool pagesOnly = Environment.GetCommandLineArgs().Contains("--pages"), kindsOnly = Environment.GetCommandLineArgs().Contains("--kinds");
        // and the pages' half in three: `--share=views` (all before the menu's actions), then the
        // menu's actions on a card (`--share=card`) and on a row (`--share=row`).
        var share = Environment.GetCommandLineArgs().FirstOrDefault(a => a.StartsWith("--share="))?["--share=".Length..];
        if (share is not (null or "views" or "card" or "row")) throw new ArgumentException("No such share: " + share);
        void CloseMenu() { if (OpenMenu() is { } open) { open.IsOpen = false; Pump(300); } }
        string Expected(bool dashboard, bool grouped) => string.Join(", ", new[]
        {
            L("Open"), L("OpenInNewTab"), L("NewSubpage"), "|",
            L("AddToFavorites"), L("CopyLink"), L("PageIconMenu"), L("RenameApply"), L("MoveTo"), grouped ? L("RemoveFromGroup") : null, L("Duplicate"), "|",
            L("ExportWithSubpages"), L("Info"), L("CalendarAssignMenu"), dashboard ? L("ReplaceFromFile") : null, "|",
            L("SelectMultiple"), "|", L("Delete")
        }.Where(part => part is not null));

        // The list gliding under a pointer held still is no drag; the pointer moving is, and only
        // from a press on that card. The first card is opened by a click; the second never is.
        void PressIsAPress(Guid opened, string title, Guid other)
        {
            var scroller = Scroller();
            scroller.ScrollToVerticalOffset(0); Pump(700);
            var pressed = Card(opened); var drags = PostedInput.SystemDrags;
            input.Move(pressed, Middle(pressed)); input.Down();
            var offset = scroller.VerticalOffset;
            for (var step = 1; step <= 8; step++) { scroller.ScrollToVerticalOffset(offset + 5 * step); Pump(30); }
            var glided = scroller.VerticalOffset - offset;
            input.Up(1500);
            Check(glided > 20 && PostedInput.SystemDrags == drags && FrontTab() == title,
                $"a click while the list glides {glided:0} under the pointer opens the card, and drags nothing ({PostedInput.SystemDrags - drags} drags, front '{FrontTab()}')");
            scroller.ScrollToVerticalOffset(0); Pump(700);
            pressed = Card(other); drags = PostedInput.SystemDrags;
            // Past what a card under the pointer lifts by, or the press would land on it.
            var beside = Enumerable.Range(6, 55).SelectMany(d => new[] { new Point(-d, Middle(pressed).Y), new Point(pressed.ActualWidth + d, Middle(pressed).Y), new Point(Middle(pressed).X, pressed.ActualHeight + d) })
                .First(p => main.InputHitTest(pressed.TranslatePoint(p, main)) is Visual hit
                    && !ControlTree(Dashboard()).OfType<FrameworkElement>().Any(c => c is LibraryCard or CollectionSelectionFrame or DashboardTileHost && (ReferenceEquals(c, hit) || c.IsAncestorOf(hit))));
            input.Move(pressed, beside); input.Down(); input.Move(pressed, Middle(pressed), 6); input.Up(600);
            Check(PostedInput.SystemDrags == drags && FrontTab() == title, $"a press beside a card, carried onto it, neither drags nor opens it ({PostedInput.SystemDrags - drags} drags, front '{FrontTab()}')");
            pressed = Card(other); var start = Middle(pressed); drags = PostedInput.SystemDrags;
            input.Move(pressed, start); input.Down(); input.Move(pressed, new Point(start.X + 24, start.Y), 4); input.Up(600);
            Check(PostedInput.SystemDrags > drags && FrontTab() == title, $"carrying the pressed pointer across a card drags it, and does not open it ({PostedInput.SystemDrags - drags} drags, front '{FrontTab()}')");
        }

        // A modal dialog: a timer running inside its loop notes it and answers (primary or close).
        var answered = new HashSet<Window>();
        Window? answeredOwner = null;
        Func<bool> AnswerNextDialog(bool primary, string? name = null)
        {
            Window? dialog = null; answeredOwner = null;
            var answer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
            var waited = 0;
            answer.Tick += (_, _) =>
            {
                waited += 100;
                dialog ??= Application.Current.Windows.OfType<Window>().FirstOrDefault(w => w.IsVisible && w != window && w != main && w.Owner is not null && !answered.Contains(w));
                if (dialog is null) { if (waited > 4000) answer.Stop(); return; }
                answer.Stop(); answered.Add(dialog); answeredOwner = dialog.Owner;
                Pump(300);
                if (name is not null && dialog.FindName("NameBox") is TextBox box) { box.Text = name; Pump(300); }
                if (primary && (dialog.FindName("PrimaryButton") ?? dialog.FindName("ApplyButton")) is Button { IsVisible: true } yes
                    && System.Windows.Automation.Peers.UIElementAutomationPeer.CreatePeerForElement(yes)?.GetPattern(System.Windows.Automation.Peers.PatternInterface.Invoke)
                        is System.Windows.Automation.Provider.IInvokeProvider press) press.Invoke();
                else dialog.Close();
            };
            answer.Start();
            // Asked, it stops waiting: one that never came must not answer a later one's dialog.
            return () => { answer.Stop(); return dialog is not null; };
        }

        // A dialog nothing answers would hold the probe forever: one left open 8 s is noted and closed.
        var seen = new Dictionary<Window, DateTime>();
        var watchdog = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        watchdog.Tick += (_, _) =>
        {
            foreach (var open in Application.Current.Windows.OfType<Window>().Where(w => w.IsVisible && w != window && w != main).ToList())
            {
                if (!seen.TryGetValue(open, out var since)) { seen[open] = DateTime.Now; continue; }
                if (DateTime.Now - since < TimeSpan.FromSeconds(8)) continue;
                seen.Remove(open);
                Check(false, $"a dialog nobody expected was left open ({open.GetType().Name} '{open.Title}')");
                open.Close();
            }
        };
        watchdog.Start();
        // `--icon-loop`: only the icon card, asked for from a row again and again.
        if (Environment.GetCommandLineArgs().Contains("--icon-loop"))
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            for (var n = 1; n <= 60; n++)
            {
                Console.WriteLine($"  round {n} at {clock.Elapsed.TotalSeconds:0.0} s: menu"); Console.Out.Flush();
                input.RightClick(List(), At(Row("Errands")), 500);
                if (OpenMenu()?.Items.OfType<MenuItem>().FirstOrDefault(i => i.Header as string == L("PageIconMenu")) is not { } ask) { Check(false, $"round {n}: no menu"); continue; }
                input.Move(ask, new Point(30, 10)); Pump(120); input.Click(ask, new Point(30, 10), 900);
                Console.WriteLine("    icon card"); Console.Out.Flush();
                var popup = PresentationSource.CurrentSources.OfType<HwndSource>().Select(s => s.RootVisual).OfType<FrameworkElement>()
                    .Select(v => v.Parent ?? LogicalTreeHelper.GetParent(v)).OfType<System.Windows.Controls.Primitives.Popup>().FirstOrDefault(p => p.IsOpen && p.Child is Border { Child: Grid });
                var pick = popup is null ? null : ControlTree(popup.Child).OfType<Button>().Skip(n % 6).FirstOrDefault();
                if (pick is null) { Check(false, $"round {n}: no icon card"); continue; }
                input.Move(pick, new Point(16, 16)); Pump(120);
                Console.WriteLine("    choosing"); Console.Out.Flush();
                input.Click(pick, new Point(16, 16), 600);
                var got = vm.Notes.Find(errands.Id)!.Document.Icon;
                if (got != Scriblucent.Icons.MindMapNodeIconCatalog.PickerKinds[n % 6].ToString()) Check(false, $"round {n}: the icon is {got ?? "none"}");
            }
            Console.WriteLine($"60 rounds in {clock.Elapsed.TotalSeconds:0} s, {failures.Count} failed."); watchdog.Stop(); window.Close(); main.Close();
            if (failures.Count > 0) throw new Exception($"{failures.Count} rounds failed."); return;
        }
        // A freeze explains itself: no turn of the window's thread for 25 s, or no check for 90 s,
        // and every thread's stack is recorded (dotnet-trace, if installed), then the probe ends.
        var beat = new System.Windows.Threading.DispatcherTimer(System.Windows.Threading.DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(250) };
        beat.Tick += (_, _) => System.Threading.Volatile.Write(ref turned, Environment.TickCount64); beat.Start();
        // From here, not from the start: building the windows can take that long beside other probes.
        Pump(300); turned = progressed = Environment.TickCount64;
        var self = System.Diagnostics.Process.GetCurrentProcess();
        var deadline = new System.Threading.Thread(() =>
        {
            var started = Environment.TickCount64; string? why = null;
            while (why is null)
            {
                System.Threading.Thread.Sleep(1000); var now = Environment.TickCount64;
                why = now - System.Threading.Volatile.Read(ref turned) > 25_000 ? "the window's thread stood still for 25 s" : now - System.Threading.Volatile.Read(ref progressed) > 90_000 ? "nothing was checked for 90 s"
                    : now - started > 480_000 ? "the probe was still running after 8 minutes" : null;
            }
            self.Refresh(); var spent = self.TotalProcessorTime; System.Threading.Thread.Sleep(2000); self.Refresh();
            Console.WriteLine($"  FAIL {why}; ended (busy {(self.TotalProcessorTime - spent).TotalSeconds / 2:0.0} of a core)."); Console.Out.Flush();
            // What the window's dispatcher believes it is waiting for, and whether ordinary work wakes it.
            try
            {
                var dispatcher = window.Dispatcher; var flags = BindingFlags.NonPublic | BindingFlags.Instance;
                string Field(string name) => typeof(System.Windows.Threading.Dispatcher).GetField(name, flags)?.GetValue(dispatcher)?.ToString() ?? "?";
                var queue = typeof(System.Windows.Threading.Dispatcher).GetField("_queue", flags)?.GetValue(dispatcher);
                var top = queue?.GetType().GetProperty("MaxPriority", flags | BindingFlags.Public)?.GetValue(queue);
                Console.WriteLine($"  (dispatcher: requested {Field("_postedProcessingType")} [0 none, 1 by timer, 2 by message], win32 timer set {Field("_isWin32TimerSet")}, due {Field("_dueTimeFound")}, top waiting {top})"); Console.Out.Flush();
                var before = System.Threading.Volatile.Read(ref turned);
                dispatcher.BeginInvoke(System.Windows.Threading.DispatcherPriority.Normal, new Action(() => { }));
                System.Threading.Thread.Sleep(3000);
                Console.WriteLine(System.Threading.Volatile.Read(ref turned) != before ? "  (one Normal item woke it: its timers ran again)" : "  (one Normal item did not wake it)"); Console.Out.Flush();
            }
            catch (Exception error) { Console.WriteLine("  (no dispatcher state: " + error.Message + ")"); Console.Out.Flush(); }
            // The native stacks too (the Windows debugger, if installed), looked at without stopping it.
            try
            {
                var cdb = @"C:\Program Files\Windows Kits\10\Debuggers\x64\cdb.exe";
                if (File.Exists(cdb))
                {
                    // -pvr: read only, the threads keep running (-pv would suspend this one, which reads nothing then);
                    // -logo: the debugger writes the file itself, so nothing here waits on its output.
                    var log = Path.Combine(_output, "freeze-native.txt");
                    var look = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(cdb, $"-pvr -p {self.Id} -logo \"{log}\" -c \"~*kn 40; qd\"")
                        { CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardInput = true, UseShellExecute = false });
                    look!.OutputDataReceived += (_, _) => { }; look.BeginOutputReadLine();
                    look.WaitForExit(90_000);
                    Console.WriteLine("  (native stacks in freeze-native.txt)"); Console.Out.Flush();
                }
            }
            catch (Exception error) { Console.WriteLine("  (no native stacks: " + error.Message + ")"); Console.Out.Flush(); }
            try
            {
                var tool = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".dotnet", "tools", "dotnet-trace.exe");
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(tool, $"collect -p {self.Id} --profile dotnet-sampled-thread-time --duration 00:00:03 --format Speedscope -o \"{Path.Combine(_output, "freeze.nettrace")}\"")
                    { CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardInput = true })?.WaitForExit(60_000);
            }
            catch (Exception error) { Console.WriteLine("  (no stacks: " + error.Message + ")"); Console.Out.Flush(); }
            self.Kill();
        }) { IsBackground = true };
        deadline.Start();
        if (kindsOnly) goto kinds;
        if (share is "card" or "row") goto menuActions;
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

            Console.WriteLine("One selection bar:");
            input.RightClick(List(), At(Row("Recipes")), 500);
            if (OpenMenu()?.Items.OfType<MenuItem>().FirstOrDefault(i => i.Header as string == L("SelectMultiple")) is { } choose)
            { input.Move(choose, new Point(30, 10)); Pump(120); input.Click(choose, new Point(30, 10), 600); }
            input.Click(List(), At(Row("Errands")), 500);
            var more = (Button)window.FindName("PagesSelectionMore");
            input.Click(more, new Point(16, 16), 600);
            var treeBar = Read(OpenMenu());
            Pump(300); if (OpenMenu() is { } barMenu) { SaveControlCapture((FrameworkElement)window.Content, "tree-selection-bar"); SaveControlCapture(barMenu, "tree-selection-menu"); }
            var expectedBar = string.Join(", |, ", new[] { new[] { "MoveTo" }, ["MassSelectPinSelected", "MassSelectUnpinSelected"], ["RenameSelected", "MassSelectAddTags"], ["SelectionExportSelected"] }
                .Select(g => string.Join(", ", g.Select(L))));
            Check(model.Selected.Count == 2 && more.IsVisible && treeBar == expectedBar, $"the tree's selection bar has the page actions under its ⋯ ({model.Selected.Count} chosen: {treeBar})");
            if (OpenMenu()?.Items.OfType<MenuItem>().FirstOrDefault(i => i.Header as string == L("MassSelectPinSelected")) is { } favour)
            { input.Move(favour, new Point(30, 10)); Pump(120); input.Click(favour, new Point(30, 10), 900); }
            var madeBoth = vm.Notes.Find(recipes.Id)!.Document.IsPinned && vm.Notes.Find(errands.Id)!.Document.IsPinned;
            Keyboard.Focus(List()); Pump(200); input.Modifiers = ModifierKeys.Control; input.Key(List(), Key.Z, 1200); input.Modifiers = ModifierKeys.None;
            Check(madeBoth && !vm.Notes.Find(recipes.Id)!.Document.IsPinned && !vm.Notes.Find(errands.Id)!.Document.IsPinned, $"its Add to favorites makes both favourites, one Ctrl+Z takes both back (made {madeBoth})");
            var into = vm.Notes.Groups[0].GroupId; var movedTo = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
            movedTo.Tick += (_, _) =>
            {
                if (Application.Current.Windows.OfType<Scriblucent.Views.PageSearchDialog>().FirstOrDefault(d => d.IsVisible) is not { } dialog) return;
                // Typed once the field has the keyboard.
                var box = (TextBox)dialog.FindName("SearchBox"); if (!box.IsKeyboardFocused) return; movedTo.Stop(); input.Type(box, vm.Notes.Groups.First(g => g.GroupId == into).Name); Pump(300); input.Key(box, Key.Enter);
            };
            input.Click(more, new Point(16, 16), 600); movedTo.Start();
            if (OpenMenu()?.Items.OfType<MenuItem>().FirstOrDefault(i => i.Header as string == L("MoveTo")) is { } moveBoth) { input.Move(moveBoth, new Point(30, 10)); Pump(120); input.Click(moveBoth, new Point(30, 10), 900); }
            movedTo.Stop(); Pump(400);
            Check(vm.Notes.Find(recipes.Id)!.Document.GroupId == into && vm.Notes.Find(errands.Id)!.Document.GroupId == into && model.IsSelecting && model.Selected.Count == 2,
                $"its Move to takes both along, and they stay chosen ({model.Selected.Count} chosen)");
            Keyboard.Focus(List()); Pump(200); input.Modifiers = ModifierKeys.Control; input.Key(List(), Key.Z, 1200); input.Modifiers = ModifierKeys.None;
            Check(vm.Notes.Find(recipes.Id)!.Document.GroupId is null && model.Selected.Count == 2, "one Ctrl+Z takes both back, still chosen");
            var copyBoth = ControlTree(window).OfType<Button>().First(b => b.IsVisible && b.ToolTip as string == L("Duplicate")); var held = vm.Notes.Items.Count;
            input.Click(copyBoth, Middle(copyBoth), 900);
            Check(vm.Notes.Items.Count == held + 2 && model.IsSelecting && model.Selected.ToHashSet().SetEquals([recipes.Id, errands.Id]), $"copying both leaves them chosen, not the copies ({vm.Notes.Items.Count - held} made, {model.Selected.Count} chosen)");
            Keyboard.Focus(List()); Pump(200); input.Modifiers = ModifierKeys.Control; input.Key(List(), Key.Z, 1200); input.Modifiers = ModifierKeys.None;
            Check(vm.Notes.Items.Count == held, "one Ctrl+Z takes both copies back");
            model.EndSelecting(); Pump(300);
            vm.DashboardSelection.Begin(recipes.Id); vm.DashboardSelection.Toggle(errands.Id); Pump(400);
            var dock = (CollectionSelectionDock)main.FindName("DashboardSelectionDock");
            var dockMore = (Button)dock.FindName("MoreButton");
            input.Click(dockMore, new Point(dockMore.ActualWidth / 2, dockMore.ActualHeight / 2), 600);
            var dashboardBar = Read(OpenMenu()); CloseMenu();
            var withoutOwn = dashboardBar.Replace(", " + L("MassSelectGroupSelected"), "").Replace(", " + L("MassSelectUngroupSelected"), "").Replace(", |, " + L("EditorClearSelection"), "");
            Check(withoutOwn == treeBar, $"the dashboard's bar has the same, with its grouping ({dashboardBar})");
            vm.DashboardSelection.End(); Pump(400);

            Console.WriteLine("A press is a press:");
            PressIsAPress(plans.Id, "Plans", genetics.Id);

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
            // Away from a card a middle click scrolls the list, until Escape.
            main.Activate(); input.Key(main, Key.Escape, 600);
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

            if (ControlTree(main).OfType<Button>().FirstOrDefault(b => b.IsVisible && b.Tag is NoteCardViewModel n && !HasTab(n.Document.Id)) is { Tag: NoteCardViewModel recent } strip)
            {
                front = FrontTab();
                input.Modifiers = ModifierKeys.Control; input.Click(strip, Middle(strip), 1500); input.Modifiers = ModifierKeys.None;
                Check(HasTab(recent.Document.Id) && FrontTab() == front, $"Ctrl+click on a recent page opens it behind (front '{FrontTab()}')");
            }
            else Console.WriteLine("  (no recent page in view to try)");

            Console.WriteLine("Keys on the dashboard:");
            Card(genetics.Id).Focus(); Pump(200);
            input.Key(Card(genetics.Id), Key.Enter, 1500);
            Check(FrontTab() == "Genetics", $"Enter on a card opens it (front '{FrontTab()}')");
            front = FrontTab(); before = Tabs();
            Card(journal.Id).Focus(); Pump(200);
            input.Modifiers = ModifierKeys.Control; input.Key(Card(journal.Id), Key.Enter, 1500); input.Modifiers = ModifierKeys.None;
            Check(HasTab(journal.Id) && FrontTab() == front, $"Ctrl+Enter on a card opens it behind (front '{FrontTab()}')");
            Card(ideas.Id).Focus(); Pump(200); SaveControlCapture(Dashboard(), $"focus-notes-{theme}");
            var renameAsked = AnswerNextDialog(primary: false);
            input.Key(Card(ideas.Id), Key.F2, 1200);
            Check(renameAsked(), "F2 on a card renames it");
            Card(ideas.Id).Focus(); Pump(200);
            var since = System.Diagnostics.Stopwatch.StartNew(); long gone = -1, followed = -1;
            input.Key(Card(ideas.Id), Key.Delete, 50);
            while (since.ElapsedMilliseconds < 5000 && followed < 0)
            {
                Pump(20);
                if (gone < 0 && vm.Notes.Find(ideas.Id) is null) gone = since.ElapsedMilliseconds;
                if (gone >= 0 && model.Rows.All(r => r.Title != "Ideas")) followed = since.ElapsedMilliseconds;
            }
            Check(gone >= 0 && followed >= 0 && followed - gone < 700, $"Delete on a card trashes the page, and the tree follows (gone at {gone} ms, off the tree at {followed} ms)");

            {
                string Where() => Keyboard.FocusedElement is CollectionSelectionFrame { DataContext: NoteCardViewModel n } ? n.Document.Title : Keyboard.FocusedElement?.GetType().Name ?? "none";
                Card(journal.Id).Focus(); Pump(200);
                var trail = new List<string>();
                foreach (var arrow in new[] { Key.Right, Key.Right, Key.Left, Key.Up, Key.Down })
                {
                    var from = Where(); input.Key(Keyboard.FocusedElement as Visual ?? Card(journal.Id), arrow, 400); trail.Add($"{arrow}: {from} → {Where()}");
                }
                Card(journal.Id).Focus(); Pump(200);
                Console.WriteLine("    (arrows from a card: " + string.Join("; ", trail) + ")");
                Check(trail.All(step => step.Split(": ", 2)[1].Split(" → ") is [var from, var to] && from != to && Keyboard.FocusedElement is not null && !to.Contains("ScrollViewer")),
                    "the arrows take the keyboard from card to card");
            }
            Card(journal.Id).Focus(); Pump(200);
            input.Key(Card(journal.Id), Key.Space, 600);
            var cardChose = vm.DashboardSelection.IsActive && vm.DashboardSelection.Contains(journal.Id);
            if (vm.DashboardSelection.IsActive) { vm.DashboardSelection.End(); Pump(400); }
            tree.FocusRow(journal.Id); Pump(200);
            input.Key(List(), Key.Space, 600);
            var rowChose = model.IsSelecting && model.Selected.SequenceEqual([journal.Id]);
            input.Key(List(), Key.Escape, 400);
            Check(cardChose && rowChose && !model.IsSelecting, $"Space starts choosing with a focused card, and with the tree's row, alike (card {cardChose}, row {rowChose})");

            Console.WriteLine("One undo:");
            var trashed = vm.Notes.Find(ideas.Id) is null;
            if (!trashed) { vm.Notes.TrashItems([ideas.Id]); Pump(600); }
            Keyboard.Focus(List()); Pump(200);
            input.Modifiers = ModifierKeys.Control; input.Key(List(), Key.Z, 1200); input.Modifiers = ModifierKeys.None;
            Check(vm.Notes.Find(ideas.Id) is not null && Find(ideas.Id) is not null, "Ctrl+Z in the tree brings back a page trashed on the dashboard");
            input.RightClick(List(), At(Row("Reading list")), 500);
            if (OpenMenu()?.Items.OfType<MenuItem>().FirstOrDefault(i => i.Header as string == L("AddToFavorites")) is { } favorite)
            { input.Move(favorite, new Point(30, 10)); Pump(120); input.Click(favorite, new Point(30, 10), 600); }
            CloseMenu();
            var favored = vm.Notes.Find(reading.Id)!.Document.IsPinned;
            Card(genetics.Id).Focus(); Pump(200);
            input.Modifiers = ModifierKeys.Control; input.Key(Card(genetics.Id), Key.Z, 1200); input.Modifiers = ModifierKeys.None;
            Check(favored && !vm.Notes.Find(reading.Id)!.Document.IsPinned, "Ctrl+Z on the dashboard takes back a favourite made in the tree");
            NoteDocument? Of(NoteDocument page) => vm.Notes.Find(page.Id)?.Document;
            void Undo(bool redo = false)
            {
                input.Modifiers = redo ? ModifierKeys.Control | ModifierKeys.Shift : ModifierKeys.Control;
                input.Key((FrameworkElement)(Keyboard.FocusedElement ?? main), Key.Z, 1200); input.Modifiers = ModifierKeys.None;
            }
            input.Key(Card(genetics.Id), Key.Escape, 100); Card(genetics.Id).Focus(); Pump(200);
            Undo(redo: true); Check(Of(reading)!.IsPinned, "and Ctrl+Shift+Z makes it again"); Undo();
            input.RightClick(Card(genetics.Id), Middle(Card(genetics.Id)), 500);
            if (OpenMenu()?.Items.OfType<MenuItem>().FirstOrDefault(i => i.Header as string == L("RemoveFromGroup")) is { } leave)
            { input.Move(leave, new Point(30, 10)); Pump(120); input.Click(leave, new Point(30, 10), 1500); }
            var left = Of(genetics)!.GroupId is null; main.Activate(); Card(genetics.Id).Focus(); Pump(200); Undo();
            Check(left && Of(genetics)!.GroupId == biology, $"a page taken out of its group goes back to it (out {left})");
            var naming = AnswerNextDialog(primary: true, name: "Genetics, renamed"); Card(genetics.Id).Focus(); input.Key(Card(genetics.Id), Key.F2, 2000);
            var called = Of(genetics)!.Title; Undo(); var firstUndo = Of(genetics)!.Title;
            Check(naming() && called == "Genetics, renamed" && firstUndo == "Genetics" && Card(genetics.Id).SelectionLabel == "Genetics" && HasTab(genetics.Id)
                && window.Sessions.First(s => s.Key.Id == genetics.Id).Editor.WorkspaceTitle == "Genetics", $"a new name is taken back, on the card and its tab ('{called}' → '{firstUndo}')");
            // Chosen cards, deleted from the selection bar's key, come back in one step.
            input.Modifiers = ModifierKeys.Shift; input.Click(Card(errands.Id), Middle(Card(errands.Id)), 500); input.Modifiers = ModifierKeys.None;
            if (vm.DashboardSelection.Count > 1) vm.DashboardSelection.Clear();
            foreach (var page in new[] { errands, recipes }) if (!vm.DashboardSelection.Contains(page.Id)) input.Click(Card(page.Id), Middle(Card(page.Id)), 400);
            var chosen = vm.DashboardSelection.Count;
            input.Key(Card(errands.Id), Key.Delete, 2500); var both = Of(errands) is null && Of(recipes) is null;
            Undo();
            Check(chosen == 2 && both && Of(errands) is not null && Of(recipes) is not null && model.Rows.Any(r => r.Title == "Recipes"), $"two chosen cards, deleted, come back in one step (chosen {chosen}, gone {both})");
            if (vm.DashboardSelection.IsActive) { vm.DashboardSelection.End(); Pump(400); }
            // Asked for while a card is still leaving, undo does not take back the step before.
            vm.Notes.SetFavorite(plans.Id, true); Pump(600);
            Card(recipes.Id).Focus(); vm.Notes.RequestDelete(vm.Notes.Find(recipes.Id)!); Pump(60); Undo();
            Check(Of(plans)!.IsPinned, "undo while a card is leaving never takes back the step before it"); if (Of(recipes) is null) Undo();
            Check(Of(recipes) is not null, "and takes back the card's leaving after it"); Undo();
            Check(!Of(plans)!.IsPinned && Find(recipes.Id) is not null, "then the step before");

            Console.WriteLine("One meaning for a drop:");
            var readingCard = vm.Notes.Find(reading.Id)!; var journalCard = vm.Notes.Find(journal.Id)!;
            Card(journal.Id);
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
            var dropped = Of(reading)!.GroupId is { } made && Of(journal)!.GroupId == made && Of(reading)!.ParentNoteId is null;
            Check(dropped && Find(reading.Id) is not null && Find(journal.Id) is not null, $"a card dropped on a card's middle makes a group with it, and both stay (groups {Of(reading)!.GroupId}, {Of(journal)!.GroupId})");
            Keyboard.Focus(List()); Pump(200);
            input.Modifiers = ModifierKeys.Control; input.Key(List(), Key.Z, 1200); input.Modifiers = ModifierKeys.None;
            Check(dropped && Of(reading)!.GroupId is null && Of(journal)!.GroupId is null && Find(reading.Id) is not null, "Ctrl+Z in the tree takes back a drop made on the dashboard");
            // The side of a card, in a group too: beside it, as in the tree, and taken back like any step.
            var geneticsCard = vm.Notes.Find(genetics.Id)!; Card(genetics.Id);
            var groupGrid = ControlTree(Dashboard()).OfType<ItemsControl>().First(l => ItemReorderBehavior.GetKind(l) == ItemReorderKind.DashboardItems && l.Items.Contains(geneticsCard));
            target = (FrameworkElement)groupGrid.ItemContainerGenerator.ContainerFromItem(geneticsCard);
            bounds = target.TransformToAncestor(groupGrid).TransformBounds(new Rect(target.RenderSize));
            var side = new Point(bounds.Left + bounds.Width * .2, bounds.Top + bounds.Height / 2); data = ReorderData(groupGrid, [readingCard]);
            ReorderEvent(groupGrid, target, data, side, DragDrop.PreviewDragOverEvent); ReorderEvent(groupGrid, target, data, side, DragDrop.PreviewDropEvent); Pump(800);
            var beside = Of(reading)!.GroupId == biology && Of(reading)!.ParentNoteId is null && groupGrid.Items.IndexOf(readingCard) == groupGrid.Items.IndexOf(geneticsCard) - 1;
            Card(genetics.Id).Focus(); Undo();
            Check(beside && Of(reading)!.GroupId is null, $"a card dropped on a card's side goes beside it, into its group, and back (beside {beside})");
        }
        catch (Exception error) { failures.Add("stopped: " + error.Message); Console.WriteLine(error); }
        if (share == "views") goto kinds;
    menuActions:
        // Whatever stopped it, the menu's actions start from a plain dashboard.
        input.Modifiers = ModifierKeys.None; CloseMenu();
        if (vm.DashboardSelection.IsActive) { vm.DashboardSelection.End(); Pump(400); }
        try
        {
            // ---- Each item of the page menu, chosen as a person chooses it, in both views ----------
            Console.WriteLine("The menu's actions:");
            // In front and holding the keyboard first: a real click brings its window there, a posted
            // one does not, and a menu does not stay open in a window that is not.
            Window first = share == "row" ? window : main; var inFront = 0;
            while ((!first.IsActive || Keyboard.FocusedElement is null) && inFront < 8000)
            { NoteMotionNative.BringToForeground(first); first.Activate(); Pump(200); if (first.IsActive && Keyboard.FocusedElement is null) Keyboard.Focus(first); inFront += 200; }
            if (!first.IsActive) Check(false, "(the window could not be brought in front)");
            else if (inFront > 0) Console.WriteLine($"  (in front after {inFront} ms)");
            void Choose(string key)
            {
                for (var waited = 0; OpenMenu() is null && waited < 3000; waited += 100) Pump(100);
                var item = OpenMenu()?.Items.OfType<MenuItem>().FirstOrDefault(i => i.IsVisible && i.Header as string == L(key))
                    ?? throw new Exception($"No '{L(key)}' in the menu. Open menus: " + string.Join(" / ", PresentationSource.CurrentSources.OfType<HwndSource>()
                        .Select(s => s.RootVisual).Where(v => v is not null).SelectMany(v => CollectionSelectionFrame.Descendants(v!)).OfType<ContextMenu>()
                        .Select(m => $"[{m.IsOpen} on {m.PlacementTarget?.GetType().Name}: " + string.Join(", ", m.Items.OfType<MenuItem>().Select(i => $"{i.Header}{(i.IsVisible ? "" : "(hidden)")}")) + "]")) + $"; keyboard on {Keyboard.FocusedElement?.GetType().Name}");
                input.Move(item, new Point(30, 10)); Pump(120); input.Click(item, new Point(30, 10), 900);
            }
            void OnCard(Guid id, string key) { input.RightClick(Card(id), Middle(Card(id)), 500); Choose(key); }
            void OnRow(string title, string key) { input.RightClick(List(), At(Row(title)), 500); Choose(key); }
            NoteDocument Doc(Guid id) => vm.Notes.Find(id)!.Document;
            int Children(Guid id) => vm.Notes.Items.Count(n => n.Document.ParentNoteId == id);
            // The page's icon on its card, before its title, and the same in the card's scroll tile.
            void IconOnCard(Guid id, Scriblucent.Icons.AppIconKind kind)
            {
                Pump(400);
                if (ControlTree(Card(id)).OfType<LibraryCard>().FirstOrDefault() is not { } note) { Check(false, "the card with an icon is not shown"); return; }
                var shown = ControlTree(note).OfType<Scriblucent.Icons.AppIcon>().FirstOrDefault(i => i.Kind == kind && i.IsVisible);
                var title = ControlTree(note).OfType<TextBlock>().First(t => t.Text == Doc(id).Title);
                if (shown is null) { Check(false, $"the card shows no {kind} icon"); return; }
                Check(shown.TranslatePoint(new Point(shown.ActualWidth, 0), title).X <= 0.5,
                    $"the card shows the page's {kind} icon just before its title");
                SaveControlCapture(note, $"page-icon-card-live-{theme}");
                SaveControlCapture(Dashboard(), $"page-icon-dashboard-{theme}");
            }
            System.Windows.Controls.Primitives.Popup? IconCard() => PresentationSource.CurrentSources.OfType<HwndSource>()
                .Select(s => s.RootVisual).OfType<FrameworkElement>().Select(v => v.Parent ?? LogicalTreeHelper.GetParent(v)).OfType<System.Windows.Controls.Primitives.Popup>()
                .FirstOrDefault(p => p.IsOpen && p.Child is Border { Child: Grid });
            var schedule = (FrameworkElement)main.FindName("NoteSchedulePanelControl");

            foreach (var onDashboard in share switch { "card" => [true], "row" => [false], _ => new[] { true, false } })
            {
                var where = onDashboard ? "card" : "row";
                void On(Guid id, string title, string key) { if (onDashboard) OnCard(id, key); else OnRow(title, key); }
                Console.WriteLine(onDashboard ? " on a card:" : " on a row:");

                var before = Tabs();
                On(errands.Id, "Errands", "Open");
                Check(FrontTab() == "Errands", $"Open, on a {where}, opens the page in front (front '{FrontTab()}')");
                var front = FrontTab();
                On(recipes.Id, "Recipes", "OpenInNewTab");
                Check(HasTab(recipes.Id) && FrontTab() == front, $"Open in new tab, on a {where}, opens it behind (front '{FrontTab()}')");
                var kids = Children(errands.Id);
                On(errands.Id, "Errands", "NewSubpage");
                Check(Children(errands.Id) == kids + 1, $"New subpage, on a {where}, adds a page under it ({kids}→{Children(errands.Id)})");

                On(errands.Id, "Errands", "AddToFavorites"); Pump(300);
                var made = Doc(errands.Id).IsPinned;
                On(errands.Id, "Errands", "RemoveFromFavorites"); Pump(300);
                Check(made && !Doc(errands.Id).IsPinned, $"Add to / Remove from favorites, on a {where}, set and clear the favourite");

                using (new KeptClipboard())
                {
                    Clipboard.Clear();
                    On(errands.Id, "Errands", "CopyLink"); Pump(300);
                    Check(Clipboard.GetText() == $"scriblucent-note://{errands.Id}", $"Copy link, on a {where}, puts the page's link on the clipboard");
                }

                On(errands.Id, "Errands", "PageIconMenu"); Pump(400);
                var card = IconCard();
                var choice = onDashboard ? 0 : 1;
                var pick = card is null ? null : ControlTree(card.Child).OfType<Button>().Skip(choice).FirstOrDefault();
                if (pick is not null) { input.Move(pick, new Point(16, 16)); Pump(120); input.Click(pick, new Point(16, 16), 600); }
                Check(pick is not null && Doc(errands.Id).Icon == Scriblucent.Icons.MindMapNodeIconCatalog.PickerKinds[choice].ToString(),
                    $"Icon…, on a {where}, offers the icon card and sets the page's icon ({Doc(errands.Id).Icon ?? "none"})");
                if (onDashboard) IconOnCard(errands.Id, Scriblucent.Icons.MindMapNodeIconCatalog.PickerKinds[choice]);

                if (onDashboard)
                {
                    var renamed = AnswerNextDialog(primary: false);
                    On(errands.Id, "Errands", "RenameApply"); Pump(600);
                    Check(renamed() && answeredOwner == main, "Rename, on a card, asks for the name over the dashboard");
                }
                else
                {
                    OnRow("Errands", "RenameApply"); Pump(400);
                    var field = Keyboard.FocusedElement as TextBox;
                    Check(field is not null && tree.IsAncestorOf(field) && field.Text == "Errands", "Rename, on a row, edits the name in place");
                    if (field is not null) { input.Key(field, Key.Escape, 300); }
                }

                var moveAsked = AnswerNextDialog(primary: false);
                On(errands.Id, "Errands", "MoveTo"); Pump(600);
                Check(moveAsked() && answeredOwner == (onDashboard ? (Window)main : window), $"Move to…, on a {where}, asks where over its own window");

                var copies = vm.Notes.Items.Count(n => n.Document.Title.StartsWith("Errands") && n.Document.Id != errands.Id && n.Document.ParentNoteId is null);
                On(errands.Id, "Errands", "Duplicate"); Pump(600);
                var copiesNow = vm.Notes.Items.Count(n => n.Document.Title.StartsWith("Errands") && n.Document.Id != errands.Id && n.Document.ParentNoteId is null);
                Check(copiesNow == copies + 1, $"Duplicate, on a {where}, copies the page ({copies}→{copiesNow})");

                var infoShown = AnswerNextDialog(primary: false);
                On(errands.Id, "Errands", "Info"); Pump(600);
                Check(infoShown() && answeredOwner == (onDashboard ? (Window)main : window), $"Info, on a {where}, shows over its own window ({answeredOwner?.GetType().Name ?? "none"})");

                On(errands.Id, "Errands", "CalendarAssignMenu"); Pump(900);
                // Over the window it was asked from: the editor sits above the dashboard that owns it.
                var asked = (Scriblucent.Views.NoteSchedulePanel)(onDashboard ? schedule : (FrameworkElement)window.FindName("SchedulePanel"));
                var other = (FrameworkElement)(onDashboard ? (FrameworkElement)window.FindName("SchedulePanel") : schedule);
                Check(asked.IsVisible && !other.IsVisible && asked.ActualWidth > 300, $"Schedule in calendar…, on a {where}, opens the schedule over its own window");
                if (!onDashboard) SaveControlCapture((FrameworkElement)window.Content, $"schedule-over-editor-{theme}");
                asked.HideAnimated(); Pump(700);

                On(plans.Id, "Plans", "RemoveFromGroup"); Pump(700);
                Check(Doc(plans.Id).GroupId is null, $"Remove from group, on a {where}, takes it out of its group");
                vm.Notes.MovePage(plans.Id, parent: null, group: biology); Pump(500);

                On(recipes.Id, "Recipes", "SelectMultiple"); Pump(500);
                var choosing = onDashboard ? vm.DashboardSelection.IsActive && vm.DashboardSelection.Contains(recipes.Id) : model.IsSelecting && model.Selected.Contains(recipes.Id);
                Check(choosing, $"Select items, on a {where}, starts choosing with that page");
                if (onDashboard) { vm.DashboardSelection.End(); } else model.EndSelecting();
                Pump(400);
            }

            var leaf = recipes.Id;
            // Open in a tab, the page's editor asks before it closes.
            var closeAsked = AnswerNextDialog(primary: true);
            OnCard(leaf, "Delete"); Pump(1500);
            closeAsked(); Check(vm.Notes.Find(leaf) is null, "Delete, on a card, trashes the page");
            OnRow("Errands", "Delete"); Pump(1200);
            Check(vm.Notes.Find(errands.Id) is null, "Delete, on a row, trashes the page");
        }
        catch (Exception error) { failures.Add("stopped: " + error.Message); Console.WriteLine(error); }
    kinds:
        try
        {
            // ---- The other dashboards' cards answer a press the same way ---------------------------
            foreach (var kind in pagesOnly ? [] : new[] { "Flashcards", "Quizzes", "MindMaps" })
            {
                Console.WriteLine($"A press is a press, on {kind}:");
                (kind == "Flashcards" ? vm.ShowFlashcardsCommand : kind == "Quizzes" ? vm.ShowQuizzesCommand : vm.ShowMindMapsCommand).Execute(null);
                WaitLoading(() => vm.ActiveDashboard == kind && vm.IsActiveDashboardReady && loading.Visibility == Visibility.Collapsed, 30000); Pump(800);
                var ids = new List<Guid>();
                for (var n = 1; n <= 12; n++)
                {
                    var id = Guid.NewGuid(); ids.Add(id); var title = $"{kind} {n:00}";
                    var saved = kind switch
                    {
                        "Flashcards" => vm.FlashcardSets.CommitFromEditor(new FlashcardSetDocument { Id = id, Title = title, Cards = [new FlashcardItem { Question = "Cell?", Answer = "Unit of life." }] }),
                        "Quizzes" => vm.Quizzes.CommitFromEditor(new QuizDocument { Id = id, Title = title }),
                        _ => vm.MindMaps.CommitFromEditor(new MindMapDocument { Id = id, Title = title, Root = new MindMapNode { Text = title, NodeShape = "Rounded" } })
                    };
                    if (!saved) throw new Exception($"{title} was not saved.");
                }
                Pump(1200); vm.Notes.SortKey = "title-asc"; Pump(600);
                input.Click(Card(ids[1]), Middle(Card(ids[1])), 2000);
                Check(FrontTab() == $"{kind} 02", $"a click opens the card (front '{FrontTab()}')");
                var before = Tabs();
                input.Modifiers = ModifierKeys.Control; input.Click(Card(ids[3]), Middle(Card(ids[3])), 1500); input.Modifiers = ModifierKeys.None;
                Check(HasTab(ids[3]) && Tabs() == before + 1 && FrontTab() == $"{kind} 02" && !vm.DashboardSelection.IsActive, $"Ctrl+click opens it behind (front '{FrontTab()}')");
                input.MiddleClick(Card(ids[4]), Middle(Card(ids[4])), 1500);
                Check(HasTab(ids[4]) && Tabs() == before + 2 && FrontTab() == $"{kind} 02", $"a middle click opens it behind (front '{FrontTab()}')");
                var behind = window.Sessions.First(s => s.Key.Id == ids[3]);
                tabs.SelectedItem = tabs.Items.OfType<TabItem>().First(t => t.ToolTip as string == $"{kind} 04"); Pump(1500);
                Check(behind.Content is FrameworkElement { IsVisible: true, ActualHeight: > 200 }, "a tab opened behind shows its document when chosen");
                input.Modifiers = ModifierKeys.Shift; input.Click(Card(ids[6]), Middle(Card(ids[6])), 600); input.Modifiers = ModifierKeys.None;
                Check(vm.DashboardSelection.Count == 3 && ids.Skip(4).Take(3).All(vm.DashboardSelection.Contains), $"Shift+click picks from the card last pressed ({vm.DashboardSelection.Count} chosen)");
                input.Key(Card(ids[6]), Key.Escape, 600);
                Check(!vm.DashboardSelection.IsActive, "Escape stops choosing");
                Card(ids[7]).Focus(); Pump(200);
                input.Modifiers = ModifierKeys.Control; input.Key(Card(ids[7]), Key.Enter, 1500); input.Modifiers = ModifierKeys.None;
                Check(HasTab(ids[7]) && FrontTab() == $"{kind} 04", $"Ctrl+Enter opens it behind (front '{FrontTab()}')");
                var renamed = AnswerNextDialog(primary: true, name: $"{kind} 08 renamed");
                input.Key(Card(ids[7]), Key.F2, 2000);
                Check(renamed() && Card(ids[7]).SelectionLabel == $"{kind} 08 renamed" && window.Sessions.First(s => s.Key.Id == ids[7]).Editor.WorkspaceTitle == $"{kind} 08 renamed",
                    $"F2 renames it, and its tab ('{Card(ids[7]).SelectionLabel}')");
                Card(ids[8]).Focus(); Pump(200);
                input.Key(Card(ids[8]), Key.Delete, 2500);
                Check(Find(ids[8]) is null, "Delete trashes it");
                // The keyboard falls back to the window when its card goes.
                input.Modifiers = ModifierKeys.Control; input.Key((FrameworkElement)(Keyboard.FocusedElement ?? main), Key.A, 600); input.Modifiers = ModifierKeys.None;
                Check(vm.DashboardSelection.Count == 11, $"Ctrl+A chooses every card, a card just gone ({vm.DashboardSelection.Count} chosen)");
                Check(Shown().All(f => OutlineOff(f) < 1.5), $"a chosen card's outline sits on its edge (off by {string.Join(", ", Shown().Select(f => OutlineOff(f).ToString("0")))})");
                vm.DashboardSelection.End(); Pump(500);
                // A card half out of view, pressed, stays under the pointer.
                var list = Scroller(); var half = Card(ids[9]);
                list.ScrollToVerticalOffset(list.VerticalOffset + half.TranslatePoint(new Point(0, half.ActualHeight * 0.6), list).Y); Pump(900);
                var at = list.VerticalOffset; var partly = half.TranslatePoint(new Point(), list).Y < -20;
                input.Modifiers = ModifierKeys.Control; input.Click(half, new Point(half.ActualWidth / 2, half.ActualHeight * 0.85), 1200); input.Modifiers = ModifierKeys.None;
                Check(partly && HasTab(ids[9]) && Math.Abs(list.VerticalOffset - at) < 1, $"a card half out of view does not move when pressed (scrolled {list.VerticalOffset - at:0}, cut off {partly})");
                list.ScrollToVerticalOffset(0); Pump(600);
                // Tab goes from a card through its own buttons to the next card, which shows it has the keyboard.
                var first = Card(ids[1]); first.Focus(); Pump(200); var stops = new List<string>(); CollectionSelectionFrame? next = null;
                while (next is null && stops.Count < 6)
                {
                    input.Key((FrameworkElement)(Keyboard.FocusedElement ?? main), Key.Tab, 300);
                    stops.Add(Keyboard.FocusedElement?.GetType().Name ?? "nothing"); next = Keyboard.FocusedElement as CollectionSelectionFrame;
                }
                Pump(300); if (kind == "Flashcards") SaveControlCapture(Dashboard(), $"focus-{kind}-{theme}");
                Check(next is { ShowsKeyboardFocus: true } && !ReferenceEquals(next, first) && OutlineOff(next) < 1.5 && !stops.Contains(nameof(DashboardTileHost)),
                    $"Tab reaches the next card, outlined on its edge ({string.Join(" → ", stops)}, off by {(next is null ? -1 : OutlineOff(next)):0})");
                PressIsAPress(ids[0], $"{kind} 01", ids[2]);
            }
        }
        catch (Exception error) { failures.Add("stopped: " + error.Message); Console.WriteLine(error); }
        finally
        {
            Console.WriteLine(failures.Count == 0 ? "All consistency checks pass." : $"{failures.Count} differ:\n  " + string.Join("\n  ", failures));
            watchdog.Stop();
            window.Close(); main.Close();
        }
        if (failures.Count > 0) throw new Exception($"{failures.Count} consistency checks differ.");
    }
}
