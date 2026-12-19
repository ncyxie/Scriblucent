using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using Scriblucent.Localization;
using Scriblucent.Models;
using Scriblucent.Services;

namespace Scriblucent.ViewModels;

/// <summary>
/// What can be done to flashcards, quizzes and mind maps, each in one place for the side panel's
/// lists and their dashboards alike. Whichever of them it was done in, either can undo it and redo
/// it. Each kind has steps of its own: Ctrl+Z among the quizzes never changes a note out of sight.
/// </summary>
public partial class MainViewModel
{
    /// <summary>Where a document stands, and what these changes touch of it.</summary>
    private readonly record struct LibraryPlace(Guid Id, string Title, Guid? Group, bool Pinned, DateTime Modified, bool Trashed, DateTime? DeletedAt)
    {
        internal static LibraryPlace Of(object item) => item switch
        {
            FlashcardSetViewModel { Document: var d } => new(d.Id, d.Title, d.GroupId, d.IsPinned, d.LastModified, d.IsDeleted, d.DeletedAt),
            QuizViewModel { Document: var d } => new(d.Id, d.Title, d.GroupId, d.IsPinned, d.LastModified, d.IsDeleted, d.DeletedAt),
            MindMapViewModel { Document: var d } => new(d.Id, d.Title, d.GroupId, d.IsPinned, d.LastModified, d.IsDeleted, d.DeletedAt),
            _ => throw new ArgumentException("Not in a flat library.", nameof(item))
        };

        internal void Put(object item)
        {
            switch (item)
            {
                case FlashcardSetViewModel { Document: var d }: (d.Title, d.GroupId, d.IsPinned, d.LastModified, d.IsDeleted, d.DeletedAt) = (Title, Group, Pinned, Modified, Trashed, DeletedAt); break;
                case QuizViewModel { Document: var d }: (d.Title, d.GroupId, d.IsPinned, d.LastModified, d.IsDeleted, d.DeletedAt) = (Title, Group, Pinned, Modified, Trashed, DeletedAt); break;
                case MindMapViewModel { Document: var d }: (d.Title, d.GroupId, d.IsPinned, d.LastModified, d.IsDeleted, d.DeletedAt) = (Title, Group, Pinned, Modified, Trashed, DeletedAt); break;
            }
        }

        /// <summary>A date alone is no change: saving a document's content moves it.</summary>
        internal bool Same(LibraryPlace other) => this with { Modified = other.Modified, DeletedAt = other.DeletedAt } == other;
    }

    private sealed record LibraryGroup(string Name, int NameVersion, string Color, int? SortOrder);

    /// <summary>A library's documents and the order, sort, groups and favorites around them. The
    /// order, sort and favorites are null where a change left them alone.</summary>
    private sealed record LibraryLayout(IReadOnlyList<LibraryPlace> Items, IReadOnlyList<Guid>? Order, string? Sort,
        IReadOnlyDictionary<Guid, LibraryGroup?> Groups, IReadOnlyList<Guid>? Favorites);
    private sealed record LibraryChange(LibraryLayout Before, LibraryLayout After)
    {
        internal bool Empty => Before is { Items.Count: 0, Order: null, Sort: null, Groups.Count: 0, Favorites: null };
    }

    private sealed class LibraryHistory
    {
        public readonly List<LibraryChange> Undo = [], Redo = [];
        /// <summary>Inside a change being taken as one: what it does is that change's.</summary>
        public int Depth;
        /// <summary>When a change was asked for that the dashboard makes only once its cards have
        /// moved out of the way: undo waits for it.</summary>
        public long? Awaited;
    }

    private readonly Dictionary<EditorDocumentKind, LibraryHistory> _libraryHistories = [];
    private LibraryHistory History(EditorDocumentKind kind) => _libraryHistories.TryGetValue(kind, out var known) ? known : _libraryHistories[kind] = new();

    internal static EditorDocumentKind KindOf(DashboardMotionScope scope) => scope switch
    {
        DashboardMotionScope.Flashcards => EditorDocumentKind.Flashcards,
        DashboardMotionScope.Quizzes => EditorDocumentKind.Quiz,
        DashboardMotionScope.MindMaps => EditorDocumentKind.MindMap,
        _ => EditorDocumentKind.Note
    };

