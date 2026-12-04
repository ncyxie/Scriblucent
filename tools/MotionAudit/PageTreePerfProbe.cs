using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Scriblucent;
using Scriblucent.Models;
using Scriblucent.Services;
using Scriblucent.ViewModels;

internal static partial class Program
{
    [DllImport("kernel32.dll")] private static extern bool QueryThreadCycleTime(IntPtr thread, out ulong cycles);
    [DllImport("kernel32.dll")] private static extern IntPtr GetCurrentThread();
    private static double _cyclesPerMs;

    private static ulong ThreadCycles() { QueryThreadCycleTime(GetCurrentThread(), out var c); return c; }

    /// <summary>How many of this thread's cycles make a millisecond of its work, measured by spinning.</summary>
    private static void CalibrateCycles()
    {
        if (_cyclesPerMs > 0) return;
        var c = ThreadCycles(); var clock = Stopwatch.StartNew();
        while (clock.ElapsedMilliseconds < 120) { }
        _cyclesPerMs = (ThreadCycles() - c) / clock.Elapsed.TotalMilliseconds;
    }

    /// <summary>Until everything queued has run (input, layout, render preparation): what a person
    /// waits for after acting. Twice, as work queued by work runs too.</summary>
    private static void SettleUi()
    {
        for (var i = 0; i < 2; i++)
        {
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(() => frame.Continue = false, DispatcherPriority.ApplicationIdle);
            Dispatcher.PushFrame(frame);
        }
    }

    private sealed record Timing(string Name, double SettleMs, double CpuMs);

    /// <summary>
    /// The pages tree timed as it is used, with real input: the panel opening docked and floating,
    /// a row clicked, a page folded and unfolded by keyboard, a search keystroke, the pointer
    /// travelling over rows, the wheel, and a note's autosave with the panel open and closed, on
    /// seeded libraries (1,000 and 20,000 pages). UI-thread work is counted in the thread's own
    /// cycles: everything it did, input and layout included, none of its waiting.
    /// `--budgets` fails the run on any of the rebuild's budgets.
    /// </summary>
    private static void ProbePageTreePerf()
    {
        CalibrateCycles();
        var enforce = Environment.GetCommandLineArgs().Contains("--budgets");
        var report = new List<string>();
        void Mark(string line) { Console.WriteLine(line); report.Add(line); File.WriteAllLines(Path.Combine(_output, "page-tree-perf.txt"), report); }
        Mark(FormattableString.Invariant($"cycles per ms: {_cyclesPerMs:F0}; render mode: {RenderOptions.ProcessRenderMode}"));
        var failures = new List<string>();
        var previousSettings = AppSettingsService.SettingsDirectoryOverride;
        try
        {
            foreach (var size in (Environment.GetEnvironmentVariable("SCRIBLUCENT_TREE_SIZES") ?? "1000,20000").Split(',').Select(int.Parse))
                PerfOneLibrary(size, Mark, (name, value, budget) =>
                {
                    if (value <= budget) return;
                    var line = FormattableString.Invariant($"over budget at {size}: {name} {value:F1} > {budget:F1}");
                    failures.Add(line); Mark("  " + line);
                });
        }
        finally { AppSettingsService.SettingsDirectoryOverride = previousSettings; }
        Mark(failures.Count == 0 ? "All within budget." : $"{failures.Count} over budget.");
        if (enforce && failures.Count > 0) throw new Exception("Page tree over budget: " + string.Join("; ", failures));
    }

