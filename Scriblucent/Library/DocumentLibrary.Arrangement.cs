using System.Collections;
using System.ComponentModel;
using System.Windows.Data;
using Scriblucent.Animations;
using Scriblucent.Services;
using Scriblucent.ViewModels;
using static Scriblucent.Library.SortKeys;

namespace Scriblucent.Library;

/// <summary>The order its items stand in, and the groups they stand in.</summary>
public sealed partial class DocumentLibrary<TDocument, TItem>
{
    private const string DefaultGroupColor = "#F8FAFF";
    private readonly ManualItemOrder _order = new();
    private readonly Dictionary<Guid, LibraryGroupData> _groupData = new();
    /// <summary>Told of one change at a time no longer, while many are made.</summary>
    private bool _quiet;

    private void Quietly(Action change)
    {
        var was = _quiet;
        _quiet = true;
        try { change(); }
        finally { _quiet = was; }
    }

    // ---- Order -----------------------------------------------------------------------------------------

    /// <summary>What an order sorts by after favorites, first to last. The dashboard's list and
    /// everything else that lists items read the same.</summary>
    private (string Path, bool Descending)[] SortedBy => _sections.Sort switch
    {
        SortLastModifiedAsc => [("Document.LastModified", false), ("Title", false)],
        SortCreatedAtDesc => [("Document.CreatedAt", true), ("Document.LastModified", true)],
        SortCreatedAtAsc => [("Document.CreatedAt", false), ("Document.LastModified", true)],
        SortTitleAsc => [("Title", false)],
        SortTitleDesc => [("Title", true)],
        var key when key == _kind.FewestFirst.Key => [("Count", false), ("Title", false)],
        var key when key == _kind.MostFirst.Key => [("Count", true), ("Title", false)],
        _ => [("Document.LastModified", true), ("Document.CreatedAt", true)]
    };

    private List<TItem> Sorted(IEnumerable<TItem> items)
    {
        var sorted = items.OrderByDescending(item => item.Document.IsPinned);
        if (_sections.Sort == SortManual) return sorted.ThenBy(item => _order.Position(item.Document.Id)).ToList();
        foreach (var (path, descending) in SortedBy)
            sorted = path switch
            {
                "Title" => descending ? sorted.ThenByDescending(item => item.Title, StringComparer.CurrentCultureIgnoreCase) : sorted.ThenBy(item => item.Title, StringComparer.CurrentCultureIgnoreCase),
                "Count" => descending ? sorted.ThenByDescending(item => item.Count) : sorted.ThenBy(item => item.Count),
                "Document.CreatedAt" => descending ? sorted.ThenByDescending(item => item.Document.CreatedAt) : sorted.ThenBy(item => item.Document.CreatedAt),
                _ => descending ? sorted.ThenByDescending(item => item.Document.LastModified) : sorted.ThenBy(item => item.Document.LastModified)
            };
        return sorted.ToList();
    }

    private void SortView()
    {
        if (View is not ListCollectionView list) return;
        list.CustomSort = _sections.Sort == SortManual ? new ByHand(_order) : null;
        if (_sections.Sort == SortManual) return;
        View.SortDescriptions.Clear();
        View.SortDescriptions.Add(new SortDescription("Document.IsPinned", ListSortDirection.Descending));
        foreach (var (path, descending) in SortedBy)
            View.SortDescriptions.Add(new SortDescription(path, descending ? ListSortDirection.Descending : ListSortDirection.Ascending));
    }

    private sealed class ByHand(ManualItemOrder order) : IComparer
    {
        public int Compare(object? x, object? y)
        {
            if (ReferenceEquals(x, y)) return 0;
            var (a, b) = (((ILibraryItem)x!).Document, ((ILibraryItem)y!).Document);
            return b.IsPinned.CompareTo(a.IsPinned) is var pinned and not 0 ? pinned : order.Position(a.Id).CompareTo(order.Position(b.Id));
        }
    }

