using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Scriblucent.Animations;
using Scriblucent.Library;
using Scriblucent.Services;
using Scriblucent.ViewModels;

namespace Scriblucent;

/// <summary>The dashboards of flashcards, quizzes and mind maps, as the window looks after them:
/// one way for all three, following their library.</summary>
public partial class MainWindow
{
    /// <summary>A part of a library's dashboard. They are named alike, each after its kind.</summary>
    private FrameworkElement? PartOf(EditorDocumentKind kind, string part)
        => FindDashboardName((kind == EditorDocumentKind.Flashcards ? "Flashcard" : kind.ToString()) + part) as FrameworkElement;
    private FrameworkElement? EmptyPanelOf(EditorDocumentKind kind) => FindDashboardName(kind.Dashboard() + "EmptyDashboardPanel") as FrameworkElement;

    private void FollowLibraries(MainViewModel vm, bool follow)
    {
        foreach (var library in vm.Libraries)
        {
            var items = (INotifyCollectionChanged)library.Items;
            if (follow)
            {
                library.PropertyChanged += Library_PropertyChanged;
                items.CollectionChanged += ViewModel_DashboardCollectionChanged;
                library.Groups.CollectionChanged += Library_GroupsChanged;
            }
            else
            {
                library.PropertyChanged -= Library_PropertyChanged;
                items.CollectionChanged -= ViewModel_DashboardCollectionChanged;
                library.Groups.CollectionChanged -= Library_GroupsChanged;
            }
        }
    }

