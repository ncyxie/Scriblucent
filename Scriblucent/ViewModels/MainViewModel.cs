using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using Scriblucent.Animations;
using Scriblucent.Behaviors;
using Scriblucent.Library;
using Scriblucent.Localization;
using Scriblucent.Models;
using Scriblucent.Services;
using Scriblucent.Services.AI;

namespace Scriblucent.ViewModels;

/// <summary>What is around the libraries (Libraries): which dashboard is in front, its toolbar, the
/// trash of all of them, what is chosen, the settings.</summary>
public partial class MainViewModel : ViewModelBase
{
    private int _recentItemsLimit = AppSettings.DefaultRecentItemsLimit;
    private bool _isLoadingSettings;
    private bool _deferredDashboardLoadsScheduled;
    private string _selectedLanguage = LocalizationService.SystemLanguage;
    private string _selectedTheme = ThemeManager.SystemTheme;
    private bool _isMassSelectMode;

    public bool IsActiveDashboardReady => ActiveLibrary.IsReady;
    public bool IsActiveDashboardLoadFailed => ActiveLibrary.ShowsLoadFailure;
    /// <summary>The dashboard in front has its documents.</summary>
    internal event EventHandler? DashboardReady;
    public bool IsDashboardRevealMotionEnabled { get; private set; }

    private AppSettings _settings;

    private bool _isCalendarFirst = true;
    public bool IsCalendarFirst
    {
        get => _isCalendarFirst;
        set
        {
            if (SetProperty(ref _isCalendarFirst, value))
            {
                CommandManager.InvalidateRequerySuggested();
                SaveAppSettings();
            }
        }
    }

    private bool _isCalendarSectionVisible = true;
    public bool IsCalendarSectionVisible
    {
        get => _isCalendarSectionVisible;
        set
        {
            if (SetProperty(ref _isCalendarSectionVisible, value))
                SaveAppSettings();
        }
    }

    private bool _isRecentSectionVisible = true;
    public bool IsRecentSectionVisible
    {
        get => _isRecentSectionVisible;
        set
        {
            if (SetProperty(ref _isRecentSectionVisible, value))
                SaveAppSettings();
        }
    }

    private bool _isCalendarSectionExpanded = true;
    public bool IsCalendarSectionExpanded
    {
        get => _isCalendarSectionExpanded;
        set
        {
            if (SetProperty(ref _isCalendarSectionExpanded, value))
                SaveAppSettings();
        }
    }

    public string SelectedLanguage
    {
        get => _selectedLanguage;
        set
        {
            var normalized = LocalizationService.NormalizeLanguage(value);
            if (_selectedLanguage != normalized)
            {
                _selectedLanguage = normalized;
                OnPropertyChanged(nameof(SelectedLanguage));
                LocalizationService.SetCulture(_selectedLanguage);
                foreach (var library in Libraries) library.RefreshSortOptions();
                OnPropertyChanged(nameof(ActiveSortButtonText));
                _calendarPlanner?.RefreshLanguage();
                _bell?.RefreshLanguage();
                RefreshActivityStats();
                SaveAppSettings();
            }
        }
    }

    public string SelectedTheme
    {
        get => _selectedTheme;
        set
        {
            var normalized = ThemeManager.NormalizeThemePreference(value);
            if (_selectedTheme != normalized)
            {
                _selectedTheme = normalized;
                OnPropertyChanged(nameof(SelectedTheme));
                ThemeManager.SetTheme(_selectedTheme);
                SaveAppSettings();
            }
        }
    }
    public object CurrentView { get; set; }
    public string ActiveDashboard => _activeKind.Dashboard();
    public bool IsNotesView => _activeKind == EditorDocumentKind.Note;
    public bool IsFlashcardsView => _activeKind == EditorDocumentKind.Flashcards;
    public bool IsMindMapsView => _activeKind == EditorDocumentKind.MindMap;
    public bool IsQuizzesView => _activeKind == EditorDocumentKind.Quiz;