    /// <summary>A library shaped like real use: groups of top-level pages, subpages up to four deep.</summary>
    private static (MainViewModel Vm, NoteCardViewModel Deep, NoteCardViewModel Other, NoteCardViewModel Wide) SeedPageLibrary(int size, string store)
    {
        Directory.CreateDirectory(store);
        AppSettingsService.SettingsDirectoryOverride = store;
        var preferences = AppSettingsService.Load(); preferences.NoteNavigatorPinned = false; preferences.ExpandedNotePages.Clear(); AppSettingsService.Save(preferences);
        var vm = new MainViewModel(new AppSettings { EnableAutoSave = false, EnableAiFeatures = false }, false, false) { PersistenceDirectoryOverride = store };
        var random = new Random(7);
        var groups = Enumerable.Range(0, 12).Select(i => Guid.NewGuid()).ToArray();
        var docs = new List<NoteDocument>(size); var depth = new List<int>(size);
        var roots = Math.Max(24, size / 25);
        for (var i = 0; i < size; i++)
        {
            var doc = new NoteDocument { Title = $"Planning {i:D5} " + (i % 7 == 0 ? "biology" : i % 5 == 0 ? "history" : "notes"), Content = "<p>Seeded page.</p>", SearchablePreview = "Seeded page." };
            if (i < roots) { doc.GroupId = i % 13 == 12 ? null : groups[i % 12]; depth.Add(0); }
            else
            {
                int parent; do parent = random.Next(i); while (depth[parent] >= 4);
                doc.ParentNoteId = docs[parent].Id; doc.GroupId = docs[parent].GroupId; depth.Add(depth[parent] + 1);
            }
            docs.Add(doc);
        }
        void Ignore(NoteCardViewModel _) { }
        var cards = docs.Select(d => new NoteCardViewModel(d, Ignore, Ignore, Ignore, Ignore)).ToList();
        for (var g = 0; g < groups.Length; g++)
            vm.NoteGroups.Add(new NoteGroupViewModel(groups[g], $"Group {g}", "#FF6C8EBF", Array.Empty<NoteCardViewModel>()));
        ((BulkObservableCollection<NoteCardViewModel>)vm.Notes).AddRange(cards);
        // The deepest page, the top-level page with the most children, and another top-level page.
        var deep = cards[Enumerable.Range(0, size).Where(i => depth[i] >= 3).First()];
        var childCount = docs.Where(d => d.ParentNoteId is not null).GroupBy(d => d.ParentNoteId!.Value).ToDictionary(g => g.Key, g => g.Count());
        var wide = cards.Take(roots).OrderByDescending(c => childCount.GetValueOrDefault(c.Document.Id)).First();
        var other = cards.Take(roots).First(c => c != wide && c.Document.GroupId == wide.Document.GroupId);
        return (vm, deep, other, wide);
    }

