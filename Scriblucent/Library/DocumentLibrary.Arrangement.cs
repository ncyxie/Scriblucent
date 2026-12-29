using System.Collections;
using System.Windows.Data;
using Scriblucent.Animations;
using Scriblucent.Services;
using Scriblucent.ViewModels;
using static Scriblucent.Library.SortKeys;

namespace Scriblucent.Library;

/// <summary>The order its items stand in, and the groups they stand in.</summary>
public partial class DocumentLibrary<TDocument, TItem>
{
    private const string DefaultGroupColor = "#F8FAFF";
    private protected readonly ManualItemOrder _order = new();
    private protected readonly Dictionary<Guid, LibraryGroupData> _groupData = new();
    /// <summary>Told of one change at a time no longer, while many are made.</summary>
    private bool _quiet;

    private protected void Quietly(Action change)
    {
        var was = _quiet;
        _quiet = true;
        try { change(); }
        finally { _quiet = was; }
    }

    // ---- Order -----------------------------------------------------------------------------------------

    /// <summary>The order things are in now, favorites first: the dashboard's list and everything else
    /// that lists them read the same.</summary>
    private sealed class InOrder(string sort, ManualItemOrder manual, (string Key, string Name)[] byCount) : IComparer<TItem>, IComparer
    {
        private readonly bool _mostFirst = byCount.Length > 0 && sort == byCount[0].Key, _fewestFirst = byCount.Length > 1 && sort == byCount[1].Key;

        int IComparer.Compare(object? x, object? y) => Compare((TItem)x!, (TItem)y!);
        public int Compare(TItem? x, TItem? y)
        {
            if (ReferenceEquals(x, y)) return 0;
            TDocument a = x!.Document, b = y!.Document;
            if (b.IsPinned.CompareTo(a.IsPinned) is var pinned and not 0) return pinned;
            if (_mostFirst || _fewestFirst) return Then(_mostFirst ? y.Count.CompareTo(x.Count) : x.Count.CompareTo(y.Count), ByTitle(x, y));
            return sort switch
            {
                SortManual => manual.Position(a.Id).CompareTo(manual.Position(b.Id)),
                SortLastModifiedAsc => a.LastModified.CompareTo(b.LastModified) is var older and not 0 ? older : ByTitle(x, y),
                SortCreatedAtDesc => Then(b.CreatedAt.CompareTo(a.CreatedAt), b.LastModified.CompareTo(a.LastModified)),
                SortCreatedAtAsc => Then(a.CreatedAt.CompareTo(b.CreatedAt), b.LastModified.CompareTo(a.LastModified)),
                SortTitleAsc => ByTitle(x, y) is var first and not 0 ? first : b.LastModified.CompareTo(a.LastModified),
                SortTitleDesc => ByTitle(y, x) is var last and not 0 ? last : b.LastModified.CompareTo(a.LastModified),
                _ => Then(b.LastModified.CompareTo(a.LastModified), b.CreatedAt.CompareTo(a.CreatedAt))
            };
        }
        private static int Then(int first, int second) => first != 0 ? first : second;
        private static int ByTitle(TItem x, TItem y) => StringComparer.CurrentCultureIgnoreCase.Compare(x.Title, y.Title);
    }

    private InOrder Order => new(_sections.Sort, _order, _kind.ByCount);
    private protected List<TItem> Sorted(IEnumerable<TItem> items) => [.. items.Order(Order)];

    private void SortView()
    {
        if (View is ListCollectionView list) list.CustomSort = Order;
    }

    private protected Guid[] LiveAndTrashed => [.. _items.Concat(_trash).Select(item => item.Document.Id)];

    private void ReconcileOrder()
    {
        if (!_order.HasOrder && _sections.Sort == SortManual) _order.Set(LiveAndTrashed);
        else _order.Reconcile(LiveAndTrashed);
    }

    /// <summary>Manual order begins as the order things were in.</summary>
    private void EnsureManualOrder()
    {
        if (_order.HasOrder) { ReconcileOrder(); return; }
        _order.Set(Sorted(_items).Concat(_trash).Select(item => item.Document.Id));
        Save();
    }

