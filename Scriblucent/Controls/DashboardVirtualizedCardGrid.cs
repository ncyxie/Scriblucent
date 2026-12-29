using System.Collections.Specialized;
using System.Collections;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Threading;
using Scriblucent.Animations;
using Scriblucent.Behaviors;
using Scriblucent.Services;
using WpfToolkit.Controls;

namespace Scriblucent.Controls;

public enum DashboardCardGridLayout
{
    WrapGrid,
    VerticalList
}

/// <summary>
/// Virtualized dashboard listing grid backed by <see cref="VirtualizingWrapPanel"/>
/// or <see cref="VirtualizingStackPanel"/> when hosted inside <see cref="DashboardVirtualizationHost"/>.
/// </summary>
public class DashboardVirtualizedCardGrid : ItemsControl
{
    private bool _pageViewportActive = true;
    // Sections scrolled out of view keep their cards, for coming back costs nothing then; past this
    // many, the ones left longest ago give theirs up.
    private const int HeldCardLimit = 160;
    [ThreadStatic] private static List<DashboardVirtualizedCardGrid>? _leftSections;
    [ThreadStatic] private static bool _releaseQueued;
    static DashboardVirtualizedCardGrid()
    {
        // Preserve the caller's visibility value/binding while parking an off-screen
        // page slice. Hidden also removes its descendants from motion/cache sweeps.
        VisibilityProperty.OverrideMetadata(typeof(DashboardVirtualizedCardGrid),
            new FrameworkPropertyMetadata(Visibility.Visible, null, (target, value) =>
                !((DashboardVirtualizedCardGrid)target)._pageViewportActive && (Visibility)value == Visibility.Visible
                    ? Visibility.Hidden : value));
    }

    internal bool SetPageViewportActive(bool active)
    {
        if (ResolveItemsPanel() is VirtualizingWrapPanel panel) panel.SetViewportParked(!active);
        if (active) _leftSections?.Remove(this); else HoldCards();
        if (_pageViewportActive == active) return false;
        _pageViewportActive = active;
        CoerceValue(VisibilityProperty);
        InvalidateMeasure();
        return true;
    }
    private void HoldCards()
    {
        if (!IsLoaded || HeldCards == 0) return;
        var left = _leftSections ??= [];
        if (!left.Contains(this)) left.Add(this);
        if (_releaseQueued || left.Sum(section => section.HeldCards) <= HeldCardLimit) return;
        _releaseQueued = true;
        Dispatcher.BeginInvoke(ReleaseOldestSections, DispatcherPriority.Background);
    }
    private static void ReleaseOldestSections()
    {
        _releaseQueued = false;
        var held = _leftSections!.Sum(section => section.HeldCards);
        foreach (var section in _leftSections!.ToList())
        {
            if (held <= HeldCardLimit) return;
            if (section.IsKeyboardFocusWithin || section._addMotionLayoutActive
                || DashboardMotionEngine.ShouldDeferVirtualizationRefresh(section.ResolveHostingMotionScope())) continue;
            held -= section.HeldCards;
            (section.ResolveItemsPanel() as VirtualizingWrapPanel)?.ReleaseRealizedContainers();
            _leftSections!.Remove(section);
        }
    }
    private int HeldCards => ResolveItemsPanel()?.Children.Count ?? 0;
    private const double VirtualizationCacheBeforePixels = 360;
    private const double VirtualizationCacheAfterPixels = 540;
    private const double CompactVirtualizationCacheBeforePixels = 220;
    private const double CompactVirtualizationCacheAfterPixels = 320;
    private const int CompactVirtualizationItemThreshold = 48;
    private const double StablePanelExtentEpsilonPixels = 1;

    public static readonly DependencyProperty LayoutProperty = DependencyProperty.Register(
        nameof(Layout),
        typeof(DashboardCardGridLayout),
        typeof(DashboardVirtualizedCardGrid),
        new PropertyMetadata(DashboardCardGridLayout.WrapGrid, OnLayoutChanged));

    public static readonly DependencyProperty ItemCellSizeProperty = DependencyProperty.Register(
        nameof(ItemCellSize),
        typeof(Size),
        typeof(DashboardVirtualizedCardGrid),
        new PropertyMetadata(Size.Empty, OnItemCellSizeChanged));

