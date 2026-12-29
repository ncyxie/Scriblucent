using System.Windows.Threading;
using Scriblucent.Localization;
using Scriblucent.Models;
using Scriblucent.Services;
using Scriblucent.ViewModels;
using static Scriblucent.Library.SortKeys;

namespace Scriblucent.Library;

/// <summary>The library as the side panel lists it: in its groups, in its dashboard's order. Only the dashboard's search and filters are not followed: the panel has a search of
/// its own.</summary>
public partial class DocumentLibrary<TDocument, TItem> : ITreeSource
{
    event EventHandler<PageTreeChangedEventArgs>? ITreeSource.PageTreeChanged
    {
        // The first to look reads it as it is now: only what changes after that is told.
        add { if (_treeChanged is null) _treeSignature = TreeSignature(); _treeChanged += value; }
        remove => _treeChanged -= value;
    }
    private EventHandler<PageTreeChangedEventArgs>? _treeChanged;
    private long _treeVersion;
    private int? _treeSignature;

    long ITreeSource.PageTreeVersion => _treeVersion;
    bool ITreeSource.Nests => false;
    bool ITreeSource.CountsDue => _kind.CountsDue;
    int ITreeSource.DueOf(ITreeItem item) => item is TDocument document ? _kind.DueIn(document) : 0;

    private TreeSourceState State => LoadFailed ? TreeSourceState.Failed : !IsReady ? TreeSourceState.Loading
        : _items.Count > 0 ? TreeSourceState.Listed : TreeSourceState.Empty;
    TreeSourceState ITreeSource.State => State;

    ITreeIndex ITreeSource.TreeIndex() => new FlatTreeIndex(_items.Select(item => item.Document));

    Comparison<ITreeItem> ITreeSource.TreeOrder()
    {
        var places = new Dictionary<Guid, int>();
        foreach (var item in Sorted(_items)) places[item.Document.Id] = places.Count;
        return (a, b) => places.GetValueOrDefault(a.Id, int.MaxValue).CompareTo(places.GetValueOrDefault(b.Id, int.MaxValue)) is var c and not 0 ? c : a.Id.CompareTo(b.Id);
    }

    IReadOnlyList<PageTreeGroup> ITreeSource.PageGroups()
    {
        var used = _items.Select(item => item.Document.GroupId).OfType<Guid>().ToHashSet();
        return [.. GroupsInOrder.Where(group => used.Contains(group.GroupId)).Select(group => new PageTreeGroup(group.GroupId, group.Name, group.BackgroundColor)),
            new PageTreeGroup(null, LocalizationService.GetString("UngroupedItems"), null)];
    }

    IReadOnlyList<ITreeItem> ITreeSource.TreeFavorites() => Favorites();
    private protected List<TDocument> Favorites()
    {
        var places = new Dictionary<Guid, int>();
        foreach (var id in List.FavoriteOrder) places.TryAdd(id, places.Count);
        return Sorted(_items).Select(item => item.Document).Where(item => item.IsPinned).OrderBy(item => places.GetValueOrDefault(item.Id, int.MaxValue)).ToList();
    }

    // ---- Remembered -----------------------------------------------------------------------------------------

    private protected virtual PagesPanelList List
    {
        get
        {
            var lists = _host.Settings.PagesPanelLists ??= [];
            if (!lists.TryGetValue(Kind.ToString(), out var list)) lists[Kind.ToString()] = list = new PagesPanelList();
            return list;
        }
    }
    /// <summary>Nothing here unfolds but groups.</summary>
    HashSet<Guid> ITreeSource.ExpandedNotePages { get; } = [];
    HashSet<Guid> ITreeSource.FoldedPageGroups => List.FoldedGroups;
    bool ITreeSource.FavoritesFolded { get => List.FavoritesFolded; set => List.FavoritesFolded = value; }

    private bool _preferencesQueued;
    /// <summary>Saved once things are quiet, as the pages' own preferences are.</summary>
    public void SavePagePreferences()
    {
        if (_preferencesQueued) return;
        _preferencesQueued = true;
        Dispatcher.CurrentDispatcher.BeginInvoke(() =>
        {
            _preferencesQueued = false;
            // Forgotten once it is gone for good; one in the trash keeps its place among them.
            if (IsReady) List.FavoriteOrder.RemoveAll(id => !_items.Concat(_trash).Any(item => item.Document.Id == id));
            var settings = AppSettingsService.Load();
            KeepPreferences(settings);
            AppSettingsService.Save(settings);
        }, DispatcherPriority.ApplicationIdle);
    }

    private protected virtual void KeepPreferences(AppSettings settings) => (settings.PagesPanelLists ??= [])[Kind.ToString()] = new PagesPanelList
        { FoldedGroups = new(List.FoldedGroups), FavoriteOrder = new(List.FavoriteOrder), FavoritesFolded = List.FavoritesFolded };

    // ---- What changed -----------------------------------------------------------------------------------------

    /// <summary>It was saved, loaded, sorted or changed: whoever lists it is told, if something they
    /// show changed.</summary>
    private void NotifyPanel()
    {
        Check();
        _host.LibraryChanged(Kind);
    }

    /// <summary>Whether anything follows its changes.</summary>
    private protected virtual bool IsFollowed => _treeChanged is not null;

