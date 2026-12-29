using System.Globalization;
using System.Windows;
using Scriblucent.Controls;
using Scriblucent.Icons;
using Scriblucent.Localization;
using Scriblucent.Models;
using Scriblucent.Services;
using Scriblucent.Services.AI;
using Scriblucent.ViewModels;

namespace Scriblucent.Views;

internal sealed record AttemptsSummary(string Average, string Words, string Detail);
internal sealed record AttemptRow(string Title, string Details, string Percentage, QuizDocument Quiz, Action Changed, QuizAttempt Attempt) : OpenableRow
{
    public bool IsGraded => Attempt.Ungraded == 0;
    public bool Passed => Attempt.Passed == true;
    public override bool CanOpen => Attempt.Answers is not null;
    /// <summary>Grading puts another in its place.</summary>
    public bool IsSameAttempt(AttemptRow other) => ReferenceEquals(Quiz, other.Quiz) && Attempt.Date == other.Attempt.Date;
    /// <summary>The model grades what the quiz was left before it had.</summary>
    public bool IsGrading { get; init; }
    public bool AiCanGrade => !IsGrading && _isLeftForAi;
    private readonly bool _isLeftForAi = Attempt.Ungraded > 0 && AnswerMarker.Model() is not null && Attempt.Answers!.Read().Any(answer => answer.Mark == AnswerMark.Waiting);
    /// <summary>First what is still to be graded, then what was missed.</summary>
    public override IEnumerable<CardRow> Inside() => Attempt.Answers!.Read().Select(Item).OrderBy(answer => answer.Mark);
    /// <summary>What nobody is grading is the person's to decide.</summary>
    public QuizResultItem Item(AttemptAnswer answer, int index)
    {
        if (answer.Mark == AnswerMark.Waiting && !IsGrading) answer.Mark = AnswerMark.Unsure;
        return new(answer, index);
    }
}

/// <summary>How the attempts at one quiz went, or at all of them, the latest first.</summary>
public partial class QuizAttemptHistoryWindow : Window
{
    private readonly bool _isAll;
    private readonly Func<IEnumerable<(QuizDocument Quiz, Action Changed)>> _quizzes;
    private readonly Action _save;
    private readonly OpenableRows _rows = [];
    private readonly HashSet<(Guid Quiz, DateTime Date)> _grading = [];
    private readonly CancellationTokenSource _closed = new();

    /// <param name="open">What an open tab holds of a quiz: it saves that over what the library has.</param>
    internal QuizAttemptHistoryWindow(MainViewModel all, Func<Guid, (QuizDocument Quiz, Action Changed)?>? open = null)
        : this(LocalizationService.GetString("QuizAllQuizzes"), true, () => all.Quizzes.Items.Select(quiz => open?.Invoke(quiz.Document.Id) ?? (quiz.Document, quiz.NotifyChanged)), () => all.Quizzes.Save()) { }

    internal QuizAttemptHistoryWindow(QuizDocument quiz, Action? changed = null) : this(quiz.Title, false, () => [(quiz, changed ?? (() => { }))], () => { }) { }

    private QuizAttemptHistoryWindow(string subject, bool isAll, Func<IEnumerable<(QuizDocument Quiz, Action Changed)>> quizzes, Action save)
    {
        InitializeComponent();
        WindowThemeService.Register(this);
        FeatureWindowBounds.Attach(this);
        (_isAll, _quizzes, _save) = (isAll, quizzes, save);
        Subject.Text = subject;
        Rows.ItemsSource = _rows;
        CommandBindings.Add(new(QuizResultItem.CountAsRight, (_, e) => Decide(e.OriginalSource, AnswerMark.Right)));
        CommandBindings.Add(new(QuizResultItem.CountAsWrong, (_, e) => Decide(e.OriginalSource, AnswerMark.Wrong)));
        Closed += (_, _) => _closed.Cancel();
        Fill();
    }

    private static string Text(string key) => LocalizationService.GetString(key);

    private void Fill()
    {
        var rows = _quizzes().SelectMany(quiz => (quiz.Quiz.Attempts ?? []).Select(attempt => Row(quiz.Quiz, quiz.Changed, attempt))).OrderByDescending(row => row.Attempt.Date).ToArray();
        var none = rows.Length == 0;
        MoreButton.IsEnabled = !none;
        Rows.Visibility = none ? Visibility.Collapsed : Visibility.Visible;
        Empty.Visibility = none ? Visibility.Visible : Visibility.Collapsed;
        _rows.Show(rows, Summary(rows));
    }

    private static AttemptsSummary Summary(IEnumerable<AttemptRow> rows)
    {
        var graded = rows.Select(row => row.Attempt).Where(attempt => attempt.Graded > 0).ToArray();
        return new(graded.Length == 0 ? NoScore : Percent(graded.Average(attempt => attempt.Percentage)), LocalizationService.Count("QuizAttemptsAverage", graded.Length),
            graded.Length == 0 ? "" : string.Format(Text("QuizAttemptsBestAndPassed"), Percent(graded.Max(attempt => attempt.Percentage)), graded.Count(attempt => attempt.Passed == true), graded.Length));
    }