    private double _pageVerticalOffset;
    private double _pageViewportHeight;
    private int _lastMeasuredItemCount = -1;
    private double _lastPanelExtentHeight = double.NaN;
    private bool _addMotionLayoutActive;
    private bool _interactiveSweepDeferred;
    private bool _interactiveSweepScheduled;
    private VirtualizationMode _savedVirtualizationMode = VirtualizationMode.Recycling;
    private DashboardMotionScope? _cachedMotionScope;
    private bool _motionScopeResolved;

    public DashboardCardGridLayout Layout
    {
        get => (DashboardCardGridLayout)GetValue(LayoutProperty);
        set => SetValue(LayoutProperty, value);
    }

    /// <summary>The least room a card gets, margin included: a row holds as many as fit, and they widen to fill it.</summary>
    public Size ItemCellSize
    {
        get => (Size)GetValue(ItemCellSizeProperty);
        set => SetValue(ItemCellSizeProperty, value);
    }

    public static readonly DependencyProperty SidebarRoomProperty = DependencyProperty.Register(
        nameof(SidebarRoom), typeof(double), typeof(DashboardVirtualizedCardGrid), new FrameworkPropertyMetadata(0d, FrameworkPropertyMetadataOptions.AffectsMeasure));

    /// <summary>What the open sidebar takes of the width: a row keeps the cards it has without it.</summary>
    public double SidebarRoom { get => (double)GetValue(SidebarRoomProperty); set => SetValue(SidebarRoomProperty, value); }

    internal int ColumnsIn(double width) => ColumnsIn(_slideWidth > 0 ? _slideWidth : width, SidebarRoom);
    internal int ColumnsIn(double width, double sidebarRoom) => VirtualizingWrapPanel.ItemsAcross(width, ResolveEffectiveCellWidth(), sidebarRoom);

