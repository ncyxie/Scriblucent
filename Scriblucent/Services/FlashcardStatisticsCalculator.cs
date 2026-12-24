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

/// <summary>
/// Figures drawn from how each card stands now (when it is due, how hard it was), never from a log of
/// reviews: the app keeps none.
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