    /// <summary>The kind the dashboard in front shows.</summary>
    internal EditorDocumentKind ActiveKind => ActiveDashboard switch
    {
        DashboardFlashcards => EditorDocumentKind.Flashcards,
        DashboardQuizzes => EditorDocumentKind.Quiz,
        DashboardMindMaps => EditorDocumentKind.MindMap,
        _ => EditorDocumentKind.Note
    };

    private LibraryTree Library(EditorDocumentKind kind) => (LibraryTree)TreeSource(kind);

    // ---- What a change changed ------------------------------------------------------------------

    private LibraryLayout CaptureLibrary(EditorDocumentKind kind)
    {
        var scope = ScopeOf(kind);
        // As saving does: or a change that only saved would seem to have moved something.
        ReconcileManualOrder(scope);
        return new([.. DashboardOrderItems(scope).Concat(DashboardOrderItems(scope, trash: true)).Select(LibraryPlace.Of)], ManualOrder(scope).Ids, DashboardSortKey(scope),
            LibraryGroupData(kind).ToDictionary(g => g.GroupId, g => (LibraryGroup?)new LibraryGroup(g.Name, g.NameVersion, g.BackgroundColor, g.SortOrder)),
            Library(kind).FavoriteOrder.ToArray());
    }

    /// <summary>Only what differs, on each side. What was not there before (a copy) stands in the
    /// trash on that side: that is where undo puts it, and where redo takes it from.</summary>
    private static LibraryChange Difference(LibraryLayout before, LibraryLayout after)
    {
        var was = before.Items.ToDictionary(p => p.Id);
        var old = new List<LibraryPlace>(); var now = new List<LibraryPlace>();
        foreach (var place in after.Items)
        {
            var from = was.TryGetValue(place.Id, out var known) ? known : place with { Trashed = true, DeletedAt = null };
            if (from.Same(place)) continue;
            old.Add(from); now.Add(place);
        }
        var order = !before.Order!.SequenceEqual(after.Order!); var sort = before.Sort != after.Sort; var favorites = !before.Favorites!.SequenceEqual(after.Favorites!);
        var groups = before.Groups.Keys.Union(after.Groups.Keys).Where(id => before.Groups.GetValueOrDefault(id) != after.Groups.GetValueOrDefault(id)).ToArray();
        LibraryLayout Side(LibraryLayout side, List<LibraryPlace> items) => new(items, order ? side.Order : null, sort ? side.Sort : null,
            groups.ToDictionary(id => id, id => side.Groups.GetValueOrDefault(id)), favorites ? side.Favorites : null);
        return new(Side(before, old), Side(after, now));
    }

    private void RecordLibraryChange(EditorDocumentKind kind, LibraryChange change)
    {
        var history = History(kind);
        history.Awaited = null;
        if (change.Empty) return;
        history.Undo.Add(change);
        if (history.Undo.Count > PageStepLimit) history.Undo.RemoveAt(0);
        history.Redo.Clear();
    }

    /// <summary>A change a dashboard makes its own way, as one step that can be undone.</summary>
    private T TakeLibraryStep<T>(EditorDocumentKind kind, Func<T> change)
    {
        var history = History(kind);
        if (history.Depth > 0) return change();
        var before = CaptureLibrary(kind); T result;
        history.Depth++;
        try { result = change(); }
        finally { history.Depth--; }
        RecordLibraryChange(kind, Difference(before, CaptureLibrary(kind)));
        return result;
    }
    private void TakeLibraryStep(EditorDocumentKind kind, Action change) => TakeLibraryStep(kind, () => { change(); return true; });

    /// <summary>The same for a change in two parts with the cards' motion between them.</summary>
    private (Action Commit, Action React) AsLibraryStep(EditorDocumentKind kind, Action commit, Action react)
    {
        LibraryLayout? before = null;
        History(kind).Awaited = Environment.TickCount64;
        return (() => { before = CaptureLibrary(kind); commit(); }, () =>
        {
            react();
            if (before is not { } from) return;
            before = null; RecordLibraryChange(kind, Difference(from, CaptureLibrary(kind)));
        });
    }

    /// <summary>A change from the side panel: one step, saved at once, or not made at all
    /// (<see cref="IOException"/>). False when it changed nothing.</summary>
    private bool ChangeLibrary(EditorDocumentKind kind, Action change, bool refresh = false)
    {
        var history = History(kind);
        if (history.Depth > 0) { change(); return true; }
        var before = CaptureLibrary(kind);
        history.Depth++;
        try { change(); }
        finally { history.Depth--; }
        var made = Difference(before, CaptureLibrary(kind));
        if (made.Empty) return false;
        if (!TrySaveLibrary(kind))
        {
            ApplyLibrary(kind, made.Before, made.After); ShowLibraryChange(kind, made);
            throw new IOException(LocalizationService.GetString("LibrarySaveFailed"));
        }
        if (refresh) ShowLibraryChange(kind, made); else Library(kind).Check(force: true);
        RecordLibraryChange(kind, made);
        return true;
    }

