using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;
using Scriblucent;
using Scriblucent.Animations;
using Scriblucent.Models;
using Scriblucent.Services;
using Scriblucent.Services.WebEditor;
using Scriblucent.ViewModels;

internal static partial class Program
{
    /// <summary>
    /// Motion on the real screen, frame by frame, on a copy of a real library: the loading page
    /// fading out at start, then the pages panel opening and closing by the editor's Pages button,
    /// with the window wide (beside the note) and narrow (the floating card). For each moving frame: when it came and where the motion stood;
    /// then the window thread's work over 6 ms, by what it ran.
    /// </summary>
    private static void ProbePagesFrames(string source)
    {
        var report = new List<string>();
        void Mark(string line) { report.Add(line); Console.WriteLine(line); File.WriteAllLines(Path.Combine(_output, "pages-frames.txt"), report); }
        var store = Path.Combine(_output, "store");
        if (Directory.Exists(store)) Directory.Delete(store, true);
        CopyLibrary(source, store);
        AppSettingsService.SettingsDirectoryOverride = store;
        var settings = new AppSettings { Theme = "Light", LastView = "Notes", EnableAutoSave = false, EnableAiFeatures = false, EnableSpellCheck = false, NoteNavigatorPinned = true };
        typeof(AppSettingsService).GetField("_cachedSettings", BindingFlags.NonPublic | BindingFlags.Static)!.SetValue(null, settings);
        WebEditorHost.MediaDirectoryOverride = Path.Combine(store, "NotesMedia");
        LoadNativeControlResources(settings.Theme);
        MotionPolicy.Configure(MotionPreference.Full, false);
        var main = new MainWindow(settings) { Width = 1280, Height = 900, Left = 40, Top = 40, WindowStartupLocation = WindowStartupLocation.Manual, ShowInTaskbar = false };
        _app.MainWindow = main;
        var vm = (MainViewModel)main.DataContext; vm.PersistenceDirectoryOverride = store;

        void Watch(string name, Action act, Func<string> where, int ms = 900, Func<bool>? until = null)
        {
            var frames = new List<(double At, string Where)>();
            var ops = new List<(double At, double Ms, string What)>();
            var starts = new Dictionary<DispatcherOperation, long>();
            var start = Stopwatch.GetTimestamp();
            var method = typeof(DispatcherOperation).GetField("_method", BindingFlags.NonPublic | BindingFlags.Instance);
            var args = typeof(DispatcherOperation).GetField("_args", BindingFlags.NonPublic | BindingFlags.Instance);
            DispatcherHookEventHandler begin = (_, e) => starts[e.Operation] = Stopwatch.GetTimestamp();
            DispatcherHookEventHandler end = (_, e) =>
            {
                if (!starts.Remove(e.Operation, out var s) || Stopwatch.GetElapsedTime(s).TotalMilliseconds is var took && took <= 6) return;
                var ran = (args?.GetValue(e.Operation) as Delegate ?? method?.GetValue(e.Operation) as Delegate)?.Method;
                ops.Add((Stopwatch.GetElapsedTime(start, s).TotalMilliseconds, took, $"{e.Operation.Priority} {ran?.DeclaringType?.Name}.{ran?.Name}"));
            };
            EventHandler frame = (_, _) => frames.Add((Stopwatch.GetElapsedTime(start).TotalMilliseconds, where()));
            Dispatcher.CurrentDispatcher.Hooks.OperationStarted += begin; Dispatcher.CurrentDispatcher.Hooks.OperationCompleted += end;
            CompositionTarget.Rendering += frame;
            act();
            var waited = Stopwatch.StartNew();
            while (until is not null && !until() && waited.ElapsedMilliseconds < 60000) Pump(20);
            Pump(ms);
            Dispatcher.CurrentDispatcher.Hooks.OperationStarted -= begin; Dispatcher.CurrentDispatcher.Hooks.OperationCompleted -= end;
            CompositionTarget.Rendering -= frame;
            var moving = frames.Where((f, i) => i > 0 && f.Where != frames[i - 1].Where).ToList();
            if (moving.Count == 0) { Mark($"{name}: nothing moved"); return; }
            var (from, to) = (moving[0].At - 30, moving[^1].At);
            var shown = frames.Where(f => f.At >= from && f.At <= to).ToList();
            var gaps = shown.Zip(shown.Skip(1), (a, b) => b.At - a.At).ToList();
            Mark($"{name}: moving from {moving[0].At:0} to {to:0} ms in {moving.Count} frames, longest gap {gaps.DefaultIfEmpty(0).Max():0} ms");
            Mark("   frames: " + string.Join("  ", shown.Select(f => $"{f.At:0}:{f.Where}")));
            var work = ops.Where(o => o.At + o.Ms >= from && o.At <= to).ToList();
            if (work.Count > 0) Mark("   work over 6 ms: " + string.Join("  ", work.Select(o => $"{o.At:0}+{o.Ms:0} {o.What}")));
        }

        try
        {
            // The loading page covers the dashboard until its cards are drawn, then fades out.
            var cover = (FrameworkElement)main.FindName("DashboardLoadingLayer");
            Watch("loading page fading out", main.Show, () => cover.IsVisible && cover.Opacity < 1 ? $"{cover.Opacity:0.00}" : "-", 600,
                () => vm.IsActiveDashboardReady && !cover.IsVisible);
            Pump(20000);

            Func<string> Docked(EditorWorkspaceWindow w) => () => $"{((FrameworkElement)w.FindName("PagesSide")).ActualWidth:0}";
            Func<string> Sheet(EditorWorkspaceWindow w) => () =>
            {
                var card = typeof(EditorWorkspaceWindow).GetField("_pagesSheetCard", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(w) as FrameworkElement;
                return card is null ? "-" : $"{(card.RenderTransform as TranslateTransform)?.X ?? 0:0}/{card.Opacity:0.00}";
            };
            Button Toggle(EditorWorkspaceWindow w) => (Button)((Control)w.FindName("EditorTabs")).Template.FindName("PagesToggle", (Control)w.FindName("EditorTabs"));
            bool PagesOpen(EditorWorkspaceWindow w) => typeof(EditorWorkspaceWindow).GetField("_pagesOpen", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(w) is true;
            var input = new PostedInput(Pump);
            // Pressed as a hand does, on the button itself; the press is posted as the system would.
            void Press(EditorWorkspaceWindow w)
            {
                var button = Toggle(w);
                input.Move(button, new Point(button.ActualWidth / 2, button.ActualHeight / 2), settle: 0);
                input.Down(settle: 0);
                input.Up(settle: 0);
            }

            main.EditorWorkspace.ShowPageNavigator(); Pump(2500);
            var window = main.EditorWorkspace.Window ?? throw new Exception("No editor window.");
            window.Left = 60; window.Top = 60; window.Width = 1400; window.Height = 860; Pump(1500);
            main.EditorWorkspace.OpenNote(vm.Notes.OrderByDescending(n => n.Document.LastModified).First()); Pump(4000);
            for (var i = 1; i <= 3; i++)
            {
                Watch($"wide, close {i}", () => Press(window), Docked(window));
                Pump(500);
                Watch($"wide, open {i}", () => Press(window), Docked(window));
                Pump(500);
            }
            // Narrow, the floating card covers the window with a layer that takes clicks beside it, and
            // it opens without waiting for anything: the button's click is raised directly.
            window.Width = 900; Pump(1500);
            if (PagesOpen(window)) { Toggle(window).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)); Pump(1000); }
            for (var i = 1; i <= 3; i++)
            {
                Watch($"narrow, open {i}", () => Toggle(window).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)), Sheet(window));
                Pump(500);
                Watch($"narrow, close {i}", () => Toggle(window).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)), Sheet(window));
                Pump(500);
            }
        }
        finally
        {
            main.EditorWorkspace.Window?.Close();
            CloseLoadingWindow(main);
            WebEditorHost.MediaDirectoryOverride = null;
        }
    }
}
