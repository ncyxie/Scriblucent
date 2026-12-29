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
/// A library of one kind of document (notes, flashcards, quizzes or mind maps): what is in it, its trash
/// and groups, how its dashboard shows it, and all that can be done to it. One for all four; what
/// sets a kind apart is its <see cref="LibraryKind{TDocument,TItem}"/>, and what only pages can do is
/// in <see cref="NotesLibrary"/>. This part is what a screen binds to. The rest by its job: Storage,
/// Arrangement, Changes, Selection, Undo and Panel.
/// </summary>
public partial class DocumentLibrary<TDocument, TItem> : ViewModelBase, IDocumentLibrary
    where TDocument : class, ILibraryDocument where TItem : LibraryItemViewModel<TDocument>
{
    private protected readonly ILibraryHost _host;
    private protected readonly LibraryKind<TDocument, TItem> _kind;
    private protected readonly BulkObservableCollection<TItem> _items = new(), _trash = new();
    private protected LibrarySections _sections = new()
    {
        GroupsVisible = true, UngroupedVisible = true, UngroupedExpanded = true,
        GroupsFirst = true, Sort = SortLastModifiedDesc
    };

    internal DocumentLibrary(ILibraryHost host, LibraryKind<TDocument, TItem> kind)
    {
        _host = host;
        _kind = kind;
        View = CollectionViewSource.GetDefaultView(_items);
        View.Filter = item => item is TItem { Document.GroupId: null } shown && Shows(shown);
        SortView();
        _items.CollectionChanged += OnItemsChanged;
    }

    public EditorDocumentKind Kind => _kind.Document;
    private DashboardMotionScope Scope => _kind.Scope;
    DashboardMotionScope IDocumentLibrary.Scope => Scope;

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
    public string CountText => LocalizationService.Count(_kind.CountFormatKey, Count);

    private bool? _hasUngrouped;
    public bool HasUngrouped => _hasUngrouped ??= _items.Any(item => !item.Document.GroupId.HasValue && Shows(item));
    private protected void NotifyHasUngroupedChanged()
    {
        _hasUngrouped = null;
        OnPropertyChanged(nameof(HasUngrouped));
    }

    // ---- Its dashboard -------------------------------------------------------------------------------

    public bool IsLoading => _host.Shows(Kind) && !IsReady;
    public bool ShowsEmpty => IsReady && _items.Count == 0;
    public bool ShowsContent => _items.Count > 0 || IsLoading;
    public string EmptyPrompt => LocalizationService.GetString(AiFeatureGate.IsEnabled ? _kind.EmptyPromptKey : _kind.EmptyPromptWithoutAiKey);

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
    private protected void NotifyChanged()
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
        Recent.ArrangeAs(recent);
        OnPropertyChanged(nameof(HasRecent));
    }

    // ---- Its sections, remembered ---------------------------------------------------------------------

    public bool IsGroupsVisible { get => _sections.GroupsVisible; set => Remember(ref _sections.GroupsVisible, value); }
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
            _words = next.Split([' ', ',', ';', '|'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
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

    private protected void RefreshTags()
    {
        TagFilterItemViewModel.Refresh(TagFilters, TagFilterItemViewModel.Sorted(_items.Select(item => item.Document.Tags)), _tags, SelectTag);
        OnPropertyChanged(nameof(HasTagFilters));
        OnPropertyChanged(nameof(HasActiveTagFilters));
        CommandManager.InvalidateRequerySuggested();
    }

    // ---- What is looked for --------------------------------------------------------------------------------

    /// <summary>What is searched for: each word may be found in another place.</summary>
    private protected string[] _words = [];
    private protected bool HasFilters => _words.Length > 0 || _tags.Count > 0;

    /// <summary>Whether it is what the search and the tags ask for: every word, and every tag.</summary>
    private protected bool Matches(TItem item)
        => _tags.All(tag => item.Document.Tags?.Any(own => tag.Equals(own?.Trim(), StringComparison.OrdinalIgnoreCase)) == true)
            && _words.All(word => item.SearchText.Contains(word, StringComparison.OrdinalIgnoreCase)
                || item.Document.GroupId is Guid group && _groupData.TryGetValue(group, out var data) && data.Name.Contains(word, StringComparison.OrdinalIgnoreCase)
                || HoldsText(item, word));

    /// <summary>Whether its dashboard has a card for it now.</summary>
    private protected virtual bool Shows(TItem item) => Matches(item);

    /// <summary>Whether what is in it (cards, questions, nodes, a text) holds a word.</summary>
    private protected virtual bool HoldsText(TItem item, string word) => _kind.ContainsText(item.Document, word);

    /// <summary>Those whose content holds each of the words.</summary>
    internal virtual Task<IEnumerable<Guid>> Holding(string[] words)
        => Task.FromResult<IEnumerable<Guid>>([.. _items.Where(item => words.All(word => HoldsText(item, word))).Select(item => item.Document.Id)]);
    Task<IEnumerable<Guid>> IDocumentLibrary.Holding(string[] words) => Holding(words);

    private protected virtual void ApplyFilters(bool rebuildGroups = true)
    {
        View.Refresh();
        if (rebuildGroups) RebuildGroups();
        NotifyChanged();
        _host.DashboardItemsChanged();
    }
}
