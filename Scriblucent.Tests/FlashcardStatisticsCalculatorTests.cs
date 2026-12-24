using Scriblucent.Models;
using Scriblucent.Services;

namespace Scriblucent.Tests;

public class FlashcardStatisticsCalculatorTests
{
    private static readonly DateTime Anchor = new(2026, 1, 15);

    [Fact]
    public void ClassifyMaturity_NeverReviewed_ReturnsNew()
    {
        Assert.Equal(CardMaturity.New, FlashcardStatisticsCalculator.ClassifyMaturity(null, null));
        Assert.Equal(CardMaturity.New, FlashcardStatisticsCalculator.ClassifyMaturity(Anchor, null));
    }

    [Fact]
    public void ClassifyMaturity_IntervalBelowThreshold_ReturnsLearning()
    {
        var maturity = FlashcardStatisticsCalculator.ClassifyMaturity(Anchor.AddDays(20), Anchor);
        Assert.Equal(CardMaturity.Learning, maturity);
    }

    [Fact]
    public void ClassifyMaturity_IntervalAtThreshold_ReturnsMature()
    {
        var maturity = FlashcardStatisticsCalculator.ClassifyMaturity(Anchor.AddDays(21), Anchor);
        Assert.Equal(CardMaturity.Mature, maturity);
    }

    [Fact]
    public void Calculate_ForecastDayZero_IncludesOverdueAndNewCards()
    {
        var cards = new[]
        {
            new FlashcardItem { DueDate = Anchor.AddDays(-3), LastReviewedAt = Anchor.AddDays(-10) }, // overdue
            new FlashcardItem { DueDate = null, LastReviewedAt = null },                              // never reviewed
            new FlashcardItem { DueDate = Anchor.AddDays(1), LastReviewedAt = Anchor.AddDays(-5) }     // due tomorrow, not today
        };

        var snapshot = FlashcardStatisticsCalculator.Calculate(cards, Anchor);

        Assert.Equal(2, snapshot.Forecast[0].Count);
        Assert.Equal(2, snapshot.Today);
        Assert.Equal(1, snapshot.Forecast[1].Count);
    }

    [Fact]
    public void Calculate_tells_repeats_from_first_studies()
    {
        var cards = new[]
        {
            new FlashcardItem { DueDate = Anchor, LastReviewedAt = Anchor.AddDays(-30) },
            new FlashcardItem { DueDate = Anchor.AddDays(-2), LastReviewedAt = Anchor.AddDays(-3) },
            new FlashcardItem(),
            new FlashcardItem { DueDate = Anchor.AddDays(40), LastReviewedAt = Anchor }
        };

        var snapshot = FlashcardStatisticsCalculator.Calculate(cards, Anchor);

        Assert.Equal((4, 2, 1, 1, 2, 3), (snapshot.Total, snapshot.Repeat, snapshot.New, snapshot.Learning, snapshot.Mature, snapshot.Today));
        Assert.Equal(3, snapshot.Forecast.Sum(day => day.Count)); // The one 40 days ahead is past what the chart shows.
    }

    [Theory]
    [InlineData(SpacedRepetitionAlgorithm.Sm2)]
    [InlineData(SpacedRepetitionAlgorithm.Fsrs6)]
    public void Hardest_cards_start_with_those_missed_and_leave_easy_ones_out(SpacedRepetitionAlgorithm algorithm)
    {
        FlashcardItem Card(string question, double ease, double difficulty, bool missed = false)
            => new() { Question = question, EaseFactor = ease, Difficulty = difficulty, IsUnknown = missed, LastReviewedAt = Anchor, DueDate = Anchor.AddDays(1) };
        var cards = new[] { Card("easy", 2.6, 3), Card("hard", 1.9, 7), Card("hardest", 1.4, 9), Card("missed", 2.5, 5, missed: true), new FlashcardItem { Question = "never studied" } };

        Assert.Equal(["missed", "hardest", "hard"], FlashcardStatisticsCalculator.Hardest(cards, algorithm, 5).Select(card => card.Question));
        Assert.Equal(["missed", "hardest"], FlashcardStatisticsCalculator.Hardest(cards, algorithm, 2).Select(card => card.Question));
    }

    [Fact]
    public void Calculate_EmptySet_ReturnsZeroedSnapshotWithoutThrowing()
    {
        var snapshot = FlashcardStatisticsCalculator.Calculate(Array.Empty<FlashcardItem>(), Anchor);

        Assert.Equal(0, snapshot.Total);
        Assert.Equal(0, snapshot.Today);
        Assert.Equal(14, snapshot.Forecast.Count);
        Assert.All(snapshot.Forecast, day => Assert.Equal(0, day.Count));
    }
}
