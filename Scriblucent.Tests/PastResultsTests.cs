using System.Text.Json;
using Scriblucent.Controls;
using Scriblucent.Models;
using Scriblucent.Services;

namespace Scriblucent.Tests;

public sealed class PastResultsTests
{
    private static AttemptAnswer Answer(AnswerMark mark, Guid? question = null) => new() { QuestionId = question ?? Guid.NewGuid(), Question = "Q", Given = "G", Right = "R", IsOwnWords = true, Mark = mark };
    private static QuizAttempt Attempt(DateTime date, params AttemptAnswer[] answers)
    {
        var attempt = new QuizAttempt
        {
            Date = date, PassingScorePercent = 60, TotalQuestions = answers.Length, CorrectCount = answers.Count(answer => answer.Mark == AnswerMark.Right),
            EarnedPoints = answers.Sum(answer => answer.Mark switch { AnswerMark.Right => 1, AnswerMark.Half => .5, _ => 0 })
        };
        attempt.Keep(answers);
        return attempt;
    }

    [Theory]
    [InlineData(9, 0, 1, 100, true)]   // 9 of 10 at worst
    [InlineData(5, 4, 1, 55.56, null)] // 5 of 10 or 6 of 10: it decides
    [InlineData(2, 7, 1, 22.22, false)]
    [InlineData(0, 0, 3, 0, null)]
    [InlineData(6, 4, 0, 60, true)]
    public void What_nobody_graded_counts_neither_way(int right, int wrong, int ungraded, double percent, bool? passed)
    {
        foreach (var open in new[] { AnswerMark.Waiting, AnswerMark.Unsure })
        {
            var attempt = Attempt(DateTime.Now, [.. Enumerable.Repeat(AnswerMark.Right, right).Concat(Enumerable.Repeat(AnswerMark.Wrong, wrong)).Concat(Enumerable.Repeat(open, ungraded)).Select(mark => Answer(mark))]);
            Assert.Equal((percent, passed, ungraded), (Math.Round(attempt.Percentage, 2), attempt.Passed, attempt.Ungraded));
        }
    }

    [Fact]
    public void Grading_later_moves_the_score_and_only_the_latest_attempt_tells_what_is_known()
    {
        Guid first = Guid.NewGuid(), second = Guid.NewGuid();
        var old = Attempt(new(2026, 12, 1), Answer(AnswerMark.Right), Answer(AnswerMark.Unsure, first), Answer(AnswerMark.Waiting, second));
        var late = Attempt(new(2026, 12, 2), Answer(AnswerMark.Wrong, first));
        var quiz = new QuizDocument { Questions = [new() { Id = first, LastAttemptCorrect = false }, new() { Id = second }], Attempts = [old, late] };

        old = quiz.Grade(old, 1, AnswerMark.Right, byAi: false);
        Assert.Equal((100, 2, 1), (old.Percentage, old.CorrectCount, old.Ungraded));
        Assert.False(quiz.Questions[0].LastAttemptCorrect);

        old = quiz.Grade(old, 2, AnswerMark.Half, byAi: true);
        Assert.Equal((2, 2.5, 0, true), (old.CorrectCount, old.EarnedPoints, old.Ungraded, old.Answers!.Read()[2].IsByAi));
        Assert.False(quiz.Questions[1].LastAttemptCorrect);

        // The person says otherwise, and once more.
        old = quiz.Grade(old, 2, AnswerMark.Right, byAi: false);
        Assert.Equal((3, 3d, false, true), (old.CorrectCount, old.EarnedPoints, old.Answers!.Read()[2].IsByAi, quiz.Questions[1].LastAttemptCorrect));
        old = quiz.Grade(old, 2, AnswerMark.Wrong, byAi: false);
        Assert.Equal((2, 2d, false), (old.CorrectCount, old.EarnedPoints, quiz.Questions[1].LastAttemptCorrect));
    }