    // ---- Undo and redo ---------------------------------------------------------------------------

    internal bool UndoStep(EditorDocumentKind kind) => kind == EditorDocumentKind.Note ? UndoPageStep() : ReplayLibrary(kind, undo: true);
    internal bool RedoStep(EditorDocumentKind kind) => kind == EditorDocumentKind.Note ? RedoPageStep() : ReplayLibrary(kind, undo: false);

    private bool ReplayLibrary(EditorDocumentKind kind, bool undo)
    {
        var history = History(kind);
        var (from, to) = undo ? (history.Undo, history.Redo) : (history.Redo, history.Undo);
        if (from.Count == 0 || history.Awaited is long since && Environment.TickCount64 - since < 3000) return false;
        var step = from[^1]; var (target, source) = undo ? (step.Before, step.After) : (step.After, step.Before);
        var live = DashboardOrderItems(ScopeOf(kind)).Select(item => LibraryPlace.Of(item).Id).ToHashSet();
        var trashed = DashboardOrderItems(ScopeOf(kind), trash: true).Select(item => LibraryPlace.Of(item).Id).ToHashSet();
        // Deleted for good since: it can no longer be taken back, and is dropped.
        if (target.Items.Any(p => !live.Contains(p.Id) && !trashed.Contains(p.Id))) { from.RemoveAt(from.Count - 1); return false; }
        // Going to the trash: one open with changes is asked about first, and may stay. So does the step.
        var leaving = target.Items.Zip(source.Items).Where(p => p.First.Trashed && !p.Second.Trashed && live.Contains(p.First.Id)).Select(p => new EditorDocumentKey(kind, p.First.Id)).ToArray();
        if (leaving.Length > 0 && EditorRemovalGuard?.Invoke(leaving) == false) return false;
        ApplyLibrary(kind, target, source);
        NormalizeLibraryGroups(kind);
        if (!TrySaveLibrary(kind))
        {
            ApplyLibrary(kind, source, target); ShowLibraryChange(kind, step);
            throw new IOException(LocalizationService.GetString("LibrarySaveFailed"));
        }
        from.RemoveAt(from.Count - 1); to.Add(step);
        ShowLibraryChange(kind, step);
        return true;
    }

    /// <summary>Puts back what differs between two sides of a change, and nothing else: what was
    /// done to the same documents since (a title typed in its editor) stays.</summary>
    private void ApplyLibrary(EditorDocumentKind kind, LibraryLayout to, LibraryLayout from)
    {
        var scope = ScopeOf(kind);
        var live = DashboardOrderItems(scope).ToDictionary(item => LibraryPlace.Of(item).Id);
        var trash = DashboardOrderItems(scope, trash: true).ToDictionary(item => LibraryPlace.Of(item).Id);
        List<object> leaving = [], returning = [];
        foreach (var (place, left) in to.Items.Zip(from.Items))
        {
            var isLive = live.TryGetValue(place.Id, out var item);
            if (!isLive && !trash.TryGetValue(place.Id, out item)) continue;
            var now = LibraryPlace.Of(item!);
            var next = now with
            {
                Title = place.Title != left.Title ? place.Title : now.Title,
                Group = place.Group != left.Group ? place.Group : now.Group,
                Pinned = place.Pinned != left.Pinned ? place.Pinned : now.Pinned,
            };
            // Its date goes back with it, unless it was edited since: then a new title dates it anew.
            next = next with { Modified = now.Modified == left.Modified ? place.Modified : next.Title != now.Title ? DateTime.Now : now.Modified };
            if (place.Trashed != left.Trashed && place.Trashed == isLive)
            {
                next = next with { Trashed = place.Trashed, DeletedAt = place.Trashed ? place.DeletedAt ?? DateTime.UtcNow : null };
                (place.Trashed ? leaving : returning).Add(item!);
            }
            next.Put(item!);
        }
        if (leaving.Count + returning.Count > 0)
            switch (kind)
            {
                case EditorDocumentKind.Flashcards: Carry(FlashcardSets, TrashedFlashcardSets, ref _flashcardBatchAddInProgress); break;
                case EditorDocumentKind.Quiz: Carry(Quizzes, TrashedQuizzes, ref _quizBatchAddInProgress); break;
                default: Carry(MindMaps, TrashedMindMaps, ref _mindMapBatchAddInProgress); break;
            }
        void Carry<T>(ObservableCollection<T> here, ObservableCollection<T> there, ref bool batch) where T : class
        {
            batch = true;
            try
            {
                RemoveManyFromObservableCollection(here, leaving.Cast<T>().ToList()); RemoveManyFromObservableCollection(there, returning.Cast<T>().ToList());
                foreach (var item in leaving.Cast<T>()) there.Add(item);
                foreach (var item in returning.Cast<T>()) here.Add(item);
            }
            finally { batch = false; }
        }
        if (to.Order is not null) ManualOrder(scope).Set(to.Order);
        if (to.Sort is not null)
            switch (kind)
            {
                case EditorDocumentKind.Flashcards: _selectedFlashcardSortOptionKey = to.Sort; break;
                case EditorDocumentKind.Quiz: _selectedQuizSortOptionKey = to.Sort; break;
                default: _selectedMindMapSortOptionKey = to.Sort; break;
            }
        foreach (var (id, data) in to.Groups) PutLibraryGroup(kind, id, data);
        if (to.Favorites is not null) Library(kind).FavoriteOrder = to.Favorites.ToList();
    }

