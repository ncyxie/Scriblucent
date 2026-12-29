using System.Collections;
using Scriblucent.Library;
using Scriblucent.Services;
using static Scriblucent.Library.SortKeys;

namespace Scriblucent.ViewModels;

public partial class MainViewModel
{
    private readonly ManualItemOrder _noteManualOrder = new();
    private int _manualOrderRevision;

    /// <summary>A card on a dashboard, a note's or a library's, by what dragging and choosing need.</summary>
    internal readonly record struct DashboardOrderItem(EditorDocumentKind Kind, Guid Id, Guid? Group, bool Pinned)
    {
        public static DashboardOrderItem From(object item) => item switch
        {
            NoteCardViewModel { Document: var note } => new(EditorDocumentKind.Note, note.Id, note.GroupId, note.IsPinned),
            ILibraryItem { Document: var document } card => new(card.Kind, document.Id, document.GroupId, document.IsPinned),
            _ => throw new ArgumentException("Not a dashboard item.", nameof(item))
        };
    }

    private IEnumerable<Guid> LiveAndTrashedPages => Notes.Concat(TrashedNotes).Select(note => note.Document.Id);
    private void ReconcileManualOrder()
    {
        if (!_noteManualOrder.HasOrder && _selectedSortOptionKey == SortManual) _noteManualOrder.Set(LiveAndTrashedPages);
        else _noteManualOrder.Reconcile(LiveAndTrashedPages);
    }
    private void EnsureManualOrder()
    {
        if (_noteManualOrder.HasOrder) { ReconcileManualOrder(); return; }
        _noteManualOrder.Set(SortNotes(Notes).Concat(TrashedNotes).Select(note => note.Document.Id));
        SaveNotes();
    }

    private sealed class ManualNoteComparer(ManualItemOrder order) : IComparer
    {
        public int Compare(object? x, object? y)
        {
            if (ReferenceEquals(x, y)) return 0;
            var (left, right) = (((NoteCardViewModel)x!).Document, ((NoteCardViewModel)y!).Document);
            var pinned = right.IsPinned.CompareTo(left.IsPinned);
            return pinned != 0 ? pinned : order.Position(left.Id).CompareTo(order.Position(right.Id));
        }
    }

    internal IReadOnlyList<object> DashboardDragItems(object source)
    {
        var item = DashboardOrderItem.From(source);
        if (!IsMassSelectMode || !DashboardSelection.Contains(item.Id)) return [source];
        IEnumerable<object> all = LibraryOf(item.Kind) is { } library ? library.InOrder : SortNotes(Notes);
        var selected = all.Where(value => DashboardSelection.Contains(DashboardOrderItem.From(value).Id)).ToArray();
        if (selected.All(value => DashboardOrderItem.From(value) is var other && other.Group == item.Group && other.Pinned == item.Pinned)) return selected;
        _dashboardSelectionScope?.ReportReorderStatus();
        return [];
    }
    internal bool CanReorderDashboard(IReadOnlyList<object> moving, object target)
    {
        if (moving.Count == 0 || moving.Contains(target)) return false;
        var destination = DashboardOrderItem.From(target); var first = DashboardOrderItem.From(moving[0]);
        return moving.All(value => DashboardOrderItem.From(value) is var item && item.Kind == destination.Kind
            && item.Pinned == destination.Pinned && item.Group == first.Group);
    }
    internal bool TryReorderDashboard(IReadOnlyList<object> moving, object target, bool after)
    {
        if (!CanReorderDashboard(moving, target)) return false;
        if (target is ILibraryItem item) return LibraryOf(item.Kind)!.Reorder([.. moving.Cast<ILibraryItem>()], item, after);
        bool done = false;
        TakePageStep(() => done = ReorderNotes([.. moving.Cast<NoteCardViewModel>()], (NoteCardViewModel)target, after));
        return done;
    }
    private bool ReorderNotes(IReadOnlyList<NoteCardViewModel> moving, NoteCardViewModel target, bool after)
    {
        var shown = SortNotes(Notes);
        var live = shown.ToHashSet();
        if (!live.Contains(target) || moving.Any(note => !live.Contains(note))) return false;
        if (!_noteManualOrder.Place([.. shown.Select(note => new OrderedItem(note.Document.Id, note.Document.GroupId, note.Document.IsPinned))], [.. LiveAndTrashedPages],
            moving.Select(note => note.Document.Id).ToHashSet(), target.Document.Id, after, _selectedSortOptionKey == SortManual)) return false;
        foreach (var note in moving)
            if (note.Document.GroupId != target.Document.GroupId) AssignPageGroup(note.Document, target.Document.GroupId);
        _selectedSortOptionKey = SortManual;
        NormalizeGroups();
        _manualOrderRevision++;
        RefreshManualOrder();
        SaveNotes(); SaveAppSettings();
        return true;
    }
    private void RefreshManualOrder()
    {
        ApplySortToUngroupedView(); RebuildGroups(); UpdateSortOptionSelection();
        OnPropertyChanged(nameof(SortButtonText));
        OnPropertyChanged(nameof(ActiveSortButtonText));
        _dashboardSelectionScope?.RefreshItems();
    }

