using System.Globalization;
using System.Windows;
using Scriblucent.Controls;
using Scriblucent.Icons;
using Scriblucent.Localization;
using Scriblucent.Models;
using Scriblucent.Services;
using Scriblucent.ViewModels;

namespace Scriblucent.Views;

internal sealed record AttemptsSummary(string Average, string Words, string Detail);
internal sealed record AttemptRow(string Title, bool Passed, string Details, string Percentage) : CardRow;

/// <summary>How the attempts at one quiz went, or at all of them, the latest first.</summary>
public partial class QuizAttemptHistoryWindow : Window
{
    private readonly MainViewModel? _all;
    private readonly QuizDocument? _quiz;

    public QuizAttemptHistoryWindow(MainViewModel mainViewModel) : this()
    {
        _all = mainViewModel;
        Subject.Text = LocalizationService.GetString("QuizAllQuizzes");
        Fill();
    }

    public QuizAttemptHistoryWindow(QuizDocument quizDocument) : this()
    {
        _quiz = quizDocument;
        Subject.Text = quizDocument.Title;
        Fill();
    }

    private QuizAttemptHistoryWindow()
    {
        InitializeComponent();
        WindowThemeService.Register(this);
        FeatureWindowBounds.Attach(this);
    }

    private static string Text(string key) => LocalizationService.GetString(key);

    private void Fill()
    {
        var attempts = (_quiz is not null ? [_quiz] : _all!.Quizzes.Items.Select(quiz => quiz.Document))
            .SelectMany(quiz => (quiz.Attempts ?? []).Select(attempt => (Quiz: quiz, Attempt: attempt))).OrderByDescending(row => row.Attempt.Date).ToArray();
        var none = attempts.Length == 0;
        MoreButton.IsEnabled = !none;
        Rows.Visibility = none ? Visibility.Collapsed : Visibility.Visible;
        Empty.Visibility = none ? Visibility.Visible : Visibility.Collapsed;
        if (none) return;
        var passed = attempts.Count(row => Passed(row.Attempt));
        Rows.ItemsSource = CardRow.Join(attempts.Select(row => Row(row.Quiz, row.Attempt))).Prepend<object>(new AttemptsSummary(
            Percent(attempts.Average(row => row.Attempt.Percentage)), LocalizationService.Count("QuizAttemptsAverage", attempts.Length),
            string.Format(Text("QuizAttemptsBestAndPassed"), Percent(attempts.Max(row => row.Attempt.Percentage)), passed, attempts.Length))).ToArray();
    }

    private AttemptRow Row(QuizDocument quiz, QuizAttempt attempt)
    {
        var date = LocalizationService.When(attempt.Date);
        var name = new[] { attempt.QuizTitle, quiz.Title, Text("Untitled") }.First(title => !string.IsNullOrWhiteSpace(title)).Trim();
        // Part of a point only shows where several right answers gave it.
        var points = attempt.EarnedPoints == Math.Floor(attempt.EarnedPoints) ? attempt.CorrectCount : attempt.EarnedPoints;
        var score = string.Format(CultureInfo.CurrentCulture, "{0:0.##} / {1}", points, attempt.TotalQuestions);
        var time = attempt.TimeTaken.ToString(attempt.TimeTaken.TotalHours >= 1 ? @"h\:mm\:ss" : @"m\:ss", CultureInfo.CurrentCulture);
        // A quiz's own attempts are told apart by when they were; those of all quizzes by the quiz first.
        return new(_quiz is null ? name : date, Passed(attempt), string.Join("  ·  ", _quiz is null ? [date, time, score] : new[] { time, score }), Percent(attempt.Percentage));
    }

    private static bool Passed(QuizAttempt attempt) => attempt.Percentage >= attempt.PassingScorePercent;
    private static string Percent(double value) => Math.Round(value, MidpointRounding.AwayFromZero).ToString(CultureInfo.CurrentCulture) + "%";

    private void More_Click(object sender, RoutedEventArgs e)
        => new MoreMenu().Add(AppIconKind.Clear, _quiz is null ? "QuizAttemptsClearAll" : "QuizAttemptsClear", Clear, danger: true).Open(MoreButton);

    private void Clear()
    {
        if (!ModernDialog.ConfirmDanger(this, Text(_quiz is null ? "QuizAttemptsClearAllTitle" : "QuizAttemptsClearTitle"),
                Text(_quiz is null ? "QuizAttemptsClearAllMessage" : "QuizAttemptsClearMessage"), Text("QuizAttemptsClearButton"))) return;
        if (_quiz is not null) _quiz.Attempts.Clear();
        else
        {
            foreach (var quiz in _all!.Quizzes.Items.Where(quiz => quiz.Document.Attempts is { Count: > 0 }))
            {
                quiz.Document.Attempts.Clear();
                quiz.NotifyChanged();
            }
            _all.Quizzes.Save();
        }
        Fill();
    }
}