    /// <summary>Everything that shows the library, told of a change: the dashboard, open tabs'
    /// titles, the trash and the side panel.</summary>
    private void ShowLibraryChange(EditorDocumentKind kind, LibraryChange change)
    {
        var scope = ScopeOf(kind); var touched = change.After.Items.Select(p => p.Id).ToHashSet();
        foreach (var item in DashboardOrderItems(scope).Where(item => touched.Contains(LibraryPlace.Of(item).Id)))
            switch (item)
            {
                case FlashcardSetViewModel set: set.NotifyChanged(); set.NotifyTitleChanged(); break;
                case QuizViewModel quiz: quiz.NotifyChanged(); quiz.NotifyTitleChanged(); break;
                case MindMapViewModel map: map.NotifyChanged(); map.NotifyTitleChanged(); break;
            }
        // A group kept through the change is the same one on the dashboard: told its name and colour.
        foreach (var id in change.After.Groups.Keys)
            if (LibraryGroupData(kind).FirstOrDefault(g => g.GroupId == id) is { } data)
                switch (DashboardGroup(kind, id))
                {
                    case FlashcardSetGroupViewModel group: group.Name = data.Name; group.SetBackground(data.BackgroundColor); break;
                    case QuizGroupViewModel group: group.Name = data.Name; group.SetBackground(data.BackgroundColor); break;
                    case MindMapGroupViewModel group: group.Name = data.Name; group.SetBackground(data.BackgroundColor); break;
                }
        _manualOrderRevision++;
        switch (kind)
        {
            case EditorDocumentKind.Flashcards: ApplyFlashcardPinSort(); RefreshAvailableFlashcardTags(); ApplyFlashcardFilters(rebuildGroups: false); RefreshManualOrder(scope); NotifyFlashcardSetsChanged(); break;
            case EditorDocumentKind.Quiz: ApplyQuizPinSort(); RefreshAvailableQuizTags(); ApplyQuizFilters(rebuildGroups: false); RefreshManualOrder(scope); NotifyQuizzesChanged(); break;
            default: ApplyMindMapPinSort(); RefreshAvailableMindMapTags(); ApplyMindMapFilters(rebuildGroups: false); RefreshManualOrder(scope); NotifyMindMapsChanged(); break;
        }
        RefreshCalendarScheduledNotes(); EnsureMassSelectionConsistency();
        if (change.Before.Sort is not null) SaveAppSettings();
        if (change.Before.Favorites is not null) Library(kind).SavePagePreferences();
        var titles = change.Before.Items.Zip(change.After.Items).Where(p => p.First.Title != p.Second.Title).Select(p => p.First.Id).ToHashSet();
        if (titles.Count > 0 && Application.Current?.MainWindow is MainWindow host)
            host.EditorWorkspace.ApplyRenamedTitles(kind, DashboardOrderItems(scope).Select(LibraryPlace.Of).Where(p => titles.Contains(p.Id)).Select(p => new RenameChange(p.Id, p.Title, p.Title)).ToArray());
        if (change.Before.Items.Zip(change.After.Items).Any(p => p.First.Trashed != p.Second.Trashed)) NotifyTrashChanged();
        Library(kind).Check(force: true);
    }

