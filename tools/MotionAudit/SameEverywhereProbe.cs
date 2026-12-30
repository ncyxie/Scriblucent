using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using Scriblucent;
using Scriblucent.Animations;
using Scriblucent.Behaviors;
using Scriblucent.Controls;
using Scriblucent.Library;
using Scriblucent.Localization;
using Scriblucent.Models;
using Scriblucent.Services;
using Scriblucent.ViewModels;
using Scriblucent.Views;
using Scriblucent.Views.Dashboards;
using static PageTreeHands;

internal static partial class Program
{
    /// <summary>
    /// One long session on one dashboard, the same for each: --same-everywhere --kind=Note|Flashcards|Quiz|MindMap
    /// [--part=groups|cards|several|looking]
    /// [--dark] [--lt] [--narrow] [--real-pointer]. The four libraries hold the same titles in the same groups, so
    /// what each run writes (same-Kind-part.txt) can be laid beside the others: they must read alike. After every step
    /// the screen must show what the library holds; what can be undone is undone and done again.
    /// With --real-pointer (the desktop people work on) cards are carried by the mouse through the system's own drag.
    /// </summary>
    private static void ProbeSameEverywhere()
    {
        var args = Environment.GetCommandLineArgs();
        var kind = Enum.Parse<EditorDocumentKind>(args.First(a => a.StartsWith("--kind="))["--kind=".Length..]);
        var theme = args.Contains("--dark") ? "Dark" : "Light"; var narrow = args.Contains("--narrow");
        var part = args.FirstOrDefault(a => a.StartsWith("--part="))?["--part=".Length..];
        if (part is not (null or "groups" or "cards" or "several" or "looking")) throw new ArgumentException("No such part: " + part);
        var store = Path.Combine(_output, $"same-{kind}-{Guid.NewGuid().ToString("N")[..6]}"); Directory.CreateDirectory(store);
        var first = Guid.NewGuid(); var second = Guid.NewGuid();
        string[] titles = ["Alpha", "Beta", "Gamma", "Delta", "Epsilon", "Zeta", "Eta red", "Theta", "Iota red", "Kappa"];
        T Made<T>(T document, int i) where T : ILibraryDocument
        {
            document.Title = titles[i]; document.GroupId = i < 3 ? first : i < 6 ? second : null;
            document.CreatedAt = new DateTime(2026, 11, 1).AddDays(i); document.LastModified = new DateTime(2026, 12, 1).AddDays((i * 7) % 10);
            if (i is 0 or 6) document.Tags = ["school"];
            return document;
        }
        IEnumerable<int> all = Enumerable.Range(0, titles.Length);
        LibraryGroupData[] kept = [new() { GroupId = first, Name = "First", NameVersion = 1, SortOrder = 0 }, new() { GroupId = second, Name = "Second", NameVersion = 1, SortOrder = 1 }];
        void Write<T>(string file, T data) => File.WriteAllText(Path.Combine(store, file), JsonSerializer.Serialize(data));
        Write("notes.json", new NotesStoreData { Notes = [.. all.Select(i => Made(new NoteDocument { Content = "<p>A few lines.</p>", SearchablePreview = "A few lines." }, i))], Groups = [.. kept] });
        Write("flashcard-sets.json", new { Sets = all.Select(i => Made(new FlashcardSetDocument(), i)).ToList(), Groups = kept });
        Write("quizzes.json", new { Quizzes = all.Select(i => Made(new QuizDocument(), i)).ToList(), Groups = kept });
        Write("mind-maps.json", new { Maps = all.Select(i => Made(NewDocumentDefaults.MindMap(), i)).ToList(), Groups = kept });

        AppSettingsService.SettingsDirectoryOverride = store;
        ThemeManager.SetTheme(theme); LoadNativeControlResources(theme); LocalizationService.SetCulture(args.Contains("--lt") ? "lt" : "en"); MotionPolicy.Configure(MotionPreference.Full, false);
        var failures = new List<string>(); var log = new List<string>(); var clock = System.Diagnostics.Stopwatch.StartNew();
        string L(string key) => LocalizationService.GetString(key).TrimEnd(':');
        void Say(string line) { log.Add(line); Console.WriteLine($"[{clock.Elapsed.TotalSeconds,5:0.0}] {line}"); Console.Out.Flush(); }
        void Check(bool ok, string what) { if (!ok) { failures.Add(what); Say("FAIL " + what); } }

        MainWindow main = null!; MainViewModel vm = null!; IDocumentLibrary library = null!; DashboardPage page = null!; PostedInput input = null!; AppSettings? settings = null;
        void Open()
        {
            settings ??= new AppSettings { Theme = theme, LastView = kind.Dashboard(), EnableAiFeatures = false, EnableSpellCheck = false, IsRecentSectionVisible = false, IsCalendarSectionVisible = false };
            typeof(AppSettingsService).GetField("_cachedSettings", BindingFlags.NonPublic | BindingFlags.Static)!.SetValue(null, settings);
            main = new MainWindow(settings) { Width = narrow ? 725 : 1240, Height = 900, Left = 30, Top = 10, WindowStartupLocation = WindowStartupLocation.Manual };
            _app.MainWindow = main; vm = (MainViewModel)main.DataContext; vm.PersistenceDirectoryOverride = store;
            main.Show(); NoteMotionNative.BringToForeground(main);
            SelectLoadingDashboard(vm, kind);
            var layer = (FrameworkElement)main.FindName("DashboardLoadingLayer");
            WaitLoading(() => vm.IsActiveDashboardReady && layer.Visibility == Visibility.Collapsed && !main.IsDashboardTransitionActive, 30000); Pump(600);
            library = vm.LibraryOf(kind); page = (DashboardPage)main.FindName(vm.ActiveDashboard + "DashboardView");
            input = new PostedInput(Pump); if (!PostedInput.RealPointer) PostedInput.EndSystemDragsAtOnce();
        }

        // ---- What is there, and what is seen of it ------------------------------------------------------
        ILibraryItem Item(string title) => library.Items.First(item => item.Title == title);
        LibraryGroupViewModel Group(string name) => library.Groups.First(group => group.Name == name);
        ScrollViewer Scroller() => (ScrollViewer)page.FindName("DashboardScrollViewer");
        IEnumerable<ItemsControl> Grids() => ControlTree(page).OfType<ItemsControl>().Where(list => list.IsVisible && ItemReorderBehavior.GetKind(list) == ItemReorderKind.DashboardItems);
        string Held()
        {
            var shown = library.Shown.ToList(); var lines = new List<string>();
            foreach (var group in library.Groups)
                lines.Add($"    {group.Name} ({group.BackgroundColor}{(group.Disclosure.IsExpanded ? "" : ", folded")}): {string.Join(", ", shown.Where(item => item.Document.GroupId == group.GroupId).Select(Called))}");
            lines.Add("    outside: " + string.Join(", ", shown.Where(item => item.Document.GroupId is null).Select(Called)));
            // A copy taken back stands in the trash: that is where it can be had again from.
            if (library.Trash.Where(item => !item.Title.Contains("(")).Select(item => item.Title).Order().ToList() is { Count: > 0 } trash) lines.Add("    trash: " + string.Join(", ", trash));
            return string.Join("\n", lines);
        }
        static string Called(ILibraryItem item) => item.Title + (item.Document.IsPinned ? "*" : "") + (item.Document.Tags.Count > 0 ? $" [{string.Join(" ", item.Document.Tags)}]" : "");
        // The screen from the top down: each heading's name and count, each list's cards where they lie.
        void Seen(string after)
        {
            var wrong = "";
            for (var wait = 0; wait < 3000; wait += 150)
            {
                wrong = Look(); if (wrong.Length == 0) return;
                Pump(150);
            }
            Check(false, $"{after}: {wrong}"); SaveControlCapture(main, $"same-{kind}-{failures.Count}");
        }
        static bool Dimmed(LibraryCard card) => card.IsVisible && (card.Opacity < .99 || card.Face.Opacity < .99 || CollectionSelectionFrame.For(card) is { Opacity: < .99 } || ControlTree(card).OfType<CardShadowLayer>().Any(shadow => shadow.Visibility != Visibility.Visible));
        string Look()
        {
            page.UpdateLayout(); var scroller = Scroller(); var back = scroller.VerticalOffset; var seen = new HashSet<Guid>(); var wrong = "";
            for (var offset = 0d; ; offset += scroller.ViewportHeight * .7)
            {
                if (scroller.ScrollableHeight > 1) { scroller.ScrollToVerticalOffset(offset); Pump(60); }
                // A card just come may still be fading in: given its time where it is.
                for (var waited = 0; waited < 1500 && Grids().SelectMany(ControlTree).OfType<LibraryCard>().Any(Dimmed); waited += 50) Pump(50);
                foreach (var grid in Grids())
                {
                    var cards = ControlTree(grid).OfType<LibraryCard>().Where(card => card.IsVisible && card.DataContext is ILibraryItem)
                        .Select(card => (Item: (ILibraryItem)card.DataContext, At: card.TranslatePoint(new Point(0, 0), grid), Card: card)).ToList();
                    foreach (var (item, _, card) in cards)
                    {
                        if (!seen.Add(item.Document.Id) && cards.Count(c => c.Item == item) > 1) wrong = $"{item.Title} is there twice";
                        if (Dimmed(card)) wrong = $"{item.Title} is dimmed (card {card.Opacity:0.00}, face {card.Face.Opacity:0.00}, frame {CollectionSelectionFrame.For(card)?.Opacity:0.00}; it lies {(Inside(card) ? "in" : "out of")} view)";
                        if (!library.Items.Contains(item)) wrong = $"{item.Title} is shown but gone from the library";
                    }
                    var order = cards.OrderBy(c => Math.Round(c.At.Y / ((DashboardVirtualizedCardGrid)grid).ItemCellSize.Height)).ThenBy(c => c.At.X).Select(c => c.Item).ToList();
                    if (!order.SequenceEqual(grid.Items.Cast<ILibraryItem>().Where(order.Contains))) wrong = "cards lie in another order than the list: " + string.Join(", ", cards.OrderBy(c => grid.Items.IndexOf(c.Item)).Select(c => $"{c.Item.Title} at {c.At.X:0},{c.At.Y:0}"));
                }
                if (offset + 1 >= scroller.ScrollableHeight) break;
            }
            if (scroller.ScrollableHeight > 1) { scroller.ScrollToVerticalOffset(back); Pump(60); }
            var want = library.Shown.Where(item => item.Document.GroupId is not { } id || library.GroupOf(id) is not { Disclosure.IsExpanded: false }).ToList();
            if (want.FirstOrDefault(item => !seen.Contains(item.Document.Id)) is { } missing) wrong = $"{missing.Title} is in the library but not on the screen";
            var folded = library.Shown.Except(want).FirstOrDefault(item => seen.Contains(item.Document.Id)); if (folded is not null) wrong = $"{folded.Title} shows in a folded group";
            foreach (var heading in ControlTree(page).OfType<SectionHeading>().Where(h => h.IsVisible && h.DataContext is LibraryGroupViewModel))
            {
                var group = (LibraryGroupViewModel)heading.DataContext; var count = library.Shown.Count(item => item.Document.GroupId == group.GroupId);
                if (!Equals(heading.Header, group.Name) || heading.ItemCount != count) wrong = $"the heading reads {heading.Header} {heading.ItemCount} for {group.Name} {count}";
            }
            if (_app.Windows.OfType<Window>().Count(w => w.IsVisible) > 1) wrong = "a window or the carried label stayed";
            return wrong;
        }

        // ---- Hands -------------------------------------------------------------------------------------
        T InReach<T>(Func<T?> find, string what) where T : FrameworkElement
        {
            var last = new Point(double.NaN, 0);
            for (var tries = 0; tries < 50; tries++)
            {
                if (find() is { IsVisible: true } there)
                {
                    var at = there.TranslatePoint(Middle(there), main); var hit = main.InputHitTest(at) as DependencyObject;
                    var reached = hit is not null && (ReferenceEquals(hit, there) || hit is System.Windows.Media.Visual v && there.IsAncestorOf(v));
                    if (reached && (at - last).Length < .5) return there;
                    if (!reached && tries % 6 == 0) there.BringIntoView();
                    last = at;
                }
                else if (tries % 6 == 5) { var s = Scroller(); s.ScrollToVerticalOffset(s.VerticalOffset + 200 >= s.ScrollableHeight + 100 ? 0 : s.VerticalOffset + 200); }
                Pump(60);
            }
            throw new Exception(what + " never came in reach.");
        }
        LibraryCard Card(string title) => InReach(() => Grids().SelectMany(ControlTree).OfType<LibraryCard>().FirstOrDefault(c => c.IsVisible && (c.DataContext as ILibraryItem)?.Title == title), $"The card {title}");
        SectionHeading Heading(string name) => InReach(() => ControlTree(page).OfType<SectionHeading>().FirstOrDefault(h => h.IsVisible && Equals(h.Header, name)), $"The heading {name}");
        void Until(Func<bool> ready, string what) { for (var waited = 0; !ready(); waited += 50) { if (waited > 5000) throw new Exception(what); Pump(50); } }
        string Reads(MenuItem item) => AutomationProperties.GetName(item) is { Length: > 0 } name ? name : item.Header as string ?? "?";
        void Choose(params string[] keys)
        {
            Until(() => OpenedMenu() is not null, "No menu opened."); ItemsControl menu = OpenedMenu()!;
            // As it opens its rows still move.
            Pump(150);
            foreach (var key in keys)
            {
                MenuItem? item = null; Until(() => (item = menu.Items.OfType<MenuItem>().FirstOrDefault(i => i.IsVisible && Reads(i) == L(key))) is not null, $"No '{L(key)}' in the menu: " + string.Join(", ", menu.Items.OfType<MenuItem>().Select(Reads)));
                Check(item!.IsEnabled, $"'{L(key)}' is greyed"); Pump(80);
                input.Move(item, new Point(24, item.ActualHeight / 2)); Pump(60); input.Click(item, new Point(24, item.ActualHeight / 2), 100); menu = item;
            }
        }
        void Menu(string title, params string[] keys) { var card = Card(title); input.RightClick(card, Middle(card)); Choose(keys); }
        void GroupMenu(string name, params string[] keys) { var heading = Heading(name); input.Move(heading, new Point(40, 18), 1, 120); var button = InReach(() => ControlTree(heading).OfType<CardActions>().First().Children.OfType<Button>().First(), "The group's ..."); input.Click(button, Middle(button)); Choose(keys); }
        // The next dialog is answered once it stands: a dialog holds the code that opened it.
        void Asked(Action open, Action<Window> answer)
        {
            var done = false; Exception? wrong = null; var waited = 0;
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(80) };
            timer.Tick += (_, _) =>
            {
                if (_app.Windows.OfType<Window>().FirstOrDefault(w => w.IsVisible && w.IsLoaded && w is DialogWindow) is not { } dialog) { if ((waited += 80) > 6000) { timer.Stop(); done = true; wrong = new Exception("No dialog came."); } return; }
                timer.Stop(); Pump(250);
                try { answer(dialog); var closing = System.Diagnostics.Stopwatch.StartNew(); while (dialog.IsVisible && closing.ElapsedMilliseconds < 1000) Pump(20); Console.WriteLine($"  closed after {closing.ElapsedMilliseconds} ms"); if (dialog.IsVisible) { wrong = new Exception("The dialog stayed."); dialog.Close(); } }
                catch (Exception error) { wrong = error; if (dialog.IsVisible) dialog.Close(); }
                done = true;
            };
            timer.Start(); open(); while (!done) Pump(50);
            if (wrong is not null) throw wrong;
        }
        void Typed(Window dialog, string box, string text, string yes)
        {
            var field = (TextBox)dialog.FindName(box); field.Focus(); field.SelectAll(); input.Type(field, text, 120);
            Press(Still((Button)dialog.FindName(yes)));
        }
        // A dialog's button once it has come to rest: it arrives with its card.
        static Button Still(Button button)
        {
            for (var last = new Point(double.NaN, 0); ;) { var at = button.PointToScreen(new Point()); if (at == last) return button; last = at; Pump(60); }
        }
        void Key_(Key key, ModifierKeys with = ModifierKeys.None) { input.Modifiers = with; input.Key(main, key, 120); input.Modifiers = ModifierKeys.None; Pump(250); }
        // Carried from a card (or a group's grip) onto a point of something else and let go there.
        void Carry(FrameworkElement from, object moved, Func<FrameworkElement> onto, Func<FrameworkElement, Point> where, bool group = false)
        {
            var target = onto(); var list = group ? (ItemsControl)page.FindName("GroupsItemsControl") : Grids().First(g => g.Items.Contains(moved));
            Point start = Middle(from);
            if (!from.IsVisible || !Inside(from)) throw new Exception("The carried thing and its place are not on the screen together.");
            if (PostedInput.RealPointer)
            {
                var a = from.PointToScreen(start); var b = target.PointToScreen(where(target)); var done = false;
                var hand = new Thread(() =>
                {
                    try
                    {
                        SetCursorPos((int)a.X, (int)a.Y); Thread.Sleep(120); mouse_event(2, 0, 0, 0, UIntPtr.Zero); Thread.Sleep(50);
                        for (var i = 1; i <= 24; i++) { SetCursorPos((int)(a.X + (b.X - a.X) * i / 24), (int)(a.Y + (b.Y - a.Y) * i / 24)); Thread.Sleep(9); }
                        Thread.Sleep(160);
                    }
                    finally { mouse_event(4, 0, 0, 0, UIntPtr.Zero); done = true; }
                });
                hand.Start(); while (!done) Pump(20); Pump(150); return;
            }
            var drags = PostedInput.SystemDrags;
            input.Move(from, start); input.Down(); input.Move(from, new Point(start.X + 14, start.Y + 10), 4); input.Up(40);
            Check(PostedInput.SystemDrags == drags + 1, $"pressing and moving starts carrying ({PostedInput.SystemDrags - drags} times, {vm.DashboardSelection.Count} chosen)");
            var chosen = !group && vm.DashboardSelection.IsActive ? library.Shown.Where(i => vm.DashboardSelection.Contains(i.Document.Id)).Cast<object>().ToList() : [moved];
            var data = ReorderData(list, chosen); target = onto();
            var at = target.TranslatePoint(where(target), main); var under = (main.InputHitTest(at) as FrameworkElement) ?? target; var point = main.TranslatePoint(at, list);
            if (!ReorderEvent(list, under, data, point, DragDrop.PreviewDragOverEvent).Handled) ReorderEvent(list, under, data, point, DragDrop.DragOverEvent);
            Pump(60);
            if (!ReorderEvent(list, under, data, point, DragDrop.PreviewDropEvent).Handled) ReorderEvent(list, under, data, point, DragDrop.DropEvent);
            Pump(120);
        }
        bool Inside(FrameworkElement element) { var at = element.TranslatePoint(Middle(element), Scroller()); return at.Y > 0 && at.Y < Scroller().ViewportHeight; }
        // Both ends in view first, as a person scrolls before carrying.
        void Both(FrameworkElement a, Func<FrameworkElement> b)
        {
            var other = b(); if (Inside(a) && Inside(other)) return;
            var s = Scroller(); var top = Math.Min(a.TranslatePoint(new Point(), s).Y, other.TranslatePoint(new Point(), s).Y);
            s.ScrollToVerticalOffset(s.VerticalOffset + top - 20); Pump(400);
        }
        void CarryCard(string title, Func<FrameworkElement> onto, double x, double y = .5)
        { var card = Card(title); Both(card, onto); Carry(card, Item(title), onto, t => new Point(t.ActualWidth * x, t.ActualHeight * y)); }