    private static void PerfOneLibrary(int size, Action<string> mark, Action<string, double, double> budget)
    {
        var store = Path.Combine(_output, $"perf-{size}");
        LoadResources("Light");
        var (vm, deep, other, wide) = SeedPageLibrary(size, store);
        var input = new PostedInput(_ => SettleUi());
        double Median(IEnumerable<double> values) { var v = values.OrderBy(x => x).ToArray(); return v.Length == 0 ? 0 : v[v.Length / 2]; }

        Timing Time(string name, Action action, int tailMs = 0)
        {
            var c = ThreadCycles(); var clock = Stopwatch.StartNew();
            action(); SettleUi();
            var settle = clock.Elapsed.TotalMilliseconds;
            if (tailMs > 0) Pump(tailMs);
            return new Timing(name, settle, (ThreadCycles() - c) / _cyclesPerMs);
        }
        // Until the first frame with the result is laid out and drawn (the motion that follows,
        // the panel's width easing open, is design and not counted).
        Timing FirstFrame(string name, Action action, int tailMs = 0)
        {
            var c = ThreadCycles(); var clock = Stopwatch.StartNew();
            action();
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(() => frame.Continue = false, DispatcherPriority.Loaded);
            Dispatcher.PushFrame(frame);
            var result = new Timing(name, clock.Elapsed.TotalMilliseconds, (ThreadCycles() - c) / _cyclesPerMs);
            if (tailMs > 0) Pump(tailMs);
            return result;
        }
        void Report(string name, IReadOnlyList<Timing> runs, double? settleBudget = null, double? cpuBudget = null)
        {
            var settle = Median(runs.Select(r => r.SettleMs)); var cpu = Median(runs.Select(r => r.CpuMs));
            mark(FormattableString.Invariant($"{size,6} {name,-34} settle median={settle,7:F1}ms max={runs.Max(r => r.SettleMs),7:F1}ms | ui work median={cpu,7:F1}ms max={runs.Max(r => r.CpuMs),7:F1}ms ({runs.Count} runs)"));
            if (settleBudget is { } s) budget(name + " settle", settle, s);
            if (cpuBudget is { } w) budget(name + " work", cpu, w);
        }

        // Autosave before any window exists: what a save costs with no tree at all.
        var saveAlone = Enumerable.Range(0, 3).Select(_ => { deep.Document.Content += " "; return Time("save", () => vm.TrySaveNotes(), 400); }).ToList();
        Report("autosave, no window (baseline)", saveAlone);
        var baselineSave = Median(saveAlone.Select(r => r.CpuMs));

        var window = new EditorWorkspaceWindow { DataContext = vm, Width = 1400, Height = 860, Left = 40, Top = 20 };
        _app.MainWindow = window; window.Show();
        window.OpenOrFocusNote(other, vm, false); window.OpenOrFocusNote(deep, vm, false); Pump(2600);
        NoteMotionNative.BringToForeground(window); Pump(300);
        var tabs = (TabControl)window.FindName("EditorTabs"); var toggle = (FrameworkElement)tabs.Template.FindName("PagesToggle", tabs);
        var host = (FrameworkElement)window.FindName("PagesHost");
        var search = (TextBox)window.FindName("PagesSearch");
        bool Open() => (bool)typeof(EditorWorkspaceWindow).GetField("_pagesOpen", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.GetValue(window)!;
        ListBox List() => Scriblucent.Controls.CollectionSelectionFrame.Descendants(host).OfType<ListBox>().First();
        Guid? RowId(object? row)
        {
            if (row is null) return null;
            var type = row.GetType();
            if (type.GetProperty("Id", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic)?.GetValue(row) is Guid id) return id;
            return (type.GetProperty("Page", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic)?.GetValue(row) as NoteDocument)?.Id;
        }
        ListBoxItem? RowFor(Guid id)
        {
            var list = List();
            var item = list.Items.Cast<object>().FirstOrDefault(r => RowId(r) == id);
            if (item is null) return null;
            list.ScrollIntoView(item); SettleUi();
            return list.ItemContainerGenerator.ContainerFromItem(item) as ListBoxItem;
        }
        Point Middle(FrameworkElement e) => new(e.ActualWidth / 2, e.ActualHeight / 2);
        Point TitleSpot(FrameworkElement e) => new(Math.Min(e.ActualWidth - 60, 90), e.ActualHeight / 2);

        try
        {
            // Docked: the toggle opens and closes the panel.
            var openDocked = new List<Timing>(); var closeDocked = new List<Timing>(); var openDockedFrame = new List<Timing>();
            for (var i = 0; i < 5; i++)
            {
                // The toggle opens the pages through the app's main window, not hosted here: what it calls.
                if (i % 2 == 0) openDocked.Add(Time("open", () => window.ShowPageNavigator(), 500));
                else openDockedFrame.Add(FirstFrame("open", () => window.ShowPageNavigator(), 500));
                if (!Open()) throw new Exception("The toggle did not open the pages.");
                closeDocked.Add(Time("close", () => input.Click(toggle, Middle(toggle)), 500));
            }
            Report("open panel, docked (with motion)", openDocked);
            Report("open panel, docked, first frame", openDockedFrame, settleBudget: size >= 20000 ? 40 : 15);
            Report("close panel, docked", closeDocked);
            window.ShowPageNavigator(); Pump(600);
            var list = List();
            var realized = Scriblucent.Controls.CollectionSelectionFrame.Descendants(list).OfType<ListBoxItem>().Count();
            mark(FormattableString.Invariant($"{size,6} realized rows                      {realized} of {list.Items.Count}"));

            // A click on a row of a page open in a tab: the tab comes forward.
            var rowOther = RowFor(other.Document.Id) ?? throw new Exception("The other page has no row.");
            var clicks = new List<Timing>();
            for (var i = 0; i < 6; i++)
            {
                var target = i % 2 == 0 ? other : deep;
                var row = RowFor(target.Document.Id) ?? throw new Exception("No row for " + target.Document.Title);
                clicks.Add(Time("click", () => input.Click(row, TitleSpot(row)), 300));
            }
            var switches = new List<Timing>();
            for (var i = 0; i < 6; i++)
            {
                var target = i % 2 == 0 ? other : deep;
                switches.Add(Time("switch", () => window.FocusDocument(new EditorDocumentKey(EditorDocumentKind.Note, target.Document.Id)), 300));
            }
            Report("click a row (tab comes forward)", clicks);
            Report("same tab switch, no tree (baseline)", switches);
            budget("click a row, tree work", Median(clicks.Select(c => c.CpuMs)) - Median(switches.Select(c => c.CpuMs)), 5);

            // Fold and unfold the widest page by keyboard.
            var wideRow = RowFor(wide.Document.Id) ?? throw new Exception("No row for the widest page.");
            var tree = (Scriblucent.Controls.PageTree.PageTreeView)window.FindName("PagesTree");
            list = List();
            var folds = new List<Timing>(); var unfolds = new List<Timing>(); var unfoldsMotion = new List<Timing>();
            // Keys reach the list as posted messages, processed without settling (the first frame
            // is what is timed; the children's stagger after it is design, reported apart).
            var keys = new PostedInput(_ =>
            {
                var handled = new DispatcherFrame();
                Dispatcher.CurrentDispatcher.BeginInvoke(() => handled.Continue = false, DispatcherPriority.Background);
                Dispatcher.PushFrame(handled);
            });
            tree.FocusRow(wide.Document.Id); SettleUi();
            input.Key(list, Key.Right); Pump(200);
            for (var i = 0; i < 6; i++)
            {
                tree.FocusRow(wide.Document.Id); SettleUi();
                folds.Add(FirstFrame("fold", () => keys.Key(list, Key.Left), 300));
                tree.FocusRow(wide.Document.Id); SettleUi();
                if (i % 2 == 0) unfolds.Add(FirstFrame("unfold", () => keys.Key(list, Key.Right), 300));
                else unfoldsMotion.Add(Time("unfold", () => keys.Key(list, Key.Right), 300));
            }
            Report("fold a page (Left), first frame", folds, cpuBudget: 8);
            Report("unfold a page (Right), first frame", unfolds, cpuBudget: 8);
            Report("unfold, with the stagger", unfoldsMotion);

            // Search: each keystroke, its work counted until the list has settled after any delay.
            input.Click(search, new Point(20, search.ActualHeight / 2)); Pump(100);
            var keystrokes = new List<Timing>();
            foreach (var c in "biolo") keystrokes.Add(Time("key", () => input.Type(search, c.ToString(), 0), 350));
            Report("search keystroke", keystrokes, cpuBudget: 16);
            search.Text = ""; Pump(400);

            // Move to…: listing every place a page may go, and narrowing it as a person types.
            var moving = new[] { deep.Document.Id };
            var listings = Enumerable.Range(0, 3).Select(_ => Time("move list", () => PageMoveDestinations.For(vm, moving))).ToList();
            Report("move dialog: list its places", listings, cpuBudget: size >= 20000 ? 40 : 15);
            var allPlaces = PageMoveDestinations.For(vm, moving);
            var finds = new[] { "b", "bi", "bio", "biol", "biolo" }.Select(q => Time("move search", () => PageMoveDestinations.Search(allPlaces, q))).ToList();
            Report("move dialog: search keystroke", finds, cpuBudget: 16);

            // The pointer travelling down the rows, a move each frame. The tree's own work is what
            // runs as the move passes through the window to the list (its handlers, and any
            // ancestor's), timed apart from the frames that draw the hover face's motion after it
            // (the sidebar button's, ported: design, as the panel's easing open is).
            list = List();
            var moves = new List<Timing>(); var handled = new List<double>();
            var routed = new Stopwatch(); var routing = false;
            MouseEventHandler enter = (_, _) => { routing = true; routed.Restart(); };
            MouseEventHandler leave = (_, _) => { if (routing) { routing = false; handled.Add(routed.Elapsed.TotalMilliseconds); } };
            window.AddHandler(UIElement.PreviewMouseMoveEvent, enter, true);
            list.AddHandler(UIElement.PreviewMouseMoveEvent, leave, true);
            input.Move(list, new Point(120, 8)); handled.Clear();
            for (var y = 12.0; y < Math.Min(list.ActualHeight - 8, 520); y += 9)
            {
                var at = y;
                moves.Add(Time("move", () => input.Move(list, new Point(120, at), 1, 0), 0));
                Pump(16);
            }
            window.RemoveHandler(UIElement.PreviewMouseMoveEvent, enter);
            list.RemoveHandler(UIElement.PreviewMouseMoveEvent, leave);
            Report("pointer move over rows, with its frames", moves);
            mark(FormattableString.Invariant($"{size,6} {"pointer move over rows, tree's work",-34} median={Median(handled),7:F2}ms max={(handled.Count > 0 ? handled.Max() : 0),7:F2}ms ({handled.Count} moves)"));
            budget("pointer move over rows, tree's work", Median(handled), 1);

            // The wheel: frames while scrolling.
            var intervals = new List<double>(); var last = Stopwatch.GetTimestamp();
            EventHandler tick = (_, _) => { var now = Stopwatch.GetTimestamp(); intervals.Add(Stopwatch.GetElapsedTime(last, now).TotalMilliseconds); last = now; };
            var wheel = Time("wheel", () =>
            {
                CompositionTarget.Rendering += tick; last = Stopwatch.GetTimestamp();
                for (var i = 0; i < 16; i++) { input.Wheel(list, new Point(120, 200), i < 8 ? -120 : 120, 0); Pump(60); }
                Pump(400);
                CompositionTarget.Rendering -= tick;
            });
            var ordered = intervals.Skip(1).OrderBy(x => x).ToArray();
            mark(FormattableString.Invariant($"{size,6} wheel scroll                       frames={ordered.Length} p90={(ordered.Length > 0 ? ordered[(int)(ordered.Length * .9)] : 0):F1}ms max={(ordered.Length > 0 ? ordered[^1] : 0):F1}ms over16.7={ordered.Count(x => x > 16.7)} | ui work={wheel.CpuMs:F1}ms"));

            // A note's text autosaved: the tree's part of it, open and closed.
            var saveOpen = Enumerable.Range(0, 3).Select(_ => { deep.Document.Content += " "; return Time("save", () => vm.TrySaveNotes(), 400); }).ToList();
            Report("autosave, panel open", saveOpen);
            budget("autosave, panel open, tree work", Median(saveOpen.Select(r => r.CpuMs)) - baselineSave, 1);
            input.Click(toggle, Middle(toggle)); Pump(600);
            var saveClosed = Enumerable.Range(0, 3).Select(_ => { deep.Document.Content += " "; return Time("save", () => vm.TrySaveNotes(), 400); }).ToList();
            Report("autosave, panel closed", saveClosed);
            budget("autosave, panel closed, tree work", Median(saveClosed.Select(r => r.CpuMs)) - baselineSave, 1);

            // Floating: a narrow window opens the panel as a card above the page.
            window.Width = 1080; Pump(800);
            var openFloating = new List<Timing>(); var openFloatingFrame = new List<Timing>();
            for (var i = 0; i < 5; i++)
            {
                if (i % 2 == 0) openFloating.Add(Time("open", () => window.ShowPageNavigator(), 500));
                else openFloatingFrame.Add(FirstFrame("open", () => window.ShowPageNavigator(), 500));
                if (!Open()) throw new Exception("The toggle did not open the floating pages.");
                input.Key(List(), Key.Escape); Pump(500);
                if (Open()) { input.Click(toggle, Middle(toggle)); Pump(500); }
            }
            Report("open panel, floating (with motion)", openFloating);
            Report("open panel, floating, first frame", openFloatingFrame, settleBudget: size >= 20000 ? 40 : 15);
        }
        finally { window.Close(); Pump(300); }
    }
}
