using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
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
    /// Frame pacing of everyday interactions in the full main window (dashboard switch, wheel
    /// scrolling, card hover sweep), measured like --sidebar-frames so each can be compared with
    /// the isolated scenes and improved one at a time.
    /// </summary>
    private static void ProbeInteractionFrames()
    {
        var count = int.Parse(Environment.GetEnvironmentVariable("SCRIBLUCENT_SIDEBAR_NOTES") ?? "300");
        var store = Path.Combine(_output, "interaction-store"); Directory.CreateDirectory(store);
        AppSettingsService.SettingsDirectoryOverride = store;
        // SCRIBLUCENT_REAL_LIBRARY=1: a copy of the user's library and settings instead of synthetic notes.
        var realLibrary = Environment.GetEnvironmentVariable("SCRIBLUCENT_REAL_LIBRARY") == "1";
        if (realLibrary)
            foreach (var file in Directory.GetFiles(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Scriblucent"), "*.json"))
                File.Copy(file, Path.Combine(store, Path.GetFileName(file)), overwrite: true);
        var settings = realLibrary ? AppSettingsService.Load()
            : new AppSettings { Theme = "Light", LastView = "Notes", EnableAutoSave = false, EnableAiFeatures = false };
        if (realLibrary) { settings.LastView = "Notes"; settings.EnableAutoSave = false; }
        typeof(AppSettingsService).GetField("_cachedSettings", BindingFlags.NonPublic | BindingFlags.Static)!.SetValue(null, settings);
        var groups = Enumerable.Range(0, int.Parse(Environment.GetEnvironmentVariable("SCRIBLUCENT_SIDEBAR_GROUPS") ?? "4"))
            .Select(i => new NoteGroupData { GroupId = Guid.NewGuid(), Name = $"Group {i}", SortOrder = i }).ToList();
        if (!realLibrary) File.WriteAllText(Path.Combine(store, "notes.json"), JsonSerializer.Serialize(new NotesStoreData
        {
            Notes = Enumerable.Range(0, count).Select(i => new NoteDocument
            {
                Title = $"Planning {i:D4}",
                Content = "A note with a few lines of preview text so cards wrap realistically.",
                SearchablePreview = "A note with a few lines of preview text so cards wrap realistically.",
                GroupId = i % 3 == 0 ? null : groups.Count == 0 ? null : groups[i % groups.Count].GroupId
            }).ToList(),
            Groups = groups
        }));
        LoadNativeControlResources(settings.Theme is "Dark" ? "Dark" : "Light");
        MotionPolicy.Configure(MotionPreference.Full, false);
        var window = new MainWindow(settings) { Width = 1280, Height = 900, ShowInTaskbar = false };
        _app.MainWindow = window;
        var vm = (MainViewModel)window.DataContext; vm.PersistenceDirectoryOverride = store;
        var report = new List<string>();
        try
        {
            window.Show(); window.Activate();
            var layer = (FrameworkElement)window.FindName("DashboardLoadingLayer");
            if (Environment.GetEnvironmentVariable("SCRIBLUCENT_MAXIMIZE") == "1") window.WindowState = WindowState.Maximized;
            WaitLoading(() => vm.IsActiveDashboardReady && layer.Visibility == Visibility.Collapsed, 30000); Pump(800);
            // Render-thread isolation: switch one visual feature off and compare frame pacing.
            var experiment = Environment.GetEnvironmentVariable("SCRIBLUCENT_EXPERIMENT") ?? "";
            void ApplyExperiment()
            {
                foreach (var node in ControlTree(window))
                {
                    if (experiment.Contains("noshadow") && node is CardShadowLayer shadow) shadow.Visibility = Visibility.Hidden;
                    if (experiment.Contains("linear") && node is Image image && image.Source is not null
                        && RenderOptions.GetBitmapScalingMode(image) == BitmapScalingMode.Fant)
                        RenderOptions.SetBitmapScalingMode(image, BitmapScalingMode.Linear);
                    if (experiment.Contains("opaque") && node is Image tile && VisualTreeHelper.GetParent(tile) is Grid { Name: "ShadowRoot" })
                        tile.Opacity = 1;
                    if ((experiment.Contains("drawing") || experiment.Contains("flat")) && node is CardShadowLayer layer
                        && layer.Content is Grid { Name: "ShadowRoot" } root && root.Children.Count == 8 && root.ActualWidth > 0)
                    {
                        var group = new DrawingGroup();
                        foreach (Image slice in root.Children)
                            group.Children.Add(new ImageDrawing(slice.Source, new Rect(slice.TranslatePoint(new Point(), root), slice.RenderSize)));
                        group.Freeze();
                        ImageSource source = new DrawingImage(group);
                        if (experiment.Contains("flat"))
                        {
                            var dpi = VisualTreeHelper.GetDpi(root);
                            var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap((int)Math.Ceiling(root.ActualWidth * dpi.DpiScaleX),
                                (int)Math.Ceiling(root.ActualHeight * dpi.DpiScaleY), dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
                            var visual = new DrawingVisual(); using (var dc = visual.RenderOpen()) dc.DrawImage(source, new Rect(root.RenderSize));
                            bitmap.Render(visual); bitmap.Freeze(); source = bitmap;
                        }
                        source.Freeze();
                        foreach (var slice in root.Children.Cast<Image>().ToArray()) root.Children.Remove(slice);
                        var single = new Image { Source = source, Stretch = Stretch.Fill };
                        Grid.SetRowSpan(single, 3); Grid.SetColumnSpan(single, 3); root.Children.Add(single);
                    }
                    if (experiment.Contains("noclip") && node is FrameworkElement clipped && clipped.Clip is RectangleGeometry { RadiusX: > 0 })
                        clipped.Clip = null;
                }
            }
            ApplyExperiment();
            Console.WriteLine($"experiment '{experiment}', window {window.ActualWidth}x{window.ActualHeight}");

            void Measure(string name, Action<Action<int>> run)
            {
                var frames = new List<double>(); var busy = 0d; long last = 0; var withGc = new List<double>(); var gcSeen = GC.CollectionCount(0) + GC.CollectionCount(1) + GC.CollectionCount(2);
                var starts = new Dictionary<DispatcherOperation, long>();
                DispatcherHookEventHandler begin = (_, e) => starts[e.Operation] = Stopwatch.GetTimestamp();
                var slow = new List<string>();
                var methodField = typeof(DispatcherOperation).GetField("_method", BindingFlags.Instance | BindingFlags.NonPublic);
                DispatcherHookEventHandler end = (_, e) =>
                {
                    if (!starts.Remove(e.Operation, out var s)) return;
                    var ms = Stopwatch.GetElapsedTime(s).TotalMilliseconds; busy += ms;
                    if (ms < 16) return;
                    var method = (methodField?.GetValue(e.Operation) as Delegate)?.Method;
                    slow.Add(string.Create(System.Globalization.CultureInfo.InvariantCulture,
                        $"{ms,7:F1} ms {e.Operation.Priority} {method?.DeclaringType?.Name}.{method?.Name} gen0={GC.CollectionCount(0)} gen1={GC.CollectionCount(1)} gen2={GC.CollectionCount(2)}"));
                };
                EventHandler onFrame = (_, _) =>
                {
                    var now = Stopwatch.GetTimestamp();
                    var gcNow = GC.CollectionCount(0) + GC.CollectionCount(1) + GC.CollectionCount(2);
                    if (last != 0) { frames.Add(Stopwatch.GetElapsedTime(last, now).TotalMilliseconds); if (gcNow != gcSeen) withGc.Add(frames[^1]); }
                    gcSeen = gcNow;
                    last = now;
                };
                ApplyExperiment();
                window.Dispatcher.Hooks.OperationStarted += begin; window.Dispatcher.Hooks.OperationCompleted += end;
                CompositionTarget.Rendering += onFrame;
                // Newly realized cards (scrolling) also get the experiment before they paint much.
                var translucent = new Dictionary<string, int>();
                void CountTranslucent()
                {
                    // Elements whose opacity forces an intermediate surface each frame.
                    foreach (var node in ControlTree(window))
                    {
                        // Non-rectangle clips: their bounds are recomputed whenever the subtree changes.
                        if (node is Visual clipped && VisualTreeHelper.GetClip(clipped) is { } clip && clip is not RectangleGeometry and not StreamGeometry)
                        {
                            var key = $"clip {clip.GetType().Name} on {clipped.GetType().Name}#{(clipped as FrameworkElement)?.Name} under {(VisualTreeHelper.GetParent(clipped) as FrameworkElement)?.GetType().Name}";
                            translucent[key] = translucent.GetValueOrDefault(key) + 1;
                        }
                        if (node is UIElement { IsVisible: true, Opacity: > 0 and < 1 } element)
                        {
                            var key = $"{element.GetType().Name}@{(VisualTreeHelper.GetParent(element) as FrameworkElement)?.Name}";
                            translucent[key] = translucent.GetValueOrDefault(key) + 1;
                        }
                    }
                }
                try { run(ms => { if (experiment.Length > 0) ApplyExperiment(); Pump(ms / 2); if (experiment.Contains("count")) CountTranslucent(); Pump(ms - ms / 2); }); }
                finally
                {
                    CompositionTarget.Rendering -= onFrame;
                    window.Dispatcher.Hooks.OperationStarted -= begin; window.Dispatcher.Hooks.OperationCompleted -= end;
                }
                var o = frames.OrderBy(f => f).ToArray();
                if (o.Length > 0) Console.WriteLine(string.Create(System.Globalization.CultureInfo.InvariantCulture,
                    $"    slow frames {o.Count(f => f > 8.3)}, of them with a GC {withGc.Count(f => f > 8.3)}; frames > 16 ms {o.Count(f => f > 16)}, with a GC {withGc.Count(f => f > 16)}; GCs {withGc.Count}"));
                var line = o.Length == 0 ? $"{name}: no frames" : string.Create(System.Globalization.CultureInfo.InvariantCulture,
                    $"{name}: {o.Length} frames, median {o[o.Length / 2]:F1} ms, p90 {o[(int)(o.Length * .9)]:F1} ms, max {o[^1]:F1} ms, > 8.3 ms: {100.0 * o.Count(f => f > 8.3) / o.Length:F0}%, UI busy {busy:F0} ms");
                report.Add(line); Console.WriteLine(line);
                foreach (var entry in slow.Take(25)) Console.WriteLine($"    slow {entry}");
                foreach (var (key, n) in translucent.OrderByDescending(p => p.Value).Take(12)) Console.WriteLine($"    translucent {key}: {n}");
                Pump(600);
            }

            var page = (FrameworkElement)window.FindName("NotesDashboardView");
            var viewer = (ScrollViewer)page.FindName("DashboardScrollViewer");

            Measure("dashboard switch x6", pump =>
            {
                for (var i = 0; i < 6; i++)
                {
                    if (i % 2 == 0) vm.ShowFlashcardsCommand.Execute(null); else vm.ShowNotesCommand.Execute(null);
                    pump(500);
                }
            });

            if (Environment.GetEnvironmentVariable("SCRIBLUCENT_LONG_SCROLL") == "1")
            {
                // Continuous wheel travel through the dashboard, as a person reading down it would.
                foreach (var direction in new[] { -120, 120 })
                    Measure($"long scroll {(direction < 0 ? "down" : "up")} x120", pump =>
                    {
                        for (var i = 0; i < 120; i++)
                        {
                            viewer.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, direction)
                                { RoutedEvent = UIElement.PreviewMouseWheelEvent, Source = viewer });
                            pump(60);
                        }
                        pump(600);
                    });
                Console.WriteLine($"offset {viewer.VerticalOffset:F0} of {viewer.ScrollableHeight:F0}");
            }
            Measure("wheel scroll x16", pump =>
            {
                for (var i = 0; i < 16; i++)
                {
                    var args = new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, i < 8 ? -120 : 120)
                        { RoutedEvent = UIElement.PreviewMouseWheelEvent, Source = viewer };
                    viewer.RaiseEvent(args);
                    pump(90);
                }
                pump(400);
            });

            var hover = typeof(CollectionSelectionFrame).GetMethod("PlayHover", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var frames = ControlTree(page).OfType<CollectionSelectionFrame>().Where(f => f.IsVisible).Take(12).ToArray();
            Measure($"hover sweep x{frames.Length}", pump =>
            {
                foreach (var frame in frames)
                {
                    hover.Invoke(frame, [true, true]); pump(70);
                    hover.Invoke(frame, [false, true]);
                }
                pump(300);
            });
            File.WriteAllLines(Path.Combine(_output, "interaction-frames.txt"), report);
        }
        finally { CloseLoadingWindow(window); }
    }
}