        // ---- Steps -------------------------------------------------------------------------------------
        void Step(string name, Action act, bool undo = true)
        {
            try
            {
                var before = Held(); act(); Pump(200); Seen(name); var after = Held();
                Say($"- {name}{(before == after ? " (nothing changed)" : "")}\n{after}");
                if (!undo || before == after) return;
                Key_(Key.Z, ModifierKeys.Control); Seen(name + ", undone"); var undone = Held();
                // A drop opens a folded group, and undo leaves it open.
                Check(undone == before.Replace(", folded", ""), $"{name}: undo does not bring back what was:\n{undone}");
                Key_(Key.Y, ModifierKeys.Control); Seen(name + ", done again"); var again = Held();
                Check(again == after, $"{name}: redo does not do it again:\n{again}");
            }
            catch (Exception error)
            {
                Check(false, $"{name} stopped: {error.Message}"); input.Modifiers = ModifierKeys.None;
                SaveControlCapture(main, $"same-{kind}-stopped-{failures.Count}");
                if (OpenedMenu() is { } menu) { menu.IsOpen = false; Pump(200); }
                if (vm.DashboardSelection.IsActive) { vm.DashboardSelection.End(); Pump(300); }
            }
        }
        // Chosen as a person does: "Select" in one card's menu, a click on each of the others.
        void Chosen(params string[] names)
        {
            Menu(names[0], "SelectMultiple"); Until(() => vm.DashboardSelection.IsActive, "Choosing did not begin."); Pump(250);
            foreach (var name in names.Skip(1)) { var card = Card(name); input.Click(card, Middle(card), 120); }
            Check(vm.DashboardSelection.Count == names.Length, $"{vm.DashboardSelection.Count} chosen instead of {names.Length}");
        }
        Button Dock(string name) => InReach(() => (Button)((FrameworkElement)main.FindName("DashboardSelectionDock")).FindName(name), "The bar's " + name);
        void Press(Button button) => input.Click(button, Middle(button), 150);
        static Button Fold(SectionHeading heading) => (Button)heading.Template.FindName("FoldButton", heading);
        void Done() { if (vm.DashboardSelection.IsActive) { Key_(Key.Escape); Until(() => !vm.DashboardSelection.IsActive, "Escape did not end choosing."); } }
        void Search(string text)
        {
            var box = (TextBox)main.FindName("TopSearchTextBox");
            if (!box.IsVisible) { Press((Button)main.FindName("TopSearchButton")); Until(() => box.IsVisible, "The search box did not open."); Pump(300); }
            box.Focus(); box.SelectAll(); if (text.Length == 0) input.Key(box, Key.Delete); else input.Type(box, text);
            Pump(700);
        }

