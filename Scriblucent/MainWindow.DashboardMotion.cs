using System.Linq;
using System.Threading;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Scriblucent.Animations;
using Scriblucent.Behaviors;
using Scriblucent.Library;
using Scriblucent.Services;
namespace Scriblucent;

public partial class MainWindow : IDashboardMotionHost
{
    private readonly Dictionary<DashboardMotionScope, DashboardMotionEngine> _dashboardMotionEngines = new();
    private readonly HashSet<DashboardMotionScope> _pendingGeometryCorrections = new();
    private bool _skipGroupRemoveAnimation;

    private DashboardMotionEngine EnsureDashboardMotionEngine(DashboardMotionScope scope)
    {
        if (!_dashboardMotionEngines.TryGetValue(scope, out var engine))
        {
            engine = new DashboardMotionEngine(Dispatcher, scope);
            _dashboardMotionEngines[scope] = engine;
        }

        engine.OnCollectionLayoutChanged = () => RefreshVirtualizationViewportForScope(scope);

        var kind = scope.Kind();
        // Notes' sections above its own body (recents, the calendar) stay out of its motion.
        engine.Bind(kind == EditorDocumentKind.Note ? NotesPart("DashboardSectionBody") : DashboardOf(kind), PartOf(kind, "UngroupedSectionBody"),
            PartOf(kind, "UngroupedItemsControl"), PartOf(kind, "DashboardScrollViewer") as ScrollViewer);

        engine.Activate();
        return engine;
    }

    private void ReleaseDashboardMotionEngines()
    {
        foreach (var engine in _dashboardMotionEngines.Values)
            engine.Deactivate();

        _dashboardMotionEngines.Clear();
    }

    public void PrepareMutation(DashboardMotionScope scope)
    {
        var engine = EnsureDashboardMotionEngine(scope);
        // Successive adds retarget one reflow; they share its eventual completion.
        if (!engine.IsLayoutAnimationActive)
            engine.BeginLayoutAnimation();
        engine.CapturePositions(ungroupedOnly: false, freezeViewport: false);
    }

    public void PrepareItemAdd(DashboardMotionScope scope, Guid itemId)
        => EnsureDashboardMotionEngine(scope).PreparePendingEnter(itemId);

    public void CompleteItemAdd(DashboardMotionScope scope, Guid itemId, bool deferCardEnter = false)
        => EnsureDashboardMotionEngine(scope).ScheduleReflowAfterLayout(itemId, deferCardEnter);

    public void BeginBatchMutation(DashboardMotionScope scope)
        => EnsureDashboardMotionEngine(scope).BeginBatchMutation();

    public void RegisterBatchItemAdd(DashboardMotionScope scope, Guid itemId)
        => EnsureDashboardMotionEngine(scope).RegisterBatchItemAdd(itemId);

    public void CompleteBatchAdd(DashboardMotionScope scope, IReadOnlyList<Guid> itemIds, Action? afterMotion = null)
        => EnsureDashboardMotionEngine(scope).CompleteBatchAdd(itemIds, afterMotion);

    public void CompleteMutation(DashboardMotionScope scope, Action? afterMotion = null)
        => EnsureDashboardMotionEngine(scope).ScheduleReflowAfterLayout(afterMotion: afterMotion);

    public void RequestItemMove(DashboardMotionScope scope, Guid itemId, Action commitMove, Action? afterMotion = null)
    {
        EnsureDashboardMotionEngine(scope).RequestItemMove(itemId, commitMove, afterMotion);
    }

    public void RequestItemMoveBatch(DashboardMotionScope scope, IReadOnlyList<Guid> itemIds, Action commitMove, Action? afterMotion = null)
    {
        EnsureDashboardMotionEngine(scope).RequestItemMoveBatch(itemIds, commitMove, afterMotion);
    }

    public void RequestDelete(DashboardMotionScope scope, Guid itemId, Action commitDelete, Action? afterMotion = null)
    {
        EnsureDashboardMotionEngine(scope).RequestDelete(itemId, commitDelete, afterMotion);
    }

    public void RequestDeleteBatch(DashboardMotionScope scope, IReadOnlyList<Guid> itemIds, Action commitDelete, Action? afterMotion = null)
    {
        EnsureDashboardMotionEngine(scope).RequestDeleteBatch(itemIds, commitDelete, afterMotion);
    }

    public void PlayDashboardContentReveal(DashboardMotionScope scope)
    {
        if (!IsLoaded)
            return;

        EnsureDashboardContentHostRestState(scope);
        if (IsLoadingDashboardActive) { EnsureListingCardsInteractive(scope); return; }

        if (DataContext is not ViewModels.MainViewModel { IsDashboardRevealMotionEnabled: true })
        {
            EnsureListingCardsInteractive(scope);
            return;
        }

        ScheduleDashboardContentReveal(scope, attempt: 0);
    }