    // Laying the cards out again costs several frames' time, so not every frame of a changing width
    // does it: meanwhile the picture of the cards, as last laid out, is widened or narrowed to it.
    private const double FollowedWidthChange = .06;
    private readonly ScaleTransform _follow = new();
    private readonly DispatcherTimer _settle = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(120) };
    private double _cardsWidth, _slideWidth;

    /// <summary>How much wider or narrower than laid out the cards are drawn at the moment.</summary>
    internal double DrawnScale => _follow.ScaleX;

    /// <summary>The width the cards are laid out in.</summary>
    internal double CardsWidth => _cardsWidth > 0 ? _cardsWidth : ActualWidth;

    /// <summary>For a slide whose end is known: lays the cards out once, for the width it ends at. Null lets go.</summary>
    internal void HoldWidth(double? width)
    {
        _slideWidth = Math.Max(0, width ?? 0);
        InvalidateMeasure();
        InvalidateArrange();
    }

    private double LayOutWidth(double width)
    {
        _settle.Stop();
        if (_slideWidth > 0) return _cardsWidth = _slideWidth;
        // A window dragged by its edge: small steps, one after another, in the same columns.
        if (_cardsWidth <= 0 || width == _cardsWidth || !IsVisible || ColumnsIn(width) != ColumnsIn(_cardsWidth)
            || Math.Abs(width / _cardsWidth - 1) > FollowedWidthChange || !HasRealizedContainers()) return _cardsWidth = width;
        _settle.Start();
        return _cardsWidth;
    }

    public DashboardVirtualizedCardGrid()
    {
        OverridesDefaultStyle = true;
        BorderThickness = new Thickness(0);
        Background = Brushes.Transparent;
        Padding = new Thickness(0);
        Focusable = false;
        IsTabStop = false;
        ClipToBounds = false;
        KeyboardNavigation.SetDirectionalNavigation(this, KeyboardNavigationMode.Once);
        ItemContainerStyle = CreateItemContainerStyle();

        ApplyVirtualizationTemplate();
        ApplyLayoutPanel(Layout);

        Loaded += OnLoaded;
        Unloaded += (_, _) =>
        {
            _motionScopeResolved = false;
            _cachedMotionScope = null;
            _leftSections?.Remove(this);
        };
        ItemContainerGenerator.StatusChanged += OnItemContainerGeneratorStatusChanged;
        SizeChanged += OnGridSizeChanged;
        RenderTransform = _follow;
        _settle.Tick += (_, _) => { _settle.Stop(); _cardsWidth = 0; InvalidateMeasure(); };
    }

    internal void ApplyPageViewport(double verticalOffset, double viewportHeight)
    {
        _pageVerticalOffset = Math.Max(0, verticalOffset);
        _pageViewportHeight = Math.Max(0, viewportHeight);
        ApplyPageViewportToPanel();
    }

    internal void ResetPageViewport()
    {
        _pageVerticalOffset = 0;
        _pageViewportHeight = 0;
        ApplyPageViewportToPanel();
        InvalidateMeasure();
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        if (!_pageViewportActive)
            return new Size(double.IsFinite(availableSize.Width) ? availableSize.Width : 0, 0);

        EnsureItemsPanelMaterialized(availableSize);

        var width = double.IsPositiveInfinity(availableSize.Width) ? ActualWidth : availableSize.Width;
        if (width <= 0)
            width = Math.Max(ActualWidth, 1);
        width = LayOutWidth(width);

        var height = _pageViewportHeight > 0
            ? _pageViewportHeight
            : double.IsPositiveInfinity(availableSize.Height) ? 0 : availableSize.Height;

        if (height <= 0)
            height = 1;

        // VirtualizingWrapPanel.SetVerticalOffset clamps against the panel's OWN ExtentHeight/
        // ViewportHeight, but those fields are only refreshed inside its MeasureOverride AFTER
        // RealizeAndVirtualizeItems. On a pass where the item count just jumped (duplicate-all),
        // a single Apply-then-Measure cycle realizes the wrong band against the stale extent;
        // Arrange then re-applies the true offset and shifts that wrong band off-screen - blank
        // reserved space. Two-phase measure when a non-zero page offset is requested:
        // 1) measure once so ExtentHeight reflects the current item count
        // 2) re-apply the target offset against the fresh extent
        // 3) measure again so realization uses the real offset
        ApplyPageViewportToPanel();
        var result = base.MeasureOverride(new Size(width, height));

        if (_pageVerticalOffset > 0.5)
        {
            var itemCount = Items.Count;
            var panel = ResolveItemsPanel() as IScrollInfo;
            var panelExtent = panel?.ExtentHeight ?? double.NaN;
            var offsetMatches = panel is not null
                && Math.Abs(panel.VerticalOffset - _pageVerticalOffset) <= 0.5;
            var countStable = itemCount == _lastMeasuredItemCount;
            var extentStable = !double.IsNaN(_lastPanelExtentHeight)
                && !double.IsNaN(panelExtent)
                && Math.Abs(panelExtent - _lastPanelExtentHeight) <= StablePanelExtentEpsilonPixels;
            var skipPhase2 = offsetMatches && countStable && extentStable;

            if (!skipPhase2)
            {
                if (ScrollPerfDiag.Enabled && !offsetMatches && panel is not null)
                {
                    ScrollPerfDiag.Log(
                        $"panelOffsetClampCorrected\trequested={_pageVerticalOffset:F0}\tgotClampedTo={panel.VerticalOffset:F0}\titems={itemCount}\tscope={ResolveHostingMotionScope()}");
                }

                ApplyPageViewportToPanel();
                result = base.MeasureOverride(new Size(width, height));

                if (ScrollPerfDiag.Enabled
                    && ResolveItemsPanel() is IScrollInfo afterTwoPhase
                    && Math.Abs(afterTwoPhase.VerticalOffset - _pageVerticalOffset) > 0.5)
                {
                    ScrollPerfDiag.Log(
                        $"panelOffsetMismatchAfterTwoPhase\trequested={_pageVerticalOffset:F0}\tgot={afterTwoPhase.VerticalOffset:F0}\textent={afterTwoPhase.ExtentHeight:F0}\tviewport={afterTwoPhase.ViewportHeight:F0}\titems={Items.Count}\tscope={ResolveHostingMotionScope()}");
                }
            }
        }

        if (HasItems && height > 1 && !HasRealizedContainers())
            result = RemeasureForRealization(width, height);

        _lastMeasuredItemCount = Items.Count;
        if (ResolveItemsPanel() is IScrollInfo measuredPanel)
            _lastPanelExtentHeight = measuredPanel.ExtentHeight;

        // Never more than was offered: cards laid out wider are drawn narrower, not cut off.
        return new Size(Math.Min(result.Width, availableSize.Width), result.Height);
    }

    protected override Size ArrangeOverride(Size arrangeBounds)
    {
        if (!_pageViewportActive) return arrangeBounds;
        var follows = _slideWidth > 0 || _settle.IsEnabled;
        _follow.ScaleX = follows ? arrangeBounds.Width / _cardsWidth : 1;
        base.ArrangeOverride(follows ? new Size(_cardsWidth, arrangeBounds.Height) : arrangeBounds);
        return arrangeBounds;
    }

    private Size RemeasureForRealization(double width, double height)
    {
        if (_pageVerticalOffset < 1)
            ApplyPageViewport(0, height);
        else
            ApplyPageViewport(_pageVerticalOffset, height);

        ApplyPageViewportToPanel();
        return base.MeasureOverride(new Size(width, height));
    }

    internal bool HasRealizedContainers()
    {
        if (ResolveItemsPanel() is not Panel panel)
            return false;

        return panel.Children.Count > 0;
    }

    internal void SyncLayoutForMotion()
        => UpdateLayout();

    internal void SyncVirtualizationCache()
    {
        var compact = Items.Count >= CompactVirtualizationItemThreshold;
        var fallbackBefore = compact ? CompactVirtualizationCacheBeforePixels : VirtualizationCacheBeforePixels;
        var fallbackAfter = compact ? CompactVirtualizationCacheAfterPixels : VirtualizationCacheAfterPixels;
        var before = ResolveColumnAwareCachePixels(fallbackBefore);
        var after = ResolveColumnAwareCachePixels(fallbackAfter);
        VirtualizingPanel.SetCacheLength(this, new VirtualizationCacheLength(before, after));
    }

    private double ResolveEffectiveCellWidth() => ItemCellSize.Width > 0 ? ItemCellSize.Width : 256;

    private double ResolveEffectiveCellHeight() => ItemCellSize.Height > 0 ? ItemCellSize.Height : 144;

    /// <summary>
    /// A maximized window packs more columns per row, so a fixed pixel cache margin would
    /// realize proportionally more off-screen cards as it widens. Scaling the margin down as
    /// columns increase keeps compositing cost roughly window-size-invariant (mirrors
    /// DashboardVirtualizationHost.ResolveViewportCachePixels).
    /// </summary>
    private double ResolveColumnAwareCachePixels(double fallbackPixels)
    {
        if (Layout != DashboardCardGridLayout.WrapGrid)
            return fallbackPixels;

        var cellHeight = ResolveEffectiveCellHeight();

        var width = ActualWidth;
        if (width <= 0 && Parent is FrameworkElement parent)
            width = parent.ActualWidth;
        if (width <= 0)
            return fallbackPixels;

        var columns = ColumnsIn(width);
        var targetExtraCards = fallbackPixels / cellHeight;
        var rows = Math.Max(1, targetExtraCards / columns);
        var budgeted = rows * cellHeight;
        return Math.Clamp(budgeted, fallbackPixels * 0.4, fallbackPixels * 2.0);
    }

    private void OnGridSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (!e.WidthChanged || Layout != DashboardCardGridLayout.WrapGrid)
            return;

        if (ColumnsIn(e.PreviousSize.Width) != ColumnsIn(e.NewSize.Width)) SyncVirtualizationCache();
    }

    /// <summary>Stop container recycling during add so sorted inserts bind to the correct slot.</summary>
    internal void BeginAddMotionLayout()
    {
        if (_addMotionLayoutActive)
            return;

        _addMotionLayoutActive = true;
        _savedVirtualizationMode = VirtualizingPanel.GetVirtualizationMode(this);
        VirtualizingPanel.SetVirtualizationMode(this, VirtualizationMode.Standard);
        InvalidateMeasure();
    }

    internal void EndAddMotionLayout()
    {
        if (!_addMotionLayoutActive)
            return;

        _addMotionLayoutActive = false;
        VirtualizingPanel.SetVirtualizationMode(this, _savedVirtualizationMode);
        InvalidateMeasure();
        if (!_pageViewportActive) HoldCards();
    }

    private void EnsureItemsPanelMaterialized(Size availableSize)
    {
        if (ResolveItemsPanel() is not null)
            return;

        ApplyTemplate();

        var width = double.IsPositiveInfinity(availableSize.Width) ? Math.Max(ActualWidth, 1) : availableSize.Width;
        if (width <= 0)
            width = 1;

        base.MeasureOverride(new Size(width, 1));
    }

    private void ApplyPageViewportToPanel()
    {
        if (ResolveItemsPanel() is not IScrollInfo scrollInfo)
            return;

        // Hybrid contract: page ScrollViewer owns scroll; this panel should not have a
        // ScrollOwner. If one appears, nested scroll or template regress is fighting the host.
        if (ScrollPerfDiag.Enabled
            && scrollInfo is VirtualizingPanelBase { ScrollOwner: not null } owned)
        {
            ScrollPerfDiag.Log(
                $"panelUnexpectedScrollOwner\townerType={owned.ScrollOwner.GetType().Name}\trequestedOffset={_pageVerticalOffset:F0}\titems={Items.Count}\tscope={ResolveHostingMotionScope()}");
        }

        scrollInfo.SetVerticalOffset(_pageVerticalOffset);

        if (ResolveItemsPanel() is VirtualizingPanelBase panelBase)
        {
            panelBase.CanVerticallyScroll = true;
            panelBase.CanHorizontallyScroll = false;
        }
    }

    internal double GetExtentHeight()
    {
        var uniformExtent = ComputeUniformExtentFallback();
        var panelExtent = ResolvePanelExtentHeight();

        return Math.Max(panelExtent, uniformExtent);
    }

    internal double GetPanelExtentHeight()
        => ResolvePanelExtentHeight();

    internal virtual void ResetVirtualizationLayoutCache()
    {
        if (ResolveItemsPanel() is VirtualizingWrapPanel wrapPanel)
            wrapPanel.ClearItemSizeCache();
    }

    internal virtual bool UsesUniformPanelLayout()
    {
        return ResolveItemsPanel() is VirtualizingWrapPanel { AllowDifferentSizedItems: false };
    }

    private double ResolvePanelExtentHeight()
        => ResolveItemsPanel() switch
        {
            VirtualizingWrapPanel wrapPanel => wrapPanel.ExtentHeight,
            VirtualizingStackPanel stackPanel => ((IScrollInfo)stackPanel).ExtentHeight,
            _ => 0
        };

    private double ComputeUniformExtentFallback()
    {
        if (ItemCellSize is not { Width: > 0, Height: > 0 } cellSize || Items.Count == 0)
            return 0;

        if (ResolveItemsPanel() is VirtualizingWrapPanel { AllowDifferentSizedItems: true })
            return 0;

        var width = ActualWidth;
        if (width <= 0 && Parent is FrameworkElement parent)
            width = parent.ActualWidth;

        if (width <= 0)
            return 0;

        var perRow = ColumnsIn(width);
        var rows = (int)Math.Ceiling(Items.Count / (double)perRow);
        return rows * cellSize.Height;
    }

    internal Panel? ResolveItemsPanel()
    {
        var count = VisualTreeHelper.GetChildrenCount(this);
        for (var i = 0; i < count; i++)
        {
            if (FindItemsHostPanel(VisualTreeHelper.GetChild(this, i)) is { } panel)
                return panel;
        }

        return null;
    }

    private static Panel? FindItemsHostPanel(DependencyObject node)
    {
        if (node is Panel { IsItemsHost: true } panel)
            return panel;

        var count = VisualTreeHelper.GetChildrenCount(node);
        for (var i = 0; i < count; i++)
        {
            if (FindItemsHostPanel(VisualTreeHelper.GetChild(node, i)) is { } nested)
                return nested;
        }

        return null;
    }

    internal void EnsureRealizedCardsInteractive()
    {
        if (Items.Count == 0)
            return;

        if (ResolveItemsPanel() is not { } panel)
            return;

        for (var i = 0; i < panel.Children.Count; i++)
        {
            if (panel.Children[i] is DependencyObject container)
                EnsureContainerCardInteractive(container);
        }
    }

    protected override void OnItemsChanged(NotifyCollectionChangedEventArgs e)
    {
        base.OnItemsChanged(e);

        if (DashboardMotionEngine.IsPinReorderActive)
            return;

        if (e.Action is not NotifyCollectionChangedAction.Move)
            SyncVirtualizationCache();

        if (e.Action is NotifyCollectionChangedAction.Move)
        {
            if (Items.Count == 0)
                ResetPageViewport();

            return;
        }

        if (e.Action is NotifyCollectionChangedAction.Reset)
        {
            NotifyHostMutationRefresh();
            return;
        }

        if (Items.Count == 0)
            ResetPageViewport();

        NotifyHostMutationRefresh();

        if (DashboardMotionEngine.ShouldDeferVirtualizationRefresh(ResolveHostingMotionScope()))
            return;

        if (DashboardScrollRenderGate.IsSmoothScrollRendering(this))
        {
            _interactiveSweepDeferred = true;
            return;
        }

        QueueInteractiveSweep();
    }

    private void QueueInteractiveSweep()
    {
        if (_interactiveSweepScheduled) return;
        _interactiveSweepScheduled = true;
        Dispatcher.BeginInvoke(() =>
        {
            _interactiveSweepScheduled = false;
            if (!IsLoaded || !_pageViewportActive) return;
            if (DashboardScrollRenderGate.IsSmoothScrollRendering(this))
            { _interactiveSweepDeferred = true; return; }
            EnsureRealizedCardsInteractive();
        }, DispatcherPriority.Loaded);
    }

    internal void FlushDeferredInteractiveSweep()
    {
        if (!_interactiveSweepDeferred)
            return;

        _interactiveSweepDeferred = false;
        EnsureRealizedCardsInteractive();
    }

    private DashboardMotionScope? ResolveHostingMotionScope()
    {
        if (_motionScopeResolved)
            return _cachedMotionScope;

        var ancestor = Parent;
        while (ancestor is not null)
        {
            if (ancestor is DashboardVirtualizationHost host)
            {
                _cachedMotionScope = host.MotionScope;
                _motionScopeResolved = true;
                return _cachedMotionScope;
            }

            ancestor = LogicalTreeHelper.GetParent(ancestor) ?? VisualTreeHelper.GetParent(ancestor);
        }

        return null;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!_pageViewportActive) HoldCards();
        EnsureRealizedCardsInteractive();
    }

    // Cards kept by the panel after a search or a removal are used again before new ones are made.
    protected override DependencyObject GetContainerForItemOverride()
        => (ResolveItemsPanel() as VirtualizingWrapPanel)?.TakeSpareContainer() ?? base.GetContainerForItemOverride();

    protected override void PrepareContainerForItemOverride(DependencyObject element, object item)
    {
        if (!ScrollPerfDiag.Enabled)
        {
            PrepareContainerForItemCore(element, item);
            return;
        }

        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        PrepareContainerForItemCore(element, item);
        if (ScrollPerfDiag.Enabled)
            ScrollPerfDiag.LogContainerPrepare(stopwatch.Elapsed.TotalMilliseconds);
    }

    private void PrepareContainerForItemCore(DependencyObject element, object item)
    {
        base.PrepareContainerForItemOverride(element, item);
        if (DashboardScrollRenderGate.ResolveMotionCard(element) is { } used) DashboardMotionEngine.EndCardExit(used);
        IndicatorRevealMotionBehavior.SyncContainer(element);
        if (!DashboardScrollRenderGate.IsSmoothScrollRendering(element))
        {
            Dispatcher.BeginInvoke(
                () => IndicatorRevealMotionBehavior.SyncContainer(element),
                DispatcherPriority.Loaded);
        }

        EnsureContainerCardInteractive(element);
    }

    protected override void ClearContainerForItemOverride(DependencyObject element, object item)
    {
        ResetContainerMotion(element);
        IndicatorRevealMotionBehavior.ResetContainer(element);

        base.ClearContainerForItemOverride(element, item);
    }

    private void OnItemContainerGeneratorStatusChanged(object? sender, EventArgs e)
    {
        if (ItemContainerGenerator.Status != GeneratorStatus.ContainersGenerated)
            return;

        // The wrap panel generates one container at a time. Scanning every card on
        // each ContainersGenerated notification made a viewport fill quadratic.
        // Per-container preparation stays immediate; repair the completed tree once.
        QueueInteractiveSweep();
    }

    private void NotifyHostMutationRefresh()
    {
        if (TryFindVirtualizationHost() is { } host)
            host.RequestMutationRefresh();
    }

    private DashboardVirtualizationHost? TryFindVirtualizationHost()
    {
        var ancestor = Parent;
        while (ancestor is not null)
        {
            if (ancestor is DashboardVirtualizationHost host)
                return host;

            ancestor = LogicalTreeHelper.GetParent(ancestor) ?? VisualTreeHelper.GetParent(ancestor);
        }

        return null;
    }

    private void EnsureContainerCardInteractive(DependencyObject container)
    {
        var scope = ResolveHostingMotionScope();

        if (DashboardScrollRenderGate.ResolveMotionCard(container) is { } card
            && CardSurfaceMotionBehavior.GetIsEnabled(card))
        {
            CardSurfaceMotionBehavior.PrepareRecycledCard(card);
            IndicatorRevealMotionBehavior.SyncContainer(card);
            DashboardMotionEngine.NotifyItemContainerRealized(card, scope);
            return;
        }

        if (container is FrameworkElement containerElement)
        {
            CardSurfaceMotionBehavior.EnsureCardVisible(containerElement);
            DashboardMotionEngine.NotifyItemContainerRealized(containerElement, scope);
        }
    }

    private static void ResetContainerMotion(DependencyObject container)
    {
        if (DashboardScrollRenderGate.ResolveMotionCard(container) is FrameworkElement card
            && CardSurfaceMotionBehavior.GetIsEnabled(card))
            CardSurfaceMotionBehavior.Cleanup(card);
    }

    private static void OnLayoutChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is DashboardVirtualizedCardGrid grid)
            grid.ApplyLayoutPanel((DashboardCardGridLayout)e.NewValue);
    }

    private static void OnItemCellSizeChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        // Through the panel's template: a section whose panel is only made once it scrolls into
        // view must lay out the same cells its host counts with.
        if (d is DashboardVirtualizedCardGrid { Layout: DashboardCardGridLayout.WrapGrid } grid)
            grid.ApplyLayoutPanel(grid.Layout);
    }

    private static Style CreateItemContainerStyle()
    {
        var style = new Style(typeof(ContentPresenter));
        style.Setters.Add(new Setter(FrameworkElement.MarginProperty, new Thickness(0)));
        style.Setters.Add(new Setter(FrameworkElement.FocusVisualStyleProperty, null));
        style.Setters.Add(new Setter(FrameworkElement.HorizontalAlignmentProperty, HorizontalAlignment.Stretch));
        style.Setters.Add(new Setter(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Stretch));
        return style;
    }

    private static readonly ControlTemplate CardsTemplate = (ControlTemplate)XamlReader.Parse("""
            <ControlTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'
                             xmlns:x='http://schemas.microsoft.com/winfx/2006/xaml'
                             TargetType='ItemsControl'>
                <Border Background='{TemplateBinding Panel.Background}'
                        BorderBrush='{TemplateBinding Border.BorderBrush}'
                        BorderThickness='{TemplateBinding Border.BorderThickness}'
                        Padding='{TemplateBinding Control.Padding}'>
                    <ItemsPresenter SnapsToDevicePixels='{TemplateBinding UIElement.SnapsToDevicePixels}'/>
                </Border>
            </ControlTemplate>
            """);

    private void ApplyVirtualizationTemplate()
    {
        Template = CardsTemplate;

        VirtualizingPanel.SetIsVirtualizing(this, true);
        VirtualizingPanel.SetVirtualizationMode(this, VirtualizationMode.Recycling);
        VirtualizingPanel.SetScrollUnit(this, ScrollUnit.Pixel);
        VirtualizingPanel.SetCacheLengthUnit(this, VirtualizationCacheLengthUnit.Pixel);
        SyncVirtualizationCache();
        VirtualizingPanel.SetIsVirtualizingWhenGrouping(this, true);
        ScrollViewer.SetCanContentScroll(this, true);
    }

    private void ApplyLayoutPanel(DashboardCardGridLayout layout)
    {
        if (layout == DashboardCardGridLayout.VerticalList)
        {
            var stackFactory = new FrameworkElementFactory(typeof(VirtualizingStackPanel));
            stackFactory.SetValue(VirtualizingStackPanel.OrientationProperty, Orientation.Vertical);
            ItemsPanel = new ItemsPanelTemplate(stackFactory);
            return;
        }

        var wrapFactory = new FrameworkElementFactory(typeof(VirtualizingWrapPanel));
        wrapFactory.SetValue(VirtualizingWrapPanel.OrientationProperty, Orientation.Horizontal);
        wrapFactory.SetValue(VirtualizingWrapPanel.SpacingModeProperty, SpacingMode.None);
        wrapFactory.SetValue(VirtualizingWrapPanel.StretchItemsProperty, true);
        wrapFactory.SetBinding(VirtualizingWrapPanel.SpareLengthProperty, new Binding(nameof(SidebarRoom)) { RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor, typeof(DashboardVirtualizedCardGrid), 1) });

        if (!ItemCellSize.IsEmpty)
            wrapFactory.SetValue(VirtualizingWrapPanel.ItemSizeProperty, ItemCellSize);

        ItemsPanel = new ItemsPanelTemplate(wrapFactory);
    }
}