        Open();
        try
        {
            library.SortKey = "title-asc"; Pump(400);
            Step("as it was", () => { }, undo: false);

            if (part is null or "groups") GroupSteps();
            if (part is null or "cards") CardSteps();
            if (part is null or "several") SeveralSteps();
            if (part is null or "looking") LookingSteps();
            Tomorrow();
        }
        finally
        {
            input.Modifiers = ModifierKeys.None;
            File.WriteAllLines(Path.Combine(_output, $"same-{kind}-{part ?? "all"}.txt"), log);
            CloseLoadingWindow(main);
        }
        Require(failures.Count == 0, $"{failures.Count} of the steps on {kind} went wrong:\n  " + string.Join("\n  ", failures));
        Console.WriteLine($"PASS {kind} {theme} {part}: the whole walk in {clock.Elapsed.TotalSeconds:0} s");

        void GroupSteps()
        {
            Say("== carrying");
            Step("a card onto the middle of another makes a group", () => CarryCard("Eta red", () => Card("Theta"), .5));
            Step("a card onto a card in a group joins it", () => CarryCard("Iota red", () => Card("Gamma"), .5));
            Step("a card onto a group's heading joins it", () => CarryCard("Kappa", () => Heading("Second"), .5));
            Step("a card onto its own group's card, middle", () => CarryCard("Alpha", () => Card("Beta"), .5));
            Step("a card from one group onto another's card", () => CarryCard("Gamma", () => Card("Delta"), .5));
            Step("a card out of its group", () => Menu("Kappa", "RemoveFromGroup"));
            Step("a card carried out of its group", () => CarryCard("Iota red", () => Heading(L("UngroupedItems")), .6));
            Step("the last but one leaves: the group goes", () => Menu("Theta", "RemoveFromGroup"));

            Say("== groups");
            Step("a group renamed", () => Asked(() => GroupMenu("First", "RenameGroup"), d => Typed(d, "InputBox", "Letters", "ConfirmButton")));
            Step("a group coloured", () => GroupMenu("Letters", "GroupBackgroundColor", "GroupColorMint"));
            Step("a group moved down", () => GroupMenu("Letters", "MoveDown"));
            Step("a group carried up by its grip", () =>
            {
                var heading = Heading("Letters"); input.Move(heading, new Point(40, 18), 1, 150);
                var grip = InReach(() => ControlTree(heading).OfType<ItemReorderGrip>().First(), "The grip"); Both(grip, () => Heading("Second"));
                Carry(grip, Group("Letters"), () => Heading("Second"), t => new Point(t.ActualWidth * .4, 3), group: true);
            });
            Step("a group folded", () => { var h = Heading("Second"); Press(Fold(h)); Pump(400); }, undo: false);
            Step("a card onto a folded group's heading", () => CarryCard("Kappa", () => Heading("Second"), .5));
            Step("the group opened", () => { if (!Group("Second").Disclosure.IsExpanded) { Press(Fold(Heading("Second"))); Pump(400); } }, undo: false);
            Step("a group taken apart, its cards kept", () => Asked(() => GroupMenu("Letters", "DisbandGroup"), d => Press(Still((Button)d.FindName("SecondaryButton")))));
            Step("a group taken apart with its cards", () => Asked(() => GroupMenu("Second", "DisbandGroup"), d => Press(Still((Button)d.FindName("PrimaryButton")))));
            Step("and brought back", () => Key_(Key.Z, ModifierKeys.Control), undo: false);

        }
        void CardSteps()
        {
            Say("== one card");
            Step("the star", () => { var card = Card("Theta"); input.Move(card, Middle(card), 1, 200); Press(InReach(() => ControlTree(card).OfType<CardActions>().First().Children.OfType<Button>().First(), "The star")); });
            Step("a favourite from the menu", () => Menu("Delta", "AddToFavorites"));
            Step("and no longer", () => Menu("Delta", "RemoveFromFavorites"));
            Step("a copy", () => Menu("Beta", "Duplicate"));
            Step("a copy of one in a group", () => Menu("Delta", "Duplicate"));
            Step("renamed with F2", () => { var card = Card("Theta"); CollectionSelectionFrame.For(card)!.Focus(); Asked(() => input.Key(main, Key.F2), d => Typed(d, "NameBox", "Theta two", "ApplyButton")); });
            Step("thrown away with Delete", () => { var card = Card("Theta two"); CollectionSelectionFrame.For(card)!.Focus(); input.Key(main, Key.Delete, 700); });
            Step("thrown away from the menu", () => { Menu("Epsilon", "Delete"); Pump(700); });
            Step("brought back from the trash", () => { library.RestoreFromTrash([.. library.Trash.Where(i => i.Title is "Epsilon" or "Theta two")]); Pump(400); });
            Step("its details", () => Asked(() => Menu("Alpha", "Info"), d =>
            {
                Pump(300); foreach (var row in ControlTree(d).OfType<SettingRow>().Where(r => r.Details is not null)) if (ControlTree(row).OfType<ButtonBase>().FirstOrDefault(b => b.IsVisible) is { } more) Press2(more);
                SaveControlCapture((FrameworkElement)d.Content, "info-" + kind);
                Say("    details: " + string.Join(" / ", ControlTree(d).OfType<TextBlock>().Where(t => t.IsVisible && t.Text.Length > 0).Select(t => t.Text))); d.Close();
                void Press2(FrameworkElement b) { input.Click(b, Middle(b), 500); }
            }), undo: false);
            foreach (var (how, open) in new (string, Action)[] { ("a right click", () => { var c = Card("Alpha"); input.RightClick(c, Middle(c)); }), ("the menu key", () => { CollectionSelectionFrame.For(Card("Alpha"))!.Focus(); input.Key(main, Key.Apps, 200); }),
                ("the ...", () => { var c = Card("Alpha"); input.Move(c, Middle(c), 1, 200); Press(InReach(() => c.MenuButton, "The ...")); }) })
                Step("the menu by " + how, () =>
                {
                    open(); Until(() => OpenedMenu() is not null, "No menu."); Pump(150);
                    Say("    menu: " + string.Join(", ", OpenedMenu()!.Items.OfType<FrameworkElement>().Where(i => i.Visibility == Visibility.Visible).Select(i => i is MenuItem m ? Reads(m) : "|")));
                    input.Key(main, Key.Escape, 200); if (OpenedMenu() is { } still) { still.IsOpen = false; Pump(200); }
                }, undo: false);

        }
        void SeveralSteps()
        {
            Say("== several cards");
            Step("grouped", () => { Chosen("Alpha", "Beta", "Kappa"); Press(Dock("MoreButton")); Choose("MassSelectGroupSelected"); Pump(300); Say($"    still choosing: {vm.DashboardSelection.IsActive}"); Done(); });
            Step("ungrouped", () => { Chosen("Alpha", "Kappa"); Press(Dock("MoreButton")); Choose("MassSelectUngroupSelected"); Pump(300); Done(); });
            Step("carried onto a card", () => { Chosen("Theta", "Kappa", "Iota red"); CarryCard("Kappa", () => Card("Delta"), .5); Say($"    still choosing: {vm.DashboardSelection.IsActive}"); Done(); });
            Step("of different groups, carried onto a heading", () => { Chosen("Alpha", "Kappa"); CarryCard("Kappa", () => Heading("First"), .5); Pump(500); Say($"    still choosing: {vm.DashboardSelection.IsActive}"); Done(); });
            Step("a click on a chosen one lets it go, whatever group the others are in", () => { Chosen("Alpha", "Theta"); var card = Card("Theta"); input.Click(card, Middle(card), 200); Check(vm.DashboardSelection.Count == 1, $"{vm.DashboardSelection.Count} still chosen"); Done(); }, undo: false);
            Step("of different groups, carried out of them", () => { Chosen("Kappa", "Theta"); CarryCard("Theta", () => Heading(L("UngroupedItems")), .6); Pump(500); Done(); });
            Step("made favourites", () => { Chosen("Alpha", "Kappa"); Press(Dock("MoreButton")); Choose("MassSelectPinSelected"); Pump(300); Done(); });
            Step("a favourite and another, carried onto a card", () => { Chosen("Kappa", "Theta"); CarryCard("Theta", () => Card("Delta"), .5); Pump(500); Done(); });
            Step("tagged", () => { Chosen("Beta", "Kappa"); Press(Dock("MoreButton")); Asked(() => Choose("MassSelectAddTags"), d => Typed(d, "InputBox", "blue, school", "ConfirmButton")); Pump(300); Done(); });
            Step("moved together", () => { Chosen("Iota red", "Theta"); Press(Dock("MoreButton")); Asked(() => Choose("MoveTo"), d => { var box = (TextBox)d.FindName("SearchBox"); input.Type(box, "First"); Pump(300); input.Key(box, Key.Enter); }); Pump(300); Say($"    still choosing: {vm.DashboardSelection.IsActive}"); Done(); });
            Step("renamed together", () => { Chosen("Iota red", "Theta"); Press(Dock("MoreButton")); Asked(() => Choose("RenameSelected"), d => { ((ComboBox)d.FindName("ModeBox")).SelectedIndex = (int)BulkRenameMode.Affixes; Typed(d, "PrefixBox", "New ", "ApplyButton"); }); Pump(300); Done(); });
            Key_(Key.Z, ModifierKeys.Control); Key_(Key.Z, ModifierKeys.Control);
            Step("copied", () => { Chosen("Iota red", "Alpha"); Press(Dock("DuplicateButton")); Pump(400); Done(); });
            Step("thrown away", () => { Chosen("Iota red", "Eta red"); Press(Dock("DeleteButton")); Pump(900); Done(); });
            Step("all thrown away", () => { CollectionSelectionFrame.For(Card("Alpha"))!.Focus(); Key_(Key.A, ModifierKeys.Control); Press(Dock("DeleteButton")); Pump(1000); Done(); Say($"    empty page shown: {((FrameworkElement)page.FindName("EmptyDashboardPanel")).IsVisible}"); });
            Step("and brought back", () => Key_(Key.Z, ModifierKeys.Control), undo: false);

        }
        void LookingSteps()
        {
            Say("== looking");
            foreach (var words in new[] { "alp", "red eta", "ETA", "school", "nothing like this" }) Step($"search '{words}'", () => { Search(words); Say($"    empty page shown: {((FrameworkElement)page.FindName("EmptyDashboardPanel")).IsVisible}"); }, undo: false);
            Step("search 'a'", () => Search("a"), undo: false);
            Step("search cleared", () => Search(""), undo: false);
            Step("by tag", () => { Press((Button)main.FindName("TagsFilterButton")); Until(() => OpenedMenu() is not null, "No tags menu."); var tag = OpenedMenu()!.Items.OfType<MenuItem>().First(i => Reads(i) == "school"); Pump(300); input.Click(tag, new Point(24, 14), 300); Check(library.HasActiveTagFilters, "a click on a tag filters by it"); input.Key(main, Key.Escape, 300); if (OpenedMenu() is { } m) { m.IsOpen = false; Pump(200); } }, undo: false);
            Check(EditorChromeContext.GetIsActive((Button)main.FindName("TagsFilterButton")), "with its menu closed, the tag button shows that a tag is chosen");
            Step("the tag off", () => { library.ClearTagFilters(); Pump(300); }, undo: false);
            Check(!EditorChromeContext.GetIsActive((Button)main.FindName("TagsFilterButton")), "and nothing once it is off");
            foreach (var key in library.SortOptions.Select(o => o.Key).ToList()) Step("sorted " + key, () => { library.SortKey = key; Pump(300); }, undo: false);

            Say("== an order of one's own");
            Step("sorted by hand", () => { library.SortKey = "manual"; Pump(300); }, undo: false);
            Step("a card before another", () => { var last = library.Shown.Where(i => i.Document.GroupId is null).Select(i => i.Title).ToList(); CarryCard(last[^1], () => Card(last[0]), .12); });
            Step("a card after another", () => { var last = library.Shown.Where(i => i.Document.GroupId is null).Select(i => i.Title).ToList(); CarryCard(last[0], () => Card(last[1]), .88); });
            Step("by keyboard, clear of the bar", () =>
            {
                Chosen("Alpha", "Beta"); Scroller().ScrollToVerticalOffset(0); Pump(300); Card("Alpha").Focus(); ControlTree(Card("Alpha")).OfType<CollectionSelectionFrame>().FirstOrDefault()?.Focus();
                var bar = (FrameworkElement)main.FindName("DashboardSelectionDock"); var reached = new List<string>(); double least = double.MaxValue;
                for (var press = 0; press < 12; press++)
                {
                    input.Key(main, Key.Down, 450); if (Keyboard.FocusedElement is not CollectionSelectionFrame card) continue;
                    var room = bar.TranslatePoint(new Point(), main).Y - card.TranslatePoint(new Point(0, card.ActualHeight), main).Y; least = Math.Min(least, room);
                    var title = (card.DataContext as ILibraryItem)?.Title ?? "?"; if (!reached.Contains(title)) reached.Add(title);
                }
                Say($"    reached {string.Join(", ", reached)}; the least room above the bar {least:0}");
                if (reached.Count < 3 || least < 0) throw new Exception($"a card stops behind the bar ({least:0}), or the keys reached too few ({reached.Count})"); Done();
            });
            Step("of different groups, before a card", () => { var one = library.Shown.Where(i => i.Document.GroupId is null && !i.IsPinned).Select(i => i.Title).ToList(); Chosen("Alpha", one[^1]); CarryCard(one[^1], () => Card(one[0]), .12); Pump(300); Done(); });
            Step("later, from the menu", () => { var one = library.Shown.First(i => i.Document.GroupId is null).Title; Menu(one, "ReorderLater"); });

        }
        void Tomorrow()
        {
            Say("== again tomorrow");
            Check(library.FinishSaving(TimeSpan.FromSeconds(10)), "saving finished"); var last = Held();
            CloseLoadingWindow(main); Pump(300); Open();
            Step("started again", () => { }, undo: false);
            Check(Held() == last, "after a restart it is not as it was left:\n" + last);
        }
    }
}