    private void SetActiveDashboard(EditorDocumentKind kind)
    {
        if (_activeKind == kind)
            return;

        if (IsMassSelectMode)
            ExitMassSelect();

        _activeKind = kind;
        CurrentView = ActiveDashboard;
        OnPropertyChanged(nameof(ActiveDashboard));
        OnPropertyChanged(nameof(IsActiveDashboardReady));
        OnPropertyChanged(nameof(CanCreateDashboardItem));
        CommandManager.InvalidateRequerySuggested();
        OnPropertyChanged(nameof(IsActiveDashboardLoadFailed));
        OnPropertyChanged(nameof(CurrentView));
        OnPropertyChanged(nameof(IsNotesView));
        OnPropertyChanged(nameof(IsFlashcardsView));
        OnPropertyChanged(nameof(IsMindMapsView));
        OnPropertyChanged(nameof(IsQuizzesView));
        OnPropertyChanged(nameof(ShowsGroupsHere));
        OnPropertyChanged(nameof(ShowsUngroupedHere));
        NotifyActiveDashboardChromeChanged();
        EnsureEditorStoreLoaded(kind);
        SaveAppSettings();
    }

    public MainViewModel(
        AppSettings? startupSettings = null,
        bool loadPersistedContent = true,
        bool applyThemeAndCulture = true)
    {
        Notes = new(this) { AsOpen = AsOpen };
        FlashcardSets = new(this, new FlashcardKind());
        MindMaps = new(this, new MindMapKind());
        Quizzes = new(this, new QuizKind());
        Libraries = [Notes, FlashcardSets, MindMaps, Quizzes];
        foreach (var library in Libraries) library.PropertyChanged += OnLibraryPropertyChanged;
        ApplyAppSettings(startupSettings ?? AppSettingsService.Load(), applyThemeAndCulture);

        ActivityTracker.ActivityUpdated += RefreshActivityStats;
        AiFeatureGate.Changed += OnAiFeatureGateChanged;

        AddNoteCommand = new RelayCommand(() => Notes.AddNew());
        ToggleSidebarCommand = new RelayCommand(ToggleSidebar);
        ClearTagFiltersCommand = new RelayCommand(() => ActiveLibrary.ClearTagFilters(), () => ActiveHasActiveTagFilters);
        ExitMassSelectCommand = new RelayCommand(ExitMassSelect, () => IsMassSelectMode);
        SelectAllVisibleNotesCommand = new RelayCommand(SelectAllVisibleMassItems, () => IsMassSelectMode);
        DeleteSelectedNotesCommand = new RelayCommand(DeleteSelectedMassItems, () => IsMassSelectMode && ActiveMassSelectedCount > 0);
        RemoveSelectedFromGroupsCommand = new RelayCommand(RemoveSelectedFromGroups, CanUngroupSelectedNotes);
        GroupSelectedNotesCommand = new RelayCommand(() => SelectedLibrary.GroupSelected(), CanGroupSelectedNotes);
        DuplicateSelectedNotesCommand = new RelayCommand(() => SelectedLibrary.DuplicateSelected(), () => IsMassSelectMode && ActiveMassSelectedCount > 0);
        CurrentView = ActiveDashboard;

        ShowNotesCommand = new RelayCommand(() => SetActiveDashboard(EditorDocumentKind.Note));
        ShowFlashcardsCommand = new RelayCommand(() => SetActiveDashboard(EditorDocumentKind.Flashcards));
        ShowMindMapsCommand = new RelayCommand(() => SetActiveDashboard(EditorDocumentKind.MindMap));
        ShowQuizzesCommand = new RelayCommand(() => SetActiveDashboard(EditorDocumentKind.Quiz));

        if (loadPersistedContent)
            LoadPersistedContent();
    }

    public void LoadPersistedContent()
    {
        EnsureEditorStoreLoaded(_activeKind);
        Application.Current?.Dispatcher.BeginInvoke(RefreshStartupSortOptions, DispatcherPriority.Background);
    }

    private void RefreshStartupSortOptions()
    {
        foreach (var library in Libraries) library.RefreshSortOptions();
    }