    public void Check(bool force = false) => Check(force, null);
    /// <param name="only">The documents that can have changed; null when any may have.</param>
    private protected void Check(bool force, IReadOnlyCollection<Guid>? only)
    {
        // Nobody is looking: whoever looks next reads afresh.
        if (!IsFollowed) { _treeSignature = null; _treeVersion++; return; }
        var signature = TreeSignature();
        if (signature == _treeSignature && !force) return;
        _treeSignature = signature;
        _treeVersion++;
        TellTree(only);
    }

    private protected virtual void TellTree(IReadOnlyCollection<Guid>? only) => _treeChanged?.Invoke(this, new PageTreeChangedEventArgs(_treeVersion, only));

    private int TreeSignature()
    {
        var items = 0;
        // When it was edited shows only in the order. By hand or by title, saving tells nobody.
        var dated = _sections.Sort is not (SortManual or SortTitleAsc or SortTitleDesc);
        foreach (var item in _items)
            if (item.Document is var d) items ^= HashCode.Combine(d.Id, d.Title, d.ParentNoteId, d.GroupId, d.IsPinned, d.Icon, dated ? d.LastModified : default, _kind.CountsDue ? _kind.DueIn(d) : 0);
        var rest = new HashCode();
        rest.Add(items); rest.Add(_items.Count); rest.Add(State); rest.Add(_sections.Sort); rest.Add(_arranged);
        foreach (var group in GroupsInOrder) { rest.Add(group.GroupId); rest.Add(group.Name); rest.Add(group.BackgroundColor); }
        return rest.ToHashCode();
    }

    // ---- What is done there --------------------------------------------------------------------------------------

    bool ITreeSource.MovePage(Guid id, Guid? parent, Guid? group, Guid? anchor, bool after, IReadOnlySet<Guid>? selection)
        => parent is null && MoveItems(selection?.Contains(id) == true ? selection.ToArray() : [id], group, anchor, after);
    void ITreeSource.AsOneStep(Action change) => Change(change, show: true);

    private protected List<TItem> Named(IReadOnlyCollection<Guid> ids) => Sorted(_items.Where(item => ids.Contains(item.Document.Id)));

    /// <summary>A new title, saved, on its card and on its open tab. Empty or unchanged titles are
    /// ignored (false).</summary>
    public bool RenameItem(Guid id, string title)
    {
        title = title.Trim();
        if (title.Length == 0 || Find(id) is not { } item || item.Document.Title == title) return false;
        return Change(() => (item.Document.Title, item.Document.LastModified) = (title, DateTime.Now), show: true);
    }

    /// <summary>Documents to a group (null: none), beside <paramref name="anchor"/> when given: they
    /// are then in manual order, as when dragged on the dashboard.</summary>
    public bool MoveItems(IReadOnlyCollection<Guid> ids, Guid? group, Guid? anchor = null, bool after = false)
    {
        var items = Named(ids);
        if (items.Count == 0) return false;
        if (anchor is Guid beside && !ids.Contains(beside) && Find(beside) is { } target) return Change(() => ReorderNow(items, target, after));
        return Change(() =>
        {
            if (group is Guid into) EnsureGroup(into);
            foreach (var item in items) PutInGroup(item, group);
            DropSmallGroups();
        }, show: true);
    }

    /// <summary>In or out of Favorites (before or after <paramref name="anchor"/>, or last). They are
    /// the dashboard's favorites too.</summary>
    public bool SetFavorite(Guid id, bool favorite, Guid? anchor = null, bool after = false)
    {
        if (Find(id) is not { } item) return false;
        Change(() =>
        {
            if (item.Document.IsPinned != favorite) TogglePin(item);
            if (!favorite) return;
            var order = Favorites().Select(document => document.Id).Where(other => other != id).ToList();
            order.Insert(anchor is Guid beside && order.IndexOf(beside) is var at and >= 0 ? at + (after ? 1 : 0) : order.Count, id);
            List.FavoriteOrder = order;
        });
        SavePagePreferences();
        return true;
    }

    /// <summary>Several in or out of Favorites, as one step; new ones go last.</summary>
    public bool SetFavorites(IReadOnlyCollection<Guid> ids, bool favorite)
    {
        var items = Named(ids).Where(item => item.Document.IsPinned != favorite).ToList();
        if (items.Count == 0) return false;
        return Change(() =>
        {
            if (favorite) PutLastInFavorites(items);
            foreach (var item in items) item.Document.IsPinned = favorite;
        }, show: true);
    }

    private void PutLastInFavorites(IEnumerable<TItem> items)
        => List.FavoriteOrder = Favorites().Select(document => document.Id).Concat(items.Select(item => item.Document.Id)).Distinct().ToList();

    /// <summary>Copies beside their originals, as the dashboard makes them.</summary>
    public bool DuplicateItems(IReadOnlyCollection<Guid> ids)
    {
        var items = Named(ids);
        if (items.Count == 0) return false;
        return Change(() => DuplicateMany(items));
    }

    /// <summary>Documents to the trash. False when none went (one open with changes was kept).</summary>
    public bool TrashItems(IReadOnlyCollection<Guid> ids)
    {
        var items = Whole(Named(ids), _items);
        return items.Count > 0 && MayRemove(items) && Change(() =>
        {
            MoveToTrash(items);
            AfterRemoval();
        });
    }
}
