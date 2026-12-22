using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Scriblucent.Animations;
using Scriblucent.Controls;
using Scriblucent.Library;
using Scriblucent.Services;
using Scriblucent.ViewModels;

namespace Scriblucent;

public partial class MainWindow
{
    private readonly Stopwatch _dashboardFrameWait = new();
    private string? _loadingDashboard;
    private int _loadingGeneration;
    private bool _loadingDashboardViewActivated;
    private bool _loadingHandoffStarted;
    private EventHandler? _loadingRenderHandler;
    private DispatcherOperation? _loadingFinishOperation;
    private FrameworkElement? _heldDashboard;
    // The longest the cover waits for the page under it to finish its own work.
    private const int SettleLimitMs = 200;

    private bool IsLoadingDashboardActive => _loadingDashboard is not null;

    private void SyncDashboardLoadingState(MainViewModel? vm)
    {
        if (vm is null)
        {
            CancelDashboardLoading();
            return;
        }

        if (vm.IsActiveDashboardLoadFailed)
        {
            ShowDashboardLoadFailure();
            return;
        }

        DashboardLoadFailurePanel.Visibility = Visibility.Collapsed;
        DashboardLoadingShell.Visibility = Visibility.Visible;

        if (!vm.IsActiveDashboardReady)
        {
            if (!string.Equals(_loadingDashboard, vm.ActiveDashboard, StringComparison.Ordinal))
                BeginDashboardLoading(vm);
            return;
        }

        if (string.Equals(_loadingDashboard, vm.ActiveDashboard, StringComparison.Ordinal))
            WaitForDashboardFirstFrame();
        else if (_loadingDashboard is not null || DashboardLoadingLayer.Visibility == Visibility.Visible)
            CancelDashboardLoading();
    }

    private void BeginDashboardLoading(MainViewModel vm)
    {
        SurfaceMotion.Stop(DashboardLoadingLayer, MotionChannel.Presence);
        CancelLoadingCallbacks();
        _loadingGeneration++;
        _loadingDashboard = vm.ActiveDashboard;
        _loadingDashboardViewActivated = !IsLoaded || string.Equals(_lastActiveDashboard, vm.ActiveDashboard, StringComparison.Ordinal);
        _loadingHandoffStarted = false;
        DashboardLoadFailurePanel.Visibility = Visibility.Collapsed;
        DashboardLoadingShell.Visibility = Visibility.Visible;
        DashboardLoadingShell.SetLayout(BuildDashboardSkeletonLayout(vm));
        DashboardLoadingShell.Opacity = 1;
        // Loading is present before Show/first paint. A delayed fade-in exposes the unfinished page.
        DashboardLoadingLayer.Opacity = 1;
        DashboardLoadingLayer.Visibility = Visibility.Visible;
        DashboardLoadingLayer.IsHitTestVisible = true;
        LayoutRevealHost.SetIsCovered(DashboardLoadingLayer.Parent, true);
        DashboardLoadingShell.StartWave();
    }

    /// <summary>Cover the outgoing page before replacing its content with the loading page.</summary>
    private void EnterDashboardLoading(string dashboard)
    {
        ActivateDashboardUnderLoadingShell(dashboard, _loadingGeneration);
    }

    private void ActivateDashboardUnderLoadingShell(string dashboard, int generation)
    {
        if (generation != _loadingGeneration
            || !string.Equals(_loadingDashboard, dashboard, StringComparison.Ordinal)
            || !string.Equals(_observedViewModel?.ActiveDashboard, dashboard, StringComparison.Ordinal))
            return;

        SetDashboardViewImmediate(dashboard);
        _loadingDashboardViewActivated = true;
        foreach (var view in AllDashboardViews())
            if (view is not null)
                view.IsHitTestVisible = true;
        _lastActiveDashboard = dashboard;
        _dashboardTransitionActive = false;
        DashboardShadowSuspender.TryResume(DashboardTransitionShadowScope);
        Dispatcher.BeginInvoke(EnsureAllListingDashboardsInteractive, DispatcherPriority.Loaded);
    }

