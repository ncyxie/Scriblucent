using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Scriblucent;
using Scriblucent.Animations;
using Scriblucent.Controls;
using Scriblucent.Localization;
using Scriblucent.Models;
using Scriblucent.Services;

internal static partial class Program
{
    private static void ProbeDashboardToolbar(string theme)
    {
        _wake16 = true;
        LoadNativeControlResources(theme); ThemeManager.SetTheme(theme);
        var (window, model, _) = LoadingWindow(theme, MotionPreference.Full, 0);
        var report = new List<string>();
        try
        {
            window.Show(); WaitLoading(() => model.IsActiveDashboardReady); Pump(400);
            var header = (DashboardHeaderPanel)window.FindName("DashboardHeader");
            var actions = (DashboardActionStrip)window.FindName("DashboardCollectionActions");
            // The whole way of an update: found, waiting in the bar and in the bell, looked at, still waiting.
            var settings = new AppSettings();
            window.InitializeUpdateNotifications(new(() => settings, _ => { }, _ => Task.FromResult(new GitHubUpdateResult
            {
                CurrentVersion = "1.0.0", IsUpdateAvailable = true, HasComparableVersions = true,
                LatestRelease = new() { Name = "Scriblucent 1.1.0", TagName = "v1.1.0", PublishedAt = DateTimeOffset.Now.AddDays(-1), HtmlUrl = GitHubUpdateService.ReleasesUrl }
            }), action => window.Dispatcher.InvokeAsync(action).Task, (_, _) => Task.CompletedTask));
            var news = (Notice)window.FindName("UpdateNotice"); var newsWord = (IconLabel)window.FindName("UpdateWord");
            WaitLoading(() => news.IsVisible); Pump(400);
            Require(newsWord.Text == "Update 1.1.0", $"The update chip says '{newsWord.Text}'.");
            var folded = new List<string>();
            void CheckNews(string where)
            {
                if (actions.IsVisible) CheckToolbarBounds(header, actions);
                window.UpdateLayout();
                Rect At(FrameworkElement part) => part.TransformToAncestor(header).TransformBounds(new Rect(part.RenderSize));
                var chip = At(news); var next = actions.IsVisible ? At(actions) : At((FrameworkElement)header.Children[2]);
                Require(news.IsVisible && chip.Left >= At((FrameworkElement)header.Children[0]).Right - 1 && chip.Right <= next.Left + 1, $"The update chip overlaps its neighbours, {where}: {chip}, next {next}.");
                var word = newsWord.Children.OfType<TextBlock>().Single();
                if (!word.IsVisible) folded.Add(where);
                Require(word.IsVisible ? chip.Width > 100 : Math.Abs(chip.Width - 40) < 1, $"The update chip is cut off, {where}: {chip}.");
            }
            CheckNews("notes 1280"); Require(folded.Count == 0, "The update chip lost its words in a wide bar.");
            SaveControlCapture((FrameworkElement)window.Content, $"toolbar-scene-{theme}-Notes");
            foreach (var kind in new[] { "Notes", "Flashcards", "Quizzes", "MindMaps" })
            {
                var command = kind switch { "Notes" => model.ShowNotesCommand, "Flashcards" => model.ShowFlashcardsCommand, "Quizzes" => model.ShowQuizzesCommand, _ => model.ShowMindMapsCommand };
                command.Execute(null); WaitLoading(() => model.IsActiveDashboardReady); Pump(32);
                WaitLoading(() => !actions.IsTransitioning);
                window.UpdateLayout();
                bool hasActions = kind is "Flashcards" or "Quizzes";
                Require(actions.IsVisible == hasActions, "Collection actions did not follow the active dashboard.");
                if (!hasActions) continue;
                var buttons = ControlTree(actions).OfType<Button>().Where(button => button.IsVisible).ToArray();
                Require(buttons.Length == 2, "Dashboard exposed an irrelevant collection action.");
                foreach (var culture in new[] { "en", "lt" })
                foreach (var width in new[] { 1280d, 900d, 760d })
                {
                    LocalizationService.SetCulture(culture); window.Width = width; Pump(220); window.UpdateLayout();
                    CheckNews($"{kind} {culture} {width}"); bool alone = folded.Count > 0 && folded[^1] == $"{kind} {culture} {width}";
                    InvokeOrderingButton((Button)window.FindName("TopSearchButton")); Pump(350);
                    var search = (FrameworkElement)window.FindName("TopSearchPanel");
                    Require(search.IsVisible && search.ActualWidth >= 80, "Narrow toolbar left no usable search field.");
                    SaveLocalControlCapture(header, $"toolbar-{theme}-{kind}-{culture}-{width}-search");
                    CheckNews($"{kind} {culture} {width} search");
                    InvokeOrderingButton((Button)window.FindName("TopSearchButton")); Pump(300);
                    CheckNews($"{kind} {culture} {width} search closed");
                    Require((folded.Count > 0 && folded[^1] == $"{kind} {culture} {width} search closed") == alone, $"The update chip did not come back as it was once the search had closed: {kind} {culture} {width}.");
                    SaveLocalControlCapture(header, $"toolbar-{theme}-{kind}-{culture}-{width}");
                }
                window.Width = 1280; Pump(250);
                SaveControlCapture((FrameworkElement)window.Content, $"toolbar-scene-{theme}-{kind}");
                foreach (var button in buttons)
                {
                    string expected = button.Name switch
                    {
                        "DashboardCombineButton" => kind == "Flashcards" ? "FlashcardCombineWindow" : "QuizLibraryWindow",
                        _ => kind == "Flashcards" ? "FlashcardStatisticsWindow" : "QuizAttemptHistoryWindow"
                    };
                    string? actual = null;
                    var closer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(60) };
                    closer.Tick += (_, _) =>
                    {
                        var dialog = window.OwnedWindows.Cast<Window>().FirstOrDefault(child => child.IsVisible);
                        if (dialog is null) return;
                        actual = dialog.GetType().Name; dialog.Close(); closer.Stop();
                    };
                    closer.Start();
                    try { InvokeOrderingButton(button); Pump(500); }
                    finally { closer.Stop(); }
                    Require(actual == expected, $"{kind}/{button.Name}: direct action opened {actual ?? "nothing"}, expected {expected}.");
                }
                report.Add($"{theme}/{kind}: pinned one-click collection actions open the correct dialogs; matching icon controls and English/Lithuanian tooltips fit at three widths, with search open/closed and no overlapping controls.");
            }
            string? looked = null;
            var details = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(60) };
            details.Tick += (_, _) =>
            {
                if (window.OwnedWindows.Cast<Window>().FirstOrDefault(child => child.IsVisible) is not { } dialog) return;
                looked = dialog.GetType().Name; details.Stop(); dialog.Close();
            };
            details.Start();
            try { InvokeOrderingButton((Button)window.FindName("UpdateButton")); Pump(600); }
            finally { details.Stop(); }
            Require(looked == "UpdateCheckDialog", $"The update chip opened {looked ?? "nothing"}.");
            Require(news.IsVisible, "The update chip left before the update was made.");
            var bell = (ReminderBellButton)window.FindName("BellButton"); var list = (System.Windows.Controls.Primitives.Popup)bell.FindName("ListPopup"); var row = (Button)bell.FindName("UpdateRow");
            InvokeOrderingButton((Button)bell.FindName("Opener")); Pump(500);
            Require(list.IsOpen && row.IsVisible && ((TextBlock)bell.FindName("UpdateName")).Text == newsWord.Text && !((FrameworkElement)bell.FindName("Number")).IsVisible, "The bell does not tell of the update, or counts it.");
            looked = null; details.Start();
            try { InvokeOrderingButton(row); Pump(600); }
            finally { details.Stop(); }
            Require(looked == "UpdateCheckDialog" && !list.IsOpen, $"The update's row opened {looked ?? "nothing"}.");
            model.Bell.DoNotDisturb = true; Pump(500); Require(!news.IsVisible && row.Visibility == Visibility.Visible, "Do not disturb leaves the chip, or takes the row.");
            model.Bell.DoNotDisturb = false; Pump(500); Require(news.IsVisible, "The chip did not come back after Do not disturb.");
            Require(((FrameworkElement)window.FindName("SettingsUpdateBadge")).IsVisible, "Settings lost its mark although the update still waits.");
            report.Add($"{theme}/update: found, waits in the bar and in the bell, both open its details, neither counts it; Do not disturb hides the chip only; Settings keeps its mark. Icon alone: {string.Join("; ", folded)}.");
        }
        finally { CloseLoadingWindow(window); }
        File.WriteAllLines(Path.Combine(_output, "toolbar-checks.txt"), report);
        foreach (var line in report) Console.WriteLine(line);
    }
    private static void CheckToolbarBounds(DashboardHeaderPanel header, StackPanel actions)
    {
        Rect Bounds(FrameworkElement element) => element.TransformToAncestor(header).TransformBounds(new Rect(element.RenderSize));
        var brand = (FrameworkElement)header.Children[0]; var utility = (FrameworkElement)header.Children[2];
        var actionBounds = Bounds(actions); var utilityBounds = Bounds(utility); var brandBounds = Bounds(brand);
        Require(brandBounds.Right <= actionBounds.Left + 1 && actionBounds.Right <= utilityBounds.Left + 1
            && utilityBounds.Right <= header.ActualWidth + 1, $"Toolbar groups overlap at {header.ActualWidth}: brand={brandBounds}, actions={actionBounds}, utility={utilityBounds}.");
        foreach (var button in ControlTree(actions).OfType<Button>().Where(button => button.IsVisible))
        {
            Require(button.IsEnabled && Math.Abs(button.ActualHeight - 32) < 1 && button.ActualWidth >= 33, $"Collection action lost its direct hit target: {button.Name}, enabled={button.IsEnabled}, size={button.RenderSize}, header={header.ActualWidth}.");
            Require(!ControlTree(button).OfType<TextBlock>().Any(), "A collection action retained a text label in the icon toolbar.");
            Require(button.ToolTip is string tip && !string.IsNullOrWhiteSpace(tip)
                && System.Windows.Automation.AutomationProperties.GetName(button) == tip, "Collection action lost its descriptive tooltip or accessible name.");
        }
    }
}
