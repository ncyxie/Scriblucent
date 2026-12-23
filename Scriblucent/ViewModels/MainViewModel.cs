using Scriblucent;
using Scriblucent.Animations;
using Scriblucent.Behaviors;
using Scriblucent.Library;
using Scriblucent.Models;
using Scriblucent.Localization;
using Scriblucent.Services;
using System.Collections;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;

using Scriblucent.Services.WebEditor;
using static Scriblucent.Library.SortKeys;

namespace Scriblucent.ViewModels;

public partial class MainViewModel : ViewModelBase
{
    private const string DefaultGroupBackground = "#F8FAFF";
    private const int MassDeleteAnimatedMax = 8;
    private int _recentItemsLimit = AppSettings.DefaultRecentItemsLimit;

    private bool _isLoadingSettings;
    private bool _saveNotesQueued;
    private DispatcherTimer? _notesMutationReactionTimer;
    private (string FontFamily, double FontSize, double IndentSize, bool WordWrap)? _cachedNoteTemplate;
    private int _ungroupedVisibleCount = -1;
    private bool _notesMutationIsLightweightAdd;
    private bool _notesMutationIsLightweightDelete;

    private bool _notesBatchAddInProgress;
    private bool _notesPinReorderInProgress;
    private bool _notesPersistedContentLoaded;
    private bool _notesLoadComplete;
    private bool _notesLoadFailed;
    private bool _notesLoadRetrying;
    private bool _deferredDashboardLoadsScheduled;
    private bool _isNotesDashboardReady;
    private const int NotesSingleCommitMax = 120;
    public event EventHandler? NotesDashboardReady;

    public bool IsActiveDashboardReady => IsReady(_activeKind);
    internal bool IsReady(EditorDocumentKind kind) => LibraryOf(kind)?.IsReady ?? _isNotesDashboardReady;
    public bool IsActiveDashboardLoadFailed => ShowsLoadFailure(_activeKind);
    internal bool ShowsLoadFailure(EditorDocumentKind kind) => LibraryOf(kind)?.ShowsLoadFailure ?? (_notesLoadFailed && !_notesLoadRetrying);

    public bool IsNotesDashboardReady => _isNotesDashboardReady;
    public bool IsNotesDashboardLoading => IsNotesView && !_isNotesDashboardReady;
    public bool ShowNotesEmptyDashboard => _isNotesDashboardReady && Notes.Count == 0;
    public bool ShouldShowNotesDashboardContent => Notes.Count > 0 || IsNotesDashboardLoading;

    public bool IsDashboardRevealMotionEnabled { get; private set; }
    private NoteCardViewModel? _notesMutationLightweightAddedNote;
    private DispatcherTimer? _autoSaveTimer;
    private bool _enableScrollbar = true;
    private bool _enableVerticalScrollbar = true;
    private bool _enableHorizontalScrollbar = true;
    private string _selectedLanguage = LocalizationService.SystemLanguage;
    private string _selectedTheme = ThemeManager.SystemTheme;
    private string _selectedSortOptionKey = SortLastModifiedDesc;
    private readonly Dictionary<Guid, NoteGroupData> _groupMetadata = new();
    private readonly HashSet<string> _selectedTags = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<Guid> _massSelectedNoteIds = new();
    private readonly Dictionary<Guid, NoteCardViewModel> _selectedNotes = new();
    private bool _isMassSelectMode;
    private AppSettings _settings;

    public bool EnableScrollbar
    {
        get => _enableScrollbar;
        set
        {
            if (_enableScrollbar != value)
            {
                _enableScrollbar = value;
                OnPropertyChanged(nameof(EnableScrollbar));
                SaveAppSettings();
            }
        }
    }

    public bool EnableVerticalScrollbar
    {
        get => _enableVerticalScrollbar;
        set
        {
            if (_enableVerticalScrollbar != value)
            {
                _enableVerticalScrollbar = value;
                OnPropertyChanged(nameof(EnableVerticalScrollbar));
                SaveAppSettings();
            }
        }
    }

    public bool EnableHorizontalScrollbar
    {
        get => _enableHorizontalScrollbar;
        set
        {
            if (_enableHorizontalScrollbar != value)
            {
                _enableHorizontalScrollbar = value;
                OnPropertyChanged(nameof(EnableHorizontalScrollbar));
                SaveAppSettings();
            }
        }
    }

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

    private bool _isGroupsSectionVisible = true;
    public bool IsGroupsSectionVisible
    {
        get => _isGroupsSectionVisible;
        set
        {
            if (SetProperty(ref _isGroupsSectionVisible, value))
                SaveAppSettings();
        }
    }

    private bool _isUngroupedSectionVisible = true;
    private bool _isNotesDashboardSectionVisible = true;
    private bool _isNotesDashboardSectionExpanded = true;
    public bool IsUngroupedSectionVisible
    {
        get => _isUngroupedSectionVisible;
        set
        {
            if (SetProperty(ref _isUngroupedSectionVisible, value))
                SaveAppSettings();
        }
    }

    public bool IsNotesDashboardSectionVisible
    {
        get => _isNotesDashboardSectionVisible;
        set
        {
            if (SetProperty(ref _isNotesDashboardSectionVisible, value))
            {
                if (!value)
                {
                    IsGroupsSectionVisible = false;
                    IsUngroupedSectionVisible = false;
                }

                SaveAppSettings();
            }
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
                RefreshSortOptions();
                foreach (var library in Libraries) library.RefreshSortOptions();
                OnPropertyChanged(nameof(SortButtonText));
                OnPropertyChanged(nameof(ActiveSortButtonText));
                OnPropertyChanged(nameof(UserActivitySummaryTitle));
                _calendarPlanner?.RefreshLanguage();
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
        OnPropertyChanged(nameof(ShownLibrary));
        NotifyActiveDashboardChromeChanged();
        EnsureEditorStoreLoaded(kind);
        SaveAppSettings();
    }


    public MainViewModel(
        AppSettings? startupSettings = null,
        bool loadPersistedContent = true,
        bool applyThemeAndCulture = true)
    {
        FlashcardSets = new(this, new FlashcardKind());
        MindMaps = new(this, new MindMapKind());
        Quizzes = new(this, new QuizKind());
        Libraries = [FlashcardSets, MindMaps, Quizzes];
        foreach (var library in Libraries) library.PropertyChanged += OnLibraryPropertyChanged;
        ApplyAppSettings(startupSettings ?? AppSettingsService.Load(), applyThemeAndCulture);

        Notes = new BulkObservableCollection<NoteCardViewModel>();
        NoteGroups = new ObservableCollection<NoteGroupViewModel>();
        TagFilters = new ObservableCollection<TagFilterItemViewModel>();
        SortOptions = new ObservableCollection<NoteSortOptionItemViewModel>();
        // Create a view for Notes so we can apply filtering for search
        _notesView = CollectionViewSource.GetDefaultView(Notes);
        _notesView.Filter = FilterUngroupedNotes;
        ApplySortToUngroupedView();
        Notes.CollectionChanged += OnNotesCollectionChanged;
        
        Scriblucent.Services.ActivityTracker.ActivityUpdated += RefreshActivityStats;
        AiFeatureGate.Changed += OnAiFeatureGateChanged;

        AddNoteCommand = new RelayCommand(AddNote);
        ToggleSidebarCommand = new RelayCommand(ToggleSidebar);
        ClearTagFiltersCommand = new RelayCommand(ClearActiveTagFilters, () => ActiveHasActiveTagFilters);
        ExitMassSelectCommand = new RelayCommand(ExitMassSelect, () => IsMassSelectMode);
        SelectAllVisibleNotesCommand = new RelayCommand(SelectAllVisibleMassItems, () => IsMassSelectMode);
        DeleteSelectedNotesCommand = new RelayCommand(DeleteSelectedMassItems, () => IsMassSelectMode && ActiveMassSelectedCount > 0);
        RemoveSelectedFromGroupsCommand = new RelayCommand(RemoveSelectedFromGroups, CanUngroupSelectedNotes);
        GroupSelectedNotesCommand = new RelayCommand(GroupSelectedNotes, CanGroupSelectedNotes);
        PinSelectedNotesCommand = new RelayCommand(PinSelectedNotes, CanPinSelectedNotes);
        UnpinSelectedNotesCommand = new RelayCommand(UnpinSelectedNotes, CanUnpinSelectedNotes);
        DuplicateSelectedNotesCommand = new RelayCommand(DuplicateSelectedNotes, CanDuplicateSelectedNotes);
        CurrentView = ActiveDashboard;

        ShowNotesCommand = new RelayCommand(() => SetActiveDashboard(EditorDocumentKind.Note));
        ShowFlashcardsCommand = new RelayCommand(() => SetActiveDashboard(EditorDocumentKind.Flashcards));
        ShowMindMapsCommand = new RelayCommand(() => SetActiveDashboard(EditorDocumentKind.MindMap));
        ShowQuizzesCommand = new RelayCommand(() => SetActiveDashboard(EditorDocumentKind.Quiz));
        ToggleGroupsSectionCommand = new RelayCommand(() => { });
        ToggleRecentSectionCommand = new RelayCommand(() => { });
        ToggleUngroupedSectionCommand = new RelayCommand(() => { });

        if (loadPersistedContent)
            LoadPersistedContent();
    }

    public void LoadPersistedContent()
    {
        EnsureEditorStoreLoaded(_activeKind);
        ApplyAutoSaveSettings(_settings);
        Application.Current?.Dispatcher.BeginInvoke(RefreshStartupSortOptions, DispatcherPriority.Background);
    }

    private void RefreshStartupSortOptions()
    {
        RefreshSortOptions();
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
    internal void EnsureEditorStoreLoaded(EditorDocumentKind kind)
    {
        if (LibraryOf(kind) is { } library) library.Load(); else LoadNotesPersistedContent();
    }

    private void LoadNotesPersistedContent()
    {
        if (_notesPersistedContentLoaded)
            return;

        _notesPersistedContentLoaded = true;

        // The notes store can be several MB (thousands of notes); read+parse it off the UI
        // thread so the app stays responsive right after the window first appears, then apply
        // the result back on the UI thread exactly as the old synchronous path did.
        var path = GetNotesFilePath();
        Task.Run(() => ReadNotesFromDisk(path)).ContinueWith(task =>
        {
            Scriblucent.Services.StartupProbe.Mark("library");
            CompleteNotesLoad(task);
        }, TaskScheduler.Default);
    }

    private void ApplyLoadedNotes(NotesLoadResult result)
    {
        // Set before any Notes mutation below (including the Clear() a few lines down): otherwise
        // that Clear() fires OnNotesCollectionChanged while the guard is still false, arming a
        // 300ms mutation-reaction timer (QueueNotesMutationReaction) that keeps re-deferring itself
        // via ShouldDeferVirtualizationRefresh for as long as the subsequent batch load keeps the
        // dashboard busy - then fires a fully redundant RebuildGroups() once things quiet down,
        // re-realizing every card a second time right as the real load just finished.
        _notesBatchAddInProgress = true;

        if (result.Status == NotesLoadStatus.ParseError)
        {
            ReportNotesLoadFailure(new InvalidDataException(
                result.BackupPath is { } backupPath
                    ? string.Format(LocalizationService.GetString("NotesLoadFailedWithBackupFormat"), backupPath)
                    : LocalizationService.GetString("NotesLoadFailedNoBackup")));
            _notesBatchAddInProgress = false;
            return;
        }

        _noteManualOrder.Set(result.ManualOrder);
        _textsMayMove = result.TextsMayMove;
        _textsNeedSave = _oldTextsMoving = result.HasTextsInside && result.TextsMayMove;
        // No library where one was expected: what it named may still be wanted when it comes back.
        _keepUnusedFiles = result.Status == NotesLoadStatus.NotFound;
        TrashedNotes.Clear();
        if (result.TrashedDocs is { Count: > 0 } trashedDocs)
        {
            ((BulkObservableCollection<NoteCardViewModel>)TrashedNotes)
                .AddRange(trashedDocs.Select(CreateNoteCard));
        }
        _pageTreeNeedsRepairSave = NoteHierarchy.Repair(result.Docs.Concat(result.TrashedDocs ?? []));
        PurgeExpiredTrashedNotes();
        NotifyTrashChanged(refreshItems: TrashedNotes.Count < 10_000);

        if (result.Docs.Count == 0)
        {
            if (result.Status == NotesLoadStatus.NotFound)
            {
                var starterDocument = new NoteDocument
                {
                    Title = LocalizationService.GetString("FirstNoteTitle"),
                    Content = LocalizationService.GetString("FirstNoteContent")
                };
                Notes.Add(CreateNoteCard(starterDocument));
                SaveNotes();
                FinishNotesLoadInitialization();
                return;
            }

            _groupMetadata.Clear();
            foreach (var metadata in result.Groups)
                _groupMetadata[metadata.GroupId] = metadata;
            Notes.Clear();
            // Persist a soft-delete migration (deleted rows left the active list) without
            // inventing a starter note over a library the user already emptied.
            if (result.MovedDeletedToTrash)
                SaveNotes();
            FinishNotesLoadInitialization();
            return;
        }

        _groupMetadata.Clear();
        foreach (var metadata in result.Groups)
            _groupMetadata[metadata.GroupId] = metadata;

        Notes.Clear();
        _notesLoadComplete = false;
        LoadNotesInBatches(result.Docs);
        Scriblucent.Services.StartupProbe.Mark("viewModels");
    }

    private void CompleteNotesLoad(Task<NotesLoadResult> read)
    {
        Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            try
            {
                var result = read.GetAwaiter().GetResult();
                // A successful read can be applied normally, including the existing legacy
                // migration save. Until this point a retry must not save the empty collection.
                _notesLoadFailed = _notesLoadRetrying = false;
                ApplyLoadedNotes(result);
            }
            catch (Exception error) { ReportNotesLoadFailure(error); }
        }, DispatcherPriority.Background);
    }

    private void ReportNotesLoadFailure(Exception error)
    {
        _notesLoadComplete = _isNotesDashboardReady = _notesLoadRetrying = false;
        _notesLoadFailed = true;
        OnPropertyChanged(nameof(NotesEditorLoadFailed));
        NotifyLoadFailed(EditorDocumentKind.Note, error);
    }

    private void NotifyLoadFailed(EditorDocumentKind kind, Exception error)
    {
        try { CrashLog.Append($"Load {kind.Dashboard()}", error); }
        catch { /* Keep the failure visible even if logging is unavailable. */ }

        foreach (var library in Libraries) library.Check();
        if (_activeKind != kind) return;
        OnPropertyChanged(nameof(IsActiveDashboardReady));
        OnPropertyChanged(nameof(CanCreateDashboardItem));
        CommandManager.InvalidateRequerySuggested();
        OnPropertyChanged(nameof(IsActiveDashboardLoadFailed));
    }

    public void RetryActiveDashboardLoad()
    {
        if (!IsActiveDashboardLoadFailed) return;
        if (ActiveLibrary is { } library) library.RetryLoad();
        else
        {
            _notesLoadRetrying = true;
            _notesPersistedContentLoaded = false;
            LoadNotesPersistedContent();
        }
        OnPropertyChanged(nameof(IsActiveDashboardLoadFailed));
    }

    internal void CancelPendingDashboardLoads()
    {
        foreach (var library in Libraries) library.StopLoading();
    }

    public NoteCardViewModel? FindNoteById(Guid noteId)
    {
        return Notes.FirstOrDefault(note => note.Document.Id == noteId);
    }


    public ObservableCollection<NoteCardViewModel> Notes { get; }
    public ObservableCollection<NoteCardViewModel> TrashedNotes { get; } = new BulkObservableCollection<NoteCardViewModel>();
    public IReadOnlyList<TrashItemViewModel> TrashedItems { get; private set; } = new LazyTrashItemList([], LibraryFiles.TrashDays);

    internal int TrashedOf(EditorDocumentKind kind) => LibraryOf(kind)?.Trash.Count ?? TrashedNotes.Count;
    public int TrashItemCount => TrashedNotes.Count + Libraries.Sum(library => library.Trash.Count);

    public bool HasTrashItems => TrashItemCount > 0;
    public IDashboardMotionHost? MotionHost { get; set; }
    public ObservableCollection<NoteGroupViewModel> NoteGroups { get; }
    public ObservableCollection<TagFilterItemViewModel> TagFilters { get; }
    public ObservableCollection<NoteSortOptionItemViewModel> SortOptions { get; }
    public IEnumerable<NoteSortOptionItemViewModel> ActiveSortOptions => ActiveLibrary?.SortOptions ?? SortOptions;
    public IEnumerable<TagFilterItemViewModel> ActiveTagFilters => ActiveLibrary?.TagFilters ?? TagFilters;
     public bool HasGroups => NoteGroups.Count > 0;
    public bool HasNotes => Notes.Count > 0;
    public bool HasUngroupedNotes => UngroupedVisibleCount > 0;