    private bool TrySaveLibrary(EditorDocumentKind kind) => kind switch
    {
        EditorDocumentKind.Flashcards => TrySaveFlashcardSets(),
        EditorDocumentKind.Quiz => TrySaveQuizzes(),
        _ => TrySaveMindMaps()
    };

    private void NormalizeLibraryGroups(EditorDocumentKind kind)
    {
        switch (kind)
        {
            case EditorDocumentKind.Flashcards: NormalizeFlashcardSetGroups(); break;
            case EditorDocumentKind.Quiz: NormalizeQuizGroups(); break;
            default: NormalizeMindMapGroups(); break;
        }
    }

    // ---- Groups ----------------------------------------------------------------------------------

    private IEnumerable<IDashboardGroupMetadata> LibraryGroupData(EditorDocumentKind kind) => kind switch
    {
        EditorDocumentKind.Flashcards => _flashcardSetGroupMetadata.Values,
        EditorDocumentKind.Quiz => _quizGroupMetadata.Values,
        _ => _mindMapGroupMetadata.Values
    };

    private void PutLibraryGroup(EditorDocumentKind kind, Guid id, LibraryGroup? data)
    {
        // A group still there keeps the place it has been given since.
        var place = LibraryGroupData(kind).FirstOrDefault(g => g.GroupId == id)?.SortOrder ?? data?.SortOrder;
        switch (kind)
        {
            case EditorDocumentKind.Flashcards when data is null: _flashcardSetGroupMetadata.Remove(id); break;
            case EditorDocumentKind.Quiz when data is null: _quizGroupMetadata.Remove(id); break;
            case EditorDocumentKind.MindMap when data is null: _mindMapGroupMetadata.Remove(id); break;
            case EditorDocumentKind.Flashcards: _flashcardSetGroupMetadata[id] = new() { GroupId = id, Name = data!.Name, NameVersion = data.NameVersion, BackgroundColor = data.Color, SortOrder = place }; break;
            case EditorDocumentKind.Quiz: _quizGroupMetadata[id] = new() { GroupId = id, Name = data!.Name, NameVersion = data.NameVersion, BackgroundColor = data.Color, SortOrder = place }; break;
            default: _mindMapGroupMetadata[id] = new() { GroupId = id, Name = data!.Name, NameVersion = data.NameVersion, BackgroundColor = data.Color, SortOrder = place }; break;
        }
    }

    private object? DashboardGroup(EditorDocumentKind kind, Guid id) => kind switch
    {
        EditorDocumentKind.Flashcards => FlashcardSetGroups.FirstOrDefault(g => g.GroupId == id),
        EditorDocumentKind.Quiz => QuizGroups.FirstOrDefault(g => g.GroupId == id),
        EditorDocumentKind.MindMap => MindMapGroups.FirstOrDefault(g => g.GroupId == id),
        _ => NoteGroups.FirstOrDefault(g => g.GroupId == id)
    };

    /// <summary>A group as its menu acts on it, also when its dashboard's search or filters hide it.</summary>
    internal object? GroupOf(EditorDocumentKind kind, Guid id)
    {
        if (kind == EditorDocumentKind.Note) return PageGroup(id);
        if (DashboardGroup(kind, id) is { } shown) return shown;
        if (LibraryGroupData(kind).FirstOrDefault(g => g.GroupId == id) is not { } data) return null;
        return kind switch
        {
            EditorDocumentKind.Flashcards => new FlashcardSetGroupViewModel(id, data.Name, data.BackgroundColor, FlashcardSets.Where(s => s.Document.GroupId == id)),
            EditorDocumentKind.Quiz => new QuizGroupViewModel(id, data.Name, data.BackgroundColor, Quizzes.Where(q => q.Document.GroupId == id)),
            _ => new MindMapGroupViewModel(id, data.Name, data.BackgroundColor, MindMaps.Where(m => m.Document.GroupId == id))
        };
    }

    internal static string GroupName(object group) => group switch
    {
        NoteGroupViewModel notes => notes.Name, FlashcardSetGroupViewModel sets => sets.Name,
        QuizGroupViewModel quizzes => quizzes.Name, MindMapGroupViewModel maps => maps.Name, _ => ""
    };