    [Fact]
    public void An_attempt_from_before_answers_were_kept_reads_and_writes_as_it_was()
    {
        const string before = """{"Date":"2026-12-01T10:00:00","CorrectCount":7,"TotalQuestions":10,"EarnedPoints":7.5,"Percentage":75,"TimeTaken":"00:01:35","QuizTitle":"Cells","PassingScorePercent":60}""";
        var attempt = JsonSerializer.Deserialize<QuizAttempt>(before)!;
        Assert.Equal((75, true, 0), (attempt.Percentage, attempt.Passed, attempt.Ungraded));
        Assert.Equal(before, JsonSerializer.Serialize(attempt));

        var kept = JsonSerializer.Deserialize<QuizAttempt>(JsonSerializer.Serialize(Attempt(DateTime.Now, Answer(AnswerMark.Unsure), Answer(AnswerMark.Half))))!;
        Assert.Equal([AnswerMark.Unsure, AnswerMark.Half], kept.Answers!.Read().Select(answer => answer.Mark));
        Assert.Equal((50, 1), (kept.Percentage, kept.Ungraded));

        // As it is saved, and however the file was set out.
        var odd = Answer(AnswerMark.Wrong); (odd.Question, odd.Given) = ("Kodėl „ą\"\\\n心 😀“ </b>?", null);
        var text = JsonSerializer.Serialize(Attempt(DateTime.Now, odd), new JsonSerializerOptions { WriteIndented = true });
        Assert.Equal((odd.Question, null), JsonSerializer.Deserialize<QuizAttempt>(text)!.Answers!.Read().Select(answer => (answer.Question, answer.Given)).Single());
    }

    private sealed record Row(int Holds) : OpenableRow
    {
        public override bool CanOpen => Holds > 0;
        public override IEnumerable<CardRow> Inside() => Enumerable.Range(0, Holds).Select(_ => new Held());
    }
    private sealed record Held : CardRow;

    [Fact]
    public void A_row_opens_right_under_itself_and_the_card_stays_whole()
    {
        // Two of them say the same.
        var (first, same, last) = (new Row(2), new Row(2), new Row(1));
        var rows = new OpenableRows();
        rows.Show([first, same, new Row(0), last], "above");
        string Shape() => string.Concat(rows.Skip(1).Cast<CardRow>().Select(row => (row is Held ? "h" : "R") + row.Part.ToString()[0]));
        Assert.Equal("RTRMRMRB", Shape());

        rows.Toggle(same); Assert.Equal("RTRMhMhMRMRB", Shape());
        rows.Toggle(last); Assert.Equal("RTRMhMhMRMRMhB", Shape());
        rows.Toggle((OpenableRow)rows[5]); Assert.Equal("RTRMhMhMRMRMhB", Shape()); // it holds nothing
        rows.Replace(rows[7], new Held()); rows.Replace(last, last with { });
        Assert.Equal("RTRMhMhMRMRMhB", Shape());
        rows.Toggle(same); Assert.Equal("RTRMRMRMhB", Shape());
        Assert.False(same.IsOpen);
    }

    [Fact]
    public void A_past_day_tells_how_each_card_went_the_first_time()
    {
        Guid set = Guid.NewGuid(), other = Guid.NewGuid(), gone = Guid.NewGuid();
        FlashcardItem missed = new() { Question = "missed" }, easy = new() { Question = "easy" };
        StudyAnswer Given(int day, Guid of, Guid card, FlashcardReviewGrade grade) => new(new(2026, 12, day), of, card, StudiedAs.Repeat, grade);
        var days = FlashcardStatisticsCalculator.PastDays(
            [Given(24, set, easy.Id, FlashcardReviewGrade.Easy), Given(24, set, missed.Id, FlashcardReviewGrade.Again), Given(24, set, missed.Id, FlashcardReviewGrade.Good),
             Given(25, set, gone, FlashcardReviewGrade.Good), Given(26, other, easy.Id, FlashcardReviewGrade.Hard), Given(26, set, easy.Id, FlashcardReviewGrade.Good)],
            [(set, missed), (set, easy), (other, easy)]);

        Assert.Equal([new DateTime(2026, 12, 26), new DateTime(2026, 12, 24)], days.Select(day => day.Date));
        Assert.Equal([(easy, FlashcardReviewGrade.Hard), (easy, FlashcardReviewGrade.Good)], days[0].Cards);
        Assert.Equal([(missed, FlashcardReviewGrade.Again), (easy, FlashcardReviewGrade.Easy)], days[1].Cards);
    }
}