    private int UngroupedVisibleCount
    {
        get
        {
            if (_ungroupedVisibleCount < 0)
                RecalculateUngroupedVisibleCount();

            return _ungroupedVisibleCount;
        }
    }
    public bool HasTagFilters => TagFilters.Count > 0;
    public bool ActiveHasTagFilters => ActiveLibrary?.HasTagFilters ?? HasTagFilters;
    public bool HasActiveTagFilters => _selectedTags.Count > 0;
    public bool ActiveHasActiveTagFilters => ActiveLibrary?.HasActiveTagFilters ?? HasActiveTagFilters;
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
    public int SelectedNotesCount => ActiveMassSelectedCount;
    public int ActiveMassSelectedCount => SelectedLibrary?.Selected.Count ?? _massSelectedNoteIds.Count;
    public string MassSelectSelectionText => string.Format(LocalizationService.GetString("MassSelectSelectedCount"), ActiveMassSelectedCount);
    public string TagFilterButtonText => TagFilterText(_selectedTags.Count);
    private static string TagFilterText(int chosen) => LocalizationService.GetString("FilterTags") + (chosen > 0 ? $" ({chosen})" : "");
    public string ActiveTagFilterButtonText => TagFilterText(ActiveLibrary?.ActiveTagFilterCount ?? _selectedTags.Count);
    public string SortButtonText => SortText(GetSortOptionDisplayName(_selectedSortOptionKey));
    private static string SortText(string name) => string.Format(LocalizationService.GetString("SortButtonFormat"), name);
    public string ActiveSortButtonText => ActiveLibrary is { } library ? SortText(library.SortName) : SortButtonText;
    public string SelectedSortOptionKey
    {
        get => _selectedSortOptionKey;
        set
        {
            var normalized = NormalizeSortOptionKey(value);
            if (normalized == SortManual) EnsureManualOrder();
            if (!SetProperty(ref _selectedSortOptionKey, normalized))
                return;

            UpdateSortOptionSelection();
            ApplySortToUngroupedView();
            OnPropertyChanged(nameof(SortButtonText));
            OnPropertyChanged(nameof(ActiveSortButtonText));
            ApplyFilters();
            SaveAppSettings();
            // The pages tree lists siblings in the dashboard's order.
            NotifyPageTreeChanged();
        }
    }

    private readonly ICollectionView _notesView;
    public ICollectionView NotesView => _notesView;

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

    private bool _isGroupsSectionExpanded = true;
    public bool IsGroupsSectionExpanded
    {
        get => _isGroupsSectionExpanded;
        set
        {
            if (SetProperty(ref _isGroupsSectionExpanded, value))
                SaveAppSettings();
        }
    }

    private bool _isUngroupedSectionExpanded = true;
    public bool IsUngroupedSectionExpanded
    {
        get => _isUngroupedSectionExpanded;
        set
        {
            if (SetProperty(ref _isUngroupedSectionExpanded, value))
                SaveAppSettings();
        }
    }

    public bool IsNotesDashboardSectionExpanded
    {
        get => _isNotesDashboardSectionExpanded;
        set
        {
            if (SetProperty(ref _isNotesDashboardSectionExpanded, value))
                SaveAppSettings();
        }
    }

    private bool _isGroupsFirst = true;
    public bool IsGroupsFirst
    {
        get => _isGroupsFirst;
        set
        {
            if (SetProperty(ref _isGroupsFirst, value))
            {
                _dashboardSelectionScope?.RefreshItems();
                CommandManager.InvalidateRequerySuggested();
                SaveAppSettings();
            }
        }
    }

    // Activity Summary Properties
    public string UserActivitySummaryTitle => LocalizationService.GetString("UserActivitySummaryTitle");
    public string StatsTotalNotes => string.Format(LocalizationService.GetString("StatsTotalNotesFormat"), Notes.Count);
    public string StatsWordsTyped => string.Format(LocalizationService.GetString("StatsWordsTypedFormat"), AppSettingsService.Load().TotalWordsTyped);
    public string StatsCharactersTyped => string.Format(LocalizationService.GetString("StatsCharactersTypedFormat"), AppSettingsService.Load().TotalCharactersTyped);
    public string StatsTimeSpent => string.Format(LocalizationService.GetString("StatsTimeSpentFormat"), GetTotalTimeSpent());
    public string StatsLastActive => string.Format(
        LocalizationService.GetString("StatsLastActiveFormat"),
        AppSettingsService.Load().LastActiveDate?.ToString("yyyy-MM-dd HH:mm") ?? LocalizationService.GetString("NotAvailable"));

    private string GetTotalTimeSpent()
    {
        var span = TimeSpan.FromSeconds(AppSettingsService.Load().TotalTimeSpentSeconds);
        return $"{(int)span.TotalHours}h {span.Minutes}m";
    }

    public void RefreshActivityStats()
    {
        OnPropertyChanged(nameof(StatsTotalNotes));
        OnPropertyChanged(nameof(StatsWordsTyped));
        OnPropertyChanged(nameof(StatsCharactersTyped));
        OnPropertyChanged(nameof(StatsTimeSpent));
        OnPropertyChanged(nameof(StatsLastActive));
    }

    private string _searchQuery = string.Empty;
    private DispatcherTimer? _searchFilterDebounceTimer;
    private Action? _pendingSearchFilterApply;
    private NoteSearchIndex? _searchIndex;
    /// <summary>For each word of <see cref="_textMatchesQuery"/>, the files of the texts holding it.</summary>
    private Dictionary<string, HashSet<string>>? _textMatches;
    private string? _textMatchesQuery;
    private bool _textsFinding;

    public string SearchQuery
    {
        get => _searchQuery;
        set
        {
            if (_searchQuery != value)
            {
                var next = value ?? string.Empty;
                var deleting = next.Length < _searchQuery.Length;
                _searchQuery = next;
                OnPropertyChanged(nameof(SearchQuery));
                OnPropertyChanged(nameof(ActiveSearchQuery));
                QueueSearchFilterApply(() => ApplyFilters(), deleting);
            }
        }
    }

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

    public string ActiveSearchQuery
    {
        get => ActiveLibrary?.SearchQuery ?? SearchQuery;
        set
        {
            if (ActiveLibrary is { } library) library.SearchQuery = value; else SearchQuery = value;
            OnPropertyChanged(nameof(ActiveSearchQuery));
        }
    }

    public ICommand AddNoteCommand { get; }
    public ICommand ToggleRecentSectionCommand { get; }
    public ICommand ToggleGroupsSectionCommand { get; }
    public ICommand ToggleUngroupedSectionCommand { get; }
    public ICommand ClearTagFiltersCommand { get; }
    public ICommand ExitMassSelectCommand { get; }
    public ICommand SelectAllVisibleNotesCommand { get; }
    public ICommand DeleteSelectedNotesCommand { get; }
    public ICommand RemoveSelectedFromGroupsCommand { get; }
    public ICommand GroupSelectedNotesCommand { get; }
    public ICommand PinSelectedNotesCommand { get; }
    public ICommand UnpinSelectedNotesCommand { get; }
    public ICommand DuplicateSelectedNotesCommand { get; }
    public ICommand ShowFlashcardsCommand { get; }
    public ICommand ShowQuizzesCommand { get; }
    public ICommand ShowNotesCommand { get; }
    public ICommand ShowMindMapsCommand { get; }

    public void SetTagFilterSelected(string tag, bool isSelected)
    {
        if (string.IsNullOrWhiteSpace(tag))
            return;

        if (isSelected)
            _selectedTags.Add(tag);
        else
            _selectedTags.Remove(tag);

        OnPropertyChanged(nameof(HasActiveTagFilters));
        OnPropertyChanged(nameof(TagFilterButtonText));
        OnPropertyChanged(nameof(ActiveHasActiveTagFilters));
        CommandManager.InvalidateRequerySuggested();
        ApplyFilters();
    }

    public NoteCardViewModel AddNoteFromDocument(NoteDocument document, NoteCardViewModel? previewSource = null)
    {
        MaterializeImportedNoteMedia(document);
        EnsureDocumentTypography(document);
        var note = CreateNoteCard(document);
        if (previewSource is not null)
            note.CopyCachedContentPreviewFrom(previewSource);
        var hadNotes = Notes.Count > 0;
        var previousUngroupedCount = UngroupedVisibleCount;

        if (!hadNotes)
        {
            Notes.Add(note);
            OnPropertyChanged(nameof(HasNotes));
            // The content/empty-state bindings use these separate properties.
            // Waiting for the debounced mutation reaction keeps the first cards
            // collapsed for the entire duration of rapid Add input.
            NotifyNotesDashboardPresentationChanged();

            if (!document.GroupId.HasValue && MatchesSearch(note))
            {
                if (_ungroupedVisibleCount < 0)
                    RecalculateUngroupedVisibleCount();
                else
                    _ungroupedVisibleCount++;

                if (previousUngroupedCount == 0)
                    OnPropertyChanged(nameof(HasUngroupedNotes));
            }

            MotionHost?.PlayDashboardContentReveal(DashboardMotionScope.Notes);
        }
        else
        {
            MotionHost?.PrepareMutation(DashboardMotionScope.Notes);
            MotionHost?.PrepareItemAdd(DashboardMotionScope.Notes, document.Id);
            Notes.Add(note);

            if (document.GroupId.HasValue)
                RebuildGroups();

            if (!document.GroupId.HasValue && MatchesSearch(note))
            {
                if (_ungroupedVisibleCount < 0)
                    RecalculateUngroupedVisibleCount();
                else
                    _ungroupedVisibleCount++;

                if (previousUngroupedCount == 0)
                    OnPropertyChanged(nameof(HasUngroupedNotes));
            }

            MotionHost?.CompleteItemAdd(DashboardMotionScope.Notes, document.Id);
        }
        QueueSaveNotes();
        QueueNotesMutationReaction();
        return note;
    }

    /// <summary>
    /// Adds imported notes as new library entries in one pass. One SaveNotes for the batch,
    /// matching AddImportedQuizzes. Group, pin, and schedule state is cleared first.
    /// </summary>
    public void AddImportedNotes(IReadOnlyList<NoteDocument> documents)
    {
        if (documents.Count == 0)
            return;

        foreach (var document in documents)
        {
            NoteFileService.NormalizeImportedDocument(
                document,
                string.IsNullOrWhiteSpace(document.Title) ? LocalizationService.GetString("NewNoteTitle") : document.Title);
            EnsureDocumentTypography(document);
            MaterializeImportedNoteMedia(document);
        }

        AddNoteCards(documents);
    }

    /// <summary>Adds prepared notes in one batch: one save, one regrouping, one reflow.</summary>
    private void AddNoteCards(IReadOnlyList<NoteDocument> documents)
    {
        var cards = documents.Select(CreateNoteCard).ToList();

        if (Notes.Count == 0)
        {
            _notesBatchAddInProgress = true;
            try
            {
                foreach (var card in cards)
                    Notes.Add(card);

                OnPropertyChanged(nameof(HasNotes));
                SaveNotes();
                MotionHost?.PlayDashboardContentReveal(DashboardMotionScope.Notes);
                RebuildGroups();
                RefreshRecentNotes();
                _ungroupedVisibleCount = _notesView is CollectionView view
                    ? view.Count
                    : _notesView.Cast<object>().Count();
                NotifyNotesChanged();
                RefreshActivityStats();
            }
            finally
            {
                _notesBatchAddInProgress = false;
            }

            return;
        }

        const int bulkAddThreshold = 128;
        var useBulkUpdate = cards.Count >= bulkAddThreshold;
        // Only cards the dashboard shows arrive; a subpage lives inside its parent.
        var shownIds = cards.Where(ShowsOnDashboard).Select(card => card.Document.Id).ToList();
        var motionIds = shownIds.Count > bulkAddThreshold
            ? shownIds.Take(64).Concat(shownIds.TakeLast(64)).ToList()
            : shownIds;

        _notesBatchAddInProgress = true;
        try
        {
            if (motionIds.Count > 0)
                MotionHost?.BeginBatchMutation(DashboardMotionScope.Notes);
            foreach (var id in motionIds)
                MotionHost?.RegisterBatchItemAdd(DashboardMotionScope.Notes, id);

            if (useBulkUpdate)
                ((BulkObservableCollection<NoteCardViewModel>)Notes).AddRange(cards);
            else
            {
                foreach (var card in cards)
                    Notes.Add(card);
            }

            SaveNotes();
            if (cards.Any(card => card.Document.Tags is { Count: > 0 }))
                RefreshAvailableTags();
            CompleteNotesBatchAdd(motionIds, useBulkUpdate);
        }
        finally
        {
            _notesBatchAddInProgress = false;
        }
    }

    private void MaterializeImportedNoteMedia(NoteDocument note)
    {
        if (note.ContentFormat != ScribDoc.Format && !note.EditHistory.Any(h => h.Format == ScribDoc.Format)) return;
        if (!note.Images.Concat(note.EditHistory.SelectMany(h => h.Images ?? [])).Any(i => !string.IsNullOrEmpty(i.Data))
            && !ScribDocFiles.All(note).Any(f => f.Data is not null)) return;
        NotePackageMedia.Materialize(note, NotesMediaPath);
    }

