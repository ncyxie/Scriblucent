using Scriblucent.Library;
using Scriblucent.Services;

namespace Scriblucent.ViewModels;

/// <summary>Cards and groups dragged on a dashboard.</summary>
public partial class MainViewModel
{
    /// <summary>What a dragged card carries: itself, or all that are chosen when it is one of them.</summary>
    internal IReadOnlyList<ILibraryItem> DashboardDragItems(ILibraryItem source)
    {
        if (!IsMassSelectMode || !DashboardSelection.Contains(source.Document.Id)) return [source];
        var selected = LibraryOf(source.Kind).InOrder.Where(item => DashboardSelection.Contains(item.Document.Id)).ToArray();
        if (selected.All(item => item.Document.GroupId == source.Document.GroupId && item.IsPinned == source.IsPinned)) return selected;
        _dashboardSelectionScope?.ReportReorderStatus();
        return [];
    }

    internal static bool CanReorderDashboard(IReadOnlyList<object> moving, object target)
        => moving.Count > 0 && !moving.Contains(target) && target is ILibraryItem beside && moving[0] is ILibraryItem first
            && moving.All(one => one is ILibraryItem item && item.Kind == beside.Kind && item.IsPinned == beside.IsPinned && item.Document.GroupId == first.Document.GroupId);

    internal bool TryReorderDashboard(IReadOnlyList<object> moving, object target, bool after)
        => CanReorderDashboard(moving, target) && target is ILibraryItem beside && LibraryOf(beside.Kind).Reorder([.. moving.Cast<ILibraryItem>()], beside, after);

    internal ItemReorderAdapter CreateDashboardReorderAdapter(bool groups) => groups
        ? new(this, "dashboard-groups", source => source is LibraryGroupViewModel ? [source] : [],
            (moving, target) => moving.Count == 1 && moving[0] is LibraryGroupViewModel group && target is LibraryGroupViewModel beside && group.Kind == beside.Kind && group != beside,
            TryReorderDashboardGroups, () => IsActiveDashboardReady)
        : new(this, "dashboard-items", source => source is ILibraryItem item ? DashboardDragItems(item) : [],
            (moving, target) => moving.Count > 0 && moving[0] is ILibraryItem first && target is ILibraryItem beside && first.Kind == beside.Kind && first.IsPinned == beside.IsPinned,
            TryReorderDashboard, () => IsActiveDashboardReady,
            // A card's middle makes a group with what is dropped on it.
            (moving, target) => target is ILibraryItem card && moving.All(item => item is ILibraryItem) && LibraryOf(card.Kind).CanGroupWith([.. moving.Cast<ILibraryItem>()], card),
            (moving, target) => target is ILibraryItem card && moving.All(item => item is ILibraryItem) && LibraryOf(card.Kind).GroupWith([.. moving.Cast<ILibraryItem>()], card));

    internal bool TryReorderDashboardGroups(IReadOnlyList<object> moving, object target, bool after)
        => moving is [LibraryGroupViewModel group] && target is LibraryGroupViewModel beside && LibraryOf(group.Kind).ReorderGroups(group, beside, after);
}