    private DashboardLoadingOverlay.Layout BuildDashboardSkeletonLayout(MainViewModel vm)
    {
        double Metric(string key, double fallback) => TryFindResource(key) is double value ? value : fallback;
        var common = new DashboardLoadingOverlay.Layout
        {
            ShowRecent = vm.IsRecentSectionVisible,
            ExpandRecent = vm.IsRecentSectionExpanded,
            ShowCalendar = vm.IsCalendarSectionVisible,
            ExpandCalendar = vm.IsCalendarSectionExpanded,
            CalendarFirst = vm.IsCalendarFirst
        };

        if (vm.ActiveLibrary is { } library)
        {
            // Mind maps' cards are wider, for the picture of the map.
            var card = library.Kind == EditorDocumentKind.MindMap ? "Dashboard.MindMapUngroupedCard" : "Dashboard.UngroupedCard";
            var (width, height) = library.Kind == EditorDocumentKind.MindMap ? (360, 224) : (330, 204);
            return common with
            {
                Kind = Enum.Parse<DashboardLoadingOverlay.DashboardKind>(library.Kind.Dashboard()),
                ShowContent = library.IsSectionVisible,
                ExpandContent = library.IsSectionExpanded,
                ShowGroups = library.IsGroupsVisible,
                ExpandGroups = library.IsGroupsExpanded,
                ShowUngrouped = library.IsUngroupedVisible,
                ExpandUngrouped = library.IsUngroupedExpanded,
                GroupsFirst = library.GroupsFirst,
                CardWidth = Metric(card + "Width", width),
                CardHeight = Metric(card + "Height", height)
            };
        }
        return vm.ActiveDashboard switch
        {
            DashboardNotes => common with
            {
                Kind = DashboardLoadingOverlay.DashboardKind.Notes,
                ShowContent = vm.IsNotesDashboardSectionVisible,
                ExpandContent = vm.IsNotesDashboardSectionExpanded,
                ShowGroups = vm.IsGroupsSectionVisible,
                ExpandGroups = vm.IsGroupsSectionExpanded,
                ShowUngrouped = vm.IsUngroupedSectionVisible,
                ExpandUngrouped = vm.IsUngroupedSectionExpanded,
                GroupsFirst = vm.IsGroupsFirst,
                CardWidth = DashboardVirtualizedNoteCardGrid.GridCellWidth,
                CardHeight = DashboardVirtualizedNoteCardGrid.GridCellHeight
            },
            _ => common with
            {
                Kind = DashboardLoadingOverlay.DashboardKind.Notes,
                ShowContent = true,
                ExpandContent = true,
                ShowUngrouped = true,
                ExpandUngrouped = true,
                GroupsFirst = true,
                CardWidth = DashboardVirtualizedNoteCardGrid.GridCellWidth,
                CardHeight = DashboardVirtualizedNoteCardGrid.GridCellHeight
            }
        };
    }

    private void WaitForDashboardFirstFrame()
    {
        if (_loadingHandoffStarted || _loadingRenderHandler is not null || _loadingFinishOperation is not null)
            return;
        if (!IsLoaded) { CancelDashboardLoading(); return; }
        _dashboardFrameWait.Restart();
        var generation = _loadingGeneration;
        _loadingRenderHandler = (_, _) =>
        {
            if (generation != _loadingGeneration || _loadingDashboard is null || !_loadingDashboardViewActivated)
                return;
            if (!IsVisibleDashboardViewportRealized() && _dashboardFrameWait.Elapsed < TimeSpan.FromSeconds(2))
                return;
            if (_loadingRenderHandler is not null)
                CompositionTarget.Rendering -= _loadingRenderHandler;
            _loadingRenderHandler = null;
            SettleUnderCover(generation);
        };
        CompositionTarget.Rendering += _loadingRenderHandler;
    }

    /// <summary>Finishes the page under the still cover, so none of that work lands in the fade: it is
    /// put at rest, and what that sets going runs. Then page and cover are held as pictures, and the
    /// cover fades once they are made: drawn part by part, a frame of the fade took three refreshes.</summary>
    private async void SettleUnderCover(int generation)
    {
        // Moving, the cover takes most of every frame, and the page never gets to its last work.
        DashboardLoadingShell.StopWave();
        EnsureAllDashboardContentHostsRestState();
        foreach (var scope in Enum.GetValues<DashboardMotionScope>()) EnsureRecentSectionRestState(scope);
        EnsureAllListingDashboardsInteractive();
        _loadingFinishOperation = Dispatcher.BeginInvoke(() => { }, DispatcherPriority.ApplicationIdle);
        await Task.WhenAny(_loadingFinishOperation.Task, Task.Delay(SettleLimitMs));
        if (generation != _loadingGeneration) return;
        _loadingFinishOperation = null;
        if (ResolveDashboardView(_loadingDashboard) is not { } view) { FinishDashboardLoading(generation); return; }
        CardShadowLayer.MakeWaitingPictures();
        _heldDashboard = view;
        UiMotion.BeginMotionPrep(view);
        UiMotion.BeginMotionPrep(DashboardLoadingShell);
        var frames = 0;
        _loadingRenderHandler = (_, _) =>
        {
            if (++frames < 3) return;
            CompositionTarget.Rendering -= _loadingRenderHandler;
            _loadingRenderHandler = null;
            FinishDashboardLoading(generation);
        };
        CompositionTarget.Rendering += _loadingRenderHandler;
    }

