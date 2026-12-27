using System.ComponentModel;
using Scriblucent.Localization;
using Scriblucent.Services;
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
    /// <summary>How much is in it: cards, questions or nodes.</summary>
    int Count { get; }
    bool IsSelectedInMassSelect { get; set; }
    /// <summary>Its note says something else than when it was made.</summary>
    bool HasNoteNews { get; set; }
    void NotifyChanged();
    void NotifyTitleChanged();
}

/// <summary>What the cards of flashcards, quizzes and mind maps share. Each adds only what its own
/// content shows.</summary>
public abstract class LibraryItemViewModel<TDocument>(TDocument document) : ViewModelBase, ILibraryItem where TDocument : class, ILibraryDocument
{
    private bool _isSelectedInMassSelect;
    private string? _tagsDisplay;
    private string? _nextScheduleDisplay;

    public TDocument Document { get; } = document;
    ILibraryDocument ILibraryItem.Document => Document;

    public abstract EditorDocumentKind Kind { get; }
    public abstract int Count { get; }
    /// <summary>The words (by their resource) for one without a title, and for the AI mark.</summary>
    protected abstract string UntitledKey { get; }
    protected abstract string GeneratedKey { get; }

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

    public bool IsAiGenerated => !string.IsNullOrWhiteSpace(Document.AiModelDisplayName);
    public bool ShowAiGeneratedChrome => IsAiGenerated && AiFeatureGate.IsEnabled;
    public string AiGeneratedTooltip => IsAiGenerated
        ? LocalizationService.FormatAiGeneratedTooltip(GeneratedKey, Document.AiModelDisplayName, includeReviewDisclaimer: !Document.AiReviewNoticeDismissed)
        : string.Empty;

    public void NotifyTitleChanged() => OnPropertyChanged(nameof(Title));

    public void NotifyChanged()
    {
        _tagsDisplay = null;
        _nextScheduleDisplay = null;
        OnPropertyChanged(nameof(Title));
        NotifyContentChanged();
        OnPropertyChanged(nameof(HasTags));
        OnPropertyChanged(nameof(TagsDisplay));
        OnPropertyChanged(nameof(IsPinned));
        OnPropertyChanged(nameof(HasSchedule));
        OnPropertyChanged(nameof(NextScheduleDisplay));
        OnPropertyChanged(nameof(IsAiGenerated));
        OnPropertyChanged(nameof(ShowAiGeneratedChrome));
        OnPropertyChanged(nameof(AiGeneratedTooltip));
    }

    /// <summary>What only this kind's card shows changed.</summary>
    protected abstract void NotifyContentChanged();
}
