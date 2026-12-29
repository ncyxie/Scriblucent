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
using Scriblucent.Models;
using Scriblucent.Services;
using Scriblucent.ViewModels;
using Scriblucent.Views;

internal static partial class Program
{
    /// <summary>A steady wheel down and up through a quiz of 120 questions, looked at and edited, its results, and the
    /// quizzes dashboard: --quiz-frames. How smooth it is shows on the real screen alone; the work of the window's thread anywhere.</summary>
    private static void ProbeQuizFrames()
    {
        var store = Path.Combine(_output, "quiz-frames-store"); if (Directory.Exists(store)) Directory.Delete(store, true); Directory.CreateDirectory(store);
        QuizQuestion Question(int i)
        {
            var kind = (QuizQuestionType)(i % 4); var question = new QuizQuestion { Type = kind, Question = $"Question {i}: what does this part of the breathing system do, and why does it matter?", Explanation = "The nose warms the air, and small hairs keep the dust out of it." };
            if (kind == QuizQuestionType.PlainText) question.PlainTextAnswer = "It warms the air and keeps the dust out";
            else question.Options = [.. Enumerable.Range(0, kind == QuizQuestionType.TrueFalse ? 2 : 4).Select(n => new QuizOption { Text = $"Answer {n}, a few words long", IsCorrect = n == 0 })];
            return question;
        }
        QuizDocument Quiz(int i, int questions) => new() { Title = $"Quiz {i:D3}", Questions = [.. Enumerable.Range(0, questions).Select(Question)] };
        File.WriteAllText(Path.Combine(store, "quizzes.json"), JsonSerializer.Serialize(Enumerable.Range(0, 400).Select(i => Quiz(i, 6)).ToList()));
        var settings = new AppSettings { Theme = "Light", LastView = "Notes", EnableSpellCheck = false, EnableAiFeatures = false, NoteNavigatorPinned = false };
        AppSettingsService.SettingsDirectoryOverride = store;
        typeof(AppSettingsService).GetField("_cachedSettings", BindingFlags.NonPublic | BindingFlags.Static)!.SetValue(null, settings);
        LoadNativeControlResources("Light"); MotionPolicy.Configure(MotionPreference.Full, false);
        var main = new MainWindow(settings) { Width = 1280, Height = 900, Left = 40, Top = 40, WindowStartupLocation = WindowStartupLocation.Manual, ShowInTaskbar = false };
        _app.MainWindow = main; var vm = (MainViewModel)main.DataContext; vm.PersistenceDirectoryOverride = store;
        var report = new List<string>();
        // SCRIBLUCENT_PROBE_ONLY=questions|editing: that part alone.
        var only = Environment.GetEnvironmentVariable("SCRIBLUCENT_PROBE_ONLY");
        void Measure(string name, Window window)
        {
            if (only is not null && !only.Split('|').Contains(name)) return;
            var viewer = ControlTree(window).OfType<ScrollViewer>().Where(v => v.IsVisible).MaxBy(v => v.ScrollableHeight)!;
            foreach (var down in new[] { true, false })
            {
                var gaps = new List<double>(); var busy = 0d; var worst = 0d; long last = 0; var from = viewer.VerticalOffset; var starts = new Dictionary<DispatcherOperation, long>(); var drawn = TimeSpan.MinValue; var at = double.NaN;
                void Began(object? s, DispatcherHookEventArgs e) => starts[e.Operation] = Stopwatch.GetTimestamp();
                void Ended(object? s, DispatcherHookEventArgs e) { if (starts.Remove(e.Operation, out var t)) { var ms = Stopwatch.GetElapsedTime(t).TotalMilliseconds; busy += ms; worst = Math.Max(worst, ms); } }
                void Frame(object? s, EventArgs e)
                {
                    if (e is RenderingEventArgs args) { if (args.RenderingTime == drawn) return; drawn = args.RenderingTime; }
                    var now = Stopwatch.GetTimestamp(); var place = Scriblucent.Controls.SmoothScrollCompositor.GetVisualOffset(viewer, Orientation.Vertical);
                    // Only while it moves: standing at the end or between two turns of the wheel, frames come slowly by themselves.
                    if (place != at && last != 0) gaps.Add(Stopwatch.GetElapsedTime(last, now).TotalMilliseconds);
                    (last, at) = (now, place);
                }
                window.Dispatcher.Hooks.OperationStarted += Began; window.Dispatcher.Hooks.OperationCompleted += Ended; CompositionTarget.Rendering += Frame;
                for (var i = 0; i < 55; i++) { viewer.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, Environment.TickCount, down ? -120 : 120) { RoutedEvent = UIElement.PreviewMouseWheelEvent, Source = viewer }); Pump(60); }
                CompositionTarget.Rendering -= Frame; window.Dispatcher.Hooks.OperationStarted -= Began; window.Dispatcher.Hooks.OperationCompleted -= Ended;
                var o = gaps.Order().ToArray();
                var line = string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{name} {(down ? "down" : "up")}: {1000 / o.Average():F0} a second, median {o[o.Length / 2]:F1} ms, p90 {o[(int)(o.Length * .9)]:F1}, worst {o[^1]:F0}, late {100.0 * o.Count(g => g > 8.3) / o.Length:F0}%, thread {busy / o.Length:F2} ms a frame, {1000 * busy / Math.Max(1, Math.Abs(viewer.VerticalOffset - from)):F0} ms for 1000 px, longest {worst:F0}, moved {Math.Abs(viewer.VerticalOffset - from):F0} of {viewer.ScrollableHeight:F0}, {gaps.Count} frames");
                report.Add(line); Console.WriteLine(line); Pump(700);
            }
        }
        try
        {
            main.Show(); main.Activate();
            var layer = (FrameworkElement)main.FindName("DashboardLoadingLayer");
            WaitLoading(() => vm.IsActiveDashboardReady && layer.Visibility == Visibility.Collapsed, 30000); Pump(800);
            vm.ShowQuizzesCommand.Execute(null); Pump(400);
            WaitLoading(() => vm.IsActiveDashboardReady && layer.Visibility == Visibility.Collapsed, 30000); Pump(1500);
            Measure("dashboard", main);
            EditorWorkspaceWindow.SavesByItself = false;
            main.EditorWorkspace.OpenQuiz(Quiz(999, 120)); var window = main.EditorWorkspace.Window!; window.Width = 1300; window.Height = 860; Pump(1800);
            var content = window.Sessions.Single().Content;
            void Press(string name) { ((Button)content.FindName(name)).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent)); Pump(1500); }
            var shown = ControlTree((FrameworkElement)content.FindName("QuestionsItemsControl")).OfType<ContentPresenter>().Where(c => c.Content is not null && c.Content.GetType().Name == "QuizPreviewQuestion").ToList();
            Console.WriteLine($"a question is made of {shown.Average(c => ControlTree(c).Count()):0} parts, {shown.Average(c => ControlTree(c).OfType<UIElement>().Count(e => !e.IsVisible)):0} of them hidden; {shown.Count} stand ready");
            Measure("questions", window);
            Press("ModeToggleButton"); Measure("editing", window); Press("ModeToggleButton");
            Press("StartQuizButton"); var taking = ((Border)content.FindName("TakingHost")).Child;
            taking.GetType().GetMethod("ShowResults", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)!.Invoke(taking, null); Pump(3000);
            Measure("results", window);
            File.WriteAllLines(Path.Combine(_output, "quiz-frames.txt"), report);
        }
        finally { CloseLoadingWindow(main); }
    }
}