    /// <summary>The other dashboards' documents, read once the first dashboard is on the screen: the
    /// last steps of a read run on the window's thread, and in the middle of the loading page fading
    /// out they cost it frames.</summary>
    public void LoadOtherDashboards()
    {
        if (_deferredDashboardLoadsScheduled)
            return;

        _deferredDashboardLoadsScheduled = true;
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null)
        {
            LoadDeferredDashboardPersistedContent();
            return;
        }

        dispatcher.BeginInvoke(LoadDeferredDashboardPersistedContent, DispatcherPriority.ApplicationIdle);
    }

    private void LoadDeferredDashboardPersistedContent()
    {
        foreach (var kind in DocumentKinds.All)
            if (kind != _activeKind) EnsureEditorStoreLoaded(kind);
    }

    /// <summary>Begins reading a kind's documents, unless it has.</summary>
    internal void EnsureEditorStoreLoaded(EditorDocumentKind kind) => LibraryOf(kind).Load();

    private void NotifyLoadFailed(EditorDocumentKind kind, Exception error)
    {
        try { CrashLog.Append($"Load {kind.Dashboard()}", error); }
        catch { /* Keep the failure visible even if logging is unavailable. */ }

        foreach (var library in Libraries) library.Check();
        NoteRead();
        if (_activeKind != kind) return;
        OnPropertyChanged(nameof(IsActiveDashboardReady));
        OnPropertyChanged(nameof(CanCreateDashboardItem));
        CommandManager.InvalidateRequerySuggested();
        OnPropertyChanged(nameof(IsActiveDashboardLoadFailed));
    }

    public void RetryActiveDashboardLoad()
    {
        if (!IsActiveDashboardLoadFailed) return;
        ActiveLibrary.RetryLoad();
        OnPropertyChanged(nameof(IsActiveDashboardLoadFailed));
    }

    internal void CancelPendingDashboardLoads()
    {
        foreach (var library in Libraries) library.StopLoading();
    }

    public IReadOnlyList<TrashItemViewModel> TrashedItems { get; private set; } = new LazyTrashItemList([], LibraryFiles.TrashDays);
    public int TrashItemCount => Libraries.Sum(library => library.Trash.Count);
    public bool HasTrashItems => TrashItemCount > 0;
    public IDashboardMotionHost? MotionHost { get; set; }

    // ---- The toolbar over the dashboards: of the one in front -----------------------------------------

    public IEnumerable<NoteSortOptionItemViewModel> ActiveSortOptions => ActiveLibrary.SortOptions;
    public IEnumerable<TagFilterItemViewModel> ActiveTagFilters => ActiveLibrary.TagFilters;
    public bool ActiveHasTagFilters => ActiveLibrary.HasTagFilters;
    public bool ActiveHasActiveTagFilters => ActiveLibrary.HasActiveTagFilters;
    public string ActiveTagFilterButtonText => LocalizationService.GetString("FilterTags") + (ActiveLibrary.ActiveTagFilterCount is > 0 and var chosen ? $" ({chosen})" : "");
    public string ActiveSortButtonText => string.Format(LocalizationService.GetString("SortButtonFormat"), ActiveLibrary.SortName);
    public string ActiveSearchQuery { get => ActiveLibrary.SearchQuery; set => ActiveLibrary.SearchQuery = value; }

    public bool IsMassSelectMode
    {
        get => _isMassSelectMode;
        private set
        {
            if (!SetProperty(ref _isMassSelectMode, value))
                return;

            OnPropertyChanged(nameof(IsNotMassSelectMode));
            OnPropertyChanged(nameof(CanCreateDashboardItem));
            CommandManager.InvalidateRequerySuggested();
        }
    }
    public bool IsNotMassSelectMode => !IsMassSelectMode;
    public int ActiveMassSelectedCount => SelectedLibrary.Selected.Count;
    public string MassSelectSelectionText => string.Format(LocalizationService.GetString("MassSelectSelectedCount"), ActiveMassSelectedCount);

    private bool _isRecentSectionExpanded = true;
    public bool IsRecentSectionExpanded
    {
        get => _isRecentSectionExpanded;
        set
        {
            if (SetProperty(ref _isRecentSectionExpanded, value))
                SaveAppSettings();
        }
    }

    /// <summary>What the activity page lists: a figure's name, and the figure.</summary>
    public IReadOnlyList<KeyValuePair<string, string>> ActivityStats
    {
        get
        {
            var settings = AppSettingsService.Load();
            return new (string Key, string Figure)[]
            {
                ("StatsTotalNotes", Notes.Items.Count.ToString("N0")), ("StatsWordsTyped", settings.TotalWordsTyped.ToString("N0")),
                ("StatsCharactersTyped", settings.TotalCharactersTyped.ToString("N0")), ("StatsTimeSpent", GetTotalTimeSpent()),
                ("StatsLastActive", settings.LastActiveDate is { } active ? LocalizationService.When(active) : LocalizationService.GetString("NotAvailable"))
            }.Select(stat => new KeyValuePair<string, string>(LocalizationService.GetString(stat.Key), stat.Figure)).ToArray();
        }
    }

    private string GetTotalTimeSpent()
    {
        var span = TimeSpan.FromSeconds(AppSettingsService.Load().TotalTimeSpentSeconds);
        return $"{(int)span.TotalHours}h {span.Minutes}m";
    }

    public void RefreshActivityStats()
    {
        OnPropertyChanged(nameof(ActivityStats));
    }

    private DispatcherTimer? _searchFilterDebounceTimer;
    private Action? _pendingSearchFilterApply;

    private const int SearchTypeDebounceMs = 250;
    private const int SearchDeleteDebounceMs = 600;

    // Search-as-you-type debounce: applying the filter re-evaluates the dashboard's
    // ICollectionView (a full Reset, dropping realized containers/scroll position) and
    // rebuilds the Recent/Calendar strips, so doing that on every keystroke is wasteful.
    // The bound TextBox still updates immediately; only the filter pass is delayed.
    // Deleting waits longer so a run of backspaces does not rebuild the dashboard
    // between characters, and clearing waits out the dismiss button's ease-out.
    private void QueueSearchFilterApply(Action applyFilters, bool deleting)
    {
        var query = ActiveSearchQuery;
        int delayMs;
        if (string.IsNullOrEmpty(query))
            delayMs = UiMotion.IsMotionDisabled ? 0 : UiMotion.HoverOutMs + 80;
        else if (deleting && !UiMotion.IsMotionDisabled)
            delayMs = SearchDeleteDebounceMs;
        else
            delayMs = SearchTypeDebounceMs;

        if (delayMs <= 0)
        {
            _searchFilterDebounceTimer?.Stop();
            _pendingSearchFilterApply = null;
            applyFilters();
            return;
        }

        _pendingSearchFilterApply = applyFilters;
        _searchFilterDebounceTimer ??= new DispatcherTimer();
        _searchFilterDebounceTimer.Interval = TimeSpan.FromMilliseconds(delayMs);
        _searchFilterDebounceTimer.Stop();
        _searchFilterDebounceTimer.Tick -= SearchFilterDebounceTimer_Tick;
        _searchFilterDebounceTimer.Tick += SearchFilterDebounceTimer_Tick;
        _searchFilterDebounceTimer.Start();
    }

    private void SearchFilterDebounceTimer_Tick(object? sender, EventArgs e)
    {
        _searchFilterDebounceTimer?.Stop();
        var applyFilters = _pendingSearchFilterApply;
        _pendingSearchFilterApply = null;
        applyFilters?.Invoke();
    }

    public ICommand AddNoteCommand { get; }
    public ICommand ClearTagFiltersCommand { get; }
    public ICommand ExitMassSelectCommand { get; }
    public ICommand SelectAllVisibleNotesCommand { get; }
    public ICommand DeleteSelectedNotesCommand { get; }
    public ICommand RemoveSelectedFromGroupsCommand { get; }
    public ICommand GroupSelectedNotesCommand { get; }
    public ICommand DuplicateSelectedNotesCommand { get; }
    public ICommand ShowFlashcardsCommand { get; }
    public ICommand ShowQuizzesCommand { get; }
    public ICommand ShowNotesCommand { get; }
    public ICommand ShowMindMapsCommand { get; }

    /// <summary>
    /// Pin icon motion first, then FLIP reflow reorder (same path as delete) via move-based sort.
    /// </summary>
    private void CommitDashboardPinToggle(
        DashboardMotionScope scope,
        object viewModel,
        bool pinning,
        Action notifyViewModel,
        Action applyPinSort,
        Action save)
    {
        CommitDashboardIndicatorToggle(
            scope,
            viewModel,
            DashboardIndicatorProperties.IsPinned,
            pinning,
            notifyViewModel,
            () => CommitPinReorderWithMotion(scope, applyPinSort, save));
    }

    private void CommitDashboardScheduleToggle(
        DashboardMotionScope scope,
        object viewModel,
        bool showingSchedule,
        Action notifyViewModel,
        Action applyScheduleUpdate,
        Action save)
    {
        CommitDashboardIndicatorToggle(
            scope,
            viewModel,
            DashboardIndicatorProperties.HasSchedule,
            showingSchedule,
            notifyViewModel,
            () =>
            {
                applyScheduleUpdate();
                save();
            });
    }

    /// <summary>
    /// Shared pin/schedule icon reveal or dismiss, then deferred dashboard commit.
    /// </summary>
    private static void CommitDashboardIndicatorToggle(
        DashboardMotionScope scope,
        object viewModel,
        string indicatorProperty,
        bool showIndicator,
        Action notifyViewModel,
        Action commitAfterIconMotion)
    {
        _ = scope;

        if (showIndicator)
        {
            IndicatorRevealMotionBehavior.ScheduleReveal(
                viewModel,
                indicatorProperty,
                deferPlayback: true);
            notifyViewModel();
            IndicatorRevealMotionBehavior.FlushPending();
            ScheduleAfterIndicatorIconMotion(
                commitAfterIconMotion,
                IndicatorRevealMotionBehavior.RevealAnimationMs);
            return;
        }

        notifyViewModel();
        ScheduleAfterIndicatorIconMotion(
            commitAfterIconMotion,
            IndicatorRevealMotionBehavior.DismissAnimationMs);
    }

    private void CommitPinReorderWithMotion(DashboardMotionScope scope, Action applyPinSort, Action save)
    {
        if (MotionHost is null || UiMotion.IsMotionDisabled)
        {
            applyPinSort();
            save();
            return;
        }

        MotionHost.PrepareMutation(scope);
        applyPinSort();
        MotionHost.CompleteMutation(scope, afterMotion: save);
    }

    private static void ScheduleAfterIndicatorIconMotion(Action commit, int animationMs)
    {
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || animationMs <= 0 || UiMotion.IsMotionDisabled)
        {
            commit();
            return;
        }

        var timer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(animationMs + 48)
        };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            commit();
        };
        timer.Start();
    }

    // ---- The trash of all of them ----------------------------------------------------------------------

    /// <summary>How many trashed pages go for good with these: themselves and the pages under
    /// them. For the one question asked before it.</summary>
    internal int TrashedBranchCount(IEnumerable<TrashItemViewModel> items) => Notes.TrashedWith([.. Sources(items).OfType<NoteCardViewModel>()]);

    /// <summary>What the rows of the trash stand for, without making a row of each.</summary>
    private static IEnumerable<ILibraryItem> Sources(IEnumerable<TrashItemViewModel> items)
        => items is LazyTrashItemList lazy ? lazy.EnumerateSources() : items.Select(item => item.Source);

    public void RestoreTrashItem(TrashItemViewModel item) => RestoreTrashItems([item]);

    /// <summary>All of them at once, each kind's dashboard following once. Notes come back with their
    /// subpages and the pages they were under.</summary>
    public void RestoreTrashItems(IEnumerable<TrashItemViewModel> items)
    {
        foreach (var kind in Sources(items).ToLookup(item => item.Kind)) LibraryOf(kind.Key).RestoreFromTrash([.. kind]);
    }

    public void PurgeTrashItemPermanently(TrashItemViewModel item) => PurgeTrashItemsPermanently([item]);

    /// <summary>All of them for good, at once, and the pages under them: the caller has asked first.</summary>
    public void PurgeTrashItemsPermanently(IEnumerable<TrashItemViewModel> items)
    {
        foreach (var kind in Sources(items).ToLookup(item => item.Kind)) LibraryOf(kind.Key).Purge([.. kind]);
    }

    /// <summary>Irreversible: the caller is responsible for confirming with the user first.</summary>
    public void EmptyTrash(EditorDocumentKind? only = null)
    {
        var changed = false;
        foreach (var library in Libraries)
            if (only is null || only == library.Kind) changed |= library.EmptyTrash();
        if (changed) NotifyTrashChanged();
    }

    /// <summary>Keep lightweight row descriptors in deletion order. The panel creates view models
    /// only for rows WPF actually realizes while scrolling.</summary>
    public void RefreshTrashedItems()
    {
        var items = new List<TrashItemEntry>(TrashItemCount);
        foreach (var library in Libraries)
        {
            // A page deleted with the page it was under is listed with it, as "+N subpages".
            var trashed = library.Nests ? library.Trash.Select(item => item.Document.Id).ToHashSet() : [];
            // What was deleted last comes first, also among those deleted together, whose times can be equal.
            foreach (var item in library.Trash.Reverse().OrderByDescending(item => item.Document.DeletedAt ?? DateTime.MinValue))
                items.Add(new TrashItemEntry(library.Kind, item.Document.Id, item.Title, item.Document.DeletedAt, item, item.Document.ParentNoteId is Guid parent && trashed.Contains(parent)));
        }

        // Read only for the rows shown.
        NoteHierarchy? pages = null;
        (string, int) Describe(Guid id)
        {
            pages ??= Notes.PageHierarchy(trash: true);
            return (string.Join(" / ", pages.AncestorTail(id).Select(n => n.Title)), pages.Branch(id).Count(n => n.IsDeleted) - 1);
        }
        TrashItemEntry[] entries = [.. items];
        if (!((LazyTrashItemList)TrashedItems).Renew(entries, Describe)) TrashedItems = new LazyTrashItemList(entries, LibraryFiles.TrashDays, Describe);
        OnPropertyChanged(nameof(TrashedItems));
    }

    private void NotifyTrashChanged()
    {
        OnPropertyChanged(nameof(TrashItemCount));
        OnPropertyChanged(nameof(HasTrashItems));
        RefreshTrashedItems();
    }

    // ---- What is chosen ----------------------------------------------------------------------------------

    public void ExitMassSelect()
    {
        if (!IsMassSelectMode) return;
        foreach (var library in Libraries) library.ClearSelection();
        IsMassSelectMode = false;
        NotifyMassSelectionChanged();
    }

    private void SelectAllVisibleMassItems()
    {
        if (IsMassSelectMode) DashboardSelection.SelectAll();
    }

    private void DeleteSelectedMassItems()
    {
        SelectedLibrary.DeleteSelected();
        NotifyMassSelectionChanged();
    }

    private void RemoveSelectedFromGroups()
    {
        if (CanUngroupSelectedNotes()) SelectedLibrary.UngroupSelected();
    }

    // CommandManager can ask these again on every mouse or focus change: they stop as soon as they know.
    private bool HasSelection => IsMassSelectMode && ActiveMassSelectedCount > 0;
    private bool CanUngroupSelectedNotes() => HasSelection && SelectedLibrary.Selected.All(item => item.Document.GroupId.HasValue);
    private bool CanGroupSelectedNotes() => HasSelection && ActiveMassSelectedCount > 1 && SelectedLibrary.Selected is var chosen
        && chosen.First().Document.GroupId is var first && (first is null || chosen.Any(item => item.Document.GroupId != first));

    private void EnsureMassSelectionConsistency()
    {
        _dashboardSelectionScope?.RefreshItems();
        foreach (var library in Libraries) library.CheckSelection();
        NotifyMassSelectionChanged();
    }

    private void NotifyMassSelectionChanged()
    {
        _dashboardSelectionScope?.Notify();
        OnPropertyChanged(nameof(ActiveMassSelectedCount));
        OnPropertyChanged(nameof(MassSelectSelectionText));
        CommandManager.InvalidateRequerySuggested();
    }

    private bool _isSidebarExpanded = false;

    public bool IsSidebarExpanded => _isSidebarExpanded;

    public double SidebarWidth
    {
        get => _isSidebarExpanded ? 232 : FoldedSidebarWidth;
    }
    private const double FoldedSidebarWidth = 64;

    /// <summary>What a sidebar this wide takes of the dashboard, beside one that is folded.</summary>
    internal static double SidebarRoom(double sidebarWidth) => Math.Max(0, sidebarWidth - FoldedSidebarWidth);

    public ICommand ToggleSidebarCommand { get; }

    private void ToggleSidebar()
    {
        _isSidebarExpanded = !_isSidebarExpanded;
        OnPropertyChanged(nameof(SidebarWidth));
        OnPropertyChanged(nameof(IsSidebarExpanded));
    }

    public void RefreshRecentItemsFromSettings()
    {
        var limit = AppSettings.NormalizeRecentItemsLimit(AppSettingsService.Load().RecentItemsLimit);
        if (_recentItemsLimit == limit)
            return;

        _recentItemsLimit = limit;
        foreach (var library in Libraries) library.RefreshRecent();
    }

    private void NotifyActiveDashboardChromeChanged()
    {
        OnPropertyChanged(nameof(ActiveSearchQuery));
        OnPropertyChanged(nameof(ActiveSortButtonText));
        OnPropertyChanged(nameof(ActiveTagFilterButtonText));
        OnPropertyChanged(nameof(ActiveSortOptions));
        OnPropertyChanged(nameof(ActiveTagFilters));
        OnPropertyChanged(nameof(ActiveHasTagFilters));
        OnPropertyChanged(nameof(ActiveHasActiveTagFilters));
        foreach (var library in Libraries) library.NotifyPresentationChanged();
        QueueNoteNews();
        CommandManager.InvalidateRequerySuggested();
    }

    /// <summary>The documents of every kind whose content holds each of the words.</summary>
    internal async Task<HashSet<Guid>> FindInContents(string query)
    {
        var words = query.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (words.Length == 0) return [];
        var holding = await Task.WhenAll(Libraries.Select(library => library.Holding(words)));
        return [.. holding.SelectMany(ids => ids)];
    }

    private void RefreshCalendarScheduledNotes()
    {
        var items = new List<CalendarScheduledItemViewModel>();
        foreach (var item in Libraries.SelectMany(library => library.Items))
            foreach (var entry in item.Document.Schedules ?? [])
                items.Add(new() { Item = item, Title = item.Title, SourceEntry = entry, ScheduledAt = entry.ScheduledAt, ScheduleNote = entry.Note ?? string.Empty });
        items.Sort((left, right) =>
        {
            var time = left.ScheduledAt.CompareTo(right.ScheduledAt);
            return time != 0 ? time : StringComparer.CurrentCultureIgnoreCase.Compare(left.Title, right.Title);
        });
        CalendarPlanner.ReplaceIndex(items);
        Bell.Follow(items, HasReadEverything);
    }

    private readonly HashSet<DashboardMotionScope> _committingGroupRemovals = [];
    private bool TryAnimateGroupRemovals(DashboardMotionScope scope, IReadOnlyList<Guid> removingIds, Action rebuild)
    {
        if (removingIds.Count == 0 || MotionHost is null || _committingGroupRemovals.Contains(scope))
            return false;

        // Filters and mutations can change during exit. Recompute from current documents,
        // rather than applying the obsolete group snapshot captured before the animation.
        MotionHost.RequestGroupRemovals(scope, removingIds, () =>
        {
            _committingGroupRemovals.Add(scope);
            try { rebuild(); }
            finally { _committingGroupRemovals.Remove(scope); }
        });
        return true;
    }

    /// <summary>A change could not be saved and was put back: what to say about it. Several that failed
    /// together are told once.</summary>
    internal event EventHandler<string>? SaveFailed;
    private bool _tellingSaveFailed;
    private void TellSaveFailed(string message)
    {
        if (_tellingSaveFailed) return;
        _tellingSaveFailed = true;
        Dispatcher.CurrentDispatcher.BeginInvoke(() => { _tellingSaveFailed = false; SaveFailed?.Invoke(this, LocalizationService.GetString(message)); });
    }

    /// <summary>Whether any library has something that is not on the disk yet.</summary>
    internal bool IsSaving => Libraries.Any(library => library.IsSaving);

    /// <summary>Waits until everything asked for is on the disk: only for what cannot go on before,
    /// such as closing. False when the time ended first.</summary>
    internal bool FinishSaving(TimeSpan limit)
    {
        var began = System.Diagnostics.Stopwatch.GetTimestamp();
        var finished = true;
        foreach (var library in Libraries) finished &= library.FinishSaving(limit - System.Diagnostics.Stopwatch.GetElapsedTime(began));
        if (_studyLog is { } log) finished &= log.Finish(limit - System.Diagnostics.Stopwatch.GetElapsedTime(began));
        return finished;
    }

    [System.Diagnostics.CodeAnalysis.MemberNotNull(nameof(_settings))]
    private void ApplyAppSettings(AppSettings settings, bool applyThemeAndCulture)
    {
        _isLoadingSettings = true;
        _settings = settings;

        _selectedLanguage = LocalizationService.NormalizeLanguage(settings.Language);
        _selectedTheme = ThemeManager.NormalizeThemePreference(settings.Theme);
        _activeKind = DocumentKinds.OfDashboard(settings.LastView);
        _isRecentSectionExpanded = settings.IsRecentSectionExpanded;
        _isCalendarSectionExpanded = settings.IsCalendarSectionExpanded;
        _isRecentSectionVisible = settings.IsRecentSectionVisible;
        _isCalendarSectionVisible = settings.IsCalendarSectionVisible;
        _isCalendarFirst = settings.IsCalendarFirst;
        _recentItemsLimit = AppSettings.NormalizeRecentItemsLimit(settings.RecentItemsLimit);
        foreach (var library in Libraries) library.ReadSections(settings);
        if (applyThemeAndCulture)
        {
            LocalizationService.SetCulture(_selectedLanguage);
            ThemeManager.SetTheme(_selectedTheme);
        }

        _isLoadingSettings = false;
    }

    private void SaveAppSettings()
    {
        if (_isLoadingSettings)
            return;

        var settings = AppSettingsService.Load();
        settings.Language = _selectedLanguage;
        settings.Theme = _selectedTheme;
        settings.CalendarFirstDayOfWeek = _settings.CalendarFirstDayOfWeek;
        settings.CollapsedDashboardGroups = _settings.CollapsedDashboardGroups ?? new();
        settings.IsRecentSectionExpanded = _isRecentSectionExpanded;
        settings.IsCalendarSectionExpanded = _isCalendarSectionExpanded;
        settings.IsRecentSectionVisible = _isRecentSectionVisible;
        settings.IsCalendarSectionVisible = _isCalendarSectionVisible;
        settings.IsCalendarFirst = _isCalendarFirst;
        settings.RecentItemsLimit = _recentItemsLimit;
        settings.LastView = ActiveDashboard;
        foreach (var library in Libraries) library.WriteSections(settings);

        AppSettingsService.Save(settings);
    }

    public void SaveAllDashboardContent()
    {
        foreach (var library in Libraries)
            if (library.IsReady) library.Save();
    }

    private void EnableDashboardRevealMotionIfActive(EditorDocumentKind kind)
    {
        if (_activeKind != kind)
            return;

        if (IsDashboardRevealMotionEnabled)
            return;

        IsDashboardRevealMotionEnabled = true;
        OnPropertyChanged(nameof(IsDashboardRevealMotionEnabled));
    }

    private void OnAiFeatureGateChanged(object? sender, EventArgs e)
    {
        foreach (var library in Libraries) library.NotifyItemsShownAnew();
        QueueNoteNews();
    }
}
