using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Scriblucent.Controls;
using Scriblucent.Localization;
using Scriblucent.Models;
using Scriblucent.Views;

internal static partial class Program
{
    private static void ProbeQuizReview()
    {
        var checks = new List<string>();
        foreach (var theme in new[] { "Light", "Dark" })
        foreach (var language in new[] { "en", "lt" })
        {
            LoadNativeControlResources(theme);
            Scriblucent.ThemeManager.SetTheme(theme);
            LocalizationService.SetCulture(language);
            var quiz = new QuizDocument
            {
                Questions = Enumerable.Range(1, 108).Select(index => new QuizQuestion
                {
                    Question = "Question " + index,
                    Options = [new() { Text = "First answer", IsCorrect = true }, new() { Text = "Second answer" }]
                }).ToList()
            };
            var progress = new QuizProgressSession { Questions = quiz.Questions, CurrentQuestionIndex = 2 };
            for (var index = 0; index < quiz.Questions.Count; index++)
            {
                if (index % 4 >= 2) progress.FlaggedQuestionIds.Add(quiz.Questions[index].Id);
                if (index % 2 == 1) progress.SelectedOptionIndexesByQuestionId[quiz.Questions[index].Id] = [0];
            }
            Window? shown = null;
            QuizTaking Open(QuizProgressSession session)
            {
                var part = new QuizTaking(quiz, resumeFrom: session);
                shown = new Window { Width = 920, Height = 720, ShowInTaskbar = false, Content = part };
                shown.Show(); Pump(450); return part;
            }
            var taking = Open(progress);
            try
            {
                var list = (ItemsControl)taking.FindName("QuestionNavItemsControl");
                Button Chip(int index) => ControlTree(list).OfType<Button>().Single(button => button.DataContext is QuizNavItem item && item.Index == index);
                void Check(int index, bool current)
                {
                    var chip = Chip(index);
                    var item = (QuizNavItem)chip.DataContext;
                    var flagged = item.IsFlagged;
                    Require(item.IsCurrent == current && Scriblucent.Behaviors.SelectionRimBehavior.GetIsSelected(chip) == current, "The rim did not follow the question shown.");
                    Require(item.State == QuizNumberState.Answered
                        ? ReferenceEquals(chip.Background, taking.FindResource("AccentPrimarySubtleHover")) : chip.Background is System.Windows.Media.SolidColorBrush { Color.A: 0 },
                        "A number did not show whether its question is answered.");
                    var flag = ControlTree(chip).OfType<System.Windows.Shapes.Ellipse>().Single(dot => dot.Name == "ReviewFlag");
                    Require(flag.IsVisible == flagged, "Review flag visibility did not follow the question.");
                    var number = ControlTree(chip).OfType<TextBlock>().Single(text => text.Name == "QuestionNumber");
                    var numberBounds = number.TransformToAncestor(chip).TransformBounds(new Rect(number.RenderSize));
                    Require(numberBounds.Left >= 0 && numberBounds.Right <= chip.ActualWidth && Math.Abs(numberBounds.Left + numberBounds.Width / 2 - chip.ActualWidth / 2) < .75,
                        "A number was cut off or not in the middle.");
                    // Its digits, without the room its line has over them.
                    if (flagged) Require(!new Rect(numberBounds.X, numberBounds.Y + 3, numberBounds.Width, numberBounds.Height - 3).IntersectsWith(flag.TransformToAncestor(chip).TransformBounds(new Rect(flag.RenderSize))), "The flag covered the number.");
                    Require(AutomationProperties.GetName(chip) == item.NavToolTip, "Navigator accessibility lost the visible question states.");
                    var face = (InteractionSurface)chip.Template.FindName("ButtonBorder", chip);
                    face.AnimateState(true, false, false);
                    if (flagged) Require(flag.IsVisible, "Hover hid the review marker.");
                    face.AnimateState(false, false, false);
                }
                foreach (var current in new[] { 0, 1, 2, 3 })
                {
                    Chip(current).RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Pump(500);
                    for (var index = 0; index < 4; index++) Check(index, index == current);
                }
                SaveControlCapture(taking, $"quiz-review-{theme}-{language}");
                var flagAction = (Button)taking.FindName("FlagQuestionButton");
                Require(((IconLabel)taking.FindName("FlagQuestionLabel")).Text == LocalizationService.GetString("QuizFlaggedForReview"),
                    "Active review button did not state that the question is flagged.");
                Require((string)flagAction.ToolTip == LocalizationService.GetString("QuizUnflagQuestion"), "Active review button did not explain how to remove the flag.");
                flagAction.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Pump(200); Check(3, true);
                Require(!taking.CaptureProgress()!.FlaggedQuestionIds.Contains(quiz.Questions[3].Id), "Unflagging was not reflected in progress.");
                flagAction.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Pump(200); Check(3, true);
                progress = taking.CaptureProgress()!;
                var scroll = ControlTree(list).OfType<ScrollViewer>().First();
                scroll.ScrollToBottom(); Pump(250);
                Check(106, false); Check(107, false);
                SaveControlCapture(taking, $"quiz-review-long-{theme}-{language}");
            }
            finally { taking.Stop(); shown!.Close(); Pump(80); }
            taking = Open(progress);
            try
            {
                Require(((IconLabel)taking.FindName("FlagQuestionLabel")).Text == LocalizationService.GetString("QuizFlaggedForReview"),
                    "Resuming lost the active question's review state.");
                quiz.ExamMode = true;
                RemainingCall(taking, "LoadQuestion"); Pump(80);
                Require(((Button)taking.FindName("PreviousButton")).Visibility == Visibility.Collapsed
                    && ((TextBlock)taking.FindName("NavStatusText")).Text == LocalizationService.GetString("QuizNavExamHint"), "An exam offered a way back or did not say it has none.");
                Require(ControlTree((ItemsControl)taking.FindName("QuestionNavItemsControl")).OfType<Button>().All(button => !button.IsHitTestVisible), "An exam let its numbers be clicked.");
            }
            finally { taking.Stop(); shown!.Close(); Pump(80); }
            checks.Add($"{theme}/{language}: all current/answered/flagged combinations, hover, toggle, resume, exam lock and three-digit virtualized tiles passed.");
        }
        File.WriteAllLines(Path.Combine(_output, "quiz-review-checks.txt"), checks);
        foreach (var check in checks) Console.WriteLine(check);
    }
}
