using Scriblucent.Behaviors;
using System.Windows.Controls.Primitives;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Scriblucent.Animations;
using Scriblucent.Controls;
using Scriblucent.Library;
using Scriblucent.Services;
using Scriblucent.ViewModels;
using Scriblucent.Views;

namespace Scriblucent;

/// <summary>The dashboards as the window looks after them: one way for all four, following their library.</summary>
public partial class MainWindow
{
    private FrameworkElement? DashboardOf(EditorDocumentKind kind) => kind switch
    {
        EditorDocumentKind.Flashcards => FlashcardsDashboardView,
        EditorDocumentKind.Quiz => QuizzesDashboardView,
        EditorDocumentKind.MindMap => MindMapsDashboardView,
        _ => NotesDashboardView
    };

    /// <summary>A part of a dashboard by its name in the page; all four name theirs alike.</summary>
    private FrameworkElement? PartOf(EditorDocumentKind kind, string part) => DashboardOf(kind)?.FindName(part) as FrameworkElement;
    private IEnumerable<FrameworkElement?> PartsOf(string part) => DocumentKinds.All.Select(kind => PartOf(kind, part));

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
                AnimateRemovedGroupCard(PartOf(group.Kind, "GroupsItemsControl") as ItemsControl, group.GroupId);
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
                case nameof(IDocumentLibrary.IsUngroupedExpanded): Fold("UngroupedSectionBody", library.IsUngroupedExpanded); break;
                case nameof(IDocumentLibrary.HasItems) when !library.HasItems:
                    EnsureDashboardContentHostRestState(library.Scope);
                    ScheduleEmptyDashboardEnter(PartOf(library.Kind, "EmptyDashboardPanel"), library.Kind.Dashboard());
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
            InvalidateDashboardBlockLayout(PartOf(library.Kind, "UngroupedSectionBody"));
        }, DispatcherPriority.Background);
    }

    private void RefreshDashboardBlockLayouts()
    {
        if (_observedViewModel is not { } vm) return;
        EnsureExpandedSectionsNotClipped(vm);
        var library = vm.ActiveLibrary;
        if (library.HasItems) EnsureDashboardContentHostRestState(library.Scope);
        InvalidateDashboardBlockLayout(PartOf(library.Kind, "GroupsItemsControl"), PartOf(library.Kind, "UngroupedItemsControl"),
            PartOf(library.Kind, "DashboardSectionBody"), PartOf(library.Kind, "UngroupedSectionBody"),
            PartOf(library.Kind, "DashboardScrollViewer"));
        RefreshDashboardVirtualizationHosts(library.Scope);
    }

    private void ShowSectionsImmediately(IDocumentLibrary library)
        => SetSectionVisibilityImmediately(PartOf(library.Kind, "UngroupedSectionBody"), library.IsUngroupedExpanded);

    private void AllowExpandedSections(IDocumentLibrary library)
    {
        if (library.IsUngroupedExpanded && PartOf(library.Kind, "UngroupedSectionBody") is { } ungrouped) AllowExpandedSectionContent(ungrouped);
    }

    internal void SwapGroupsAndUngrouped(EditorDocumentKind kind, bool groupsFirst)
    {
        if (DataContext is not MainViewModel vm) return;
        var library = vm.LibraryOf(kind);
        if (library.GroupsFirst == groupsFirst) return;
        AnimateDashboardSectionPairSwap(PartOf(kind, "GroupsSectionContainer"), PartOf(kind, "UngroupedSectionContainer"),
            () => library.GroupsFirst = groupsFirst,
            kind.Scope(), () => ScheduleReflowVirtualizationRefresh(kind.Scope()));
    }

    internal void SwapCalendarAndDashboard(EditorDocumentKind kind, bool calendarFirst)
    {
        if (DataContext is not MainViewModel vm || vm.IsCalendarFirst == calendarFirst) return;
        AnimateDashboardSectionPairSwap(PartOf(kind, "CalendarSectionContainer"), PartOf(kind, "DashboardContentHost"),
            () => vm.IsCalendarFirst = calendarFirst, kind.Scope(), () => ScheduleReflowVirtualizationRefresh(kind.Scope()));
    }

    private static bool IsEmpty(MainViewModel? vm, EditorDocumentKind kind) => vm is not null && !vm.LibraryOf(kind).HasItems;
}