    public bool Reorder(IReadOnlyList<ILibraryItem> moving, ILibraryItem target, bool after) => Take(() => ReorderNow(moving, target, after));
    private bool ReorderNow(IReadOnlyList<ILibraryItem> moving, ILibraryItem target, bool after)
    {
        if (target is not TItem beside || !_items.Contains(beside) || moving.Any(item => item is not TItem mine || !_items.Contains(mine))) return false;
        var shown = Sorted(_items).Select(item => new OrderedItem(item.Document.Id, item.Document.GroupId, item.Document.IsPinned)).ToArray();
        // Favorites stand first wherever they are: of both kinds only those like the target get a place beside it.
        var placed = _order.Place(shown, LiveAndTrashed, moving.Where(item => item.IsPinned == target.IsPinned).Select(item => item.Document.Id).ToHashSet(), target.Document.Id, after, _sections.Sort == SortManual);
        var joining = moving.Where(item => item.Document.GroupId != target.Document.GroupId).ToList();
        if (!placed && joining.Count == 0) return false;
        foreach (var item in joining)
        {
            PutInGroup((TItem)item, target.Document.GroupId);
            item.NotifyChanged();
        }
        if (placed) _sections.Sort = SortManual;
        DropSmallGroups();
        _arranged++;
        ShowArrangement();
        Save();
        _host.SaveAppSettings();
        return true;
    }

    /// <summary>How often it was arranged by hand: what stands where may differ though nothing else does.</summary>
    private int _arranged;

    /// <param name="only">The one document it is about, when it is one.</param>
    private void ShowArrangement(TItem? only = null)
    {
        if (only is null) SortView(); else PlaceCard(only);
        RebuildGroups();
        MarkSortOption();
        OnPropertyChanged(nameof(SortKey));
        _host.DashboardItemsChanged();
    }

    /// <summary>One was edited: only its card goes to its new place, or every pause in typing would make all of them anew.</summary>
    private protected void ShowEdited(TItem item)
    {
        if (HasFilters) { ApplyFilters(); return; }
        PlaceCard(item);
        RefreshRecent();
    }

    /// <summary>One card to where it stands now, the others left as they are.</summary>
    private void PlaceCard(TItem item)
    {
        if (View is ListCollectionView list)
        {
            list.EditItem(item);
            list.CommitEdit();
        }
        if (Groups.FirstOrDefault(group => group.GroupId == item.Document.GroupId) is { } shown) shown.Items.ArrangeAs([.. Sorted(shown.Items.Cast<TItem>())]);
    }

    private void PlacePinned(TItem item)
    {
        DashboardMotionEngine.BeginPinReorder();
        try { PlaceCard(item); }
        finally { DashboardMotionEngine.EndPinReorder(); }
        RefreshRecent();
    }

    // ---- Groups ------------------------------------------------------------------------------------------

    /// <summary>Into a group, or out of one (null).</summary>
    private protected virtual void PutInGroup(TItem item, Guid? group) => item.Document.GroupId = group;

    private IOrderedEnumerable<LibraryGroupData> GroupsInOrder => _groupData.Values.OrderBy(group => group.SortOrder ?? int.MaxValue);

    private protected LibraryGroupData EnsureGroup(Guid id)
    {
        if (!_groupData.TryGetValue(id, out var group))
            _groupData[id] = group = new LibraryGroupData
            {
                GroupId = id, Name = DashboardGroupNaming.NextName(_groupData.Values), NameVersion = DashboardGroupNaming.Version, BackgroundColor = DefaultGroupColor
            };
        group.SortOrder ??= _groupData.Values.Max(other => other.SortOrder ?? -1) + 1;
        return group;
    }

    string IDocumentLibrary.NameOfGroup(Guid id) => EnsureGroup(id).Name;

    /// <summary>A group is of two or more: one alone stands by itself again.</summary>
    private protected void DropSmallGroups()
    {
        var small = _items.Where(item => item.Document.GroupId.HasValue).GroupBy(item => item.Document.GroupId!.Value).Where(group => group.Count() < 2).ToList();
        foreach (var group in small)
        {
            foreach (var item in group)
            {
                item.Document.GroupId = null;
                item.NotifyChanged();
            }
            _groupData.Remove(group.Key);
        }
        if (small.Count > 0) View.Refresh();
    }

