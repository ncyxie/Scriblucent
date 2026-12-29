using Scriblucent.Icons;
using Scriblucent.Library;
using Scriblucent.Localization;
using Scriblucent.Services;

namespace Scriblucent.ViewModels;

public sealed class TrashItemViewModel : ViewModelBase
{
    private bool _isExcludedFromLogicalSelection;

    public bool IsExcludedFromLogicalSelection
    {
        get => _isExcludedFromLogicalSelection;
        set => SetProperty(ref _isExcludedFromLogicalSelection, value);
    }

    public TrashItemViewModel(
        EditorDocumentKind kind,
        Guid id,
        string title,
        DateTime? deletedAtUtc,
        ILibraryItem source,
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
    public string Place { get; private set; }
    /// <summary>How many pages are in the trash with it, under it.</summary>
    public int Subpages { get; private set; }
    public bool HasSubpages => Subpages > 0;

    /// <summary>Its words said again: the day, the language or the pages it was under may be others by now.</summary>
    internal void Renew(string place, int subpages)
    {
        (Place, Subpages) = (place, subpages);
        OnPropertyChanged(string.Empty);
    }

    public string SubpagesDisplay => Subpages switch
    {
        <= 0 => "",
        1 => LocalizationService.GetString("TrashOneSubpage"),
        _ => string.Format(LocalizationService.GetString("TrashSubpagesFormat"), Subpages)
    };
    /// <summary>What it is, or for a page under others, where it was.</summary>
    public string WhereDisplay => Place.Length == 0 ? KindDisplayName : string.Format(LocalizationService.GetString("TrashPlaceFormat"), Place);

    public EditorDocumentKind Kind { get; }
    public Guid Id { get; }
    public string Title { get; }
    public DateTime DeletedAtUtc { get; }
    public ILibraryItem Source { get; }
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

    public string DeletedAtDisplay => LocalizationService.When(DeletedAtLocal);

    public string DaysLeftDisplay => DaysLeft <= 0
        ? LocalizationService.GetString("TrashExpiresToday")
        : string.Format(LocalizationService.GetString("TrashDaysLeftFormat"), DaysLeft);

    public string KindDisplayName => LocalizationService.GetString(Kind.NameKey());

    public AppIconKind KindIcon => Source is NoteCardViewModel { HasPageIcon: true } page ? page.PageIcon : Kind.Icon();
}
