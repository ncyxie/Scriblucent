using Scriblucent.Library;
using Scriblucent.Localization;
using Scriblucent.Models;
using Scriblucent.Services;

namespace Scriblucent.ViewModels;

public sealed class FlashcardSetViewModel(FlashcardSetDocument document) : LibraryItemViewModel<FlashcardSetDocument>(document)
{
    private int? _setCount;

    public override EditorDocumentKind Kind => EditorDocumentKind.Flashcards;
    public override int Count => Document.Cards?.Count ?? 0;
    protected override string UntitledKey => "FlashcardSetUntitled";
    protected override string GeneratedKey => "FlashcardsGeneratedWithModel";

    public string CardCountText => LocalizationService.Count("FlashcardCardsCountFormat", Count);

    public int SetCount => _setCount ??= Document.Cards?.Select(card => Math.Max(1, card.SetIndex)).Distinct().Count() ?? 0;
    private string SetCountText => LocalizationService.Count("FlashcardSetCountFormat", SetCount);

    /// <summary>"24 cards in 2 sets"; one set goes without saying.</summary>
    public string ContentText => SetCount > 1
        ? string.Format(LocalizationService.GetString("FlashcardCardsInSetsFormat"), CardCountText, SetCountText) : CardCountText;

    /// <summary>How many cards are due right now - algorithm-agnostic, since IsDue only reads
    /// DueDate, which SM-2 and FSRS populate identically. This is the dashboard's only standing
    /// signal for "is there anything to study" - finishing a session used to leave no way to tell
    /// when to come back short of opening the set or reading a one-time completion popup.</summary>
    public int DueCount => Document.Cards?.Count(card => FlashcardReviewScheduler.IsDue(card.DueDate, DateTime.Now)) ?? 0;

    public bool HasDueCards => DueCount > 0;

    /// <summary>"{n} due" when something needs review now, otherwise "Next review: ..." from the
    /// soonest upcoming DueDate among cards that have one - null only for a set with nothing ever
    /// scheduled (e.g. no cards at all).</summary>
    public string? DueStatusText
    {
        get
        {
            if (DueCount > 0)
                return string.Format(LocalizationService.GetString("FlashcardDueCountFormat"), DueCount);

            var upcomingDueDates = Document.Cards?
                .Where(card => card.DueDate.HasValue)
                .Select(card => card.DueDate!.Value)
                .ToList();

            if (upcomingDueDates is not { Count: > 0 })
                return null;

            var days = (upcomingDueDates.Min().Date - DateTime.Now.Date).Days;
            return days <= 1
                ? LocalizationService.GetString("FlashcardNextReviewTomorrow")
                : string.Format(LocalizationService.GetString("FlashcardNextReviewInDaysFormat"), days);
        }
    }

    public bool ShowNextReviewText => !HasDueCards && !string.IsNullOrEmpty(DueStatusText);

    protected override void NotifyContentChanged()
    {
        _setCount = null;
        OnPropertyChanged(nameof(Count));
        OnPropertyChanged(nameof(CardCountText));
        OnPropertyChanged(nameof(SetCount));
        OnPropertyChanged(nameof(ContentText));
        OnPropertyChanged(nameof(DueCount));
        OnPropertyChanged(nameof(HasDueCards));
        OnPropertyChanged(nameof(DueStatusText));
        OnPropertyChanged(nameof(ShowNextReviewText));
    }
}