    private void ScheduleDashboardContentReveal(DashboardMotionScope scope, int attempt)
    {
        if (!IsLoaded)
            return;

        Dispatcher.BeginInvoke(() =>
        {
            EnsureDashboardContentHostRestState(scope);
            if (IsLoadingDashboardActive) { EnsureListingCardsInteractive(scope); return; }

            var target = PartOf(scope.Kind(), "UngroupedSectionContainer");
            if (target is null || target.Visibility != Visibility.Visible)
            {
                if (attempt < 24)
                {
                    ScheduleDashboardContentReveal(scope, attempt + 1);
                    return;
                }

                EnsureDashboardContentHostRestState(scope);
                return;
            }

            UiMotion.AnimateDashboardContentHostEnter(target, onComplete: () =>
            {
                EnsureDashboardContentHostRestState(scope);
                EnsureListingCardsInteractive(scope);
            });
        }, attempt == 0 ? DispatcherPriority.Render : DispatcherPriority.Loaded);
    }

    internal void EnsureDashboardContentHostRestState(DashboardMotionScope scope)
    {
        var host = PartOf(scope.Kind(), "DashboardContentHost");
        if (host is not null)
            UiMotion.EnsureContentRevealRestState(host);

        if (PartOf(scope.Kind(), "UngroupedSectionContainer") is { } target)
            UiMotion.EnsureContentRevealRestState(target);
    }

    internal void EnsureAllDashboardContentHostsRestState()
    {
        foreach (var scope in Enum.GetValues<DashboardMotionScope>())
            EnsureDashboardContentHostRestState(scope);
    }

    public void RequestGroupRemovals(DashboardMotionScope scope, IReadOnlyList<Guid> groupIds, Action commitSync)
    {
        if (groupIds.Count == 0)
        {
            commitSync();
            return;
        }

        if (!IsLoaded || UiMotion.IsMotionDisabled)
        {
            commitSync();
            return;
        }

        var itemsControl = PartOf(scope.Kind(), "GroupsItemsControl") as ItemsControl;
        if (itemsControl is null)
        {
            commitSync();
            return;
        }

        itemsControl.UpdateLayout();
        var borders = new List<FrameworkElement>();
        foreach (var groupId in groupIds)
        {
            var border = FindGroupCardBorder(itemsControl, groupId);
            if (border is not null)
                borders.Add(border);
        }

        if (borders.Count == 0)
        {
            commitSync();
            return;
        }

        var remaining = borders.Count;
        foreach (var border in borders)
        {
            Behaviors.CardSurfaceMotionBehavior.PlayExit(border, () =>
            {
                remaining--;
                if (remaining > 0)
                    return;

                _skipGroupRemoveAnimation = true;
                try
                {
                    commitSync();
                    // A filter reversal can keep a group that was already leaving.
                    foreach (var surviving in borders.Where(candidate => itemsControl.Items.Contains(candidate.DataContext)))
                        Behaviors.CardSurfaceMotionBehavior.PlayGroupEnter(surviving);
                }
                finally
                {
                    Dispatcher.BeginInvoke(() => _skipGroupRemoveAnimation = false, DispatcherPriority.Loaded);
                }
            });
        }
    }

    public void ScheduleGroupCardEnter(DashboardMotionScope scope, Guid groupId)
        => ScheduleGroupCardEnterCore(scope, groupId, attempt: 0);

    private void ScheduleGroupCardEnterCore(DashboardMotionScope scope, Guid groupId, int attempt)
    {
        if (!IsLoaded || UiMotion.IsMotionDisabled)
            return;

        Dispatcher.BeginInvoke(() =>
        {
            var itemsControl = PartOf(scope.Kind(), "GroupsItemsControl") as ItemsControl;
            var border = itemsControl is null ? null : FindGroupCardBorder(itemsControl, groupId);
            if (border is null)
            {
                if (attempt < 24)
                    ScheduleGroupCardEnterCore(scope, groupId, attempt + 1);

                return;
            }

            Behaviors.CardSurfaceMotionBehavior.PlayGroupEnter(border);
        }, attempt == 0 ? DispatcherPriority.Render : DispatcherPriority.Loaded);
    }

    internal bool ShouldSkipGroupRemoveAnimation => _skipGroupRemoveAnimation;

    public void EnsureListingCardsInteractive(DashboardMotionScope scope)
    {
        EnsureDashboardMotionEngine(scope).ReleaseStuckEnteringCards();
        EnsureDashboardCardGridsInteractive(scope);
    }

