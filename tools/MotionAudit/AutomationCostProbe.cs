using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Interop;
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
    /// Measures what an attached UI Automation client (screen reader, text-input host, assistive or
    /// clipboard tools) costs the dashboard, and which elements make up the automation tree.
    /// </summary>
    private static void ProbeAutomationCost()
    {
        var count = int.Parse(Environment.GetEnvironmentVariable("SCRIBLUCENT_AUTOMATION_NOTES") ?? "400");
        var store = Path.Combine(_output, "automation-store"); Directory.CreateDirectory(store);
        AppSettingsService.SettingsDirectoryOverride = store;
        var settings = new AppSettings { Theme = "Light", LastView = "Notes", EnableAutoSave = false, EnableAiFeatures = false };
        typeof(AppSettingsService).GetField("_cachedSettings", BindingFlags.NonPublic | BindingFlags.Static)!.SetValue(null, settings);
        var groups = Enumerable.Range(0, 6).Select(i => new NoteGroupData { GroupId = Guid.NewGuid(), Name = $"Group {i}", SortOrder = i }).ToList();
        File.WriteAllText(Path.Combine(store, "notes.json"), JsonSerializer.Serialize(new NotesStoreData
        {
            Notes = Enumerable.Range(0, count).Select(i => new NoteDocument
            {
                Title = $"Planning {i:D4}", Content = "A short note for automation measurements.",
                SearchablePreview = "A short note for automation measurements.", GroupId = i % 3 == 0 ? null : groups[i % groups.Count].GroupId
            }).ToList(),
            Groups = groups
        }));
        LoadNativeControlResources(settings.Theme);
        MotionPolicy.Configure(MotionPreference.Full, false);
        var window = new MainWindow(settings) { Width = 1280, Height = 900, ShowInTaskbar = false };
        _app.MainWindow = window;
        var vm = (MainViewModel)window.DataContext; vm.PersistenceDirectoryOverride = store;
        var report = new List<string>();
        void Mark(string line) { report.Add(line); Console.WriteLine(line); }
        try
        {
            window.Show(); window.Activate();
            var layer = (FrameworkElement)window.FindName("DashboardLoadingLayer");
            WaitLoading(() => vm.IsActiveDashboardReady && layer.Visibility == Visibility.Collapsed, 30000); Pump(600);

            double Scenario(string label)
            {
                var total = 0d;
                double Run(string name, Action action, int settleMs = 700)
                {
                    var busy = 0d; var starts = new Dictionary<DispatcherOperation, long>();
                    DispatcherHookEventHandler begin = (_, e) => starts[e.Operation] = Stopwatch.GetTimestamp();
                    DispatcherHookEventHandler end = (_, e) => { if (starts.Remove(e.Operation, out var s)) busy += Stopwatch.GetElapsedTime(s).TotalMilliseconds; };
                    window.Dispatcher.Hooks.OperationStarted += begin; window.Dispatcher.Hooks.OperationCompleted += end;
                    try { var clock = Stopwatch.StartNew(); action(); busy += clock.Elapsed.TotalMilliseconds; Pump(settleMs); }
                    finally { window.Dispatcher.Hooks.OperationStarted -= begin; window.Dispatcher.Hooks.OperationCompleted -= end; }
                    total += busy; return busy;
                }
                var page = (FrameworkElement)window.FindName("NotesDashboardView");
                var viewer = (ScrollViewer)page.FindName("DashboardScrollViewer");
                var steps = new List<string>();
                for (var i = 0; i < 4; i++) steps.Add($"sidebar{i}={Run("sidebar", () => vm.ToggleSidebarCommand.Execute(null)):F0}");
                steps.Add($"scrollDown={Run("scroll", () => { for (var i = 0; i < 12; i++) { viewer.ScrollToVerticalOffset(viewer.VerticalOffset + 220); Pump(16); } }):F0}");
                steps.Add($"scrollUp={Run("scroll", () => viewer.ScrollToTop()):F0}");
                steps.Add($"search={Run("search", () => vm.SearchQuery = "Planning 01", 900):F0}");
                steps.Add($"clear={Run("clear", () => vm.SearchQuery = "", 900):F0}");
                steps.Add($"toFlashcards={Run("flash", () => vm.ShowFlashcardsCommand.Execute(null), 1200):F0}");
                steps.Add($"toNotes={Run("notes", () => vm.ShowNotesCommand.Execute(null), 1200):F0}");
                Mark($"{label}: UI busy total={total:F0} ms  [{string.Join(' ', steps)}]");
                return total;
            }

            // Warm-up pass so JIT and first-realization costs don't pollute either measurement.
            Scenario("warmup");
            var quiet = Scenario("no automation client");

            // A real out-of-process-style UIA client on its own MTA thread, subscribing the way
            // assistive and text-input tools do. WPF starts maintaining its peer tree once one listens.
            var hwnd = new WindowInteropHelper(window).Handle;
            var ready = new ManualResetEventSlim();
            AutomationElement? root = null;
            var client = new Thread(() =>
            {
                root = AutomationElement.FromHandle(hwnd);
                Automation.AddStructureChangedEventHandler(root, TreeScope.Subtree, (_, _) => { });
                Automation.AddAutomationFocusChangedEventHandler((_, _) => { });
                Automation.AddAutomationPropertyChangedEventHandler(root, TreeScope.Subtree, (_, _) => { },
                    AutomationElement.NameProperty, AutomationElement.BoundingRectangleProperty);
                ready.Set();
            }) { IsBackground = true };
            client.SetApartmentState(ApartmentState.MTA); client.Start();
            var wait = Stopwatch.StartNew();
            while (!ready.IsSet && wait.ElapsedMilliseconds < 15000) Pump(50);
            Pump(1500);
            Mark($"client attached={ready.IsSet} ClientsAreListening={AutomationInteropProvider.ClientsAreListening}");

            Scenario("automation warmup");
            var listening = Scenario("with automation client");
            Mark($"automation overhead: {listening - quiet:F0} ms over the same scenario ({(quiet > 0 ? listening / quiet : 0):F2}x)");

            // Census: which elements make up the automation tree the client forces WPF to maintain.
            var byType = new Dictionary<string, int>(); var total = 0; var maxDepth = 0;
            void Walk(AutomationPeer peer, int depth)
            {
                total++; maxDepth = Math.Max(maxDepth, depth);
                var owner = (peer as UIElementAutomationPeer)?.Owner;
                var key = owner is null ? peer.GetType().Name : $"{owner.GetType().Name} ({peer.GetType().Name})";
                byType[key] = byType.GetValueOrDefault(key) + 1;
                foreach (var child in peer.GetChildren() ?? []) Walk(child, depth + 1);
            }
            if (UIElementAutomationPeer.CreatePeerForElement(window) is { } windowPeer) Walk(windowPeer, 0);
            Mark($"automation peers: {total}, max depth {maxDepth}");
            foreach (var (key, n) in byType.OrderByDescending(kv => kv.Value).Take(30)) Mark($"  {n,5}  {key}");
            File.WriteAllLines(Path.Combine(_output, "automation-cost.txt"), report);
        }
        finally { CloseLoadingWindow(window); }
    }
}