    private Guid[] LiveAndTrashed => [.. _items.Concat(_trash).Select(item => item.Document.Id)];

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
        if (!_order.Place(shown, LiveAndTrashed, moving.Select(item => item.Document.Id).ToHashSet(), target.Document.Id, after, _sections.Sort == SortManual)) return false;
        foreach (var item in moving.Where(item => item.Document.GroupId != target.Document.GroupId))
        {
            item.Document.GroupId = target.Document.GroupId;
            item.NotifyChanged();
        }
        _sections.Sort = SortManual;
        DropSmallGroups();
        _arranged++;
        ShowArrangement();
        Save();
        _host.SaveAppSettings();
        return true;
    }

    /// <summary>How often it was arranged by hand: what stands where may differ though nothing else does.</summary>
    private int _arranged;

    private void ShowArrangement()
    {
        SortView();
        RebuildGroups();
        MarkSortOption();
        OnPropertyChanged(nameof(SortKey));
        _host.DashboardItemsChanged();
    }

    /// <summary>The items themselves in the file's order.</summary>
    private void ReorderItems() => Quietly(() =>
    {
        var ordered = Stored().ToList();
        _items.Clear();
        foreach (var item in ordered) _items.Add(item);
    });

    /// <summary>The items in the screen's order, each card moved rather than made anew.</summary>
    private void SortItems()
    {
        var ordered = Sorted(_items);
        DashboardMotionEngine.BeginPinReorder();
        try { Quietly(() => _items.ArrangeAs(ordered)); }
        finally { DashboardMotionEngine.EndPinReorder(); }
        foreach (var group in Groups) group.Items.ArrangeAs([.. Sorted(group.Items.Cast<TItem>())]);
        RefreshRecent();
    }

    // ---- Groups ------------------------------------------------------------------------------------------

    private IOrderedEnumerable<LibraryGroupData> GroupsInOrder => _groupData.Values.OrderBy(group => group.SortOrder ?? int.MaxValue);

    private LibraryGroupData EnsureGroup(Guid id)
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
    private void DropSmallGroups()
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

    private void RebuildGroups()
    {
        DashboardGroupNaming.Normalize(_groupData.Values);
        var shown = new List<LibraryGroupViewModel>();
        foreach (var group in _items.Where(item => item.Document.GroupId.HasValue).GroupBy(item => item.Document.GroupId!.Value)
            .OrderBy(group => EnsureGroup(group.Key).SortOrder).ThenByDescending(group => group.Max(item => item.Document.LastModified)).ToList())
        {
            var items = Sorted(group.Where(Matches));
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

    public bool ReorderGroups(LibraryGroupViewModel moving, LibraryGroupViewModel target, bool after)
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
    }

    /// <summary>The group gone: its items to the trash, or left ungrouped.</summary>
    public void DisbandGroup(LibraryGroupViewModel group, bool deleteItems) => Take(() =>
    {
        var items = _items.Where(item => item.Document.GroupId == group.GroupId).ToList();
        if (deleteItems)
        {
            if (!MayRemove(items)) return;
            foreach (var item in items)
            {
                _items.Remove(item);
                PutInTrash(item);
            }
            _host.NotifyTrashChanged();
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

    public bool MoveToGroup(ILibraryItem item, LibraryGroupViewModel group)
    {
        if (item.Document.GroupId == group.GroupId) return false;
        AfterMoving(item, () =>
        {
            item.Document.GroupId = group.GroupId;
            EnsureGroup(group.GroupId);
            item.NotifyChanged();
            DropSmallGroups();
            RebuildGroups();
            View.Refresh();
            Save();
            RefreshRecent();
            NotifyChanged();
        });
        return true;
    }

    public void RemoveFromGroup(ILibraryItem item)
    {
        if (item?.Document.GroupId is null) return;
        AfterMoving(item, () =>
        {
            item.Document.GroupId = null;
            item.NotifyChanged();
            DropSmallGroups();
            RebuildGroups();
            ApplyFilters();
            Save();
        });
    }

    /// <summary>A change that its card moves for first, as one step.</summary>
    private void AfterMoving(ILibraryItem item, Action change)
    {
        if (_host.MotionHost is not { } motion) { Take(change); return; }
        _history.Await();
        motion.RequestItemMove(Scope, item.Document.Id, () => Take(change));
    }
}
