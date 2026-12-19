using Scriblucent.Icons;
using Scriblucent.Localization;
using System;

namespace Scriblucent.ViewModels;

public enum TrashItemKind
{
    Note,
    FlashcardSet,
    MindMap,
    Quiz
}

public sealed class TrashItemViewModel : ViewModelBase
{
    private bool _isExcludedFromLogicalSelection;

    public bool IsExcludedFromLogicalSelection
    {
        get => _isExcludedFromLogicalSelection;
        set => SetProperty(ref _isExcludedFromLogicalSelection, value);
    }

    public TrashItemViewModel(
        TrashItemKind kind,
        Guid id,
        string title,
        DateTime? deletedAtUtc,
        object source,
        int retentionDays,
        string place = "",
        int subpages = 0)
    {
        Kind = kind;
        Id = id;
        Title = string.IsNullOrWhiteSpace(title)
            ? LocalizationService.GetString("Untitled")
            : title;
        DeletedAtUtc = deletedAtUtc ?? DateTime.UtcNow;
        Source = source;
        RetentionDays = retentionDays;
        Place = place;
        Subpages = subpages;
    }

    /// <summary>The pages a page was under, outermost first; empty for one at the top.</summary>
    public string Place { get; }
    /// <summary>How many pages are in the trash with it, under it.</summary>
    public int Subpages { get; }
    public bool HasSubpages => Subpages > 0;
    public string SubpagesDisplay => Subpages switch
    {
        <= 0 => "",
        1 => LocalizationService.GetString("TrashOneSubpage"),
        _ => string.Format(LocalizationService.GetString("TrashSubpagesFormat"), Subpages)
    };
    /// <summary>What it is, or for a page under others, where it was.</summary>
    public string WhereDisplay => Place.Length == 0 ? KindDisplayName : string.Format(LocalizationService.GetString("TrashPlaceFormat"), Place);

    public TrashItemKind Kind { get; }
    public Guid Id { get; }
    public string Title { get; }
    public DateTime DeletedAtUtc { get; }
    public object Source { get; }
    public int RetentionDays { get; }

    public DateTime DeletedAtLocal => DeletedAtUtc.ToLocalTime();

    public int DaysLeft
    {
        get
        {
            var expiresAt = DeletedAtUtc.AddDays(RetentionDays);
            var days = (int)Math.Ceiling((expiresAt - DateTime.UtcNow).TotalDays);
            return Math.Max(0, days);
        }
    }

    public string DeletedAtDisplay => DeletedAtLocal.ToString("g");

    public string DaysLeftDisplay => DaysLeft <= 0
        ? LocalizationService.GetString("TrashExpiresToday")
        : string.Format(LocalizationService.GetString("TrashDaysLeftFormat"), DaysLeft);

    public string KindDisplayName => Kind switch
    {
        TrashItemKind.Note => LocalizationService.GetString("NotesDashboard"),
        TrashItemKind.FlashcardSet => LocalizationService.GetString("FlashcardsDashboard"),
        TrashItemKind.MindMap => LocalizationService.GetString("MindMapsDashboard"),
        TrashItemKind.Quiz => LocalizationService.GetString("QuizzesDashboard"),
        _ => Kind.ToString()
    };

    public AppIconKind KindIcon => Kind switch
    {
        TrashItemKind.Note => Source is NoteCardViewModel { HasPageIcon: true } page ? page.PageIcon : AppIconKind.Notes,
        TrashItemKind.FlashcardSet => AppIconKind.Flashcards,
        TrashItemKind.MindMap => AppIconKind.MindMaps,
        TrashItemKind.Quiz => AppIconKind.Quizzes,
        _ => AppIconKind.Trash
    };
}
