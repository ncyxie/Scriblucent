using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Scriblucent;
using Scriblucent.Animations;
using Scriblucent.Controls;
using Scriblucent.Models;
using Scriblucent.Services;
using Scriblucent.ViewModels;

internal static partial class Program
{
    /// <summary>
    /// Sidebar collapse/expand on a realistic Notes dashboard: UI-thread work per animation
    /// frame, so the cost of the per-frame dashboard reflow can be measured and compared.
    /// </summary>
    private static void ProbeSidebarFrames()
    {
        var count = int.Parse(Environment.GetEnvironmentVariable("SCRIBLUCENT_SIDEBAR_NOTES") ?? "300");
        var store = Path.Combine(_output, "sidebar-store"); Directory.CreateDirectory(store);
        AppSettingsService.SettingsDirectoryOverride = store;
        var settings = new AppSettings { Theme = "Light", LastView = "Notes", EnableAiFeatures = false };
        typeof(AppSettingsService).GetField("_cachedSettings", BindingFlags.NonPublic | BindingFlags.Static)!.SetValue(null, settings);
        var groups = Enumerable.Range(0, int.Parse(Environment.GetEnvironmentVariable("SCRIBLUCENT_SIDEBAR_GROUPS") ?? "4")).Select(i => new LibraryGroupData { GroupId = Guid.NewGuid(), Name = $"Group {i}", SortOrder = i }).ToList();
        File.WriteAllText(Path.Combine(store, "notes.json"), JsonSerializer.Serialize(new NotesStoreData
        {
            Notes = Enumerable.Range(0, count).Select(i => new NoteDocument
            {
                Title = $"Planning {i:D4}",
                Content = "A note with a few lines of preview text so cards wrap realistically when the dashboard width changes.",
                SearchablePreview = "A note with a few lines of preview text so cards wrap realistically when the dashboard width changes.",
                GroupId = i % 3 == 0 ? null : groups[i % groups.Count].GroupId
            }).ToList(),
            Groups = groups
        }));
        LoadNativeControlResources(settings.Theme);
        MotionPolicy.Configure(MotionPreference.Full, false);
        var window = new MainWindow(settings) { Width = double.Parse(Environment.GetEnvironmentVariable("SCRIBLUCENT_SIDEBAR_WINDOW") ?? "1280"), Height = 900, ShowInTaskbar = false };
        _app.MainWindow = window;
        var vm = (MainViewModel)window.DataContext; vm.PersistenceDirectoryOverride = store;
        try
        {
            window.Show(); window.Activate();
            var layer = (FrameworkElement)window.FindName("DashboardLoadingLayer");
            WaitLoading(() => vm.IsActiveDashboardReady && layer.Visibility == Visibility.Collapsed, 30000); Pump(800);
            // Another dashboard than the notes', its cards ungrouped.
            var kind = Enum.Parse<EditorDocumentKind>(Environment.GetEnvironmentVariable("SCRIBLUCENT_SIDEBAR_KIND") ?? "Note");
            if (kind != EditorDocumentKind.Note)
            {
                vm.EnsureEditorStoreLoaded(kind); var library = vm.LibraryOf(kind)!; Until(() => library.IsReady, "The library did not load.");
                for (var i = 0; i < 60; i++)
                    if (kind == EditorDocumentKind.Flashcards) library.CommitFromEditor(new FlashcardSetDocument { Title = $"Planning {i:D4}", Cards = [.. Enumerable.Range(0, 5).Select(n => new FlashcardItem { Question = "Question " + n, Answer = "Answer" })] }, _ => { });
                    else if (kind == EditorDocumentKind.Quiz) library.CommitFromEditor(new QuizDocument { Title = $"Planning {i:D4}", Questions = [.. Enumerable.Range(0, 5).Select(n => new QuizQuestion { Question = "Question " + n })] }, _ => { });
                    else library.CommitFromEditor(new MindMapDocument { Title = $"Planning {i:D4}", Root = new() { Text = "Planning", Children = [.. Enumerable.Range(0, 5).Select(n => new MindMapNode { Text = "Branch " + n })] } }, _ => { });
                library.FinishSaving(TimeSpan.FromSeconds(10)); SelectLoadingDashboard(vm, kind);
                WaitLoading(() => vm.IsActiveDashboardReady && layer.Visibility == Visibility.Collapsed && !window.IsDashboardTransitionActive, 30000); Pump(800);
            }

            var frames = new List<double>(); var byDirection = new[] { new List<double>(), new List<double>() }; var direction = 0;
            var busy = 0d; long frameStart = 0; var measuring = false;
            // The gaps between pictures in which something moved: a tick without work shows nothing new,
            // and counting those made a slide with twice the ticks look twice as smooth.
            var moved = new List<double>(); var busyAtTick = 0d; long lastMove = 0;
            var starts = new Dictionary<DispatcherOperation, long>();
            DispatcherHookEventHandler begin = (_, e) => starts[e.Operation] = Stopwatch.GetTimestamp();
            DispatcherHookEventHandler end = (_, e) => { if (measuring && starts.Remove(e.Operation, out var s)) busy += Stopwatch.GetElapsedTime(s).TotalMilliseconds; };
            EventHandler onFrame = (_, _) =>
            {
                if (!measuring) return;
                var now = Stopwatch.GetTimestamp();
                if (busy - busyAtTick > 1.5)
                {
                    if (lastMove != 0 && Stopwatch.GetElapsedTime(lastMove, now).TotalMilliseconds is < 60 and var gap) moved.Add(gap);
                    lastMove = now;
                }
                busyAtTick = busy;
                if (frameStart != 0) { var interval = Stopwatch.GetElapsedTime(frameStart, now).TotalMilliseconds; frames.Add(interval); byDirection[direction].Add(interval); }
                frameStart = now;
            };
            // How far a card lies over the next one of its row, on the worst frame of each slide.
            var overlap = 0d; var overlapMs = 0d; long slideStart = 0;
            var watchOverlap = Environment.GetEnvironmentVariable("SCRIBLUCENT_SIDEBAR_OVERLAP") == "1";
            EventHandler onOverlap = (_, _) =>
            {
                if (!measuring) return;
                var places = ControlTree(window).OfType<CollectionSelectionFrame>().Where(card => card.IsVisible)
                    .Select(card => card.TransformToAncestor(window).TransformBounds(new Rect(card.RenderSize))).Where(r => r.Top < window.ActualHeight).OrderBy(r => Math.Round(r.Top)).ThenBy(r => r.Left).ToList();
                for (var i = 1; i < places.Count; i++)
                    if (Math.Abs(places[i].Top - places[i - 1].Top) < 1 && places[i - 1].Right - places[i].Left is var over and > 0)
                    { overlap = Math.Max(overlap, over); overlapMs = Stopwatch.GetElapsedTime(slideStart).TotalMilliseconds; }
            };
            if (watchOverlap) CompositionTarget.Rendering += onOverlap;
            window.Dispatcher.Hooks.OperationStarted += begin; window.Dispatcher.Hooks.OperationCompleted += end;
            CompositionTarget.Rendering += onFrame;
            try
            {
                var toggleCount = int.Parse(Environment.GetEnvironmentVariable("SCRIBLUCENT_SIDEBAR_TOGGLES") ?? "8");
                for (var toggle = 0; toggle < toggleCount; toggle++)
                {
                    if (toggle == 2) { moved.Clear(); frames.Clear(); byDirection[0].Clear(); byDirection[1].Clear(); busy = 0; }
                    direction = toggle % 2;   // the first two are warm-up
                    measuring = true; frameStart = 0; overlap = overlapMs = 0; slideStart = Stopwatch.GetTimestamp();
                    vm.ToggleSidebarCommand.Execute(null);
                    Pump(450);
                    measuring = false;
                    if (watchOverlap) Console.WriteLine($"  slide {toggle}: cards overlap by {overlap:F1} px at most, until {overlapMs:F0} ms");
                    Pump(150);
                }
            }
            finally
            {
                CompositionTarget.Rendering -= onFrame; CompositionTarget.Rendering -= onOverlap;
                window.Dispatcher.Hooks.OperationStarted -= begin; window.Dispatcher.Hooks.OperationCompleted -= end;
            }
            var sorted = frames.OrderBy(f => f).ToArray();
            double Pct(double p) => sorted.Length == 0 ? 0 : sorted[Math.Min(sorted.Length - 1, (int)(sorted.Length * p))];
            var line = string.Create(System.Globalization.CultureInfo.InvariantCulture,
                $"sidebar: {frames.Count} frames over {int.Parse(Environment.GetEnvironmentVariable("SCRIBLUCENT_SIDEBAR_TOGGLES") ?? "8") - 2} toggles; frame interval median {Pct(.5):F1} ms, p90 {Pct(.9):F1} ms, max {sorted.LastOrDefault():F1} ms; " +
                $"intervals > 8.3 ms: {frames.Count(f => f > 8.3)}, > 16.7 ms: {frames.Count(f => f > 16.7)}; UI busy {busy:F0} ms");
            Console.WriteLine(line);
            var gaps = moved.Order().ToArray();
            if (gaps.Length > 0) Console.WriteLine($"  moving: {gaps.Length} pictures, gap median {gaps[gaps.Length / 2]:F1} ms, p90 {gaps[(int)(gaps.Length * .9)]:F1} ms, max {gaps[^1]:F1} ms");
            foreach (var (name, list) in new[] { ("first toggle direction", byDirection[0]), ("second toggle direction", byDirection[1]) })
            {
                var o = list.OrderBy(f => f).ToArray();
                if (o.Length == 0) continue;
                var d = string.Create(System.Globalization.CultureInfo.InvariantCulture,
                    $"  {name}: {o.Length} frames, median {o[o.Length / 2]:F1} ms, p90 {o[(int)(o.Length * .9)]:F1} ms, > 8.3 ms: {o.Count(f => f > 8.3)}");
                Console.WriteLine(d);
            }
            File.WriteAllText(Path.Combine(_output, "sidebar-frames.txt"), line);
        }
        finally { CloseLoadingWindow(window); }
    }
}
