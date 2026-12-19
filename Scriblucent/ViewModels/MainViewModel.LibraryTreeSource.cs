using Scriblucent.Localization;
using Scriblucent.Models;
using Scriblucent.Services;

namespace Scriblucent.ViewModels;

public partial class MainViewModel
{
    private readonly Dictionary<EditorDocumentKind, LibraryTree> _libraryTrees = [];

    /// <summary>What the side panel lists for a kind: the pages themselves, or a flat library.</summary>
    internal ITreeSource TreeSource(EditorDocumentKind kind)
    {
        if (kind == EditorDocumentKind.Note) return this;
        if (!_libraryTrees.TryGetValue(kind, out var tree)) _libraryTrees[kind] = tree = new LibraryTree(this, kind);
        return tree;
    }

    /// <summary>A library was saved, loaded, sorted or changed: its list in the panel is told, if
    /// something it shows changed (and only if it is showing).</summary>
    private void NotifyLibraryTreeChanged(EditorDocumentKind kind)
    {
        if (_libraryTrees.TryGetValue(kind, out var tree)) tree.Check();
        if (kind == EditorDocumentKind.Flashcards) FlashcardsDueChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>The flashcards changed, and with them perhaps how many are due.</summary>
    internal event EventHandler? FlashcardsDueChanged;

    /// <summary>A day may have passed, and cards come due with it: the panel catches up.</summary>
    internal void CheckFlashcardsDue() => NotifyLibraryTreeChanged(EditorDocumentKind.Flashcards);

    /// <summary>Every card to review now, trash left out (none while the library is not loaded).</summary>
    internal int FlashcardsDue() { var now = DateTime.Now; return DashboardOrderItems(DashboardMotionScope.Flashcards).OfType<FlashcardSetViewModel>().Sum(set => DueIn(set.Document, now)); }

    private static int DueIn(FlashcardSetDocument set, DateTime now)
    {
        var due = 0;
        foreach (var card in set.Cards ?? []) if (FlashcardReviewScheduler.IsDue(card.DueDate, now)) due++;
        return due;
    }

    private static string DashboardOf(EditorDocumentKind kind) => kind switch
    {
        EditorDocumentKind.Flashcards => DashboardFlashcards,
        EditorDocumentKind.Quiz => DashboardQuizzes,
        EditorDocumentKind.MindMap => DashboardMindMaps,
        _ => DashboardNotes
    };

    internal static DashboardMotionScope ScopeOf(EditorDocumentKind kind) => kind switch
    {
        EditorDocumentKind.Flashcards => DashboardMotionScope.Flashcards,
        EditorDocumentKind.Quiz => DashboardMotionScope.Quizzes,
        EditorDocumentKind.MindMap => DashboardMotionScope.MindMaps,
        _ => DashboardMotionScope.Notes
    };

    /// <summary>One document of a kind, as its dashboard holds it; null when it is not there (a new
    /// one not saved yet, or one in the trash).</summary>
    internal object? LibraryItem(EditorDocumentKind kind, Guid id) => kind == EditorDocumentKind.Note ? FindNoteById(id)
        : DashboardOrderItems(ScopeOf(kind)).FirstOrDefault(item => DashboardOrderItem.From(item).Id == id);

    /// <summary>The kind the side panel shows, remembered.</summary>
    internal EditorDocumentKind PagesPanelKind
    {
        get => Enum.TryParse<EditorDocumentKind>(_settings.PagesPanelKind, out var kind) && Enum.IsDefined(kind) ? kind : EditorDocumentKind.Note;
        set
        {
            if (PagesPanelKind == value) return;
            _settings.PagesPanelKind = value.ToString();
            var settings = AppSettingsService.Load();
            settings.PagesPanelKind = _settings.PagesPanelKind;
            AppSettingsService.Save(settings);
        }
    }

    /// <summary>Flashcards, quizzes or mind maps as the side panel lists them: in their groups, in
    /// their dashboard's order, none under another. Only the dashboard's search and filters are not
    /// followed: the panel has a search of its own.</summary>
    private sealed class LibraryTree(MainViewModel vm, EditorDocumentKind kind) : ITreeSource
    {
        private readonly DashboardMotionScope _scope = ScopeOf(kind);
        private int? _signature;

        public event EventHandler<PageTreeChangedEventArgs>? PageTreeChanged;
        public long PageTreeVersion { get; private set; }
        public bool Nests => false;
        public bool CountsDue => kind == EditorDocumentKind.Flashcards;
        public int DueOf(ITreeItem item) => item is FlashcardSetDocument set ? DueIn(set, DateTime.Now) : 0;

        public TreeSourceState State => vm._dashboardLoadFailures.Contains(DashboardOf(kind)) ? TreeSourceState.Failed
            : !Ready ? TreeSourceState.Loading
            : vm.DashboardOrderItems(_scope).Any() ? TreeSourceState.Listed : TreeSourceState.Empty;

        private bool Ready => kind switch
        {
            EditorDocumentKind.Flashcards => vm._isFlashcardsDashboardReady,
            EditorDocumentKind.Quiz => vm._isQuizzesDashboardReady,
            _ => vm._isMindMapsDashboardReady
        };

        private static ITreeItem Document(object item) => item switch
        {
            FlashcardSetViewModel set => set.Document,
            QuizViewModel quiz => quiz.Document,
            MindMapViewModel map => map.Document,
            _ => throw new ArgumentException("Not in a flat library.", nameof(item))
        };

        private static DateTime Modified(object item) => item switch
        {
            FlashcardSetViewModel set => set.Document.LastModified,
            QuizViewModel quiz => quiz.Document.LastModified,
            MindMapViewModel map => map.Document.LastModified,
            _ => default
        };

        public ITreeIndex TreeIndex() => new FlatTreeIndex(vm.DashboardOrderItems(_scope).Select(Document));

        public Comparison<ITreeItem> TreeOrder()
        {
            var places = new Dictionary<Guid, int>();
            foreach (var item in vm.SortedDashboardOrderItems(_scope)) places[Document(item).Id] = places.Count;
            return (a, b) => places.GetValueOrDefault(a.Id, int.MaxValue).CompareTo(places.GetValueOrDefault(b.Id, int.MaxValue)) is var c and not 0 ? c : a.Id.CompareTo(b.Id);
        }

        private IEnumerable<IDashboardGroupMetadata> GroupData => kind switch
        {
            EditorDocumentKind.Flashcards => vm._flashcardSetGroupMetadata.Values.OrderBy(g => g.SortOrder ?? int.MaxValue),
            EditorDocumentKind.Quiz => vm._quizGroupMetadata.Values.OrderBy(g => g.SortOrder ?? int.MaxValue),
            _ => vm._mindMapGroupMetadata.Values.OrderBy(g => g.SortOrder ?? int.MaxValue)
        };

        public IReadOnlyList<PageTreeGroup> PageGroups()
        {
            var used = vm.DashboardOrderItems(_scope).Select(item => Document(item).GroupId).OfType<Guid>().ToHashSet();
            return [.. GroupData.Where(g => used.Contains(g.GroupId)).Select(g => new PageTreeGroup(g.GroupId, g.Name, g.BackgroundColor)),
                new PageTreeGroup(null, LocalizationService.GetString("UngroupedItems"), null)];
        }

        public IReadOnlyList<ITreeItem> TreeFavorites()
        {
            var places = new Dictionary<Guid, int>();
            foreach (var id in List.FavoriteOrder) places.TryAdd(id, places.Count);
            return vm.SortedDashboardOrderItems(_scope).Select(Document).Where(item => item.IsPinned)
                .OrderBy(item => places.GetValueOrDefault(item.Id, int.MaxValue)).ToList();
        }

        // ---- Remembered --------------------------------------------------------------------------

        private PagesPanelList List
        {
            get
            {
                var lists = vm._settings.PagesPanelLists ??= [];
                if (!lists.TryGetValue(kind.ToString(), out var list)) lists[kind.ToString()] = list = new PagesPanelList();
                return list;
            }
        }
        /// <summary>Nothing here unfolds but groups.</summary>
        public HashSet<Guid> ExpandedNotePages { get; } = [];
        public HashSet<Guid> FoldedPageGroups => List.FoldedGroups;
        internal List<Guid> FavoriteOrder { get => List.FavoriteOrder; set => List.FavoriteOrder = value; }
        public bool FavoritesFolded { get => List.FavoritesFolded; set => List.FavoritesFolded = value; }

        private bool _saveQueued;
        /// <summary>Saved once things are quiet, as the pages' own preferences are.</summary>
        public void SavePagePreferences()
        {
            if (_saveQueued) return;
            _saveQueued = true;
            System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(() =>
            {
                _saveQueued = false;
                var settings = AppSettingsService.Load();
                (settings.PagesPanelLists ??= [])[kind.ToString()] = new PagesPanelList
                { FoldedGroups = new(List.FoldedGroups), FavoriteOrder = new(List.FavoriteOrder), FavoritesFolded = List.FavoritesFolded };
                AppSettingsService.Save(settings);
            }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
        }

        // ---- What changed ------------------------------------------------------------------------

        internal void Check(bool force = false)
        {
            // Nobody is looking: whoever looks next reads afresh.
            if (PageTreeChanged is null) { _signature = null; PageTreeVersion++; return; }
            var signature = Signature();
            if (signature == _signature && !force) return;
            _signature = signature;
            PageTreeVersion++;
            PageTreeChanged.Invoke(this, new PageTreeChangedEventArgs(PageTreeVersion, null));
        }

        private int Signature()
        {
            var items = 0; var count = 0;
            foreach (var item in vm.DashboardOrderItems(_scope))
            {
                var shown = Document(item); count++;
                items ^= HashCode.Combine(shown.Id, shown.Title, shown.GroupId, shown.IsPinned, Modified(item), DueOf(shown));
            }
            var rest = new HashCode();
            rest.Add(items); rest.Add(count); rest.Add(State); rest.Add(vm.DashboardSortKey(_scope)); rest.Add(vm._manualOrderRevision);
            foreach (var group in GroupData) { rest.Add(group.GroupId); rest.Add(group.Name); rest.Add(group.BackgroundColor); }
            return rest.ToHashCode();
        }

        // ---- Moving --------------------------------------------------------------------------------

        public bool MovePage(Guid id, Guid? parent, Guid? group, Guid? anchor, bool after, IReadOnlySet<Guid>? selection)
            => parent is null && vm.MoveLibraryItems(kind, selection?.Contains(id) == true ? selection.ToArray() : [id], group, anchor, after);
        public bool SetFavorite(Guid id, bool favorite, Guid? anchor, bool after) => vm.SetLibraryFavorite(kind, id, favorite, anchor, after);
        public void AsOneStep(Action change) => vm.ChangeLibrary(kind, change, refresh: true);
    }
}