    private void OnNotesCollectionChanged(object? sender, System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
    {
        if (_notesBatchAddInProgress || _notesPinReorderInProgress)
            return;

        if (e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Add
            && e.NewItems?.Count == 1
            && e.NewItems[0] is NoteCardViewModel added)
        {
            _notesMutationIsLightweightAdd = true;
            _notesMutationLightweightAddedNote = added;
            _notesMutationIsLightweightDelete = false;
        }
        else if (e.Action == System.Collections.Specialized.NotifyCollectionChangedAction.Remove)
        {
            _notesMutationIsLightweightAdd = false;
            _notesMutationLightweightAddedNote = null;
            _notesMutationIsLightweightDelete = true;
        }
        else
        {
            _notesMutationIsLightweightAdd = false;
            _notesMutationLightweightAddedNote = null;
            _notesMutationIsLightweightDelete = false;
        }

        QueueNotesMutationReaction();
    }

    private void RecalculateUngroupedVisibleCount()
    {
        _ungroupedVisibleCount = Notes.Count(note =>
            !note.Document.GroupId.HasValue && MatchesSearch(note));
    }

    private void InvalidateUngroupedVisibleCount()
    {
        _ungroupedVisibleCount = -1;
    }

    private void QueueNotesMutationReaction()
    {
        _notesMutationReactionTimer ??= new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
        _notesMutationReactionTimer.Stop();
        _notesMutationReactionTimer.Tick -= NotesMutationReactionTimer_Tick;
        _notesMutationReactionTimer.Tick += NotesMutationReactionTimer_Tick;
        _notesMutationReactionTimer.Start();
    }

    private void NotesMutationReactionTimer_Tick(object? sender, EventArgs e)
    {
        _notesMutationReactionTimer?.Stop();

        if (DashboardMotionEngine.ShouldDeferVirtualizationRefresh(DashboardMotionScope.Notes))
        {
            QueueNotesMutationReaction();
            return;
        }

        var previousUngroupedCount = UngroupedVisibleCount;
        var lightweightAdd = _notesMutationIsLightweightAdd;
        var lightweightDelete = _notesMutationIsLightweightDelete;
        var addedNote = _notesMutationLightweightAddedNote;
        _notesMutationIsLightweightAdd = false;
        _notesMutationIsLightweightDelete = false;
        _notesMutationLightweightAddedNote = null;

        if (lightweightDelete)
        {
            RefreshActivityStats();
            return;
        }

        if (lightweightAdd && addedNote != null)
            ApplyLightweightNotesAddReaction(addedNote);
        else
            ApplyFilters();

        RecalculateUngroupedVisibleCount();
        if (previousUngroupedCount != UngroupedVisibleCount)
            OnPropertyChanged(nameof(HasUngroupedNotes));

        NotifyNotesChanged();
        RefreshActivityStats();
        EnsureMassSelectionConsistency();
    }

    private void ApplyLightweightNotesAddReaction(NoteCardViewModel addedNote)
    {
        if (addedNote.Document.Tags is { Count: > 0 })
            RefreshAvailableTags();

        RefreshRecentNotes();
        RefreshCalendarScheduledNotes();
    }

    private void AddNote() => CreateNoteForEditor();

    internal NoteCardViewModel CreateNoteForEditor(bool quickAdd = false)
    {

        var template = GetCachedNoteTemplate();

        var document = new NoteDocument
        {
            Title = LocalizationService.GetString("NewNoteTitle"),
            Content = string.Empty,
            FontFamily = template.FontFamily,
            FontSize = template.FontSize,
            IndentSize = template.IndentSize,
            IsWordWrapEnabled = template.WordWrap
        };
        if (quickAdd) TrackQuickAdd(EditorDocumentKind.Note, document.Id);
        var created = AddNoteFromDocument(document);
        // A new page is a step of its own: undo takes it back, not the change before it.
        RecordPagesAdded([document.Id]);
        return created;
    }

    private void EnsureDocumentTypography(NoteDocument document)
    {
        var template = GetCachedNoteTemplate();

        if (string.IsNullOrWhiteSpace(document.FontFamily))
            document.FontFamily = template.FontFamily;

        if (document.FontSize <= 0)
            document.FontSize = template.FontSize;

        if (document.IndentSize is not > 0)
            document.IndentSize = template.IndentSize;

        if (document.IsWordWrapEnabled is null)
            document.IsWordWrapEnabled = template.WordWrap;
    }

    private (string FontFamily, double FontSize, double IndentSize, bool WordWrap) GetCachedNoteTemplate()
    {
        if (_cachedNoteTemplate is { } cached)
            return cached;

        var settings = AppSettingsService.Load();
        _cachedNoteTemplate = (
            string.IsNullOrWhiteSpace(settings.PreferredFontFamily) ? "Calibri" : settings.PreferredFontFamily,
            settings.PreferredFontSize > 0 ? settings.PreferredFontSize : 14,
            settings.PreferredIndentSize > 0 ? settings.PreferredIndentSize : 48,
            settings.IsEditorWordWrapEnabled);
        return _cachedNoteTemplate.Value;
    }

    public void InvalidatePreferredTypographyCache()
        => _cachedNoteTemplate = null;

    private void DuplicateNote(NoteCardViewModel noteCard)
    {
        try { DuplicatePageBranch(noteCard.Document.Id); }
        catch (Exception error) when (error is IOException or InvalidOperationException)
        { if (Application.Current?.MainWindow is Window owner) MessageBox.Show(owner,error.Message); else throw; }
    }

    internal static List<NoteImageAttachment> CloneImageAttachments(IEnumerable<NoteImageAttachment>? source, bool preserveIds = false)
    {
        if (source is null)
            return new List<NoteImageAttachment>();

        return source.Select(image => new NoteImageAttachment
        {
            Id = preserveIds ? image.Id : Guid.NewGuid(),
            Data = image.Data,
            DataFilePath = image.DataFilePath,
            Width = image.Width,
            Height = image.Height,
            Left = image.Left,
            Top = image.Top,
            LockAspectRatio = image.LockAspectRatio,
            WrapMode = image.WrapMode,
            InlineAnchorOffset = image.InlineAnchorOffset,
            ZIndex = image.ZIndex,
            CaptionLabel = image.CaptionLabel,
            CaptionText = image.CaptionText,
            CaptionNumbering = image.CaptionNumbering,
            CaptionSeparator = image.CaptionSeparator,
            CaptionPosition = image.CaptionPosition,
            CaptionExcludeLabel = image.CaptionExcludeLabel
        }).ToList();
    }

    private void TogglePin(NoteCardViewModel noteCard)
    {
        noteCard.Document.IsPinned = !noteCard.Document.IsPinned;
        CommitDashboardPinToggle(
            DashboardMotionScope.Notes,
            noteCard,
            noteCard.IsPinned,
            noteCard.NotifyPinChanged,
            ApplyNotePinSort,
            SaveNotes);
        // Pinned pages are the pages panel's Favorites.
        NotifyPageTreeChanged();
    }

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

    private void ApplyNotePinSort()
    {
        InvalidateUngroupedVisibleCount();
        ReorderNotesForPinSort();
        SyncGroupedNoteOrder();
        RefreshRecentNotes();
        RefreshCalendarScheduledNotes();
    }

    private void SyncGroupedNoteOrder()
    {
        foreach (var group in NoteGroups)
        {
            var ordered = SortNotes(group.Notes);
            group.Notes.ArrangeAs(ordered);
        }
    }

    private void RequestDeleteNote(NoteCardViewModel noteCard)
    {
        if (noteCard is not null && PageHierarchy().Children(noteCard.Document.Id).Count > 0)
        { if (ConfirmPageTrash(PageHierarchy().Branch(noteCard.Document.Id).Count)) TrashPages([noteCard.Document.Id]); return; }
        if (noteCard is null) return;
        if (EditorRemovalGuard?.Invoke(new[] { new EditorDocumentKey(EditorDocumentKind.Note, noteCard.Document.Id) }) == false) return;
        // The step is the whole of it: the page gone, and what its going changed (a group of one).
        PageLayout? before = null;
        void Commit() { before = CapturePages(); CommitDeleteNote(noteCard); }
        void React() { ApplyNotesDeleteReaction(); if (before is not null) RecordPageTrash(before, new HashSet<Guid> { noteCard.Document.Id }); }
        if (MotionHost is not null)
        {
            PageHistory.Await();
            MotionHost.RequestDelete(DashboardMotionScope.Notes, noteCard.Document.Id, Commit, React);
            return;
        }

        Commit();
        React();
    }

    private void CommitDeleteNote(NoteCardViewModel noteCard)
    {
        _massSelectedNoteIds.Remove(noteCard.Document.Id);
        _selectedNotes.Remove(noteCard.Document.Id);
        noteCard.IsSelectedInMassSelect = false;
        Notes.Remove(noteCard);
        MoveNoteToTrash(noteCard);
    }

    /// <summary>Deleting a note is a soft-delete - it moves to TrashedNotes rather than vanishing,
    /// so RestoreNote can bring it back with tags/pin/group membership intact. Only PurgeNotePermanently
    /// and EmptyTrash perform an actual, irreversible removal.</summary>
    private void MoveNoteToTrash(NoteCardViewModel noteCard)
    {
        MoveNoteToTrashCore(noteCard);
        NotifyTrashChanged();
    }

    /// <summary>Mutation only, no NotifyTrashChanged() - batch callers run this in a loop and
    /// notify once after, since NotifyTrashChanged rebuilds the whole trash list.</summary>
    private void MoveNoteToTrashCore(NoteCardViewModel noteCard)
    {
        noteCard.Document.IsDeleted = true;
        noteCard.Document.DeletedAt = DateTime.UtcNow;
        TrashedNotes.Add(noteCard);
    }

    private void ApplyNotesDeleteReaction() => ApplyNotesDeleteReaction(bulkNoteUpdate: false);

    private void ApplyNotesDeleteReaction(bool bulkNoteUpdate)
    {
        NormalizeGroups();
        RebuildGroups(bulkNoteUpdate);
        QueueSaveNotes();
        RecalculateUngroupedVisibleCount();
        NotifyNotesChanged();
        RefreshRecentNotes();
        RefreshCalendarScheduledNotes();
        EnsureMassSelectionConsistency();
    }

    /// <summary>Brings a trashed note back with its tags/pin/group membership intact - GroupId is
    /// left untouched, so it rejoins its group automatically once RebuildGroups runs below if that
    /// group still exists, or just lands ungrouped otherwise (same as any lone note).</summary>
    public void RestoreNote(NoteCardViewModel noteCard)
    {
        RestoreTrashedPages([noteCard]);
    }

    public void RestoreTrashItem(TrashItemViewModel item) => RestoreTrashItems([item]);

    /// <summary>How many trashed pages go for good with these: themselves and the pages under
    /// them. For the one question asked before it.</summary>
    internal int TrashedBranchCount(IEnumerable<TrashItemViewModel> items)
    {
        var sources = items is LazyTrashItemList lazy ? lazy.EnumerateSources() : items.Select(item => item.Source);
        var notes = sources.OfType<NoteCardViewModel>().ToList();
        if (notes.Count == 0) return 0;
        var index = PageHierarchy(true);
        return notes.SelectMany(n => index.Branch(n.Document.Id)).Where(n => n.IsDeleted).Select(n => n.Id).Distinct().Count();
    }

    /// <summary>Irreversible - the caller is responsible for confirming with the user first
    /// (unlike the regular move-to-trash delete, which no longer prompts since it's undoable).
    /// The pages under it go too (<see cref="TrashedBranchCount"/>).</summary>
    public void PurgeNotePermanently(NoteCardViewModel noteCard) => PurgeNotes([noteCard]);
    private void PurgeNotes(IReadOnlyCollection<NoteCardViewModel> notes)
    {
        var index = PageHierarchy(true);
        var ids = notes.SelectMany(n => index.Branch(n.Document.Id)).Where(n => n.IsDeleted).Select(n => n.Id).ToHashSet();
        TrashedNotes.RemoveMany(TrashedNotes.Where(n => ids.Contains(n.Document.Id)).ToList());
        QueueSaveNotes(); NotifyTrashChanged();
    }

    public void PurgeTrashItemPermanently(TrashItemViewModel item) => PurgeTrashItemsPermanently([item]);

    /// <summary>All of them at once, each kind's dashboard following once. Notes come back with their
    /// subpages and the pages they were under.</summary>
    public void RestoreTrashItems(IEnumerable<TrashItemViewModel> items)
    {
        var (notes, documents) = TrashSources(items);
        if (notes.Count > 0) RestoreTrashedPages(notes);
        foreach (var kind in documents) LibraryOf(kind.Key)!.RestoreFromTrash([.. kind]);
    }

    /// <summary>What the rows of the trash stand for, without making a row of each.</summary>
    private static (List<NoteCardViewModel> Notes, ILookup<EditorDocumentKind, ILibraryItem> Documents) TrashSources(IEnumerable<TrashItemViewModel> items)
    {
        var sources = (items is LazyTrashItemList lazy ? lazy.EnumerateSources() : items.Select(item => item.Source)).ToList();
        return (sources.OfType<NoteCardViewModel>().ToList(), sources.OfType<ILibraryItem>().ToLookup(item => item.Kind));
    }

    internal static void AddRestoredNotes(
        ObservableCollection<NoteCardViewModel> activeNotes,
        IReadOnlyList<NoteCardViewModel> restoredNotes)
    {
        foreach (var note in restoredNotes)
        {
            note.Document.IsDeleted = false;
            note.Document.DeletedAt = null;
        }

        if (activeNotes is BulkObservableCollection<NoteCardViewModel> bulk)
            bulk.AddRange(restoredNotes);
        else
        {
            foreach (var note in restoredNotes)
                activeNotes.Add(note);
        }
    }

    /// <summary>All of them for good, at once: the caller has asked first.</summary>
    public void PurgeTrashItemsPermanently(IEnumerable<TrashItemViewModel> items)
    {
        var (notes, documents) = TrashSources(items);
        if (notes.Count > 0) PurgeNotes(notes);
        foreach (var kind in documents) LibraryOf(kind.Key)!.Purge([.. kind]);
    }

    /// <summary>Irreversible - the caller is responsible for confirming with the user first.</summary>
    public void EmptyTrash() => EmptyTrash(null);

    public void EmptyTrash(EditorDocumentKind? only)
    {
        var changed = false;
        if (only is null or EditorDocumentKind.Note && TrashedNotes.Count > 0)
        {
            TrashedNotes.Clear();
            QueueSaveNotes();
            changed = true;
        }
        foreach (var library in Libraries)
            if (only is null || only == library.Kind) changed |= library.EmptyTrash();
        if (changed)
            NotifyTrashChanged();
    }

    /// <summary>Keep lightweight row descriptors in deletion order. The panel creates view models
    /// only for rows WPF actually realizes while scrolling.</summary>
    public void RefreshTrashedItems()
    {
        var items = new List<TrashItemEntry>(TrashItemCount);

        // A page deleted with the page it was under is listed with it, as "+N subpages".
        var trashedPages = TrashedNotes.Select(n => n.Document.Id).ToHashSet();
        foreach (var note in TrashedNotes.OrderByDescending(n => n.Document.DeletedAt ?? DateTime.MinValue))
        {
            items.Add(new TrashItemEntry(
                EditorDocumentKind.Note,
                note.Document.Id,
                note.Title,
                note.Document.DeletedAt,
                note,
                note.Document.ParentNoteId is Guid parent && trashedPages.Contains(parent)));
        }

        foreach (var library in Libraries)
            // What was deleted last comes first, also among those deleted together, whose times can be equal.
            foreach (var item in library.Trash.Reverse().OrderByDescending(item => item.Document.DeletedAt ?? DateTime.MinValue))
                items.Add(new TrashItemEntry(library.Kind, item.Document.Id, item.Title, item.Document.DeletedAt, item));

        // Read only for the rows shown.
        NoteHierarchy? pages = null;
        TrashedItems = new LazyTrashItemList(items.ToArray(), LibraryFiles.TrashDays, id =>
        {
            pages ??= PageHierarchy(true);
            return (string.Join(" / ", pages.AncestorTail(id).Select(n => n.Title)), pages.Branch(id).Count(n => n.IsDeleted) - 1);
        });
        OnPropertyChanged(nameof(TrashedItems));
    }

    private void NotifyTrashChanged(bool refreshItems = true)
    {
        OnPropertyChanged(nameof(TrashItemCount));
        OnPropertyChanged(nameof(HasTrashItems));
        if (refreshItems)
            RefreshTrashedItems();
        else
        {
            TrashedItems = new LazyTrashItemList([], LibraryFiles.TrashDays);
            OnPropertyChanged(nameof(TrashedItems));
        }
    }

    /// <summary>Runs once per app start (see ApplyLoadedNotes) rather than on a timer - a note-taking
    /// app isn't running continuously enough for a background timer to matter here.</summary>
    private void PurgeExpiredTrashedNotes()
    {
        if (TrashedNotes.Count == 0)
            return;

        var cutoff = DateTime.UtcNow.AddDays(-LibraryFiles.TrashDays);
        var expired = TrashedNotes.Where(note => (note.Document.DeletedAt ?? DateTime.UtcNow) < cutoff).ToList();
        if (expired.Count == 0)
            return;

        if (PersistenceDirectoryOverride is null)
            foreach (var note in expired) DeleteNoteMediaFiles(note.Document);
        TrashedNotes.RemoveMany(expired);
        var expiredIds = expired.Select(n => n.Document.Id).ToHashSet();
        foreach (var survivor in Notes.Concat(TrashedNotes))
            if (survivor.Document.ParentNoteId is Guid parent && expiredIds.Contains(parent)) survivor.Document.ParentNoteId = null;

        QueueSaveNotes();
        NotifyTrashChanged(refreshItems: TrashedNotes.Count < 10_000);
    }

    /// <summary>Deletes photo files in the media directory that no attachment references
    /// (orphans from crashed saves, cancelled operations, or failed migrations). Runs once at
    /// startup, off the UI thread, failure-safe.</summary>
    private void SweepOrphanMediaFiles()
    {
        var mediaDir = NotesMediaPath;
        var referenced = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var vm in Notes)
        {
            foreach (var file in ScribDocFiles.All(vm.Document)) referenced.Add(file.DataFilePath);
            foreach (var image in vm.Document.Images.Concat((vm.Document.EditHistory ?? []).SelectMany(v => v.Images ?? [])))
            {
                if (!string.IsNullOrEmpty(image.DataFilePath))
                    referenced.Add(image.DataFilePath);
            }
        }

        foreach (var vm in TrashedNotes)
        {
            foreach (var file in ScribDocFiles.All(vm.Document)) referenced.Add(file.DataFilePath);
            foreach (var image in vm.Document.Images.Concat((vm.Document.EditHistory ?? []).SelectMany(v => v.Images ?? [])))
            {
                if (!string.IsNullOrEmpty(image.DataFilePath))
                    referenced.Add(image.DataFilePath);
            }
        }

        _ = Task.Run(() =>
        {
            try
            {
                if (!Directory.Exists(mediaDir))
                    return;

                foreach (var file in Directory.EnumerateFiles(mediaDir))
                {
                    var name = Path.GetFileName(file);
                    if (referenced.Contains(name) || NoteMediaStore.IsRetained(mediaDir,name) || File.GetLastWriteTimeUtc(file) > DateTime.UtcNow.AddHours(-1))
                        continue;

                    try
                    {
                        File.Delete(file);
                    }
                    catch
                    {
                    }
                }
            }
            catch
            {
            }
        });
    }

    private void SweepOrphanTexts()
    {
        var notes = Notes.Concat(TrashedNotes).Select(note => note.Document).ToList();
        var texts = notes.Select(note => note.Text.File).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        var versions = notes.SelectMany(note => note.EditHistory ?? []).Select(version => version.Text.File).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        var (textFolder, historyFolder) = (NotesFolder(NoteTextStore.TextFolderName), NotesFolder(NoteTextStore.HistoryFolderName));
        _ = Task.Run(() =>
        {
            NoteTextStore.Sweep(textFolder, texts);
            NoteTextStore.Sweep(historyFolder, versions);
            _searchIndex?.Forget(texts);
        });
    }