    private AttemptRow Row(QuizDocument quiz, Action changed, QuizAttempt attempt)
    {
        var date = LocalizationService.When(attempt.Date);
        var name = new[] { attempt.QuizTitle, quiz.Title, Text("Untitled") }.First(title => !string.IsNullOrWhiteSpace(title)).Trim();
        var details = new List<string> { attempt.TimeTaken.ToString(attempt.TimeTaken.TotalHours >= 1 ? @"h\:mm\:ss" : @"m\:ss", CultureInfo.CurrentCulture) };
        // A quiz's own attempts are told apart by when they were; those of all quizzes by the quiz first.
        if (_isAll) details.Insert(0, date);
        if (attempt.Graded > 0) details.Add(string.Format(CultureInfo.CurrentCulture, "{0:0.##} / {1}", attempt.Points, attempt.Graded));
        if (attempt.Ungraded > 0) details.Add(string.Format(CultureInfo.CurrentCulture, Text("QuizNotGraded"), attempt.Ungraded));
        return new AttemptRow(_isAll ? name : date, string.Join("  ·  ", details), attempt.Graded > 0 ? Percent(attempt.Percentage) : NoScore, quiz, changed, attempt) { IsGrading = _grading.Contains((quiz.Id, attempt.Date)) };
    }

    private const string NoScore = "–";
    private static string Percent(double value) => Math.Round(value, MidpointRounding.AwayFromZero).ToString(CultureInfo.CurrentCulture) + "%";

    private void More_Click(object sender, RoutedEventArgs e)
        => new MoreMenu().Add(AppIconKind.Clear, _isAll ? "QuizAttemptsClearAll" : "QuizAttemptsClear", Clear, danger: true).Open(MoreButton);

    private void Clear()
    {
        if (!ModernDialog.ConfirmDanger(this, Text(_isAll ? "QuizAttemptsClearAllTitle" : "QuizAttemptsClearTitle"),
                Text(_isAll ? "QuizAttemptsClearAllMessage" : "QuizAttemptsClearMessage"), Text("QuizAttemptsClearButton"))) return;
        foreach (var (quiz, changed) in _quizzes().Where(quiz => quiz.Quiz.Attempts is { Count: > 0 }).ToArray())
        {
            quiz.Attempts.Clear();
            changed();
        }
        _save();
        Fill();
    }

    private void Row_Click(object sender, RoutedEventArgs e) => _rows.Toggle((OpenableRow)((FrameworkElement)sender).DataContext);

    private void Continue_Click(object sender, RoutedEventArgs e)
    {
        // It stands on the row, which opens and closes by a click.
        e.Handled = true;
        _ = ContinueAsync((AttemptRow)((FrameworkElement)sender).DataContext);
        Focus();
    }

    /// <summary>Opens the attempt, and the model goes on where the quiz was left; what it cannot say is the person's to decide.</summary>
    private async Task ContinueAsync(AttemptRow row)
    {
        var key = (row.Quiz.Id, row.Attempt.Date);
        if (row.IsOpen) _rows.Toggle(row);
        if (!row.AiCanGrade) { _rows.Toggle(row); return; }
        _grading.Add(key);
        Renew(row);
        _rows.Toggle(Now(row)!);
        try
        {
            foreach (var (index, answer) in row.Attempt.Answers!.Read().Index().Where(answer => answer.Item.Mark == AnswerMark.Waiting))
            {
                var question = new QuizQuestion { Type = QuizQuestionType.PlainText, Question = answer.Question, PlainTextAnswer = answer.Right ?? "" };
                var mark = await AnswerMarker.CompareAsync(question, answer.Given ?? "", _closed.Token);
                if (_closed.IsCancellationRequested || Now(row) is null) return;
                Grade(row, index, mark, byAi: mark != AnswerMark.Unsure);
            }
        }
        catch (OperationCanceledException) { } // it waits for the next time
        finally
        {
            _grading.Remove(key);
            if (!_closed.IsCancellationRequested) Renew(row);
        }
    }

    /// <summary>The row an attempt has now; none once the history was cleared.</summary>
    private AttemptRow? Now(AttemptRow row) => _rows.OfType<AttemptRow>().FirstOrDefault(row.IsSameAttempt);

    private void Renew(AttemptRow which, QuizAttempt? graded = null)
    {
        if (Now(which) is { } row) _rows.Replace(row, Row(row.Quiz, row.Changed, graded ?? row.Attempt) with { IsOpen = row.IsOpen });
    }

    private void Decide(object source, AnswerMark mark)
    {
        if (source is not FrameworkElement { DataContext: QuizResultItem item }) return;
        // It stands under the attempt it belongs to.
        Grade(_rows.TakeWhile(row => !ReferenceEquals(row, item)).OfType<AttemptRow>().Last(), item.Index, mark, byAi: false);
        Focus();
    }

    private void Grade(AttemptRow which, int index, AnswerMark mark, bool byAi)
    {
        var row = Now(which)!;
        var graded = row.Quiz.Grade(row.Attempt, index, mark, byAi);
        // The answer stays where it is: it would jump away from under the pointer.
        if (row.IsOpen) _rows.Replace(_rows.SkipWhile(item => !ReferenceEquals(item, row)).OfType<QuizResultItem>().First(item => item.Index == index), row.Item(graded.Answers!.Read()[index], index));
        Renew(row, graded);
        _rows.Replace(_rows[0], Summary(_rows.OfType<AttemptRow>()));
        row.Changed();
        _save();
    }
}