    internal void EnsureActiveListingDashboardInteractive()
    {
        if (DataContext is not ViewModels.MainViewModel vm)
            return;

        EnsureListingCardsInteractive(vm.ActiveKind.Scope());
    }

    internal void EnsureAllListingDashboardsInteractive()
    {
        AttachDashboardVirtualizationHosts();

        foreach (var scope in Enum.GetValues<DashboardMotionScope>())
            EnsureListingCardsInteractive(scope);
    }

    private void AttachDashboardVirtualizationHosts()
    {
        foreach (var kind in DocumentKinds.All)
            AttachVirtualizationHosts(PartOf(kind, "DashboardScrollViewer") as ScrollViewer, DashboardOf(kind), kind.Scope());
    }

    internal void RefreshDashboardVirtualizationHosts(DashboardMotionScope? scope = null)
    {
        if (IsDashboardTransitionActive)
            return;

        AttachDashboardVirtualizationHosts();

        if (scope is { } singleScope)
        {
            RefreshVirtualizationViewportForScope(singleScope);
            return;
        }

        foreach (var dashboardScope in Enum.GetValues<DashboardMotionScope>())
            RefreshVirtualizationViewportForScope(dashboardScope);
    }

    private static void AttachVirtualizationHosts(ScrollViewer? scrollViewer, DependencyObject? root, DashboardMotionScope scope)
    {
        if (scrollViewer is null || root is null)
            return;

        foreach (var host in EnumerateDescendantVirtualizationHosts(root))
        {
            if (host.MotionScope != scope)
            {
                host.MotionScope = scope;
                host.InvalidateSectionGeometry();
            }

            if (host.ScrollViewerElement is null)
            {
                host.ScrollViewerElement = scrollViewer;
                host.InvalidateSectionGeometry();
            }
            else if (!ReferenceEquals(host.ScrollViewerElement, scrollViewer))
            {
                host.ScrollViewerElement = scrollViewer;
                host.InvalidateSectionGeometry();
            }
        }
    }

