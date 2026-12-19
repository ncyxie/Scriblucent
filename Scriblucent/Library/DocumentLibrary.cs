using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Data;
using System.Windows.Input;
using Scriblucent.Localization;
using Scriblucent.Models;
using Scriblucent.Services;
using Scriblucent.ViewModels;
using static Scriblucent.Library.SortKeys;

namespace Scriblucent.Library;

/// <summary>
/// A library of one kind of document (flashcards, quizzes or mind maps): what is in it, its trash
/// and groups, how its dashboard shows it, and all that can be done to it. One for all three; what
/// sets a kind apart is its <see cref="LibraryKind{TDocument,TItem}"/>. This part is what a screen
/// binds to. The rest by its job: Storage, Arrangement, Changes, Selection, Undo and Panel.
/// </summary>
public sealed partial class DocumentLibrary<TDocument, TItem> : ViewModelBase, IDocumentLibrary
    where TDocument : class, ILibraryDocument where TItem : LibraryItemViewModel<TDocument>
{
    private readonly ILibraryHost _host;
    private readonly LibraryKind<TDocument, TItem> _kind;
    private readonly BulkObservableCollection<TItem> _items = new(), _trash = new();
    private LibrarySections _sections = new()
    {
        Visible = true, Expanded = true, GroupsVisible = true, GroupsExpanded = true, UngroupedVisible = true, UngroupedExpanded = true,
        GroupsFirst = true, Sort = SortLastModifiedDesc
    };

    internal DocumentLibrary(ILibraryHost host, LibraryKind<TDocument, TItem> kind)
    {
        _host = host;
        _kind = kind;
        View = CollectionViewSource.GetDefaultView(_items);
        View.Filter = item => item is TItem { Document.GroupId: null } shown && Matches(shown);
        SortView();
        _items.CollectionChanged += OnItemsChanged;
    }

    public EditorDocumentKind Kind => _kind.Document;
    private DashboardMotionScope Scope => _kind.Scope;
    DashboardMotionScope IDocumentLibrary.Scope => Scope;
    string IDocumentLibrary.DeleteKey => _kind.DeleteKey;

    // ---- What is in it ------------------------------------------------------------------------------

    public ObservableCollection<TItem> Items => _items;
    public ObservableCollection<TItem> Trash => _trash;
    /// <summary>The last edited few.</summary>
    public ObservableCollection<TItem> Recent { get; } = new();
    public ObservableCollection<LibraryGroupViewModel> Groups { get; } = new();
    /// <summary>What is in no group, filtered and in order.</summary>
    public ICollectionView View { get; }
    IReadOnlyList<ILibraryItem> IDocumentLibrary.Items => _items;
    IReadOnlyList<ILibraryItem> IDocumentLibrary.Trash => _trash;
    IReadOnlyList<ILibraryItem> IDocumentLibrary.InOrder => Sorted(_items);

    public TItem? Find(Guid id) => _items.FirstOrDefault(item => item.Document.Id == id);
    ILibraryItem? IDocumentLibrary.Find(Guid id) => Find(id);

    public bool HasItems => _items.Count > 0;
    public bool HasGroups => Groups.Count > 0;
    public bool HasRecent => Recent.Count > 0;
    public int Count => _items.Count;
    public string CountText => string.Format(LocalizationService.GetString(_kind.CountFormatKey), Count);

    private bool? _hasUngrouped;
    public bool HasUngrouped => _hasUngrouped ??= _items.Any(item => !item.Document.GroupId.HasValue && Matches(item));
    private void NotifyHasUngroupedChanged()
    {
        _hasUngrouped = null;
        OnPropertyChanged(nameof(HasUngrouped));
    }

    // ---- Its dashboard -------------------------------------------------------------------------------

    public bool IsLoading => _host.Shows(Kind) && !IsReady;
    public bool ShowsEmpty => IsReady && _items.Count == 0;
    public bool ShowsContent => _items.Count > 0 || IsLoading;
    public string EmptyPrompt => LocalizationService.GetString(AiFeatureGate.IsEnabled ? _kind.EmptyPromptKey : _kind.EmptyPromptWithoutAiKey);

    public string SectionName => LocalizationService.GetString(Kind.Words().Section);
    public string RecentName => LocalizationService.GetString(Kind.Words().Recent);

    public void NotifyPresentationChanged()
    {
        OnPropertyChanged(nameof(IsLoading));
        OnPropertyChanged(nameof(ShowsEmpty));
        OnPropertyChanged(nameof(ShowsContent));
    }

    /// <summary>AI was turned on or off: its marks and suggestions come or go.</summary>
    public void NotifyItemsShownAnew()
    {
        OnPropertyChanged(nameof(EmptyPrompt));
        foreach (var item in _items) item.NotifyChanged();
    }

    /// <summary>Everything that tells how much there is.</summary>
    private void NotifyChanged()
    {
        NotifyPanel();
        OnPropertyChanged(nameof(HasItems));
        OnPropertyChanged(nameof(HasGroups));
        NotifyHasUngroupedChanged();
        OnPropertyChanged(nameof(Count));
        OnPropertyChanged(nameof(CountText));
        NotifyPresentationChanged();
        RefreshRecent();
    }

    public void RefreshRecent()
    {
        var recent = _items.Where(Matches).OrderByDescending(item => item.Document.LastModified).Take(_host.RecentItemsLimit).ToList();
        Recent.Clear();
        foreach (var item in recent) Recent.Add(item);
        OnPropertyChanged(nameof(HasRecent));
    }

    // ---- Its sections, remembered ---------------------------------------------------------------------

    /// <summary>The whole list, below what is recent. Hidden, it takes its two parts with it.</summary>
    public bool IsSectionVisible
    {
        get => _sections.Visible;
        set
        {
            if (!SetProperty(ref _sections.Visible, value)) return;
            if (!value) IsGroupsVisible = IsUngroupedVisible = false;
            ApplyFilters();
            _host.SaveAppSettings();
        }
    }
    public bool IsSectionExpanded { get => _sections.Expanded; set => Remember(ref _sections.Expanded, value); }
    public bool IsGroupsVisible { get => _sections.GroupsVisible; set => Remember(ref _sections.GroupsVisible, value); }
    public bool IsGroupsExpanded { get => _sections.GroupsExpanded; set => Remember(ref _sections.GroupsExpanded, value); }
    public bool IsUngroupedVisible { get => _sections.UngroupedVisible; set => Remember(ref _sections.UngroupedVisible, value); }
    public bool IsUngroupedExpanded { get => _sections.UngroupedExpanded; set => Remember(ref _sections.UngroupedExpanded, value); }
    public bool GroupsFirst
    {
        get => _sections.GroupsFirst;
        set
        {
            if (!SetProperty(ref _sections.GroupsFirst, value)) return;
            _host.DashboardItemsChanged();
            _host.SaveAppSettings();
        }
    }

    private void Remember(ref bool section, bool value, [CallerMemberName] string? name = null)
    {
        if (SetProperty(ref section, value, name)) _host.SaveAppSettings();
    }

    /// <summary>As last remembered, before anything is loaded.</summary>
    public void ReadSections(AppSettings settings)
    {
        _sections = _kind.ReadSections(settings);
        _sections.Sort = Known(_kind.Sorts, _sections.Sort);
        if (!_sections.Visible) _sections.GroupsVisible = _sections.UngroupedVisible = false;
        SortView();
    }

    public void WriteSections(AppSettings settings) => _kind.WriteSections(settings, _sections);

    // ---- Sort, search and tags --------------------------------------------------------------------------

    public ObservableCollection<NoteSortOptionItemViewModel> SortOptions { get; } = new();
    IReadOnlyCollection<NoteSortOptionItemViewModel> IDocumentLibrary.SortOptions => SortOptions;
    public string SortName => DisplayName(_kind.Sorts, _sections.Sort);

    public string SortKey
    {
        get => _sections.Sort;
        set
        {
            var known = Known(_kind.Sorts, value);
            if (known == SortManual) EnsureManualOrder();
            if (!SetProperty(ref _sections.Sort, known)) return;
            MarkSortOption();
            SortView();
            RebuildGroups();
            NotifyPanel();
            _host.DashboardItemsChanged();
            _host.SaveAppSettings();
        }
    }

    /// <summary>Its words, in the language of now.</summary>
    public void RefreshSortOptions()
    {
        OnPropertyChanged(nameof(EmptyPrompt));
        OnPropertyChanged(nameof(SectionName));
        OnPropertyChanged(nameof(RecentName));
        SortOptions.Clear();
        foreach (var (key, name) in _kind.Sorts)
            SortOptions.Add(new NoteSortOptionItemViewModel(key, LocalizationService.GetString(name), key == _sections.Sort, (chosen, on) => { if (on) SortKey = chosen; }));
    }

    private void MarkSortOption()
    {
        foreach (var option in SortOptions) option.IsSelected = option.Key == _sections.Sort;
    }

    public string SearchQuery
    {
        get;
        set
        {
            var next = value ?? string.Empty;
            if (field == next) return;
            var deleting = next.Length < field.Length;
            field = next;
            OnPropertyChanged();
            _host.QueueSearchFilterApply(() => ApplyFilters(), deleting);
        }
    } = string.Empty;

    private readonly HashSet<string> _tags = new(StringComparer.OrdinalIgnoreCase);
    public ObservableCollection<TagFilterItemViewModel> TagFilters { get; } = new();
    IReadOnlyCollection<TagFilterItemViewModel> IDocumentLibrary.TagFilters => TagFilters;
    public bool HasTagFilters => TagFilters.Count > 0;
    public bool HasActiveTagFilters => _tags.Count > 0;
    public int ActiveTagFilterCount => _tags.Count;

    public void SelectTag(string tag, bool selected)
    {
        if (string.IsNullOrWhiteSpace(tag)) return;
        if (selected) _tags.Add(tag); else _tags.Remove(tag);
        OnPropertyChanged(nameof(HasActiveTagFilters));
        CommandManager.InvalidateRequerySuggested();
        ApplyFilters();
    }

    public void ClearTagFilters()
    {
        if (_tags.Count == 0) return;
        _tags.Clear();
        foreach (var tag in TagFilters) tag.IsSelected = false;
        OnPropertyChanged(nameof(HasActiveTagFilters));
        CommandManager.InvalidateRequerySuggested();
        ApplyFilters();
    }

    private void RefreshTags()
    {
        TagFilterItemViewModel.Refresh(TagFilters, TagFilterItemViewModel.Sorted(_items.Select(item => item.Document.Tags)), _tags, SelectTag);
        OnPropertyChanged(nameof(HasTagFilters));
        OnPropertyChanged(nameof(HasActiveTagFilters));
        CommandManager.InvalidateRequerySuggested();
    }

    private bool Matches(TItem item)
    {
        if (!_sections.Visible) return false;
        if (_tags.Count > 0 && item.Document.Tags?.Any(_tags.Contains) != true) return false;
        var query = SearchQuery.Trim();
        return query.Length == 0 || item.Title.Contains(query, StringComparison.OrdinalIgnoreCase)
            || item.TagsDisplay.Contains(query, StringComparison.OrdinalIgnoreCase) || _kind.ContainsText(item.Document, query);
    }

    private void ApplyFilters(bool rebuildGroups = true)
    {
        View.Refresh();
        if (rebuildGroups) RebuildGroups();
        RefreshRecent();
        NotifyChanged();
        _host.DashboardItemsChanged();
    }
}