    private void ReleaseHeldDashboard()
    {
        if (_heldDashboard is not { } view) return;
        _heldDashboard = null;
        UiMotion.EndMotionPrep(view);
        UiMotion.EndMotionPrep(DashboardLoadingShell);
    }

    private bool IsVisibleDashboardViewportRealized()
    {
        var view = ResolveDashboardView(_loadingDashboard);
        if (view is null || !view.IsVisible || view.ActualWidth <= 0 || view.ActualHeight <= 0)
            return false;

        return AreVisibleCardGridsRealized(view);
    }

    private bool AreVisibleCardGridsRealized(DependencyObject node)
    {
        if (node is UIElement { IsVisible: false }) return true;
        if (node is DashboardVirtualizedCardGrid { HasItems: true } grid
            && grid.IsVisible && IsInDashboardViewport(grid) && !grid.HasRealizedContainers())
            return false;

        if (node is NoteCardControl { IsBitmapMode: false, DataContext: NoteCardViewModel note } card
            && card.IsVisible && IsInDashboardViewport(card) && !note.IsContentPreviewCached)
            return false;

        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++)
        {
            if (!AreVisibleCardGridsRealized(VisualTreeHelper.GetChild(node, i)))
                return false;
        }
        return true;
    }

    private bool IsInDashboardViewport(FrameworkElement element)
    {
        if (element.ActualWidth <= 0 || element.ActualHeight <= 0)
            return false;

        try
        {
            var bounds = element.TransformToAncestor(DashboardLoadingLayer.Parent as Visual ?? this)
                .TransformBounds(new Rect(0, 0, element.ActualWidth, element.ActualHeight));
            return bounds.IntersectsWith(new Rect(0, 0,
                DashboardLoadingLayer.ActualWidth, DashboardLoadingLayer.ActualHeight));
        }
        catch (InvalidOperationException)
        {
            return false;
        }
    }

    private void FinishDashboardLoading(int generation)
    {
        if (generation != _loadingGeneration || _loadingDashboard is null
            || _observedViewModel is not { IsActiveDashboardReady: true } vm
            || !string.Equals(vm.ActiveDashboard, _loadingDashboard, StringComparison.Ordinal)) return;
        FadeDashboardLoadingShell(generation);
    }

    private void FadeDashboardLoadingShell(int generation)
    {
        if (generation != _loadingGeneration || _loadingDashboard is null || _loadingHandoffStarted) return;
        _loadingHandoffStarted = true;
        _dashboardFrameWait.Reset();
        // Only the cover dissolves. The hydrated dashboard is already opaque and at rest.
        SurfaceMotion.Animate(DashboardLoadingLayer, 0, 180, UiMotion.InOutSine, false, () =>
        {
            if (generation == _loadingGeneration) CancelDashboardLoading();
        });
    }

    private void CancelDashboardLoading()
    {
        SurfaceMotion.Stop(DashboardLoadingLayer, MotionChannel.Presence);
        CancelLoadingCallbacks();
        _loadingGeneration++;
        _loadingDashboard = null;
        _loadingDashboardViewActivated = false;
        _loadingHandoffStarted = false;
        DashboardLoadingShell.StopWave();
        DashboardLoadingShell.Opacity = 1;
        DashboardLoadingShell.Visibility = Visibility.Visible;
        DashboardLoadFailurePanel.Visibility = Visibility.Collapsed;
        DashboardLoadingLayer.Opacity = 1;
        DashboardLoadingLayer.IsHitTestVisible = false;
        DashboardLoadingLayer.Visibility = Visibility.Collapsed;
        LayoutRevealHost.SetIsCovered(DashboardLoadingLayer.Parent, false);
        RefreshUpdateNotifications();
        (DataContext as MainViewModel)?.LoadOtherDashboards();
    }

    private void ShowDashboardLoadFailure()
    {
        if (_loadingDashboard is not null || DashboardLoadFailurePanel.Visibility != Visibility.Visible)
            CancelDashboardLoading();

        DashboardLoadingShell.Visibility = Visibility.Collapsed;
        DashboardLoadFailurePanel.Visibility = Visibility.Visible;
        DashboardLoadingLayer.Opacity = 1;
        DashboardLoadingLayer.IsHitTestVisible = true;
        DashboardLoadingLayer.Visibility = Visibility.Visible;
    }

    private void RetryDashboardLoad_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is MainViewModel vm)
            vm.RetryActiveDashboardLoad();
    }

    private void CancelLoadingCallbacks()
    {
        if (_loadingRenderHandler is not null)
            CompositionTarget.Rendering -= _loadingRenderHandler;
        _loadingRenderHandler = null;
        _loadingFinishOperation?.Abort();
        _loadingFinishOperation = null;
        _dashboardFrameWait.Reset();
        ReleaseHeldDashboard();
    }
}