    internal void ColorGroup(object group, string color)
    {
        switch (group)
        {
            case NoteGroupViewModel notes: SetGroupBackgroundColor(notes, color); break;
            case FlashcardSetGroupViewModel sets: SetFlashcardSetGroupBackgroundColor(sets, color); break;
            case QuizGroupViewModel quizzes: SetQuizGroupBackgroundColor(quizzes, color); break;
            case MindMapGroupViewModel maps: SetMindMapGroupBackgroundColor(maps, color); break;
        }
    }

    internal void NameGroup(object group, string name)
    {
        switch (group)
        {
            case NoteGroupViewModel notes: RenameGroup(notes, name); break;
            case FlashcardSetGroupViewModel sets: RenameFlashcardSetGroup(sets, name); break;
            case QuizGroupViewModel quizzes: RenameQuizGroup(quizzes, name); break;
            case MindMapGroupViewModel maps: RenameMindMapGroup(maps, name); break;
        }
    }

    /// <summary>The group gone: its documents to the trash, or left ungrouped.</summary>
    internal void DisbandAnyGroup(object group, bool deleteItems)
    {
        switch (group)
        {
            case NoteGroupViewModel notes: DisbandGroup(notes, deleteItems); break;
            case FlashcardSetGroupViewModel sets: DisbandFlashcardSetGroup(sets, deleteItems); break;
            case QuizGroupViewModel quizzes: DisbandQuizGroup(quizzes, deleteItems); break;
            case MindMapGroupViewModel maps: DisbandMindMapGroup(maps, deleteItems); break;
        }
    }

    // ---- What the side panel does ------------------------------------------------------------------

    private List<object> LibraryItems(EditorDocumentKind kind, IReadOnlyCollection<Guid> ids)
        => SortedDashboardOrderItems(ScopeOf(kind)).Where(item => ids.Contains(LibraryPlace.Of(item).Id)).ToList();

    /// <summary>A new title, saved, on its card and on its open tab. Empty or unchanged titles are
    /// ignored (false).</summary>
    internal bool RenameLibraryItem(EditorDocumentKind kind, Guid id, string title)
    {
        title = title.Trim();
        if (title.Length == 0 || LibraryItem(kind, id) is not { } item || LibraryPlace.Of(item).Title == title) return false;
        return ChangeLibrary(kind, () => (LibraryPlace.Of(item) with { Title = title, Modified = DateTime.Now }).Put(item), refresh: true);
    }

    /// <summary>Documents to a group (null: none), beside <paramref name="anchor"/> when given:
    /// they are then in manual order, as when dragged on the dashboard.</summary>
    internal bool MoveLibraryItems(EditorDocumentKind kind, IReadOnlyCollection<Guid> ids, Guid? group, Guid? anchor = null, bool after = false)
    {
        var items = LibraryItems(kind, ids);
        if (items.Count == 0) return false;
        if (anchor is Guid beside && !ids.Contains(beside) && LibraryItem(kind, beside) is { } target)
            return ChangeLibrary(kind, () => ReorderDashboard(items, target, after));
        return ChangeLibrary(kind, () =>
        {
            if (group is Guid into) GetDashboardGroupName(ScopeOf(kind), into);
            foreach (var item in items) (LibraryPlace.Of(item) with { Group = group }).Put(item);
            // A group is of two or more, wherever the move was made.
            NormalizeLibraryGroups(kind);
        }, refresh: true);
    }

    /// <summary>In or out of Favorites (before or after <paramref name="anchor"/>, or last). They
    /// are the dashboard's favorites too.</summary>
    internal bool SetLibraryFavorite(EditorDocumentKind kind, Guid id, bool favorite, Guid? anchor = null, bool after = false)
    {
        if (LibraryItem(kind, id) is not { } item) return false;
        var library = Library(kind);
        ChangeLibrary(kind, () =>
        {
            if (LibraryPlace.Of(item).Pinned != favorite) ToggleLibraryPin(item);
            if (!favorite) return;
            var order = library.TreeFavorites().Select(f => f.Id).Where(f => f != id).ToList();
            order.Insert(anchor is Guid a && order.IndexOf(a) is var i and >= 0 ? i + (after ? 1 : 0) : order.Count, id);
            library.FavoriteOrder = order;
        });
        library.SavePagePreferences();
        return true;
    }