    /// <summary>Removes the photo files of a note that is being permanently deleted (trash
    /// purge), so the file-per-photo media folder does not accumulate orphans.</summary>
    private void DeleteNoteMediaFiles(NoteDocument document)
    {
        var mediaDir = NotesMediaPath;
        var shared = Notes.Concat(TrashedNotes).Where(n => n.Document.Id != document.Id)
            .SelectMany(n => n.Document.Images.Concat((n.Document.EditHistory ?? []).SelectMany(h => h.Images ?? [])))
            .Select(i => i.DataFilePath).ToHashSet(StringComparer.OrdinalIgnoreCase);
        shared.UnionWith(Notes.Concat(TrashedNotes).Where(n => n.Document.Id != document.Id).SelectMany(n => ScribDocFiles.All(n.Document)).Select(f => f.DataFilePath));
        foreach (var image in document.Images.Concat((document.EditHistory ?? []).SelectMany(h => h.Images ?? [])))
        {
            if (string.IsNullOrEmpty(image.DataFilePath) || shared.Contains(image.DataFilePath) || NoteMediaStore.IsRetained(mediaDir, image.DataFilePath))
                continue;

            try
            {
                var filePath = NoteMediaStore.Resolve(mediaDir, image.DataFilePath);
                if (File.Exists(filePath))
                    File.Delete(filePath);
            }
            catch
            {
            }
        }
        foreach (var file in ScribDocFiles.All(document))
        {
            if (shared.Contains(file.DataFilePath) || NoteMediaStore.IsRetained(mediaDir, file.DataFilePath)) continue;
            try { if (NoteMediaStore.Resolve(mediaDir, file.DataFilePath) is { } path) File.Delete(path); }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
    }

    public void EnterMassSelect(NoteCardViewModel initialNote)
    {
        _selectionKind = EditorDocumentKind.Note;
        SetNoteSelectedState(initialNote, true, notify: false);
        IsMassSelectMode = true;
        NotifyMassSelectionChanged();
    }

    public void EnterMassSelect(ILibraryItem item)
    {
        _selectionKind = item.Kind;
        LibraryOf(item.Kind)!.Select(item, true);
        IsMassSelectMode = true;
        NotifyMassSelectionChanged();
    }

    public void ExitMassSelect()
    {
        if (!IsMassSelectMode)
            return;

        _massSelectedNoteIds.Clear();
        foreach (var note in _selectedNotes.Values)
            note.IsSelectedInMassSelect = false;
        _selectedNotes.Clear();
        foreach (var library in Libraries) library.ClearSelection();

        IsMassSelectMode = false;
        NotifyMassSelectionChanged();
    }

    public int AddTagsToSelected(string tagsInput)
    {
        if (!IsMassSelectMode || string.IsNullOrWhiteSpace(tagsInput))
            return 0;
        if (SelectedLibrary is not { } library)
            return AddTagsToPages(_massSelectedNoteIds.ToList(), tagsInput);
        return library.TagSelected(tagsInput.Split([',', ';', '|'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList());
    }

    public bool TryMoveNoteToGroup(NoteCardViewModel draggedNote, NoteGroupViewModel targetGroup)
    {
        if (draggedNote.Document.GroupId == targetGroup.GroupId)
            return false;

        var noteId = draggedNote.Document.Id;
        void CommitMove()
        {
            AssignPageGroup(draggedNote.Document, targetGroup.GroupId);
            EnsureGroupMetadata(targetGroup.GroupId);
            draggedNote.NotifyGroupChanged();
            NormalizeGroups();
            RebuildGroups();
            _notesView.Refresh();
            SaveNotes();
        }

        if (TryRequestNoteMove(noteId, () => TakePageStep(CommitMove)))
            return true;

        TakePageStep(CommitMove);
        return true;
    }

    public void RemoveFromGroup(NoteCardViewModel note)
    {
        if (!note.Document.GroupId.HasValue)
            return;

        var noteId = note.Document.Id;
        void CommitMove()
        {
            AssignPageGroup(note.Document, null);
            note.NotifyGroupChanged();
            NormalizeGroups();
            RebuildGroups();
            _notesView.Refresh();
            SaveNotes();
        }

        if (TryRequestNoteMove(noteId, () => TakePageStep(CommitMove)))
            return;

        TakePageStep(CommitMove);
    }

    public bool TryDropToUngrouped(NoteCardViewModel draggedNote)
    {
        if (!draggedNote.Document.GroupId.HasValue)
            return false;

        RemoveFromGroup(draggedNote);
        return true;
    }

    public bool RenameGroup(NoteGroupViewModel group, string newName)
    {
        var trimmed = (newName ?? string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(trimmed))
            return false;

        var metadata = EnsureGroupMetadata(group.GroupId);
        if (string.Equals(metadata.Name, trimmed, StringComparison.Ordinal))
            return false;

        metadata.Name = trimmed;
        metadata.NameVersion = DashboardGroupNaming.Version;
        group.Name = trimmed;
        SaveNotes();
        return true;
    }

    public bool SetGroupBackgroundColor(NoteGroupViewModel group, string backgroundColor)
    {
        if (string.IsNullOrWhiteSpace(backgroundColor))
            return false;

        var metadata = EnsureGroupMetadata(group.GroupId);
        if (string.Equals(metadata.BackgroundColor, backgroundColor, StringComparison.OrdinalIgnoreCase))
            return false;

        metadata.BackgroundColor = backgroundColor;
        group.SetBackground(backgroundColor);
        SaveNotes();
        return true;
    }

    public void DisbandGroup(NoteGroupViewModel group, bool deleteNotes)
    {
        var notesInGroup = Notes.Where(n => n.Document.GroupId == group.GroupId).ToList();
        if (!deleteNotes)
        {
            TakePageStep(() =>
            {
                foreach (var note in notesInGroup)
                {
                    note.Document.GroupId = null;
                    note.NotifyGroupChanged();
                }
                Remove();
            });
            return;
        }

        var ids = notesInGroup.Select(n => n.Document.Id).ToHashSet();
        var before = CapturePages();
        if (!TrashPageBranches(ids)) return;
        Remove();
        RecordPageTrash(before, ids);

        void Remove()
        {
            _groupMetadata.Remove(group.GroupId);
            NormalizeGroups();
            RebuildGroups();
            SaveNotes();
        }
    }

    private bool _isSidebarExpanded = false;

    public bool IsSidebarExpanded => _isSidebarExpanded;

    public double SidebarWidth
    {
        get => _isSidebarExpanded ? 232 : 64;
    }

    public ICommand ToggleSidebarCommand { get; }

    private void ToggleSidebar()
    {
        _isSidebarExpanded = !_isSidebarExpanded;
        OnPropertyChanged(nameof(SidebarWidth));
        OnPropertyChanged(nameof(IsSidebarExpanded));
    }

    public ObservableCollection<NoteCardViewModel> RecentNotes { get; } = new();

    private static List<NoteCardViewModel> ComputeRecentNotes(List<NoteCardViewModel> notes, HashSet<string> selectedTags, int limit)
    {
        return notes
            .Where(note => MatchesSelectedTags(note, selectedTags))
            .OrderByDescending(n => n.Document.LastModified)
            .Take(limit)
            .ToList();
    }

    public void RefreshRecentNotes()
    {
        var recent = Notes
            .Where(MatchesSearch)
            .OrderByDescending(n => n.Document.LastModified)
            .Take(_recentItemsLimit)
            .ToList();
        RecentNotes.Clear();
        foreach (var note in recent)
            RecentNotes.Add(note);

        Scriblucent.Services.StartupProbe.MarkOnce("recentStrip");
    }

    public void RefreshRecentItemsFromSettings()
    {
        var limit = AppSettings.NormalizeRecentItemsLimit(AppSettingsService.Load().RecentItemsLimit);
        if (_recentItemsLimit == limit)
            return;

        _recentItemsLimit = limit;
        RefreshRecentNotes();
        foreach (var library in Libraries) library.RefreshRecent();
    }

    
   
    private bool FilterUngroupedNotes(object? obj)
    {
        if (obj is not NoteCardViewModel note)
            return false;

        if (note.Document.GroupId.HasValue)
            return false;

        return ShowsOnDashboard(note);
    }

    /// <summary>Whether a note has a card on the dashboard. As Notion's workspace (and its gallery
    /// views) lists only top-level pages, a subpage lives inside its parent and in the pages
    /// panel, not beside it; a search or tag filter shows every match, at any depth.</summary>
    private bool ShowsOnDashboard(NoteCardViewModel note)
        => MatchesSearch(note) && (note.Document.ParentNoteId is null || _selectedTags.Count > 0 || !string.IsNullOrWhiteSpace(SearchQuery));

    /// <summary><see cref="ShowsOnDashboard(NoteCardViewModel)"/> for the off-thread rebuild,
    /// which runs only without a text search.</summary>
    private static bool ShowsOnDashboard(NoteCardViewModel note, HashSet<string> selectedTags)
        => MatchesSelectedTags(note, selectedTags) && (note.Document.ParentNoteId is null || selectedTags.Count > 0);

    /// <summary>Tag-only subset of <see cref="MatchesSearch"/> - never touches
    /// <see cref="NoteCardViewModel.Content"/>, which lazily builds a WPF FlowDocument and is
    /// therefore not safe to call off the UI thread. Equivalent to MatchesSearch whenever
    /// SearchQuery is empty.</summary>
    private static bool MatchesSelectedTags(NoteCardViewModel note, HashSet<string> selectedTags)
    {
        if (selectedTags.Count == 0)
            return true;

        var noteTags = note.Document.Tags
            .Where(tag => !string.IsNullOrWhiteSpace(tag))
            .Select(tag => tag.Trim())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        return selectedTags.All(noteTags.Contains);
    }

    private bool MatchesSearch(NoteCardViewModel note)
    {
        if (_selectedTags.Count > 0)
        {
            var noteTags = note.Document.Tags
                .Where(tag => !string.IsNullOrWhiteSpace(tag))
                .Select(tag => tag.Trim())
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            if (!_selectedTags.All(noteTags.Contains))
                return false;
        }

        if (string.IsNullOrWhiteSpace(SearchQuery))
            return true;

        var tokens = GetSearchTokens();
        if (tokens.Length == 0)
            return true;

        // Tokens never contain spaces, so matching the parts separately is identical to matching
        // them space-joined, without building a combined string per note on every filter pass.
        if (!note.TryGetSearchHaystack(out var haystack))
        {
            haystack = BuildSearchHaystack(note);
            note.SetSearchHaystack(haystack);
        }
        // The note's text, as the index found it for this query.
        var text = _textMatchesQuery == SearchQuery ? note.Document.Text.File : null;

        var groupName = GetNoteGroupName(note) ?? string.Empty;
        var groupState = (note.Document.GroupId.HasValue
            ? LocalizationService.GetString("Groups")
            : LocalizationService.GetString("UngroupedNotes")) ?? string.Empty;

        foreach (var token in tokens)
        {
            if (!haystack.Contains(token, StringComparison.OrdinalIgnoreCase)
                && !groupName.Contains(token, StringComparison.OrdinalIgnoreCase)
                && !groupState.Contains(token, StringComparison.OrdinalIgnoreCase)
                && !(text is not null && _textMatches!.TryGetValue(token, out var texts) && texts.Contains(text)))
                return false;
        }

        return true;
    }

    private string? _searchTokensQuery;
    private string[] _searchTokens = [];

    // Split once per query instead of once per note.
    private string[] GetSearchTokens()
    {
        var query = SearchQuery;
        if (!string.Equals(query, _searchTokensQuery, StringComparison.Ordinal))
        {
            _searchTokens = query
                .Split([' ', ',', ';', '|'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            _searchTokensQuery = query;
        }

        return _searchTokens;
    }

    private string BuildSearchHaystack(NoteCardViewModel note)
    {
        var lastModified = note.Document.LastModified.ToString("yyyy-MM-dd HH:mm dd MMM yyyy", CultureInfo.CurrentCulture);
        var createdAt = note.Document.CreatedAt.ToLocalTime().ToString("yyyy-MM-dd HH:mm dd MMM yyyy", CultureInfo.CurrentCulture);
        var scheduleSearchText = BuildScheduleSearchText(note.Document);

        return string.Join(' ',
            note.Title,
            note.TagsSearchText,
            note.Document.FontFamily,
            note.Document.FontSize.ToString(CultureInfo.InvariantCulture),
            lastModified,
            createdAt,
            scheduleSearchText);
    }

    private static string BuildScheduleSearchText(NoteDocument document)
    {
        var schedules = GetEffectiveSchedules(document);
        if (schedules.Count == 0)
            return string.Empty;

        return string.Join(' ', schedules.Select(entry =>
            $"{entry.ScheduledAt:yyyy-MM-dd HH:mm dd MMM yyyy} {entry.Note}"));
    }

    private string GetNoteGroupName(NoteCardViewModel note)
    {
        if (!note.Document.GroupId.HasValue)
            return LocalizationService.GetString("UngroupedNotes");

        if (_groupMetadata.TryGetValue(note.Document.GroupId.Value, out var metadata)
            && !string.IsNullOrWhiteSpace(metadata.Name))
        {
            return metadata.Name;
        }

        return EnsureGroupMetadata(note.Document.GroupId.Value).Name;
    }

    private void RefreshAvailableTags() => ShowTags(TagFilterItemViewModel.Sorted(Notes.Select(note => note.Document.Tags)));

    private void ShowTags(IReadOnlyList<string> tags)
    {
        TagFilterItemViewModel.Refresh(TagFilters, tags, _selectedTags, SetTagFilterSelected);
        NotifyTagFilterPropertiesChanged();
        CommandManager.InvalidateRequerySuggested();
    }

    private void NotifyTagFilterPropertiesChanged()
    {
        OnPropertyChanged(nameof(HasTagFilters));
        OnPropertyChanged(nameof(ActiveHasTagFilters));
        OnPropertyChanged(nameof(HasActiveTagFilters));
        OnPropertyChanged(nameof(TagFilterButtonText));
        OnPropertyChanged(nameof(ActiveHasActiveTagFilters));
        OnPropertyChanged(nameof(ActiveTagFilterButtonText));
    }

    private void ClearActiveTagFilters()
    {
        if (ActiveLibrary is { } library) library.ClearTagFilters(); else ClearTagFilters();
    }

    private void ClearTagFilters()
    {
        if (_selectedTags.Count == 0)
            return;

        _selectedTags.Clear();
        foreach (var tag in TagFilters)
            tag.IsSelected = false;

        OnPropertyChanged(nameof(HasActiveTagFilters));
        OnPropertyChanged(nameof(TagFilterButtonText));
        OnPropertyChanged(nameof(ActiveTagFilterButtonText));
        CommandManager.InvalidateRequerySuggested();
        ApplyFilters();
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
        NotifyNotesDashboardPresentationChanged();
        foreach (var library in Libraries) library.NotifyPresentationChanged();
        CommandManager.InvalidateRequerySuggested();
    }

    private void ApplyFilters(bool rebuildGroups = true)
    {
        // A new query waits for the words found inside the notes, so the lists change once.
        if (FindInTexts())
            return;
        InvalidateUngroupedVisibleCount();
        _notesView.Refresh();
        if (rebuildGroups)
            RebuildGroups();
        RefreshRecentNotes();
        RefreshCalendarScheduledNotes();
        _dashboardSelectionScope?.RefreshItems();
    }

    /// <summary>Asks the search index which texts hold the query's words, unless it has answered for
    /// this query; true while the answer is awaited. The filter runs again with the answer.</summary>
    private bool FindInTexts()
    {
        var query = SearchQuery;
        if (_searchIndex is null || string.IsNullOrWhiteSpace(query) || query == _textMatchesQuery)
            return false;
        if (_textsFinding)
            return true;
        _textsFinding = true;
        _searchIndex.Find(GetSearchTokens()).ContinueWith(found =>
        {
            _textsFinding = false;
            if (query != SearchQuery)
            {
                ApplyFilters();
                return;
            }
            if (!found.IsCompletedSuccessfully)
                CrashLog.Append("NoteSearchFind", found.Exception!);
            // Unanswered, titles, tags and dates still match.
            (_textMatches, _textMatchesQuery) = (found.IsCompletedSuccessfully ? found.Result : [], query);
            ApplyFilters();
        }, TaskScheduler.FromCurrentSynchronizationContext());
        return true;
    }

    /// <summary>Indexes the texts that have their files, then asks again for a search under way.</summary>
    private void IndexNoteTexts()
    {
        var texts = Notes.Concat(TrashedNotes).Select(note => note.Document).Where(note => note.Text.File is not null)
            .DistinctBy(note => note.Text.File, StringComparer.OrdinalIgnoreCase)
            .Select(note => (note.Text.File!, note.Text.Folder, note.ContentFormat)).ToList();
        _searchIndex ??= new NoteSearchIndex(NotesFolder(NoteSearchIndex.FileName));
        _searchIndex.Add(texts).ContinueWith(added =>
        {
            // A search typed before the index was ready is answered now too.
            if (!added.IsCompletedSuccessfully || string.IsNullOrWhiteSpace(SearchQuery) || !added.Result && _textMatchesQuery == SearchQuery)
                return;
            var shown = Notes.Select(ShowsOnDashboard).ToList();
            _textMatchesQuery = null;
            _searchIndex.Find(GetSearchTokens()).ContinueWith(found =>
            {
                if (!found.IsCompletedSuccessfully || _textsFinding || _textMatchesQuery is not null) return;
                (_textMatches, _textMatchesQuery) = (found.Result, SearchQuery);
                if (Notes.Select(ShowsOnDashboard).Where((shows, i) => i >= shown.Count || shows != shown[i]).Any())
                    ApplyFilters();
            }, TaskScheduler.FromCurrentSynchronizationContext());
        }, TaskScheduler.FromCurrentSynchronizationContext());
    }

    private void SelectAllVisibleMassItems()
    {
        if (IsMassSelectMode) DashboardSelection.SelectAll();
    }

    private void DeleteSelectedMassItems()
    {
        if (SelectedLibrary is { } library) library.DeleteSelected(); else DeleteSelectedNotesBatch();
        NotifyMassSelectionChanged();
    }

    private void DeleteSelectedNotesBatch()
    {
        var tree = PageHierarchy();
        var expandedIds = GetMassSelectedNotes().SelectMany(n => tree.Branch(n.Document.Id)).Select(n => n.Id).ToHashSet();
        if (expandedIds.Count > GetMassSelectedNotes().Count)
        { if (ConfirmPageTrash(expandedIds.Count)) TrashPages(expandedIds); return; }
        if (EditorRemovalGuard?.Invoke(GetMassSelectedNotes().Select(item => new EditorDocumentKey(EditorDocumentKind.Note, item.Document.Id)).ToArray()) == false) return;
        var traceDelete = _massSelectedNoteIds.Count >= 1_000 && ScrollPerfDiag.Enabled;
        var stageStartedAt = traceDelete ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
        void TraceStage(string stage)
        {
            if (!traceDelete)
                return;

            var now = System.Diagnostics.Stopwatch.GetTimestamp();
            ScrollPerfDiag.Log($"massDeleteStage\tstage={stage}\tselected={_massSelectedNoteIds.Count}\tnotes={Notes.Count}\ttrash={TrashedNotes.Count}\tdeltaMs={System.Diagnostics.Stopwatch.GetElapsedTime(stageStartedAt, now).TotalMilliseconds:F1}");
            stageStartedAt = now;
        }

        var notes = GetMassSelectedNotes();
        if (notes.Count == 0)
            return;
        TraceStage("gather");

        foreach (var note in notes)
        {
            _massSelectedNoteIds.Remove(note.Document.Id);
            _selectedNotes.Remove(note.Document.Id);
            note.IsSelectedInMassSelect = false;
        }
        TraceStage("clearSelection");

        PageLayout? before = null;
        void Commit() { before = CapturePages(); CommitRemoveNotesBatch(notes); }
        void React() { ApplyNotesDeleteReaction(); if (before is not null) RecordPageTrash(before, notes.Select(note => note.Document.Id).ToHashSet()); }
        if (MotionHost is not null && notes.Count <= MassDeleteAnimatedMax)
        {
            PageHistory.Await();
            MotionHost.RequestDeleteBatch(DashboardMotionScope.Notes, notes.Select(note => note.Document.Id).ToList(), Commit, React);
            return;
        }

        // A large removal has no useful per-card motion to capture, and capturing its layout
        // adds another synchronous pass before the collection can change.
        var animateLayout = notes.Count <= 256;
        if (animateLayout)
            MotionHost?.PrepareMutation(DashboardMotionScope.Notes);
        Commit();
        TraceStage("commit");
        React();
        TraceStage("reaction");
        if (animateLayout)
            MotionHost?.CompleteMutation(DashboardMotionScope.Notes);
    }

    private void CommitRemoveNotesBatch(IReadOnlyList<NoteCardViewModel> notes)
    {
        _notesBatchAddInProgress = true;
        try
        {
            Notes.RemoveMany(notes);
        }
        finally
        {
            _notesBatchAddInProgress = false;
        }

        var deletedAt = DateTime.UtcNow;
        foreach (var note in notes)
        {
            note.Document.IsDeleted = true;
            note.Document.DeletedAt = deletedAt;
        }

        if (notes.Count >= 128 && TrashedNotes is BulkObservableCollection<NoteCardViewModel> bulkTrash)
            bulkTrash.AddRange(notes);
        else
        {
            foreach (var note in notes)
                TrashedNotes.Add(note);
        }

        // The Trash panel repopulates on opening. Building and sorting a million wrappers here,
        // while that panel is closed, needlessly blocks the dashboard's delete click.
        NotifyTrashChanged(refreshItems: notes.Count < 10_000);
    }

    private void RemoveSelectedFromGroups()
    {
        if (!CanUngroupSelectedNotes()) return;
        if (SelectedLibrary is { } library) library.UngroupSelected();
        else TakePageStep(() => MoveNotes(GetMassSelectedNotes(), null));
    }

    private void MoveNotes(IEnumerable<NoteCardViewModel> notes, Guid? group)
    {
        if (group is Guid id) EnsureGroupMetadata(id);
        foreach (var note in notes)
        {
            AssignPageGroup(note.Document, group);
            note.Document.LastModified = DateTime.Now;
            note.NotifyContentChanged();
        }
        NormalizeGroups();
        RebuildGroups();
        SaveNotes();
        RefreshAvailableTags();
        ApplyFilters();
        NotifyNotesChanged();
    }

    private void GroupSelectedNotes()
    {
        if (SelectedLibrary is { } library) { library.GroupSelected(); return; }
        var selected = GetMassSelectedNotes();
        if (selected.Count < 2) return;
        var into = selected.FirstOrDefault(note => note.Document.GroupId.HasValue)?.Document.GroupId ?? Guid.NewGuid();
        var moving = selected.Where(note => note.Document.GroupId != into).ToList();
        if (moving.Count == 0) return;
        void Commit() => TakePageStep(() => MoveNotes(moving.Where(note => note.Document.GroupId != into), into));
        if (MotionHost is null) { Commit(); return; }
        // GroupSlide Loaded enter is the single pop; do not ScheduleGroupCardEnter again.
        PageHistory.Await();
        MotionHost.RequestItemMoveBatch(DashboardMotionScope.Notes, [.. moving.Select(note => note.Document.Id)], Commit);
    }

    private void PinSelectedNotes() => SetSelectedPinned(true);

    private void UnpinSelectedNotes() => SetSelectedPinned(false);
    private void SetSelectedPinned(bool pinned)
    {
        if (SelectedLibrary is { } library) library.PinSelected(pinned); else SetFavorites(_massSelectedNoteIds.ToList(), pinned);
    }

    private void DuplicateSelectedNotes()
    {
        if (SelectedLibrary is { } library) library.DuplicateSelected(); else DuplicatePages(GetMassSelectedNotes().Select(n => n.Document.Id).ToList());
    }

    private void CompleteNotesBatchAdd(IReadOnlyList<Guid> addedIds, bool useBulkUpdate)
    {
        RebuildGroups(bulkNoteUpdate: useBulkUpdate);

        void AfterMotion()
        {
            // RebuildGroups() above already ran synchronously so containers exist for the enter
            // animation. Nothing about Notes/grouping changes between then and here, so rebuilding
            // again would just swap in fresh NoteGroupViewModel/host instances mid-flight, out from
            // under whatever DashboardVirtualizationHost state has already settled for the previous
            // instances - leaving stale cached extent/slice state and rendering as blank gaps.
            // Add/AddRange already updated the sorted and filtered WPF view. Refreshing it here
            // would sort and filter the entire, now larger library a second time.
            RefreshRecentNotes();
            _ungroupedVisibleCount = _notesView is CollectionView view
                ? view.Count
                : _notesView.Cast<object>().Count();
            NotifyNotesChanged();
            RefreshActivityStats();
            // Adding unselected copies cannot invalidate any selected IDs. Copies also do not
            // inherit schedules, so the calendar data remains unchanged.
        }

        if (MotionHost is null || addedIds.Count == 0)
            AfterMotion();
        else
            MotionHost.CompleteBatchAdd(DashboardMotionScope.Notes, addedIds, AfterMotion);
    }

    private bool CanUngroupSelectedNotes()
    {
        if (!IsMassSelectMode || ActiveMassSelectedCount == 0)
            return false;

        foreach (var (groupId, _) in EnumerateSelectedGroupableStates())
        {
            if (!groupId.HasValue)
                return false;
        }

        return true;
    }

    private bool CanGroupSelectedNotes()
    {
        if (!IsMassSelectMode || ActiveMassSelectedCount < 2)
            return false;

        Guid? firstGroupId = null;
        var hasFirst = false;
        foreach (var (groupId, _) in EnumerateSelectedGroupableStates())
        {
            if (!hasFirst)
            {
                firstGroupId = groupId;
                hasFirst = true;
                if (!groupId.HasValue)
                    return true;
            }
            else if (groupId != firstGroupId)
            {
                return true;
            }
        }

        return false;
    }

    private bool CanPinSelectedNotes()
    {
        if (!IsMassSelectMode || ActiveMassSelectedCount == 0)
            return false;

        foreach (var (_, isPinned) in EnumerateSelectedGroupableStates())
        {
            if (!isPinned)
                return true;
        }

        return false;
    }

    private bool CanUnpinSelectedNotes()
    {
        if (!IsMassSelectMode || ActiveMassSelectedCount == 0)
            return false;

        foreach (var (_, isPinned) in EnumerateSelectedGroupableStates())
        {
            if (isPinned)
                return true;
        }

        return false;
    }

    // CommandManager can reevaluate all mass-action buttons on every mouse or focus change.
    // The editable adapter path allocates an adapter and several delegates per selected item;
    // these read-only checks need only two value fields and can stop as soon as they know.
    private IEnumerable<(Guid? GroupId, bool IsPinned)> EnumerateSelectedGroupableStates() => SelectedLibrary is { } library
        ? library.Selected.Select(item => (item.Document.GroupId, item.IsPinned))
        : _selectedNotes.Values.Select(note => (note.Document.GroupId, note.Document.IsPinned));

    private bool CanDuplicateSelectedNotes()
    {
        return IsMassSelectMode && ActiveMassSelectedCount > 0;
    }

    private List<NoteCardViewModel> GetMassSelectedNotes()
    {
        if (_massSelectedNoteIds.Count == 0)
            return new List<NoteCardViewModel>();

        return Notes
            .Where(note => _massSelectedNoteIds.Contains(note.Document.Id))
            .ToList();
    }

    private void SetNoteSelectedState(NoteCardViewModel note, bool isSelected, bool notify = true)
    {
        if (isSelected)
        {
            if (_massSelectedNoteIds.Add(note.Document.Id))
                note.IsSelectedInMassSelect = true;
            _selectedNotes[note.Document.Id] = note;
        }
        else
        {
            if (_massSelectedNoteIds.Remove(note.Document.Id))
                note.IsSelectedInMassSelect = false;
            _selectedNotes.Remove(note.Document.Id);
        }

        if (notify)
            NotifyMassSelectionChanged();
    }

    private void EnsureMassSelectionConsistency()
    {
        _dashboardSelectionScope?.RefreshItems();
        _selectedNotes.Clear();
        if (_massSelectedNoteIds.Count > 0)
        {
            var existingIds = Notes.Select(note => note.Document.Id).ToHashSet();
            _massSelectedNoteIds.RemoveWhere(id => !existingIds.Contains(id));
            foreach (var note in Notes)
            {
                var selected = _massSelectedNoteIds.Contains(note.Document.Id);
                note.IsSelectedInMassSelect = selected;
                if (selected)
                    _selectedNotes[note.Document.Id] = note;
            }
        }

        foreach (var library in Libraries) library.CheckSelection();
        NotifyMassSelectionChanged();
    }

    private void NotifyMassSelectionChanged()
    {
        _dashboardSelectionScope?.Notify();
        OnPropertyChanged(nameof(SelectedNotesCount));
        OnPropertyChanged(nameof(ActiveMassSelectedCount));
        OnPropertyChanged(nameof(MassSelectSelectionText));
        CommandManager.InvalidateRequerySuggested();
    }

    private void SetSortOptionSelected(string key, bool isSelected)
    {
        if (isSelected) SelectedSortOptionKey = key;
    }

    private void RefreshSortOptions()
    {
        SortOptions.Clear();
        foreach (var (key, name) in All)
            SortOptions.Add(new NoteSortOptionItemViewModel(key, LocalizationService.GetString(name), key == _selectedSortOptionKey, SetSortOptionSelected));
    }

    private void UpdateSortOptionSelection()
    {
        foreach (var option in SortOptions)
            option.IsSelected = string.Equals(option.Key, _selectedSortOptionKey, StringComparison.Ordinal);
    }

    private void ApplySortToUngroupedView()
    {
        if (_notesView is ListCollectionView listView)
        {
            // Sorting through property paths reflects over every card on each comparison.
            // A direct comparer keeps bulk Reset/duplicate costs manageable for large libraries.
            listView.CustomSort = _selectedSortOptionKey == SortManual
                ? new ManualNoteComparer(_noteManualOrder) : new NoteCardSortComparer(_selectedSortOptionKey);
            return;
        }

        _notesView.SortDescriptions.Clear();

        // Always sort pinned notes first
        _notesView.SortDescriptions.Add(new SortDescription("Document.IsPinned", ListSortDirection.Descending));

        switch (_selectedSortOptionKey)
        {
            case SortLastModifiedAsc:
                _notesView.SortDescriptions.Add(new SortDescription("Document.LastModified", ListSortDirection.Ascending));
                _notesView.SortDescriptions.Add(new SortDescription("Document.Title", ListSortDirection.Ascending));
                break;
            case SortCreatedAtDesc:
                _notesView.SortDescriptions.Add(new SortDescription("Document.CreatedAt", ListSortDirection.Descending));
                _notesView.SortDescriptions.Add(new SortDescription("Document.LastModified", ListSortDirection.Descending));
                break;
            case SortCreatedAtAsc:
                _notesView.SortDescriptions.Add(new SortDescription("Document.CreatedAt", ListSortDirection.Ascending));
                _notesView.SortDescriptions.Add(new SortDescription("Document.LastModified", ListSortDirection.Descending));
                break;
            case SortTitleAsc:
                _notesView.SortDescriptions.Add(new SortDescription("Document.Title", ListSortDirection.Ascending));
                _notesView.SortDescriptions.Add(new SortDescription("Document.LastModified", ListSortDirection.Descending));
                break;
            case SortTitleDesc:
                _notesView.SortDescriptions.Add(new SortDescription("Document.Title", ListSortDirection.Descending));
                _notesView.SortDescriptions.Add(new SortDescription("Document.LastModified", ListSortDirection.Descending));
                break;
            default:
                _notesView.SortDescriptions.Add(new SortDescription("Document.LastModified", ListSortDirection.Descending));
                _notesView.SortDescriptions.Add(new SortDescription("Document.CreatedAt", ListSortDirection.Descending));
                break;
        }
    }

    internal sealed class NoteCardSortComparer(string sortOptionKey) : IComparer
    {
        public int Compare(object? x, object? y)
        {
            var left = ((NoteCardViewModel)x!).Document;
            var right = ((NoteCardViewModel)y!).Document;
            var pinned = right.IsPinned.CompareTo(left.IsPinned);
            if (pinned != 0)
                return pinned;

            int primary;
            int secondary;
            switch (sortOptionKey)
            {
                case SortLastModifiedAsc:
                    primary = left.LastModified.CompareTo(right.LastModified);
                    secondary = Comparer.Default.Compare(left.Title, right.Title);
                    break;
                case SortCreatedAtDesc:
                    primary = right.CreatedAt.CompareTo(left.CreatedAt);
                    secondary = right.LastModified.CompareTo(left.LastModified);
                    break;
                case SortCreatedAtAsc:
                    primary = left.CreatedAt.CompareTo(right.CreatedAt);
                    secondary = right.LastModified.CompareTo(left.LastModified);
                    break;
                case SortTitleAsc:
                    primary = Comparer.Default.Compare(left.Title, right.Title);
                    secondary = right.LastModified.CompareTo(left.LastModified);
                    break;
                case SortTitleDesc:
                    primary = Comparer.Default.Compare(right.Title, left.Title);
                    secondary = right.LastModified.CompareTo(left.LastModified);
                    break;
                default:
                    primary = right.LastModified.CompareTo(left.LastModified);
                    secondary = right.CreatedAt.CompareTo(left.CreatedAt);
                    break;
            }

            return primary != 0 ? primary : secondary;
        }
    }

    private void ReorderNotesForPinSort()
    {
        var ordered = SortNotes(Notes);
        DashboardMotionEngine.BeginPinReorder();
        _notesPinReorderInProgress = true;
        try
        {
            Notes.ArrangeAs(ordered);
        }
        finally
        {
            _notesPinReorderInProgress = false;
            DashboardMotionEngine.EndPinReorder();
        }
    }

    private static List<NoteCardViewModel> SortNotesBy(IEnumerable<NoteCardViewModel> notes, string sortOptionKey, IReadOnlyDictionary<Guid, int>? manual = null)
    {
        return sortOptionKey switch
        {
            SortManual => notes.OrderByDescending(n => n.Document.IsPinned).ThenBy(n => manual?.GetValueOrDefault(n.Document.Id, -1) ?? -1).ToList(),
            SortLastModifiedAsc => notes
                .OrderByDescending(n => n.Document.IsPinned)
                .ThenBy(n => n.Document.LastModified)
                .ThenBy(n => n.Document.Title, StringComparer.CurrentCultureIgnoreCase)
                .ToList(),
            SortCreatedAtDesc => notes
                .OrderByDescending(n => n.Document.IsPinned)
                .ThenByDescending(n => n.Document.CreatedAt)
                .ThenByDescending(n => n.Document.LastModified)
                .ToList(),
            SortCreatedAtAsc => notes
                .OrderByDescending(n => n.Document.IsPinned)
                .ThenBy(n => n.Document.CreatedAt)
                .ThenByDescending(n => n.Document.LastModified)
                .ToList(),
            SortTitleAsc => notes
                .OrderByDescending(n => n.Document.IsPinned)
                .ThenBy(n => n.Document.Title, StringComparer.CurrentCultureIgnoreCase)
                .ThenByDescending(n => n.Document.LastModified)
                .ToList(),
            SortTitleDesc => notes
                .OrderByDescending(n => n.Document.IsPinned)
                .ThenByDescending(n => n.Document.Title, StringComparer.CurrentCultureIgnoreCase)
                .ThenByDescending(n => n.Document.LastModified)
                .ToList(),
            _ => notes
                .OrderByDescending(n => n.Document.IsPinned)
                .ThenByDescending(n => n.Document.LastModified)
                .ThenByDescending(n => n.Document.CreatedAt)
                .ToList()
        };
    }

    private List<NoteCardViewModel> SortNotes(IEnumerable<NoteCardViewModel> notes)
        => SortNotesBy(notes, _selectedSortOptionKey, _noteManualOrder.Positions);

    public void RefreshTagFiltersAfterNoteEdit()
    {
        // Compute dashboard tags, groups, recents, and calendar projections off-thread.
        // Active text searches stay on the UI thread because NoteCardViewModel.Content
        // lazily creates a WPF FlowDocument (see WarmContentPreview).
        if (!string.IsNullOrWhiteSpace(SearchQuery))
        {
            RefreshAvailableTags();
            ApplyFilters();
            return;
        }

        if (_dashboardRefreshInFlight)
        {
            _dashboardRefreshPending = true;
            return;
        }

        _dashboardRefreshInFlight = true;

        var notesSnapshot = Notes.ToList();
        var selectedTagsSnapshot = new HashSet<string>(_selectedTags, StringComparer.OrdinalIgnoreCase);
        var metadataSnapshot = _groupMetadata.ToDictionary(
            kvp => kvp.Key,
            kvp => new NoteGroupData
            {
                GroupId = kvp.Value.GroupId,
                Name = kvp.Value.Name,
                NameVersion = kvp.Value.NameVersion,
                BackgroundColor = kvp.Value.BackgroundColor,
                SortOrder = kvp.Value.SortOrder
            });
        var sortOptionKey = _selectedSortOptionKey;
        var manualSnapshot = new Dictionary<Guid, int>(_noteManualOrder.Positions);
        var orderRevision = _manualOrderRevision;
        var recentLimit = _recentItemsLimit;
        var uiScheduler = TaskScheduler.FromCurrentSynchronizationContext();

        Task.Run(() =>
        {
            var noteTags = TagFilterItemViewModel.Sorted(notesSnapshot.Select(note => note.Document.Tags));
            var groups = ComputeNoteGroups(notesSnapshot, selectedTagsSnapshot, sortOptionKey, metadataSnapshot, manualSnapshot);
            var recentNotes = ComputeRecentNotes(notesSnapshot, selectedTagsSnapshot, recentLimit);

            return new DashboardRefreshResult(noteTags, groups, metadataSnapshot, recentNotes);
        }).ContinueWith(task =>
        {
            _dashboardRefreshInFlight = false;

            if (task.IsCompletedSuccessfully && orderRevision == _manualOrderRevision && sortOptionKey == _selectedSortOptionKey)
                ApplyDashboardRefreshResult(task.Result);

            if (_dashboardRefreshPending)
            {
                _dashboardRefreshPending = false;
                RefreshTagFiltersAfterNoteEdit();
            }
        }, uiScheduler);
    }

    public void SetNoteSchedules(NoteCardViewModel note, IEnumerable<NoteScheduleEntry>? schedules)
    {
        if (note is null)
            return;

        var normalized = ScheduleEntries.Normalize(schedules);
        var current = GetEffectiveSchedules(note.Document);
        if (ScheduleEntries.Same(current, normalized))
            return;

        var hadSchedule = note.HasSchedule;
        var willHaveSchedule = normalized.Count > 0;

        note.Document.Schedules = normalized;
        SyncLegacyScheduleFields(note.Document);
        note.Document.LastModified = DateTime.Now;

        if (hadSchedule == willHaveSchedule)
        {
            note.NotifyContentChanged();
            ApplyNoteScheduleUpdate();
            SaveNotes();
            return;
        }

        CommitDashboardScheduleToggle(
            DashboardMotionScope.Notes,
            note,
            willHaveSchedule,
            note.NotifyContentChanged,
            ApplyNoteScheduleUpdate,
            SaveNotes);
    }

    private void ApplyNoteScheduleUpdate()
    {
        InvalidateUngroupedVisibleCount();
        if (!string.IsNullOrWhiteSpace(SearchQuery))
            _notesView.Refresh();

        RefreshRecentNotes();
        RefreshCalendarScheduledNotes();
    }

    private void RefreshCalendarScheduledNotes()
    {
        var items = new List<CalendarScheduledItemViewModel>();
        foreach (var note in Notes.Where(note => !note.Document.IsDeleted && HasNoteSchedule(note.Document)))
            foreach (var entry in GetEffectiveSchedules(note.Document))
                items.Add(new() { ItemType = EditorDocumentKind.Note, Note = note, Title = note.Title, SourceEntry = entry, ScheduledAt = entry.ScheduledAt, ScheduleNote = entry.Note ?? string.Empty });
        foreach (var item in Libraries.SelectMany(library => library.Items).Where(item => !item.Document.IsDeleted))
            foreach (var entry in item.Document.Schedules ?? [])
                items.Add(new() { ItemType = item.Kind, Item = item, Title = item.Title, SourceEntry = entry, ScheduledAt = entry.ScheduledAt, ScheduleNote = entry.Note ?? string.Empty });
        items.Sort((left, right) =>
        {
            var time = left.ScheduledAt.CompareTo(right.ScheduledAt);
            return time != 0 ? time : StringComparer.CurrentCultureIgnoreCase.Compare(left.Title, right.Title);
        });
        CalendarPlanner.ReplaceIndex(items);
    }

    private static bool HasNoteSchedule(NoteDocument document)
        => document.Schedules is { Count: > 0 } || document.ScheduledAt.HasValue;

    private static IReadOnlyList<NoteScheduleEntry> GetEffectiveSchedules(NoteDocument document)
    {
        EnsureDocumentSchedules(document);
        return document.Schedules;
    }

    private static void EnsureDocumentSchedules(NoteDocument document)
    {
        document.Schedules ??= new List<NoteScheduleEntry>();

        if (document.Schedules.Count == 0 && document.ScheduledAt.HasValue)
        {
            document.Schedules.Add(new NoteScheduleEntry
            {
                ScheduledAt = document.ScheduledAt.Value,
                Note = document.ScheduleNote ?? string.Empty
            });
        }

        if (document.Schedules.Count > 0)
        {
            var normalized = ScheduleEntries.Normalize(document.Schedules);
            if (!ScheduleEntries.Same(document.Schedules, normalized))
                document.Schedules = normalized;
        }

        SyncLegacyScheduleFields(document);
    }

    private static void SyncLegacyScheduleFields(NoteDocument document)
    {
        if (document.Schedules is null || document.Schedules.Count == 0)
        {
            document.ScheduledAt = null;
            document.ScheduleNote = string.Empty;
            return;
        }

        var primary = document.Schedules[0];
        document.ScheduledAt = primary.ScheduledAt;
        document.ScheduleNote = primary.Note ?? string.Empty;
    }

    private void NormalizeGroups()
    {
        var grouped = Notes
            .Where(n => n.Document.GroupId.HasValue)
            .GroupBy(n => n.Document.GroupId!.Value)
            .ToList();

        foreach (var group in grouped)
        {
            if (group.Count() >= 2)
                continue;

            foreach (var note in group)
            {
                note.Document.GroupId = null;
                note.NotifyGroupChanged();
            }

            _groupMetadata.Remove(group.Key);
        }
    }

    private sealed record NoteGroupPlan(Guid GroupId, string Name, string BackgroundColor, List<NoteCardViewModel> Notes);

    /// <summary>Background-safe mirror of <see cref="RebuildGroups"/>: same grouping/sort/filter
    /// logic, but returns plain plan records instead of constructing NoteGroupViewModel/Brush
    /// instances (not provably thread-safe - see GroupBrushFactory's Application.Current.Resources
    /// fallback) and mutates a private metadata clone instead of the live _groupMetadata
    /// dictionary (which EnsureGroupMetadata both reads and writes).</summary>
    private static List<NoteGroupPlan> ComputeNoteGroups(
        List<NoteCardViewModel> notes,
        HashSet<string> selectedTags,
        string sortOptionKey,
        Dictionary<Guid, NoteGroupData> metadata, IReadOnlyDictionary<Guid, int>? manual = null)
    {
        DashboardGroupNaming.Normalize(metadata.Values);
        var groupedByRecent = notes
            .Where(n => n.Document.GroupId.HasValue)
            .GroupBy(n => n.Document.GroupId!.Value)
            .OrderByDescending(g => g.Max(n => n.Document.LastModified))
            .ToList();

        var nextOrder = 0;
        foreach (var group in groupedByRecent)
        {
            var groupMetadata = EnsureGroupMetadata(metadata, group.Key);
            if (!groupMetadata.SortOrder.HasValue)
                groupMetadata.SortOrder = nextOrder;

            nextOrder = Math.Max(nextOrder, groupMetadata.SortOrder.Value + 1);
        }

        var grouped = groupedByRecent
            .OrderBy(g => EnsureGroupMetadata(metadata, g.Key).SortOrder ?? int.MaxValue)
            .ThenByDescending(g => g.Max(n => n.Document.LastModified))
            .ToList();

        var plans = new List<NoteGroupPlan>();
        foreach (var group in grouped)
        {
            var visibleNotes = SortNotesBy(group.Where(n => ShowsOnDashboard(n, selectedTags)), sortOptionKey, manual);
            if (visibleNotes.Count == 0)
                continue;

            var groupMetadata = EnsureGroupMetadata(metadata, group.Key);
            plans.Add(new NoteGroupPlan(group.Key, groupMetadata.Name, groupMetadata.BackgroundColor, visibleNotes));
        }

        return plans;
    }

    private void RebuildGroups(bool bulkNoteUpdate = false)
    {
        DashboardGroupNaming.Normalize(_groupMetadata.Values);
        var groupTimer = bulkNoteUpdate && ScrollPerfDiag.Enabled
            ? System.Diagnostics.Stopwatch.StartNew()
            : null;
        Scriblucent.Services.ScrollPerfDiag.Log($"rebuildGroups\tnotesCount={Notes.Count}\tnoteGroupsCountBefore={NoteGroups.Count}");
        // The collection's bulk Reset refreshes the view. Avoid a second full-library sort.

        var groupedByRecent = Notes
            .Where(n => n.Document.GroupId.HasValue)
            .GroupBy(n => n.Document.GroupId!.Value)
            .OrderByDescending(g => g.Max(n => n.Document.LastModified))
            .ToList();
        if (groupTimer is not null)
            ScrollPerfDiag.Log($"duplicateGroupStage\tstage=scan\tgroups={groupedByRecent.Count}\ttotalMs={groupTimer.ElapsedMilliseconds}");

        var nextOrder = 0;
        foreach (var group in groupedByRecent)
        {
            var metadata = EnsureGroupMetadata(group.Key);
            if (!metadata.SortOrder.HasValue)
                metadata.SortOrder = nextOrder;

            nextOrder = Math.Max(nextOrder, metadata.SortOrder.Value + 1);
        }

        var grouped = groupedByRecent
            .OrderBy(g => EnsureGroupMetadata(g.Key).SortOrder ?? int.MaxValue)
            .ThenByDescending(g => g.Max(n => n.Document.LastModified))
            .ToList();
        if (groupTimer is not null)
            ScrollPerfDiag.Log($"duplicateGroupStage\tstage=order\tgroups={grouped.Count}\ttotalMs={groupTimer.ElapsedMilliseconds}");

        var desiredGroups = new List<NoteGroupViewModel>();
        foreach (var group in grouped)
        {
            var visibleNotes = SortNotes(group.Where(ShowsOnDashboard));
            if (visibleNotes.Count == 0)
                continue;

            var metadata = EnsureGroupMetadata(group.Key);
            desiredGroups.Add(new NoteGroupViewModel(group.Key, metadata.Name, metadata.BackgroundColor, visibleNotes, GetGroupDisclosure(DashboardMotionScope.Notes, group.Key)));
        }
        if (groupTimer is not null)
            ScrollPerfDiag.Log($"duplicateGroupStage\tstage=buildDesired\tgroups={desiredGroups.Count}\ttotalMs={groupTimer.ElapsedMilliseconds}");

        var desiredIds = desiredGroups.Select(group => group.GroupId).ToHashSet();
        var removingIds = NoteGroups
            .Where(group => !desiredIds.Contains(group.GroupId))
            .Select(group => group.GroupId)
            .ToList();

        if (TryAnimateGroupRemovals(DashboardMotionScope.Notes, removingIds, () => RebuildGroups(bulkNoteUpdate)))
            return;

        SyncNoteGroups(desiredGroups, bulkNoteUpdate);
        if (groupTimer is not null)
            ScrollPerfDiag.Log($"duplicateGroupStage\tstage=sync\tgroups={desiredGroups.Count}\ttotalMs={groupTimer.ElapsedMilliseconds}");
    }

    private void SyncNoteGroups(IReadOnlyList<NoteGroupViewModel> desiredGroups, bool bulkNoteUpdate = false)
    {
        var desiredIds = desiredGroups.Select(group => group.GroupId).ToHashSet();
        for (var i = NoteGroups.Count - 1; i >= 0; i--)
        {
            if (!desiredIds.Contains(NoteGroups[i].GroupId))
                NoteGroups.RemoveAt(i);
        }

        for (var i = 0; i < desiredGroups.Count; i++)
        {
            var desired = desiredGroups[i];
            var existing = NoteGroups.FirstOrDefault(group => group.GroupId == desired.GroupId);
            if (existing is null)
            {
                NoteGroups.Insert(Math.Min(i, NoteGroups.Count), desired);
                continue;
            }

            if (NoteGroups.IndexOf(existing) != i)
                NoteGroups.Move(NoteGroups.IndexOf(existing), i);

            if (bulkNoteUpdate && existing.Notes is BulkObservableCollection<NoteCardViewModel> bulk)
            {
                if (!existing.Notes.SequenceEqual(desired.Notes))
                    bulk.ReplaceAll(desired.Notes);
            }
            else
            {
                existing.Notes.ArrangeAs(desired.Notes.ToList());
            }
        }

        OnPropertyChanged(nameof(NoteGroups));
        OnPropertyChanged(nameof(NotesView));
        OnPropertyChanged(nameof(HasGroups));
        OnPropertyChanged(nameof(HasUngroupedNotes));
        OnPropertyChanged(nameof(HasNotes));
        NotifyNotesDashboardPresentationChanged();
        _dashboardSelectionScope?.RefreshItems();
    }

    private sealed record DashboardRefreshResult(
        List<string> NoteTags,
        List<NoteGroupPlan> Groups,
        Dictionary<Guid, NoteGroupData> GroupMetadata,
        List<NoteCardViewModel> RecentNotes);

    private void ApplyDashboardRefreshResult(DashboardRefreshResult result)
    {
        // Coalesced with everything else here rather than run eagerly at dispatch time (see
        // RefreshTagFiltersAfterNoteEdit) - a rapid batch of saves used to pay this full-list
        // Refresh() cost once per save even though the rest of the rebuild already coalesced into
        // a single background cycle; now it runs exactly once, when the batch actually applies.
        InvalidateUngroupedVisibleCount();
        _notesView.Refresh();

        ShowTags(result.NoteTags);

        // Fill-gaps-only merge: a rename/recolor/create that happened live while this snapshot's
        // background compute was still running must win over the (now slightly stale) computed
        // metadata - only ever create a missing entry or fill a still-null SortOrder.
        foreach (var (groupId, computed) in result.GroupMetadata)
        {
            if (!_groupMetadata.TryGetValue(groupId, out var live))
            {
                _groupMetadata[groupId] = computed;
                continue;
            }

            live.SortOrder ??= computed.SortOrder;
        }

        var desiredGroups = result.Groups
            .Select(plan => new NoteGroupViewModel(plan.GroupId, plan.Name, plan.BackgroundColor, plan.Notes, GetGroupDisclosure(DashboardMotionScope.Notes, plan.GroupId)))
            .ToList();

        var desiredIds = desiredGroups.Select(group => group.GroupId).ToHashSet();
        var removingIds = NoteGroups
            .Where(group => !desiredIds.Contains(group.GroupId))
            .Select(group => group.GroupId)
            .ToList();

        if (!TryAnimateGroupRemovals(DashboardMotionScope.Notes, removingIds, () => RebuildGroups()))
            SyncNoteGroups(desiredGroups);

        RecentNotes.Clear();
        foreach (var note in result.RecentNotes)
            RecentNotes.Add(note);
        Scriblucent.Services.StartupProbe.MarkOnce("recentStrip");

        // Project the current planner state; this background snapshot may predate a selection or schedule edit.
        RefreshCalendarScheduledNotes();
    }

    private void NotifyNotesChanged()
    {
        NotifyPageTreeChanged();
        OnPropertyChanged(nameof(HasNotes));
        OnPropertyChanged(nameof(HasGroups));
        OnPropertyChanged(nameof(HasUngroupedNotes));
        OnPropertyChanged(nameof(NoteGroups));
        OnPropertyChanged(nameof(NotesView));
        NotifyNotesDashboardPresentationChanged();
        CommandManager.InvalidateRequerySuggested();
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

    private bool TryRequestNoteMove(Guid itemId, Action commitMove)
    {
        if (MotionHost is null)
            return false;

        PageHistory.Await();
        MotionHost.RequestItemMove(DashboardMotionScope.Notes, itemId, commitMove);
        return true;
    }

    // Persistence: save/load notes to a local JSON file
    private string GetNotesFilePath()
    {
        Directory.CreateDirectory(LibraryFolder);
        return Path.Combine(LibraryFolder, "notes.json");
    }

    /// <summary>Folder holding the notes' photo files (file-per-photo attachments, mirroring the
    /// flashcard media pattern) - keeps the Base64 out of the store JSON. The coordinator is
    /// pointed here when a note loads.</summary>
    public static string NotesMediaDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Scriblucent", "NotesMedia");

    private bool _notesWriteInFlight;
    private bool _notesWritePending;
    private bool _dashboardRefreshInFlight;
    private bool _dashboardRefreshPending;
    private string? _lastSavedNotesSignature;

    /// <summary>Load never assigned these, so the first autosave treated every store as dirty
    /// and rewrote it. The signature is a field fingerprint, computed after the in-memory
    /// library matches what was just read.</summary>
    private void SeedNotesSaveSignature()
    {
        try { _lastSavedNotesSignature = BuildNotesStoreSignature(); }
        catch { _lastSavedNotesSignature = null; }
    }

    /// <summary>Shared serializer options - the metadata cache is per-instance, so reusing one
    /// instance avoids re-discovering the whole store object graph on every save.</summary>
    /// <remarks>Quotation marks as two characters, not six: the web editor's notes are JSON
    /// themselves, and this file was twice as long as they are.</remarks>
    private static readonly JsonSerializerOptions StoreJsonOptions = new() { WriteIndented = false, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private string NotesFolder(string name) => Path.Combine(LibraryFolder, name);
    /// <summary>Texts may leave notes.json: it holds none from before they had files, or it was copied first.</summary>
    private bool _textsMayMove = true;
    private bool _textsNeedSave, _oldTextsMoving, _keepUnusedFiles;

    /// <summary>The texts a save moves into files of their own: the notes' and their earlier versions'.</summary>
    private readonly record struct TextsInside(List<NoteText> Texts, List<NoteText> Versions);

    /// <summary>Writes the library, its texts into their own files first. Returns whether some of an
    /// old library's many still wait: no save stands waiting for all of them.</summary>
    private static bool WriteNotesStore(string path, NotesStoreData store, TextsInside inside, TimeSpan limit)
    {
        var folder = Path.GetDirectoryName(path)!;
        var deadline = System.Diagnostics.Stopwatch.GetTimestamp() + (long)(limit.TotalSeconds * System.Diagnostics.Stopwatch.Frequency);
        var more = NoteTextStore.MoveOut(inside.Texts, Path.Combine(folder, NoteTextStore.TextFolderName), deadline)
            | NoteTextStore.MoveOut(inside.Versions, Path.Combine(folder, NoteTextStore.HistoryFolderName), deadline);
        AtomicFileWriter.Write(path, stream => JsonSerializer.Serialize(stream, store, StoreJsonOptions));
        return more;
    }

    /// <summary>Goes on moving a moment later, so that a save asked meanwhile comes in between.</summary>
    private void MoveMoreTexts()
    {
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        timer.Tick += (_, _) => { timer.Stop(); _lastSavedNotesSignature = string.Empty; SaveNotes(); };
        timer.Start();
    }

    private TextsInside TextsToMove(NotesStoreData store)
    {
        var notes = store.Notes.Concat(store.TrashedNotes).ToList();
        return _textsMayMove ? new(NoteTextStore.Inside(notes), NoteTextStore.HistoryInside(notes)) : new([], []);
    }

    /// <summary>
    /// Persists the notes store. The JSON payload carries every photo's Base64 data (a photo
    /// note can push the store past 50MB), so the serialize + atomic write run on a background
    /// thread - the UI thread only captures the snapshot. Concurrent saves coalesce: a save that
    /// arrives while a write is mid-flight marks the state dirty and re-runs when the write
    /// finishes, so the latest edits are never dropped and two writers can never race the same
    /// temp file.
    /// </summary>
    public void SaveNotes()
    {
        NotifyPageTreeChanged();
        if (_notesLoadFailed)
            return;
        if (_notesWriteInFlight)
        {
            // The completing writer will check the latest state once. Re-hashing it
            // for every queued mutation adds work and can miss a revert to an older
            // saved state while a newer snapshot is still being written.
            _notesWritePending = true;
            return;
        }
        // Skip the write entirely when nothing changed since the last one - the auto-save tick
        // would otherwise rewrite the whole (tens of MB) store every interval even when the
        // library is untouched. The signature covers every persisted field (see
        // BuildNotesStoreSignature); any failure falls through to a full save.
        string signature;
        try
        {
            var signatureStartedAt = ScrollPerfDiag.Enabled && Notes.Count + TrashedNotes.Count >= 1_000
                ? System.Diagnostics.Stopwatch.GetTimestamp()
                : 0;
            signature = BuildNotesStoreSignature();
            if (signatureStartedAt != 0)
                ScrollPerfDiag.Log($"notesSaveSignature\tnotes={Notes.Count}\ttrash={TrashedNotes.Count}\tdurationMs={System.Diagnostics.Stopwatch.GetElapsedTime(signatureStartedAt).TotalMilliseconds:F1}");
            if (string.Equals(signature, _lastSavedNotesSignature, StringComparison.Ordinal))
            {
                CompleteQuickAddSave(EditorDocumentKind.Note, PendingQuickAddIds(EditorDocumentKind.Note), true);
                return;
            }
        }
        catch
        {
            signature = string.Empty;
        }

        _notesWriteInFlight = true;
        var quickAddIds = PendingQuickAddIds(EditorDocumentKind.Note);
        NotesStoreData snapshot;
        TextsInside inside;
        string filePath;
        var uiScheduler = TaskScheduler.FromCurrentSynchronizationContext();
        try
        {
            snapshot = BuildNotesStoreSnapshot();
            inside = TextsToMove(snapshot);
            filePath = GetNotesFilePath();
        }
        catch
        {
            // Existing notes remain intact; only unconfirmed quick additions are rolled back.
            _notesWriteInFlight = false;
            CompleteQuickAddSave(EditorDocumentKind.Note, quickAddIds, false);
            return;
        }

        var more = false;
        Task.Run(() =>
        {
            try
            {
                var writeTimer = ScrollPerfDiag.Enabled
                    ? System.Diagnostics.Stopwatch.StartNew()
                    : null;
                more = WriteNotesStore(filePath, snapshot, inside, TimeSpan.FromMilliseconds(500));
                if (writeTimer is not null)
                    ScrollPerfDiag.Log($"notesWrite\tnotes={snapshot.Notes.Count}\tdurationMs={writeTimer.ElapsedMilliseconds}");
                // Only a completed write may be remembered as "saved" - otherwise a failed
                // write would make the next save skip and the changes would never persist.
                _lastSavedNotesSignature = signature;
                return true;
            }
            catch
            {
                return false;
            }
        }).ContinueWith(write =>
        {
            _notesWriteInFlight = false;
            CompleteQuickAddSave(EditorDocumentKind.Note, quickAddIds, write.Result);
            if (inside.Texts.Count > 0) IndexNoteTexts();
            if (more) MoveMoreTexts();
            else if (_oldTextsMoving && write.Result)
            {
                // The old library was read whole once; now that its texts have files, its memory goes
                // back to Windows rather than staying with the app for the rest of its run.
                _oldTextsMoving = false;
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
            }
            if (_notesWritePending)
            {
                _notesWritePending = false;
                SaveNotes();
            }
        }, uiScheduler);
    }

    /// <summary>Called from App.OnExit before the process is allowed to terminate. SaveNotes()
    /// writes on a background thread and only clears _notesWriteInFlight/_notesWritePending (and
    /// QueueSaveNotes's _saveNotesQueued) via a UI-thread continuation - with nothing pumping the
    /// dispatcher during a normal exit, the process could terminate mid-write, and a relaunch
    /// racing that still-finishing write was seen to throw a transient I/O exception that
    /// ReadNotesFromDisk misreports as file corruption. Pumps the dispatcher (Dispatcher.PushFrame)
    /// so that continuation - and any not-yet-started QueueSaveNotes callback - actually gets a
    /// chance to run, bounded so a stuck write can never hang shutdown.</summary>
    public void FlushPendingNotesSaveBeforeExit(TimeSpan timeout, bool queueLatest = true)
    {
        if (queueLatest) SaveNotes();

        if (!_saveNotesQueued && !_notesWriteInFlight && !_notesWritePending)
            return;

        var dispatcher = Application.Current?.Dispatcher ?? Dispatcher.CurrentDispatcher;

        var deadline = DateTime.UtcNow + timeout;
        var frame = new DispatcherFrame();
        var pollTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(50) };
        pollTimer.Tick += (_, _) =>
        {
            var settled = !_saveNotesQueued && !_notesWriteInFlight && !_notesWritePending;
            if (settled || DateTime.UtcNow >= deadline)
            {
                pollTimer.Stop();
                frame.Continue = false;
            }
        };
        pollTimer.Start();
        Dispatcher.PushFrame(frame);
        pollTimer.Stop();
    }

    private NotesStoreData BuildNotesStoreSnapshot()
    {
        var docs = new List<NoteDocument>();
        foreach (var vm in Notes)
            docs.Add(vm.Document);

        var trashedDocs = new List<NoteDocument>();
        foreach (var vm in TrashedNotes)
            trashedDocs.Add(vm.Document);

        return new NotesStoreData
        {
            ManualOrder = _noteManualOrder.Ids.ToList(),
            Notes = docs,
            TrashedNotes = trashedDocs,
            Groups = _groupMetadata.Values
                .OrderBy(g => g.SortOrder ?? int.MaxValue)
                .ThenBy(g => g.Name)
                .ToList()
        };
    }

    /// <summary>
    /// Cheap fingerprint of everything <see cref="SaveNotes"/> persists, so an unchanged
    /// library skips the whole write. Note edits are covered by <see cref="NoteDocument.LastModified"/>
    /// (set on every content/title/tags/font/image change); structural changes (group moves,
    /// renames, pinning, ordering, trash) are covered field-by-field. The note sequence order
    /// matters - a reorder must look like a change.
    /// </summary>
    private string BuildNotesStoreSignature()
    {
        ReconcileManualOrder();
        return ComputeNotesStoreSignature(Notes.Select(vm => vm.Document),
            TrashedNotes.Select(vm => vm.Document), TrashedNotes.Count, _groupMetadata.Values, _noteManualOrder.Ids);
    }

    internal static string ComputeNotesStoreSignature(
        IEnumerable<NoteDocument> notes,
        IEnumerable<NoteDocument> trashedNotes,
        int trashedCount,
        IEnumerable<NoteGroupData> groups, IEnumerable<Guid>? manualOrder = null)
    {
        // This digest is an in-memory change check, not part of the store format.
        // Buffer binary fields instead of formatting every GUID/timestamp as text:
        // a large batch must not allocate several strings per note on the UI thread.
        using var sha256 = SHA256.Create();
        using var hashingStream = new CryptoStream(Stream.Null, sha256, CryptoStreamMode.Write,
            leaveOpen: true);
        using (var buffered = new BufferedStream(hashingStream, 8192))
        {
            using var writer = new BinaryWriter(buffered, Encoding.UTF8, leaveOpen: true);
            Span<byte> guid = stackalloc byte[16];
            foreach (var doc in notes)
            {
                writer.Write((byte)1);
                doc.Id.TryWriteBytes(guid); writer.Write(guid);
                writer.Write(doc.LastModified.Ticks);
                // Each change of text makes a new text object; one moving to its file stays the same.
                writer.Write(System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(doc.Text));
                writer.Write(doc.ContentFormat ?? string.Empty);
                writer.Write(doc.SourceContentHash ?? string.Empty);
                writer.Write(doc.Images?.Count ?? 0);
                writer.Write(doc.Attachments?.Count ?? 0);
                writer.Write(doc.ParentNoteId.HasValue);
                if (doc.ParentNoteId is { } parentId) { parentId.TryWriteBytes(guid); writer.Write(guid); }
                writer.Write(doc.GroupId.HasValue);
                if (doc.GroupId is { } groupId) { groupId.TryWriteBytes(guid); writer.Write(guid); }
                writer.Write(doc.IsPinned);
                writer.Write(doc.IsEditorFontPanelOpen is { } fontPanel ? fontPanel ? (byte)2 : (byte)1 : (byte)0);
                writer.Write(doc.IsWordWrapEnabled is { } wrap ? wrap ? (byte)2 : (byte)1 : (byte)0);
            }

            writer.Write((byte)2);
            writer.Write(trashedCount);
            foreach (var doc in trashedNotes)
            {
                doc.Id.TryWriteBytes(guid); writer.Write(guid);
                writer.Write(doc.LastModified.Ticks);
            }

            writer.Write((byte)3);
            foreach (var group in groups
                .OrderBy(g => g.SortOrder ?? int.MaxValue)
                .ThenBy(g => g.Name))
            {
                group.GroupId.TryWriteBytes(guid); writer.Write(guid);
                writer.Write(group.Name ?? string.Empty);
                writer.Write(group.BackgroundColor ?? string.Empty);
                writer.Write(group.SortOrder.HasValue);
                if (group.SortOrder is { } order) writer.Write(order);
            }
            writer.Write((byte)4);
            if (manualOrder is not null)
                foreach (var id in manualOrder) { id.TryWriteBytes(guid); writer.Write(guid); }
            writer.Flush();
            hashingStream.FlushFinalBlock();
            return Convert.ToHexString(sha256.Hash ?? throw new InvalidOperationException("Note signature hash failed."));
        }
    }

    [System.Diagnostics.CodeAnalysis.MemberNotNull(nameof(_settings))]
    private void ApplyAppSettings(AppSettings settings, bool applyThemeAndCulture)
    {
        _isLoadingSettings = true;
        _settings = settings;

        _enableScrollbar = settings.EnableScrollbar;
        _enableVerticalScrollbar = settings.EnableVerticalScrollbar;
        _enableHorizontalScrollbar = settings.EnableHorizontalScrollbar;
        _selectedLanguage = LocalizationService.NormalizeLanguage(settings.Language);
        _selectedTheme = ThemeManager.NormalizeThemePreference(settings.Theme);
        _activeKind = DocumentKinds.OfDashboard(settings.LastView);
        _selectedSortOptionKey = NormalizeSortOptionKey(settings.NoteSortOptionKey);
        _isRecentSectionExpanded = settings.IsRecentSectionExpanded;
        _isGroupsSectionExpanded = settings.IsGroupsSectionExpanded;
        _isUngroupedSectionExpanded = settings.IsUngroupedSectionExpanded;
        _isNotesDashboardSectionVisible = settings.IsNotesDashboardSectionVisible;
        _isNotesDashboardSectionExpanded = settings.IsNotesDashboardSectionExpanded;
        _isCalendarSectionExpanded = settings.IsCalendarSectionExpanded;
        _isRecentSectionVisible = settings.IsRecentSectionVisible;
        _isGroupsSectionVisible = settings.IsGroupsSectionVisible;
        _isUngroupedSectionVisible = settings.IsUngroupedSectionVisible;
        _isCalendarSectionVisible = settings.IsCalendarSectionVisible;
        _isGroupsFirst = settings.IsGroupsFirst;
        _isCalendarFirst = settings.IsCalendarFirst;
        _recentItemsLimit = AppSettings.NormalizeRecentItemsLimit(settings.RecentItemsLimit);
        foreach (var library in Libraries) library.ReadSections(settings);
        if (!_isNotesDashboardSectionVisible)
        {
            _isGroupsSectionVisible = false;
            _isUngroupedSectionVisible = false;
        }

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
        settings.NoteSortOptionKey = _selectedSortOptionKey;
        settings.CollapsedDashboardGroups = _settings.CollapsedDashboardGroups ?? new();
        settings.EnableScrollbar = _enableScrollbar;
        settings.EnableVerticalScrollbar = _enableVerticalScrollbar;
        settings.EnableHorizontalScrollbar = _enableHorizontalScrollbar;
        settings.IsRecentSectionExpanded = _isRecentSectionExpanded;
        settings.IsGroupsSectionExpanded = _isGroupsSectionExpanded;
        settings.IsUngroupedSectionExpanded = _isUngroupedSectionExpanded;
        settings.IsNotesDashboardSectionVisible = _isNotesDashboardSectionVisible;
        settings.IsNotesDashboardSectionExpanded = _isNotesDashboardSectionExpanded;
        settings.IsCalendarSectionExpanded = _isCalendarSectionExpanded;
        settings.IsRecentSectionVisible = _isRecentSectionVisible;
        settings.IsGroupsSectionVisible = _isGroupsSectionVisible;
        settings.IsUngroupedSectionVisible = _isUngroupedSectionVisible;
        settings.IsCalendarSectionVisible = _isCalendarSectionVisible;
        settings.IsGroupsFirst = _isGroupsFirst;
        settings.IsCalendarFirst = _isCalendarFirst;
        settings.DefaultViewMode = "Grid";
        settings.RecentItemsLimit = _recentItemsLimit;
        settings.LastView = ActiveDashboard;
        foreach (var library in Libraries) library.WriteSections(settings);

        AppSettingsService.Save(settings);
        GlobalScrollBarSettingsService.Apply(settings);
    }

    public void RefreshAutoSaveSettings()
    {
        ApplyAutoSaveSettings(AppSettingsService.Load());
    }

    private void ApplyAutoSaveSettings(AppSettings settings)
    {
        if (!settings.EnableAutoSave)
        {
            StopAutoSaveTimer();
            return;
        }

        var intervalSeconds = Math.Clamp(settings.AutoSaveIntervalSeconds, 5, 86400);
        _autoSaveTimer ??= new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromSeconds(intervalSeconds)
        };
        _autoSaveTimer.Tick -= AutoSaveTimer_Tick;
        _autoSaveTimer.Tick += AutoSaveTimer_Tick;
        _autoSaveTimer.Interval = TimeSpan.FromSeconds(intervalSeconds);
        _autoSaveTimer.Start();
    }

    private void StopAutoSaveTimer()
    {
        if (_autoSaveTimer is null)
            return;

        _autoSaveTimer.Stop();
        _autoSaveTimer.Tick -= AutoSaveTimer_Tick;
    }

    private void AutoSaveTimer_Tick(object? sender, EventArgs e)
    {
        SaveAllDashboardContent();
    }

    public void SaveAllDashboardContent()
    {
        if (_notesLoadComplete)
            SaveNotes();
        foreach (var library in Libraries)
            if (library.IsReady) library.TrySave();
    }

    private enum NotesLoadStatus
    {
        Success,
        NotFound,
        ParseError
    }

    private readonly record struct NotesLoadResult(
        NotesLoadStatus Status,
        List<NoteDocument> Docs,
        List<NoteGroupData> Groups,
        string? BackupPath = null,
        List<NoteDocument>? TrashedDocs = null,
        bool MovedDeletedToTrash = false, List<Guid>? ManualOrder = null,
        bool HasTextsInside = false, bool TextsMayMove = true);

    private static NotesLoadResult ReadNotesFromDisk(string path)
    {
        using var stream = LibraryFiles.Open(path);
        if (stream is null)
            return new NotesLoadResult(NotesLoadStatus.NotFound, new List<NoteDocument>(), new List<NoteGroupData>());

        var result = ReadNotesStore(stream, path);
        var notes = result.Docs.Concat(result.TrashedDocs ?? []).ToList();
        var library = Path.GetDirectoryName(path)!;
        var texts = Path.Combine(library, NoteTextStore.TextFolderName);
        var history = Path.Combine(library, NoteTextStore.HistoryFolderName);
        foreach (var note in notes)
        {
            note.Text.Folder = texts;
            foreach (var version in note.EditHistory ?? []) version.Text.Folder = history;
        }
        var oldTexts = NoteTextStore.Inside(notes).Count > 0;
        var oldHistory = NoteTextStore.HistoryInside(notes).Count > 0;
        if (oldTexts) NotePreviewService.KeepPreviewsOfTextsInside(notes);
        return !oldTexts && !oldHistory ? result : result with
        {
            HasTextsInside = true,
            TextsMayMove = (!oldHistory || KeepBefore(stream, path, "notes.before-history.json")) && (!oldTexts || KeepBefore(stream, path, "notes.before-text.json"))
        };
    }

    /// <summary>Copies the library once, as it was before its texts or its earlier versions got files.</summary>
    private static bool KeepBefore(FileStream library, string path, string name)
    {
        var copy = Path.Combine(Path.GetDirectoryName(path)!, name);
        try
        {
            if (File.Exists(copy)) return true;
            library.Position = 0;
            AtomicFileWriter.Write(copy, library.CopyTo);
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            CrashLog.Append("NoteTextBackup", error);
            return false;
        }
    }

    private static NotesLoadResult ReadNotesStore(FileStream stream, string path)
    {
        NotesStoreData? store = null;
        JsonException? storeError = null;
        try
        {
            store = JsonSerializer.Deserialize<NotesStoreData>(stream);
        }
        catch (JsonException ex)
        {
            storeError = ex;
        }

        if (store?.Notes != null)
        {
            var rawNotes = store.Notes;
            var trashedDocs = store.TrashedNotes ?? new List<NoteDocument>();
            var deletedInActiveList = rawNotes.Where(note => note.IsDeleted).ToList();
            trashedDocs.AddRange(deletedInActiveList);
            var docs = rawNotes.Where(note => !note.IsDeleted).ToList();
            return new NotesLoadResult(
                NotesLoadStatus.Success,
                docs,
                store.Groups ?? new List<NoteGroupData>(),
                TrashedDocs: trashedDocs,
                MovedDeletedToTrash: deletedInActiveList.Count > 0, ManualOrder: store.ManualOrder);
        }

        stream.Position = 0;
        List<NoteDocument>? legacyDocs;
        try
        {
            legacyDocs = JsonSerializer.Deserialize<List<NoteDocument>>(stream);
        }
        catch (JsonException ex)
        {
            LibraryFiles.KeepAside(path);
            throw storeError ?? ex;
        }

        if (legacyDocs is null)
        {
            LibraryFiles.KeepAside(path);
            throw new JsonException("Notes file contains null.");
        }

        var trashedLegacy = legacyDocs.Where(note => note.IsDeleted).ToList();
        var liveLegacy = legacyDocs.Where(note => !note.IsDeleted).ToList();
        return new NotesLoadResult(
            NotesLoadStatus.Success,
            liveLegacy,
            new List<NoteGroupData>(),
            TrashedDocs: trashedLegacy,
            MovedDeletedToTrash: trashedLegacy.Count > 0);
    }

    private void LoadNotesInBatches(IReadOnlyList<NoteDocument> docs)
    {
        _notesBatchAddInProgress = true;

        if (docs.Count <= NotesSingleCommitMax)
        {
            Application.Current?.Dispatcher.BeginInvoke(
                () => CommitLoadedNotes(docs),
                DispatcherPriority.Background);
            return;
        }

        // Build view models off-thread, then apply collection notifications on the UI thread.
        // The constructor chain does not access WPF state; RelayCommand subscribes to
        // CommandManager.RequerySuggested when the UI binding is attached.
        var docsArray = docs as NoteDocument[] ?? docs.ToArray();
        var task = Task.Run(() =>
        {
            var vms = new NoteCardViewModel[docsArray.Length];
            for (var i = 0; i < docsArray.Length; i++)
                vms[i] = CreateNoteCard(docsArray[i]);

            return vms;
        });

        task.ContinueWith(completed =>
        {
            var vms = completed.Result;
            Application.Current?.Dispatcher.BeginInvoke(
                () => CommitBulkNotes(vms),
                DispatcherPriority.Background);
        }, TaskScheduler.Default);
    }

    /// <summary>Applies prebuilt view models on the UI thread with one collection reset.</summary>
    private void CommitBulkNotes(NoteCardViewModel[] vms)
    {
        Scriblucent.Services.StartupProbe.Mark("bulkVmsReady");

        Notes.Clear();
        if (Notes is BulkObservableCollection<NoteCardViewModel> bulk)
        {
            bulk.AddRange(vms);
        }
        else
        {
            foreach (var vm in vms)
                Notes.Add(vm);
        }

        Scriblucent.Services.StartupProbe.Mark("bulkReset");
        Application.Current?.Dispatcher.BeginInvoke(
            () => CompleteNotesStartupPresentation(),
            DispatcherPriority.Background);
    }

    private void CommitLoadedNotes(IReadOnlyList<NoteDocument> docs)
    {
        try
        {
            Notes.Clear();
            foreach (var doc in docs)
            {
                Notes.Add(CreateNoteCard(doc));
            }

            CompleteNotesStartupPresentation();
        }
        finally
        {
            _notesBatchAddInProgress = false;
        }
    }

    private void FinishNotesLoadInitialization(bool markLoadComplete = true)
    {
        try
        {
            CompleteNotesStartupPresentation(markLoadComplete);
        }
        finally
        {
            _notesBatchAddInProgress = false;
        }
    }

    private void CompleteNotesStartupPresentation(bool markLoadComplete = true)
    {
        Scriblucent.Services.StartupProbe.Mark("completeStart");
        RefreshAvailableTags();
        Scriblucent.Services.StartupProbe.Mark("completeTags");
        NormalizeGroups();
        RebuildGroups();
        RecalculateUngroupedVisibleCount();
        _notesBatchAddInProgress = false;
        if (markLoadComplete)
        {
            _notesLoadComplete = true;
            SeedNotesSaveSignature();
        }
        NotifyNotesChanged();
        Scriblucent.Services.StartupProbe.Mark("completeGroups");
        RefreshRecentNotes();
        RefreshCalendarScheduledNotes();
        Scriblucent.Services.StartupProbe.Mark("completeRecent");
        MarkNotesDashboardReady();
        if (_pageTreeNeedsRepairSave || _textsNeedSave) { _pageTreeNeedsRepairSave = _textsNeedSave = false; _lastSavedNotesSignature = string.Empty; QueueSaveNotes(); }
        IndexNoteTexts();
        if (_keepUnusedFiles) return;
        SweepOrphanMediaFiles();
        SweepOrphanTexts();
    }

    private void MarkNotesDashboardReady()
    {
        if (_isNotesDashboardReady)
            return;

        _isNotesDashboardReady = true;
        OnPropertyChanged(nameof(IsActiveDashboardReady));
        OnPropertyChanged(nameof(CanCreateDashboardItem));
        CommandManager.InvalidateRequerySuggested();
        NotifyNotesDashboardPresentationChanged();
        EnableDashboardRevealMotionIfActive(EditorDocumentKind.Note);
        NotesDashboardReady?.Invoke(this, EventArgs.Empty);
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

    private void NotifyNotesDashboardPresentationChanged()
    {
        OnPropertyChanged(nameof(IsNotesDashboardLoading));
        OnPropertyChanged(nameof(ShowNotesEmptyDashboard));
        OnPropertyChanged(nameof(ShouldShowNotesDashboardContent));
    }

    private void OnAiFeatureGateChanged(object? sender, EventArgs e)
    {
        foreach (var library in Libraries) library.NotifyItemsShownAnew();
    }

    private Action<NoteCardViewModel>? _deleteNoteAction, _removeNoteFromGroupAction, _duplicateNoteAction, _toggleNotePinAction;

    /// <summary>Every NoteCardViewModel construction funnels through here so ScheduledAt stays in
    /// sync with the soonest Schedules entry (EnsureDocumentSchedules/SyncLegacyScheduleFields) -
    /// the dashboard card's reminder tooltip binds to ScheduledAt directly. Load paths used to call
    /// EnsureDocumentSchedules themselves before this, but AddNoteFromDocument (import) did not,
    /// so an imported note with populated Schedules but a stale/absent ScheduledAt would show a
    /// wrong or missing reminder until the next full load.</summary>
    private NoteCardViewModel CreateNoteCard(NoteDocument doc)
    {
        EnsureDocumentSchedules(doc);
        return new NoteCardViewModel(
            doc, 
            _deleteNoteAction ??= RequestDeleteNote,
            _removeNoteFromGroupAction ??= RemoveFromGroup,
            _duplicateNoteAction ??= DuplicateNote,
            _toggleNotePinAction ??= ToggleFavorite
            ) { ResolveParentPath = () => PagePath(doc.Id), ResolveSubpageCount = () => PageHierarchy().Children(doc.Id).Count };
    }

    private NoteGroupData EnsureGroupMetadata(Guid groupId) => EnsureGroupMetadata(_groupMetadata, groupId);

    private static NoteGroupData EnsureGroupMetadata(Dictionary<Guid, NoteGroupData> metadata, Guid groupId)
    {
        if (metadata.TryGetValue(groupId, out var existing))
        {
            existing.SortOrder ??= GetNextGroupSortOrder(metadata);
            return existing;
        }

        var created = new NoteGroupData
        {
            GroupId = groupId,
            Name = DashboardGroupNaming.NextName(metadata.Values),
            NameVersion = DashboardGroupNaming.Version,
            BackgroundColor = DefaultGroupBackground,
            SortOrder = GetNextGroupSortOrder(metadata)
        };
        metadata[groupId] = created;
        return created;
    }

    private int GetNextGroupSortOrder() => GetNextGroupSortOrder(_groupMetadata);

    private static int GetNextGroupSortOrder(Dictionary<Guid, NoteGroupData> metadata)
    {
        if (metadata.Count == 0)
            return 0;

        return metadata.Values
            .Select(m => m.SortOrder ?? -1)
            .DefaultIfEmpty(-1)
            .Max() + 1;
    }

    private void QueueSaveNotes()
    {
        if (_saveNotesQueued)
            return;

        _saveNotesQueued = true;
        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null)
        {
            _saveNotesQueued = false;
            SaveNotes();
            return;
        }

        dispatcher.BeginInvoke(new Action(() =>
        {
            _saveNotesQueued = false;
            SaveNotes();
        }), DispatcherPriority.Background);
    }
}