    private protected void RebuildGroups()
    {
        DashboardGroupNaming.Normalize(_groupData.Values);
        var shown = new List<LibraryGroupViewModel>();
        foreach (var group in _items.Where(item => item.Document.GroupId.HasValue).GroupBy(item => item.Document.GroupId!.Value)
            .OrderByDescending(group => group.Max(item => item.Document.LastModified)).OrderBy(group => EnsureGroup(group.Key).SortOrder).ToList())
        {
            var items = Sorted(group.Where(Shows));
            if (items.Count > 0) shown.Add(MakeGroup(EnsureGroup(group.Key), items, _host.GetGroupDisclosure(Scope, group.Key)));
        }
        var staying = shown.Select(group => group.GroupId).ToHashSet();
        // Filters and changes can come while the leaving ones fade: they are read afresh after it.
        if (_host.TryAnimateGroupRemovals(Scope, Groups.Select(group => group.GroupId).Where(id => !staying.Contains(id)).ToList(), RebuildGroups)) return;

        for (var i = Groups.Count - 1; i >= 0; i--)
            if (!staying.Contains(Groups[i].GroupId)) Groups.RemoveAt(i);
        for (var i = 0; i < shown.Count; i++)
        {
            var known = Groups.FirstOrDefault(group => group.GroupId == shown[i].GroupId);
            if (known is null) { Groups.Insert(Math.Min(i, Groups.Count), shown[i]); continue; }
            if (Groups.IndexOf(known) is var at && at != i) Groups.Move(at, i);
            known.Items.ArrangeAs(shown[i].Items);
        }
        OnPropertyChanged(nameof(HasGroups));
        NotifyHasUngroupedChanged();
        _host.DashboardItemsChanged();
    }

    private LibraryGroupViewModel MakeGroup(LibraryGroupData data, IEnumerable<ILibraryItem> items, GroupDisclosureState? disclosure = null)
        => new(Kind, data.GroupId, data.Name, data.BackgroundColor, items, disclosure);

    /// <summary>A group as its menu acts on it, also when its dashboard's search or filters hide it.</summary>
    public LibraryGroupViewModel? GroupOf(Guid id) => Groups.FirstOrDefault(group => group.GroupId == id)
        ?? (_groupData.TryGetValue(id, out var data) ? MakeGroup(data, _items.Where(item => item.Document.GroupId == id)) : null);

    public bool RenameGroup(LibraryGroupViewModel group, string name) => Take(() =>
    {
        name = (name ?? string.Empty).Trim();
        if (name.Length == 0) return false;
        var data = EnsureGroup(group.GroupId);
        data.Name = group.Name = name;
        data.NameVersion = DashboardGroupNaming.Version;
        Save();
        return true;
    });

    public bool ColorGroup(LibraryGroupViewModel group, string color) => Take(() =>
    {
        if (string.IsNullOrWhiteSpace(color)) return false;
        EnsureGroup(group.GroupId).BackgroundColor = color;
        group.SetBackground(color);
        Save();
        return true;
    });

    public bool ReorderGroups(LibraryGroupViewModel moving, LibraryGroupViewModel target, bool after) => Take(() =>
    {
        if (ReferenceEquals(moving, target) || !Groups.Contains(moving) || !Groups.Contains(target)) return false;
        var ids = GroupsInOrder.Select(group => group.GroupId).ToList();
        var moved = ItemOrdering.Move(ids, new HashSet<Guid> { moving.GroupId }, target.GroupId, after);
        if (moved.SequenceEqual(ids)) return false;
        for (var i = 0; i < moved.Count; i++) _groupData[moved[i]].SortOrder = i;
        _arranged++;
        Groups.ArrangeAs([.. Groups.OrderBy(group => _groupData[group.GroupId].SortOrder)]);
        Save();
        return true;
    });

    /// <summary>The group gone: its items to the trash, or left ungrouped.</summary>
    public void DisbandGroup(LibraryGroupViewModel group, bool deleteItems) => Take(() =>
    {
        var items = _items.Where(item => item.Document.GroupId == group.GroupId).ToList();
        if (deleteItems)
        {
            if (!MayRemove(items)) return;
            MoveToTrash(items);
        }
        else
            foreach (var item in items)
            {
                item.Document.GroupId = null;
                item.NotifyChanged();
            }
        _groupData.Remove(group.GroupId);
        DropSmallGroups();
        RebuildGroups();
        ApplyFilters();
        Save();
    });

    public bool MoveToGroup(IReadOnlyList<ILibraryItem> items, Guid? group)
    {
        var moving = items.Where(item => item.Document.GroupId != group).Cast<TItem>().ToList();
        if (moving.Count == 0) return false;
        // Where it stands is no edit of it: its date stays.
        AfterMoving(moving, () =>
        {
            if (group is { } id) EnsureGroup(id);
            foreach (var item in moving)
            {
                PutInGroup(item, group);
                item.NotifyChanged();
            }
            AfterGrouping();
        });
        return true;
    }

    /// <summary>A change that its cards move for first, as one step.</summary>
    private void AfterMoving(IReadOnlyList<TItem> items, Action change)
    {
        if (_host.MotionHost is not { } motion) { Take(change); return; }
        _history.Await();
        motion.RequestItemMoves(Scope, [.. items.Select(item => item.Document.Id)], () => Take(change));
    }
}