    private void ToggleLibraryPin(object item)
    {
        switch (item)
        {
            case FlashcardSetViewModel set: ToggleFlashcardSetPin(set); break;
            case QuizViewModel quiz: ToggleQuizPin(quiz); break;
            case MindMapViewModel map: ToggleMindMapPin(map); break;
        }
    }

    /// <summary>Chosen documents in or out of Favorites, as one step; new ones go last.</summary>
    internal bool SetLibraryFavorites(EditorDocumentKind kind, IReadOnlyCollection<Guid> ids, bool favorite)
    {
        var items = LibraryItems(kind, ids).Where(item => LibraryPlace.Of(item).Pinned != favorite).ToList();
        if (items.Count == 0) return false;
        return ChangeLibrary(kind, () =>
        {
            var library = Library(kind); var order = library.TreeFavorites().Select(f => f.Id).ToList();
            foreach (var item in items) (LibraryPlace.Of(item) with { Pinned = favorite }).Put(item);
            if (favorite) library.FavoriteOrder = order.Concat(items.Select(item => LibraryPlace.Of(item).Id)).Distinct().ToList();
        }, refresh: true);
    }

    /// <summary>Copies beside their originals, as their dashboard makes them.</summary>
    internal bool DuplicateLibraryItems(EditorDocumentKind kind, IReadOnlyCollection<Guid> ids)
    {
        var items = LibraryItems(kind, ids);
        if (items.Count == 0) return false;
        return ChangeLibrary(kind, () =>
        {
            switch (items[0])
            {
                case FlashcardSetViewModel set when items.Count == 1: DuplicateFlashcardSet(set); break;
                case QuizViewModel quiz when items.Count == 1: DuplicateQuiz(quiz); break;
                case MindMapViewModel map when items.Count == 1: DuplicateMindMap(map); break;
                case FlashcardSetViewModel: DuplicateFlashcardSets(items.Cast<FlashcardSetViewModel>().ToList()); break;
                case QuizViewModel: DuplicateQuizzes(items.Cast<QuizViewModel>().ToList()); break;
                case MindMapViewModel: DuplicateMindMaps(items.Cast<MindMapViewModel>().ToList()); break;
            }
        });
    }

    /// <summary>Asks before one document goes to the trash, as its dashboard does; several, as the
    /// dashboard's selection does.</summary>
    internal bool ConfirmLibraryTrash(Window? owner, EditorDocumentKind kind, IReadOnlyCollection<Guid> ids)
    {
        if (owner is null) return true;
        if (ids.Count > 1)
            return ModernDialog.ConfirmDanger(owner, LocalizationService.GetString("MassSelectDeleteSelected"), string.Format(LocalizationService.GetString("DeleteSelectedNotesConfirmation"), ids.Count),
                LocalizationService.GetString("Confirm"));
        if (ids.Count == 0 || LibraryItem(kind, ids.First()) is not { } item) return false;
        var key = kind switch { EditorDocumentKind.Flashcards => "DeleteFlashcardSet", EditorDocumentKind.Quiz => "DeleteQuiz", _ => "DeleteMindMap" };
        return ModernDialog.ConfirmDanger(owner, LocalizationService.GetString(key), string.Format(LocalizationService.GetString(key + "ConfirmationFormat"), LibraryPlace.Of(item).Title),
            LocalizationService.GetString("Confirm"));
    }

    /// <summary>Documents to the trash. False when none went (one open with changes was kept).</summary>
    internal bool TrashLibraryItems(EditorDocumentKind kind, IReadOnlyCollection<Guid> ids)
    {
        var items = LibraryItems(kind, ids);
        if (items.Count == 0 || EditorRemovalGuard?.Invoke(items.Select(item => new EditorDocumentKey(kind, LibraryPlace.Of(item).Id)).ToArray()) == false) return false;
        return ChangeLibrary(kind, () =>
        {
            switch (kind)
            {
                case EditorDocumentKind.Flashcards: CommitRemoveFlashcardSetsBatch(items.Cast<FlashcardSetViewModel>().ToList()); ApplyFlashcardSetDeleteReaction(); break;
                case EditorDocumentKind.Quiz: CommitRemoveQuizzesBatch(items.Cast<QuizViewModel>().ToList()); ApplyQuizDeleteReaction(); break;
                default: CommitRemoveMindMapsBatch(items.Cast<MindMapViewModel>().ToList()); ApplyMindMapDeleteReaction(); break;
            }
        });
    }
}