    private static IEnumerable<Controls.DashboardVirtualizationHost> EnumerateDescendantVirtualizationHosts(DependencyObject root)
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is Controls.DashboardVirtualizationHost host)
                yield return host;

            foreach (var nested in EnumerateDescendantVirtualizationHosts(child))
                yield return nested;
        }
    }

    private void RefreshVirtualizationViewportForScope(DashboardMotionScope scope)
    {
        var animActive = _dashboardMotionEngines.TryGetValue(scope, out var engine) && engine.IsLayoutAnimationActive;
        Scriblucent.Services.ScrollPerfDiag.Log($"refreshViewportForScope\tscope={scope}\tanimActive={animActive}");
        if (animActive)
            return;

        if (DashboardOf(scope.Kind()) is { } root)
        {
            Dispatcher.BeginInvoke(() =>
            {
                var count = 0;
                foreach (var host in EnumerateDescendantVirtualizationHosts(root))
                {
                    count++;
                    host.FlushDeferredMutationRefresh();
                    host.RequestViewportRefresh();
                }
                Scriblucent.Services.ScrollPerfDiag.Log($"refreshViewportForScope-hostsRefreshed\tscope={scope}\tcount={count}");

                EnsureDashboardCardGridsInteractive(scope);
                IndicatorRevealMotionBehavior.FlushPending();
                ScheduleSectionGeometryCorrection(scope);
            }, DispatcherPriority.Loaded);
            return;
        }

        Dispatcher.BeginInvoke(() =>
        {
            EnsureDashboardCardGridsInteractive(scope);
            IndicatorRevealMotionBehavior.FlushPending();
        }, DispatcherPriority.Loaded);
    }

    /// <summary>
    /// A second, deliberately-delayed sweep after RefreshVirtualizationViewportForScope's own
    /// Loaded-priority pass. A section created in the same mutation as this refresh (e.g. a new
    /// group from GroupSelectedNotes) may not have generated its DashboardVirtualizationHost yet,
    /// or may not have settled to its final arranged height yet, when that first sweep runs -
    /// existing SIBLING hosts swept at that point can latch a _sectionTop computed against the
    /// still-settling section, with no second correction ever scheduled (TryUpdateSectionTop only
    /// recomputes when _sectionTopIsCurrent is false). Background priority is strictly lower than
    /// Loaded/Render, so this cannot run until any layout pass from the new section's own first
    /// measure/arrange has fully drained, making it safe to unconditionally re-latch here.
    /// </summary>
    private void ScheduleSectionGeometryCorrection(DashboardMotionScope scope)
    {
        if (!_pendingGeometryCorrections.Add(scope))
            return;

        Dispatcher.BeginInvoke(() =>
        {
            _pendingGeometryCorrections.Remove(scope);

            if (_dashboardMotionEngines.TryGetValue(scope, out var engine) && engine.IsLayoutAnimationActive)
                return;

            AttachDashboardVirtualizationHosts();

            if (DashboardOf(scope.Kind()) is not { } root)
                return;

            var count = 0;
            foreach (var host in EnumerateDescendantVirtualizationHosts(root))
            {
                count++;
                host.InvalidateSectionGeometry();
                host.RequestViewportRefresh();
            }

            Scriblucent.Services.ScrollPerfDiag.Log($"sectionGeometryCorrection\tscope={scope}\thosts={count}");
            EnsureDashboardCardGridsInteractive(scope);
        }, DispatcherPriority.Background);
    }

    private void EnsureDashboardCardGridsInteractive(DashboardMotionScope scope)
    {
        foreach (var grid in ResolveDashboardCardGrids(scope))
            grid.EnsureRealizedCardsInteractive();
    }

    private static DashboardMotionScope? ResolveDashboardMotionScope(string? dashboard)
        => DocumentKinds.All.Where(kind => kind.Dashboard() == dashboard).Select(kind => (DashboardMotionScope?)kind.Scope()).FirstOrDefault();

    private void EnsureRecentSectionRestState(DashboardMotionScope scope)
    {
        if (PartOf(scope.Kind(), "RecentSectionBody") is { } recentBody)
            UiMotion.EnsureContentRevealRestState(recentBody);
    }

    // The arriving dashboard's sections, a picture each until the last of them has slid into place.
    private List<FrameworkElement>? _arrivingSections;
    private void ReleaseArrivingSections()
    {
        Controls.SmoothScrollCompositor.RestoreCachedShells(_arrivingSections);
        _arrivingSections = null;
    }

    private void PlayDashboardNavigationChoreography(DashboardMotionScope scope, FrameworkElement dashboard)
    {
        ReleaseArrivingSections();
        if (PartOf(scope.Kind(), "EmptyDashboardPanel") is { IsVisible: true } empty)
        { UiMotion.AnimateEmptyDashboardEnter(empty); return; }
        var candidates = new[] { PartOf(scope.Kind(), "CalendarSectionContainer"), PartOf(scope.Kind(), "RecentSectionBody"), PartOf(scope.Kind(), "DashboardContentHost") };
        var sections = candidates.OfType<FrameworkElement>().Where(e => e.IsVisible && e.ActualHeight > 0).ToList();
        if (sections.Count == 0) return;
        var held = _arrivingSections = Controls.SmoothScrollCompositor.CacheScrollShells(dashboard);
        var index = 0;
        foreach (var element in sections)
        {
            var move = UiMotion.ChannelTranslate(element, MotionChannel.Navigation);
            SurfaceMotion.Stop(element, MotionChannel.Navigation);
            move.Y = MotionPolicy.Spatial ? 14 : 0;
            SurfaceMotion.AnimateTracks(element, MotionChannel.Navigation,
                [new(move, System.Windows.Media.TranslateTransform.YProperty, 0, true)],
                240, UiMotion.InOutSine, startDelayMs: Math.Min(80, index++ * 40));
        }

        // A slide that something else stops never reports its end, so the frames look for it.
        void Settled(object? sender, EventArgs e)
        {
            var current = ReferenceEquals(held, _arrivingSections);
            if (current && sections.Any(section => NativeSurfaceMotion.IsRunning(section, MotionChannel.Navigation))) return;
            RenderTransitionClock.RemoveFrameObserver(Settled);
            if (current) ReleaseArrivingSections();
        }
        if (held is not null) RenderTransitionClock.AddFrameObserver(Settled);
    }

    private IEnumerable<Controls.DashboardVirtualizedCardGrid> ResolveDashboardCardGrids(DashboardMotionScope scope)
    {
        if (PartOf(scope.Kind(), "UngroupedItemsControl") is Controls.DashboardVirtualizedCardGrid ungrouped)
            yield return ungrouped;
        if (PartOf(scope.Kind(), "GroupsItemsControl") is not { } groupsControl)
            yield break;

        foreach (var grid in EnumerateDescendantCardGrids(groupsControl))
            yield return grid;
    }

    private static IEnumerable<Controls.DashboardVirtualizedCardGrid> EnumerateDescendantCardGrids(DependencyObject root)
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is Controls.DashboardVirtualizedCardGrid grid)
                yield return grid;

            foreach (var nested in EnumerateDescendantCardGrids(child))
                yield return nested;
        }
    }
}
