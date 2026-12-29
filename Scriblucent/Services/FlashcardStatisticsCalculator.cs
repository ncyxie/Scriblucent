using Scriblucent.Models;

namespace Scriblucent.Services;

public enum CardMaturity
{
    New,
    Learning,
    Mature
}

public readonly record struct ForecastDay(DateTime Date, int Count);

/// <param name="Repeat">Cards studied before that are due today or were due earlier.</param>
/// <param name="Forecast">Today and the days after it, with the cards due on each.</param>
public sealed record FlashcardStatisticsSnapshot(
    int Total,
    int Repeat,
    int New,
    int Learning,
    int Mature,
    IReadOnlyList<ForecastDay> Forecast)
{
    public int Today => Forecast[0].Count;
}

/// <param name="Cards">How many different cards were studied.</param>
/// <param name="Repeated">Answers to cards studied before, and how many of them were remembered.</param>
internal readonly record struct StudiedDay(DateTime Date, int Cards, int Repeated, int Remembered);

/// <param name="Streak">Days in a row with some study, up to today, or to yesterday while today has none yet.</param>
/// <param name="Days">The last two weeks, today last.</param>
internal sealed record StudiedSnapshot(int Streak, int LongestStreak, IReadOnlyList<StudiedDay> Days, int CardsADay)
{
    public int Repeated => Days.Sum(day => day.Repeated);
    public int? RememberedPercent => Percent(Days.Sum(day => day.Remembered), Repeated);
    internal static int? Percent(int remembered, int repeated) => repeated == 0 ? null : (int)Math.Round(100.0 * remembered / repeated);
}

/// <param name="Cards">The missed ones first.</param>
internal sealed record PastDay(DateTime Date, IReadOnlyList<(FlashcardItem Card, FlashcardReviewGrade Grade)> Cards);

/// <summary>
/// Figures drawn from how each card stands now (when it is due, how hard it was), and from the log of
/// the answers given.
/// </summary>
public static class FlashcardStatisticsCalculator
{
    private const int MatureIntervalDays = 21; // matches Anki's own young/mature threshold
    private const int ForecastDayCount = 14;

    /// <summary>New if never reviewed; otherwise Mature once the last-applied interval reaches
    /// MatureIntervalDays, else Learning. Algorithm-agnostic - both schedulers populate DueDate/
    /// LastReviewedAt the same way, so this works identically for SM-2 and FSRS cards.</summary>
    public static CardMaturity ClassifyMaturity(DateTime? dueDate, DateTime? lastReviewedAt)
    {
        if (lastReviewedAt is null || dueDate is null)
            return CardMaturity.New;

        var intervalDays = (dueDate.Value.Date - lastReviewedAt.Value.Date).Days;
        return intervalDays >= MatureIntervalDays ? CardMaturity.Mature : CardMaturity.Learning;
    }

    /// <summary>A card without a date waits for its first study, so it is due.</summary>
    public static bool IsDueOrOverdue(DateTime? dueDate, DateTime now)
        => dueDate is null || dueDate.Value.Date <= now.Date;

    public static FlashcardStatisticsSnapshot Calculate(IEnumerable<FlashcardItem> cards, DateTime now)
    {
        int total = 0, repeat = 0, learning = 0, mature = 0;
        var days = new int[ForecastDayCount];
        foreach (var card in cards)
        {
            total++;
            var maturity = ClassifyMaturity(card.DueDate, card.LastReviewedAt);
            if (maturity == CardMaturity.Learning) learning++;
            else if (maturity == CardMaturity.Mature) mature++;
            if (IsDueOrOverdue(card.DueDate, now))
            {
                days[0]++;
                if (maturity != CardMaturity.New) repeat++;
            }
            else if ((card.DueDate!.Value.Date - now.Date).Days is var ahead && ahead < ForecastDayCount) days[ahead]++;
        }
        return new FlashcardStatisticsSnapshot(total, repeat, total - learning - mature, learning, mature,
            days.Select((count, day) => new ForecastDay(now.Date.AddDays(day), count)).ToArray());
    }

