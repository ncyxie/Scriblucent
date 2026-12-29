using System.IO;
using Scriblucent.Services;

namespace Scriblucent.Tests;

public sealed class StudyLogTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "study-log-" + Guid.NewGuid().ToString("N"));
    private static readonly DateTime Now = new(2026, 12, 24, 20, 0, 0);
    private static readonly Guid Set = Guid.NewGuid(), Other = Guid.NewGuid();
    private string Log => Path.Combine(_folder, StudyLog.FileName);
    public void Dispose() { if (Directory.Exists(_folder)) Directory.Delete(_folder, true); }

    private static StudyAnswer On(int daysAgo, Guid? card = null, StudiedAs kind = StudiedAs.Repeat, bool known = true)
        => new(DateOnly.FromDateTime(Now).AddDays(-daysAgo), Set, card ?? Guid.NewGuid(), kind, known ? FlashcardReviewGrade.Good : FlashcardReviewGrade.Again);

    [Fact]
    public void Answers_come_back_from_the_file()
    {
        var card = Guid.NewGuid();
        var log = new StudyLog(_folder);
        // Late in the evening somewhere east: it was that day there, whatever it is in Greenwich.
        log.Add(new DateTimeOffset(2026, 12, 24, 1, 30, 0, TimeSpan.FromHours(2)), Set, card, StudiedAs.First, FlashcardReviewGrade.Again);
        log.Add(new DateTimeOffset(2026, 12, 24, 23, 30, 0, TimeSpan.FromHours(2)), Other, card, StudiedAs.Practice, FlashcardReviewGrade.Easy);
        Assert.True(log.Finish(TimeSpan.FromSeconds(5)));

        var again = new StudyLog(_folder);
        Assert.Equal(log.Answers(), again.Answers());
        Assert.Equal([new StudyAnswer(new(2026, 12, 24), Set, card, StudiedAs.First, FlashcardReviewGrade.Again)], again.Answers(Set));
    }

    [Fact]
    public void A_line_cut_off_harms_no_other()
    {
        var log = new StudyLog(_folder);
        log.Add(Set, Guid.NewGuid(), StudiedAs.Repeat, FlashcardReviewGrade.Good);
        log.Finish(TimeSpan.FromSeconds(5));
        File.AppendAllText(Log, "2026-12-24T10:00:00+02:00 abc");

        var next = new StudyLog(_folder);
        next.Add(Set, Guid.NewGuid(), StudiedAs.Repeat, FlashcardReviewGrade.Good);
        next.Finish(TimeSpan.FromSeconds(5));
        Assert.Equal(2, new StudyLog(_folder).Answers().Count);
    }

    [Fact]
    public void A_line_that_could_not_be_written_goes_with_the_next()
    {
        var log = new StudyLog(_folder);
        log.Add(Set, Guid.NewGuid(), StudiedAs.Repeat, FlashcardReviewGrade.Good);
        log.Finish(TimeSpan.FromSeconds(5));
        using (new FileStream(Log, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            log.Add(Set, Guid.NewGuid(), StudiedAs.Repeat, FlashcardReviewGrade.Good);
            Assert.True(log.Finish(TimeSpan.FromSeconds(5)));
        }
        log.Add(Set, Guid.NewGuid(), StudiedAs.Repeat, FlashcardReviewGrade.Good);
        log.Finish(TimeSpan.FromSeconds(5));
        Assert.Equal(3, new StudyLog(_folder).Answers().Count);
    }

    [Fact]
    public void One_set_or_all_can_be_forgotten()
    {
        var log = new StudyLog(_folder);
        foreach (var set in new[] { Set, Other, Set }) log.Add(set, Guid.NewGuid(), StudiedAs.Repeat, FlashcardReviewGrade.Good);
        log.Clear(Set);
        Assert.Equal([Other], log.Answers().Select(answer => answer.Set));
        Assert.Equal([Other], new StudyLog(_folder).Answers().Select(answer => answer.Set));
        log.Clear();
        Assert.Empty(log.Answers());
        Assert.Empty(new StudyLog(_folder).Answers());
    }

    [Theory]
    [InlineData(new[] { 0, 1, 2 }, 3, 3)]
    [InlineData(new[] { 1, 2 }, 2, 2)]           // none yet today: not broken
    [InlineData(new[] { 2, 3, 4 }, 0, 3)]        // yesterday was missed
    [InlineData(new[] { 0, 2, 3, 4, 5 }, 1, 4)]
    public void Days_in_a_row(int[] daysAgo, int streak, int longest)
    {
        var studied = FlashcardStatisticsCalculator.Studied([.. daysAgo.Select(day => On(day))], Now)!;
        Assert.Equal((streak, longest), (studied.Streak, studied.LongestStreak));
    }

    [Fact]
    public void Cards_a_day_and_how_many_were_remembered()
    {
        var card = Guid.NewGuid();
        var studied = FlashcardStatisticsCalculator.Studied([
            On(3), On(3), On(3, known: false),                                         // three cards, one missed
            On(1, card, known: false), On(1, card),                                    // one card, answered twice
            On(1, kind: StudiedAs.First, known: false), On(1, kind: StudiedAs.Practice, known: false), // studied, but no repeats
            On(40)], Now)!;
        Assert.Equal(14, studied.Days.Count);
        Assert.Equal((Now.Date, 0), (studied.Days[^1].Date, studied.Days[^1].Cards));
        Assert.Equal([3, 0, 3, 0], studied.Days.TakeLast(4).Select(day => day.Cards));
        Assert.Equal((5, 60), (studied.Repeated, studied.RememberedPercent));
        // Six cards over the thirteen days before today, which has none yet: never "0 a day" when there were some.
        Assert.Equal(1, studied.CardsADay);
        Assert.Null(FlashcardStatisticsCalculator.Studied([], Now));
        Assert.Equal(3, FlashcardStatisticsCalculator.Studied([On(1), On(1), On(1), On(0), On(0), On(0)], Now)!.CardsADay);
    }
}