    private void Library_GroupsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e is { Action: NotifyCollectionChangedAction.Remove, OldItems: { } gone } && !ShouldSkipGroupRemoveAnimation)
            foreach (LibraryGroupViewModel group in gone)
                AnimateRemovedGroupCard(PartOf(group.Kind, "DashboardGroupsItemsControl") as ItemsControl, group.GroupId);
        QueueDashboardLayoutRefresh();
    }

    private void Library_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is not IDocumentLibrary library) return;
        Dispatcher.Invoke(() =>
        {
            void Fold(string part, bool expanded) => AnimateSectionVisibility(PartOf(library.Kind, part), expanded,
                () => ScheduleVirtualizationRefreshAfterSectionAnimation(() => RefreshDashboardVirtualizationHosts(library.Scope)));
            switch (e.PropertyName)
            {
                case nameof(IDocumentLibrary.IsSectionExpanded): Fold("GroupsSectionBody", library.IsSectionExpanded); break;
                case nameof(IDocumentLibrary.IsGroupsExpanded): Fold("DashboardGroupsSectionBody", library.IsGroupsExpanded); break;
                case nameof(IDocumentLibrary.IsUngroupedExpanded): Fold("DashboardUngroupedSectionBody", library.IsUngroupedExpanded); break;
                case nameof(IDocumentLibrary.HasItems) when !library.HasItems:
                    EnsureDashboardContentHostRestState(library.Scope);
                    ScheduleEmptyDashboardEnter(EmptyPanelOf(library.Kind), library.Kind.Dashboard());
                    break;
                case nameof(IDocumentLibrary.HasItems) or nameof(IDocumentLibrary.HasGroups): QueueDashboardLayoutRefresh(); break;
                case nameof(IDocumentLibrary.HasUngrouped): QueueUngroupedLayoutRefresh(library); break;
            }
            if (DataContext is MainViewModel vm) RefreshLoadingLayout(vm);
        });
    }

    private readonly HashSet<EditorDocumentKind> _ungroupedRefreshQueued = [];
    private void QueueUngroupedLayoutRefresh(IDocumentLibrary library)
    {
        if (_dashboardTransitionActive || DashboardMotionEngine.ShouldDeferVirtualizationRefresh(library.Scope) || !_ungroupedRefreshQueued.Add(library.Kind)) return;
        Dispatcher.BeginInvoke(() =>
        {
            _ungroupedRefreshQueued.Remove(library.Kind);
            InvalidateDashboardBlockLayout(PartOf(library.Kind, "DashboardUngroupedSectionBody"));
        }, DispatcherPriority.Background);
    }

    private void RefreshDashboardBlockLayouts()
    {
        if (_observedViewModel is not { } vm) return;
        EnsureExpandedSectionsNotClipped(vm);
        if (vm.ActiveLibrary is not { } library) return;
        if (library.HasItems) EnsureDashboardContentHostRestState(library.Scope);
        InvalidateDashboardBlockLayout(PartOf(library.Kind, "DashboardGroupsItemsControl"), PartOf(library.Kind, "DashboardUngroupedItemsControl"),
            PartOf(library.Kind, "GroupsSectionBody"), PartOf(library.Kind, "DashboardGroupsSectionBody"), PartOf(library.Kind, "DashboardUngroupedSectionBody"),
            FindDashboardName(library.Kind.Dashboard() + "ScrollViewer") as FrameworkElement);
        RefreshDashboardVirtualizationHosts(library.Scope);
    }

    private void ShowSectionsImmediately(IDocumentLibrary library)
    {
        SetSectionVisibilityImmediately(PartOf(library.Kind, "GroupsSectionBody"), library.IsSectionExpanded);
        SetSectionVisibilityImmediately(PartOf(library.Kind, "DashboardGroupsSectionBody"), library.IsGroupsExpanded);
        SetSectionVisibilityImmediately(PartOf(library.Kind, "DashboardUngroupedSectionBody"), library.IsUngroupedExpanded);
    }

    private void AllowExpandedSections(IDocumentLibrary library)
    {
        if (library.IsGroupsExpanded && PartOf(library.Kind, "DashboardGroupsSectionBody") is { } groups) AllowExpandedSectionContent(groups);
        if (library.IsUngroupedExpanded && PartOf(library.Kind, "DashboardUngroupedSectionBody") is { } ungrouped) AllowExpandedSectionContent(ungrouped);
    }

    private void SwapGroupsAndUngrouped(EditorDocumentKind kind, bool groupsFirst)
    {
        if ((DataContext as MainViewModel)?.LibraryOf(kind) is not { } library || library.GroupsFirst == groupsFirst) return;
        AnimateDashboardSectionPairSwap(PartOf(kind, "DashboardGroupsSectionContainer"), PartOf(kind, "DashboardUngroupedSectionContainer"),
            () => library.GroupsFirst = groupsFirst, library.Scope, () => ScheduleReflowVirtualizationRefresh(library.Scope));
    }

    private void SwapCalendarAndDashboard(EditorDocumentKind kind, bool calendarFirst)
    {
        if (DataContext is not MainViewModel vm || vm.IsCalendarFirst == calendarFirst) return;
        AnimateDashboardSectionPairSwap(PartOf(kind, "CalendarSectionContainer"), FindDashboardName(kind.Dashboard() + "DashboardContentHost") as FrameworkElement,
            () => vm.IsCalendarFirst = calendarFirst, kind.Scope(), () => ScheduleReflowVirtualizationRefresh(kind.Scope()));
    }

    private static bool IsEmpty(MainViewModel? vm, EditorDocumentKind kind) => vm is not null && !(vm.LibraryOf(kind)?.HasItems ?? vm.HasNotes);

    /// <summary>The library's item a card, a button or a menu stands for.</summary>
    private static ILibraryItem? ItemOf(object sender)
    {
        if (sender is not FrameworkElement element) return null;
        var placed = ((element as MenuItem)?.Parent as ContextMenu)?.PlacementTarget as FrameworkElement;
        return element.DataContext as ILibraryItem ?? element.Tag as ILibraryItem ?? placed?.DataContext as ILibraryItem;
    }

    private void WithItem(object sender, Action<IDocumentLibrary, ILibraryItem> run)
    {
        if (DataContext is MainViewModel vm && ItemOf(sender) is { } item) run(vm.LibraryOf(item.Kind)!, item);
    }
}