    /// <summary>What was studied lately; null when nothing ever was.</summary>
    internal static StudiedSnapshot? Studied(IReadOnlyList<StudyAnswer> answers, DateTime now)
    {
        var today = DateOnly.FromDateTime(now);
        var days = answers.Where(answer => answer.Day <= today).GroupBy(answer => answer.Day).ToDictionary(day => day.Key, day => day.ToList());
        if (days.Count == 0) return null;
        int run = 0, longest = 0;
        DateOnly last = default;
        foreach (var day in days.Keys.Order())
        {
            run = run > 0 && day == last.AddDays(1) ? run + 1 : 1;
            longest = Math.Max(longest, run);
            last = day;
        }
        var from = today.AddDays(1 - ForecastDayCount);
        var lately = Enumerable.Range(0, ForecastDayCount).Select(from.AddDays).Select(day =>
        {
            var given = days.GetValueOrDefault(day) ?? [];
            var repeats = given.Where(answer => answer.Kind == StudiedAs.Repeat).ToList();
            return new StudiedDay(day.ToDateTime(TimeOnly.MinValue), given.Select(answer => answer.Card).Distinct().Count(), repeats.Count, repeats.Count(answer => answer.Known));
        }).ToArray();
        // Over the days since studying began, and today only once it has begun today.
        var first = days.Keys.Min();
        var over = today.DayNumber - (first > from ? first : from).DayNumber + (last == today ? 1 : 0);
        var cards = lately.Sum(day => day.Cards);
        return new(last >= today.AddDays(-1) ? run : 0, longest, lately, cards == 0 ? 0 : Math.Max(1, (int)Math.Round((double)cards / over)));
    }

    /// <summary>Every day something was studied, the latest first, and how each card went the first time it was asked that day: a card that
    /// was missed and then practiced was still not known. Cards that are gone are left out.</summary>
    internal static IReadOnlyList<PastDay> PastDays(IReadOnlyList<StudyAnswer> answers, IEnumerable<(Guid Set, FlashcardItem Card)> cards)
    {
        var known = cards.DistinctBy(card => (card.Set, card.Card.Id)).ToDictionary(card => (card.Set, card.Card.Id), card => card.Card);
        return [.. answers.GroupBy(answer => answer.Day).OrderByDescending(day => day.Key)
            .Select(day => new PastDay(day.Key.ToDateTime(TimeOnly.MinValue), [.. day.DistinctBy(answer => (answer.Set, answer.Card))
                .Where(answer => known.ContainsKey((answer.Set, answer.Card))).Select(answer => (known[(answer.Set, answer.Card)], answer.Grade)).OrderBy(card => card.Grade)]))
            .Where(day => day.Cards.Count > 0)];
    }

    /// <summary>The cards that give most trouble, hardest first: those missed last time, then those the
    /// scheduler has come to see as hard. A card that goes as expected is not among them.</summary>
    public static IReadOnlyList<FlashcardItem> Hardest(IEnumerable<FlashcardItem> cards, SpacedRepetitionAlgorithm algorithm, int most)
    {
        // Both on one scale where 0 is a card as easy as any new one.
        double Trouble(FlashcardItem card) => algorithm == SpacedRepetitionAlgorithm.Fsrs6 ? card.Difficulty - 6 : 2.3 - card.EaseFactor;
        return cards.Where(card => card.LastReviewedAt is not null && (card.IsUnknown || Trouble(card) > 0))
            .OrderByDescending(card => card.IsUnknown).ThenByDescending(Trouble)
            .Take(most).ToArray();
    }

    /// <summary>Every card as if it was never studied.</summary>
    public static void ClearProgress(FlashcardSetDocument document)
    {
        foreach (var card in document.Cards)
        {
            card.IsKnown = card.IsUnknown = false;
            card.EaseFactor = 2.5;
            card.IntervalDays = card.Repetitions = 0;
            card.DueDate = card.LastReviewedAt = null;
            card.Stability = card.Difficulty = 0;
        }
        document.StudySession = new FlashcardStudySession();
        document.LastModified = DateTime.Now;
    }
}
