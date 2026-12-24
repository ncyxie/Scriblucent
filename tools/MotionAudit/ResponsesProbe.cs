using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Scriblucent;
using Scriblucent.Animations;
using Scriblucent.Controls;
using Scriblucent.Models;
using Scriblucent.Services;
using Scriblucent.Services.WebEditor;
using Scriblucent.ViewModels;

internal static partial class Program
{
    /// <summary>
    /// How soon the main window answers what people do, on a copy of a real library: a card's menu
    /// the first time and after, searching and clearing the search, folding the sidebar, and each
    /// dashboard on its first visit and after. For each: how long until it shows, how long the
    /// window's thread was busy, its longest single piece of work (a freeze), the longest gap
    /// between frames, and how many cards were made anew and loaded (a search should reuse them).
    /// </summary>
    private static void ProbeResponses(string source)
    {
        var report = new List<string>();
        void Mark(string line) { report.Add(line); Console.WriteLine(line); File.WriteAllLines(Path.Combine(_output, "responses.txt"), report); }
        var store = Path.Combine(_output, "store");
        if (Directory.Exists(store)) Directory.Delete(store, true);
        CopyLibrary(source, store);
        AppSettingsService.SettingsDirectoryOverride = store;
        var settings = new AppSettings { Theme = "Light", LastView = "Notes", EnableAiFeatures = false, EnableSpellCheck = false };
        typeof(AppSettingsService).GetField("_cachedSettings", BindingFlags.NonPublic | BindingFlags.Static)!.SetValue(null, settings);
        WebEditorHost.MediaDirectoryOverride = Path.Combine(store, "NotesMedia");
        LoadNativeControlResources(settings.Theme);
        MotionPolicy.Configure(MotionPreference.Full, false);
        var window = new MainWindow(settings) { Width = 1280, Height = 900, ShowInTaskbar = false };
        _app.MainWindow = window;
        var vm = (MainViewModel)window.DataContext; vm.PersistenceDirectoryOverride = store;
        ContextMenu? opened = null;
        EventManager.RegisterClassHandler(typeof(ContextMenu), ContextMenu.OpenedEvent, new RoutedEventHandler((s, _) => opened = (ContextMenu)s));
        try
        {
            window.Show(); window.Activate();
            WaitLoading(() => vm.IsActiveDashboardReady, 60000);
            // A first start moves the library's texts out and indexes them, in the background.
            Pump(20000);
            Mark($"INFO {vm.Notes.Count} pages");
            var seenCards = new System.Runtime.CompilerServices.ConditionalWeakTable<NoteCardControl, object>();
            int newCards = 0, cardLoads = 0;
            foreach (var card in Descendants<NoteCardControl>(window)) seenCards.TryAdd(card, card);
            EventManager.RegisterClassHandler(typeof(NoteCardControl), FrameworkElement.LoadedEvent, new RoutedEventHandler((s, _) =>
            {
                cardLoads++;
                if (seenCards.TryAdd((NoteCardControl)s, s)) newCards++;
            }));
            var input = new PostedInput(Pump);

            void Measure(string name, Action act, Func<bool>? shown = null, int settle = 900)
            {
                (newCards, cardLoads) = (0, 0);
                var busy = 0d; var longest = 0d; var starts = new Dictionary<DispatcherOperation, long>();
                DispatcherHookEventHandler begin = (_, e) => starts[e.Operation] = Stopwatch.GetTimestamp();
                DispatcherHookEventHandler end = (_, e) =>
                {
                    if (!starts.Remove(e.Operation, out var s)) return;
                    var ms = Stopwatch.GetElapsedTime(s).TotalMilliseconds; busy += ms; longest = Math.Max(longest, ms);
                };
                var frames = new List<long>();
                EventHandler frame = (_, _) => frames.Add(Stopwatch.GetTimestamp());
                window.Dispatcher.Hooks.OperationStarted += begin; window.Dispatcher.Hooks.OperationCompleted += end;
                CompositionTarget.Rendering += frame;
                var start = Stopwatch.GetTimestamp();
                double? until = null;
                try
                {
                    act();
                    var own = Stopwatch.GetElapsedTime(start).TotalMilliseconds; busy += own; longest = Math.Max(longest, own);
                    var clock = Stopwatch.StartNew();
                    while (clock.ElapsedMilliseconds < settle + 4000)
                    {
                        if (until is null && shown?.Invoke() == true)
                        {
                            // Shown once a frame has been drawn with it.
                            var count = frames.Count;
                            while (frames.Count == count && clock.ElapsedMilliseconds < settle + 4000) Pump(1);
                            until = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                        }
                        if ((shown is null || until is not null) && clock.ElapsedMilliseconds >= settle) break;
                        Pump(1);
                    }
                }
                finally
                {
                    window.Dispatcher.Hooks.OperationStarted -= begin; window.Dispatcher.Hooks.OperationCompleted -= end;
                    CompositionTarget.Rendering -= frame;
                }
                var gap = 0d; var last = start;
                foreach (var at in frames) { gap = Math.Max(gap, Stopwatch.GetElapsedTime(last, at).TotalMilliseconds); last = at; }
                Mark($"{name,-34} {(until is { } u ? $"{u,6:0} ms" : "     -   ")}   busy {busy,6:0} ms   longest {longest,5:0} ms   frame gap {gap,5:0} ms   cards new {newCards}, loaded {cardLoads}");
            }

            var page = (FrameworkElement)window.FindName("NotesDashboardView");
            List<NoteCardControl> Cards() => Descendants<NoteCardControl>(page).Where(c => c.IsVisible && c.ActualWidth > 0
                && new Rect(window.RenderSize).Contains(c.TranslatePoint(new Point(c.ActualWidth / 2, c.ActualHeight / 2), window))).ToList();
            void Menu(string name, NoteCardControl card)
            {
                opened = null;
                // The pointer rests on the card first, as a person's does.
                input.Move(card, new Point(card.ActualWidth / 2, card.ActualHeight / 2), settle: 0); Pump(600);
                // Pressed as a hand does, a moment before letting go; timed from the release.
                input.RightDown(settle: 0); Pump(100);
                Measure(name, () => input.RightUp(settle: 0), () => opened?.IsOpen == true, 300);
                if (opened is { } menu) menu.IsOpen = false;
                Pump(400);
            }
            Mark("action                             shown       window's thread");
            var cards = Cards();
            Require(cards.Count >= 3, "Too few cards are shown.");
            Menu("card menu, first", cards[0]);
            Menu("card menu, another card", cards[1]);
            Menu("card menu, first card again", cards[0]);
            foreach (var word in new[] { "the", "note" })
            {
                Measure($"search \"{word}\"", () => vm.SearchQuery = word, () => LargeField<string?>(vm, "_textMatchesQuery") == word, 600);
                Measure("clear the search", () => vm.SearchQuery = string.Empty, settle: 1200);
            }
            // The window waits in this dialog: timed from a timer running inside it.
            foreach (var pass in new[] { "first", "again" })
            {
                static T Of<T>(object on, string name) => (T)on.GetType().GetField(name, System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(on)!;
                var start = Stopwatch.GetTimestamp();
                var look = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(2) };
                look.Tick += (_, _) =>
                {
                    if (_app.Windows.OfType<Scriblucent.Views.PageSearchDialog>().FirstOrDefault(d => d.IsVisible) is not { } dialog) return;
                    var places = (ListBox)dialog.FindName("Places");
                    if (places.ItemContainerGenerator.ContainerFromIndex(0) is null) return;
                    look.Stop();
                    Mark($"{"Ctrl+K, " + pass,-34} {Stopwatch.GetElapsedTime(start).TotalMilliseconds,6:0} ms   {places.Items.Count} documents");
                    Pump(600);
                    foreach (var word in new[] { "note", "the" })
                        Measure($"  type \"{word}\"", () => ((TextBox)dialog.FindName("SearchBox")).Text = word, () => !Of<DispatcherTimer>(dialog, "_searchPause").IsEnabled && Of<Task>(dialog, "_finding").IsCompleted, 600);
                    dialog.Close();
                };
                look.Start(); window.GoToDocument(window); Pump(600);
            }
            for (var i = 0; i < 4; i++) Measure($"sidebar fold {(i % 2 == 0 ? "in" : "out")} {i / 2 + 1}", () => vm.ToggleSidebarCommand.Execute(null), settle: 900);
            foreach (var pass in new[] { "first", "again" })
                foreach (var (name, command) in new[] { ("flashcards", vm.ShowFlashcardsCommand), ("mind maps", vm.ShowMindMapsCommand), ("quizzes", vm.ShowQuizzesCommand), ("notes", vm.ShowNotesCommand) })
                    Measure($"to {name}, {pass}", () => command.Execute(null), () => vm.IsActiveDashboardReady, 1000);
            Menu("card menu, after the dashboards", Cards()[2]);
        }
        finally
        {
            CloseLoadingWindow(window);
            WebEditorHost.MediaDirectoryOverride = null;
        }

        static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
        {
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            {
                var child = VisualTreeHelper.GetChild(root, i);
                if (child is T match) yield return match;
                foreach (var inner in Descendants<T>(child)) yield return inner;
            }
        }
    }
}