    internal ItemReorderAdapter CreateDashboardReorderAdapter(bool groups) => groups
        ? new(this, "dashboard-groups", source => IsDashboardGroup(source) ? [source] : [],
            (moving, target) => moving.Count == 1 && IsDashboardGroup(target) && moving[0].GetType() == target.GetType() && !ReferenceEquals(moving[0], target),
            TryReorderDashboardGroups, () => IsActiveDashboardReady)
        : new(this, "dashboard-items", DashboardDragItems,
            (moving, target) => moving.Count > 0 && DashboardOrderItem.From(moving[0]) is var first
                && DashboardOrderItem.From(target) is var destination && first.Kind == destination.Kind && first.Pinned == destination.Pinned,
            TryReorderDashboard, () => IsActiveDashboardReady, CanTakeIn, TryTakeIn);

    /// <summary>A card's middle: a page takes others into it, as in the tree; any other card makes a group with them.</summary>
    private bool? CanTakeIn(IReadOnlyList<object> moving, object target) => target switch
    {
        NoteCardViewModel => CanNestPages(moving, target),
        ILibraryItem card when moving.All(item => item is ILibraryItem) && LibraryOf(card.Kind)!.CanGroupWith([.. moving.Cast<ILibraryItem>()], card) => true,
        _ => null
    };
    private bool TryTakeIn(IReadOnlyList<object> moving, object target) => target is ILibraryItem card
        ? moving.All(item => item is ILibraryItem) && LibraryOf(card.Kind)!.GroupWith([.. moving.Cast<ILibraryItem>()], card)
        : TryNestPages(moving, target);

    private bool? CanNestPages(IReadOnlyList<object> moving, object target)
        => target is not NoteCardViewModel parent ? null
            : PageHierarchy() is var index && moving.All(item => item is NoteCardViewModel page && index.CanMove(page.Document.Id, parent.Document.Id));

    /// <summary>Pages dropped on a page's card become its subpages, and it stands open in the tree.</summary>
    internal bool TryNestPages(IReadOnlyList<object> moving, object target)
    {
        if (CanNestPages(moving, target) != true) return false;
        var pages = moving.Cast<NoteCardViewModel>().Select(page => page.Document.Id).ToHashSet(); var parent = ((NoteCardViewModel)target).Document.Id;
        if (!MovePage(pages.First(), parent, selection: pages)) return false;
        if (ExpandedNotePages.Add(parent)) { SavePagePreferences(); NotifyPageTreeChanged(); }
        // Their cards have left the dashboard: a choice of pages no longer shown would be acted on unseen.
        if (IsMassSelectMode) DashboardSelection.End();
        return true;
    }

    internal static bool IsDashboardGroup(object item) => item is NoteGroupViewModel or LibraryGroupViewModel;
    internal bool TryReorderDashboardGroups(IReadOnlyList<object> moving, object target, bool after)
    {
        if (moving.Count != 1) return false;
        if (moving[0] is LibraryGroupViewModel one && target is LibraryGroupViewModel other) return LibraryOf(one.Kind)!.ReorderGroups(one, other, after);
        if (moving[0] is not NoteGroupViewModel group || target is not NoteGroupViewModel beside || ReferenceEquals(group, beside)
            || !NoteGroups.Contains(group) || !NoteGroups.Contains(beside)) return false;
        var ids = _groupMetadata.Values.OrderBy(item => item.SortOrder ?? int.MaxValue).Select(item => item.GroupId).ToList();
        var result = ItemOrdering.Move(ids, new HashSet<Guid> { group.GroupId }, beside.GroupId, after);
        if (result.SequenceEqual(ids)) return false;
        for (int i = 0; i < result.Count; i++) EnsureGroupMetadata(result[i]).SortOrder = i;
        _manualOrderRevision++;
        NoteGroups.ArrangeAs([.. NoteGroups.OrderBy(item => _groupMetadata[item.GroupId].SortOrder)]);
        SaveNotes();
        return true;
    }
}
