using System.ComponentModel;
using System.Globalization;
using Scriblucent.Icons;
using Scriblucent.Localization;
using Scriblucent.Services;
using Scriblucent.Services.AI;
using Scriblucent.ViewModels;

namespace Scriblucent.Library;

/// <summary>A library's document as its card shows it, whichever kind it is.</summary>
public interface ILibraryItem : INotifyPropertyChanged
{
    ILibraryDocument Document { get; }
    EditorDocumentKind Kind { get; }
    string Title { get; }
    string TagsDisplay { get; }
    bool IsPinned { get; }
    bool HasSchedule { get; }
    /// <summary>How much is in it: cards, questions, nodes or subpages.</summary>
    int Count { get; }
    bool IsSelectedInMassSelect { get; set; }
    /// <summary>Its note says something else than when it was made.</summary>
    bool HasNoteNews { get; set; }
    void NotifyChanged();
    void NotifyTitleChanged();
}

/// <summary>What the cards of notes, flashcards, quizzes and mind maps share. Each adds only what its own
/// content shows.</summary>
public abstract class LibraryItemViewModel<TDocument>(TDocument document) : ViewModelBase, ILibraryItem where TDocument : class, ILibraryDocument
{
    private bool _isSelectedInMassSelect;
    private string? _tagsDisplay;
    private string? _nextScheduleDisplay;
    private string? _searchText;
    private CultureInfo? _searchCulture;

    public TDocument Document { get; } = document;
    ILibraryDocument ILibraryItem.Document => Document;

    public abstract EditorDocumentKind Kind { get; }
    public abstract int Count { get; }
    /// <summary>The words (by their resource) for one without a title, and for the AI mark.</summary>
    protected abstract string UntitledKey { get; }

    public string Title => string.IsNullOrWhiteSpace(Document.Title) ? LocalizationService.GetString(UntitledKey) : Document.Title.Trim();

    public bool HasTags => Document.Tags?.Any(tag => !string.IsNullOrWhiteSpace(tag)) == true;
    public string TagsDisplay => _tagsDisplay ??= HasTags
        ? string.Join("   ", Document.Tags.Where(tag => !string.IsNullOrWhiteSpace(tag)).Select(tag => $"#{tag.Trim()}"))
        : string.Empty;

    public bool IsPinned => Document.IsPinned;

    public bool IsSelectedInMassSelect
    {
        get => _isSelectedInMassSelect;
        set => SetProperty(ref _isSelectedInMassSelect, value);
    }

    private bool _hasNoteNews;
    public bool HasNoteNews { get => _hasNoteNews; set => SetProperty(ref _hasNoteNews, value); }

    public bool HasSchedule => Document.Schedules?.Any() == true;
    public string NextScheduleDisplay => _nextScheduleDisplay ??= HasSchedule
        ? LocalizationService.When(Document.Schedules.Min(schedule => schedule.ScheduledAt))
        : string.Empty;

    /// <summary>The icon it was given, as the side panel shows it; None for its kind's own.</summary>
    public AppIconKind PageIcon => Enum.TryParse<AppIconKind>(Document.Icon, out var kind) ? kind : AppIconKind.None;
    public bool HasPageIcon => PageIcon != AppIconKind.None;

    public bool IsAiGenerated => !string.IsNullOrWhiteSpace(Document.AiModelDisplayName);
    public bool ShowAiGeneratedChrome => IsAiGenerated && AiFeatureGate.IsEnabled;
    public string AiGeneratedTooltip => IsAiGenerated ? AiModel.MadeWith(Document.AiModelDisplayName) : string.Empty;

    /// <summary>What a search finds it by, apart from its content: its title, tags and reminders, and the
    /// days it was made and last edited on.</summary>
    internal string SearchText
    {
        get
        {
            if (_searchText is not null && ReferenceEquals(_searchCulture, CultureInfo.CurrentCulture)) return _searchText;
            _searchCulture = CultureInfo.CurrentCulture;
            string Day(DateTime day) => day.ToString("yyyy-MM-dd dd MMM yyyy", _searchCulture);
            return _searchText = string.Join(' ', [Title, TagsDisplay, Day(Document.LastModified), Day(Document.CreatedAt.ToLocalTime()),
                .. (Document.Schedules ?? []).Select(entry => $"{Day(entry.ScheduledAt)} {entry.ScheduledAt:HH:mm} {entry.Note}")]);
        }
    }

    public void NotifyTitleChanged()
    {
        _searchText = null;
        OnPropertyChanged(nameof(Title));
    }

    public void NotifyChanged()
    {
        _searchText = null;
        _tagsDisplay = null;
        _nextScheduleDisplay = null;
        OnPropertyChanged(nameof(Title));
        NotifyContentChanged();
        OnPropertyChanged(nameof(HasTags));
        OnPropertyChanged(nameof(TagsDisplay));
        OnPropertyChanged(nameof(IsPinned));
        OnPropertyChanged(nameof(PageIcon));
        OnPropertyChanged(nameof(HasPageIcon));
        OnPropertyChanged(nameof(HasSchedule));
        OnPropertyChanged(nameof(NextScheduleDisplay));
        OnPropertyChanged(nameof(IsAiGenerated));
        OnPropertyChanged(nameof(ShowAiGeneratedChrome));
        OnPropertyChanged(nameof(AiGeneratedTooltip));
    }

    /// <summary>What only this kind's card shows changed.</summary>
    protected abstract void NotifyContentChanged();
}
