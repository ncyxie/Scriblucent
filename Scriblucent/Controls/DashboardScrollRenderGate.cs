using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Scriblucent.Animations;
using Scriblucent.Behaviors;

namespace Scriblucent.Controls;

/// <summary>
/// Detects active smooth-scroll compositor sessions and holds dashboard cards in their light
/// scrolling form (picture, no hover, no shadow plate) until the scroll settles.
/// </summary>
internal static class DashboardScrollRenderGate
{
    public static bool IsSmoothScrollRendering(DependencyObject? element)
    {
        var current = element;
        while (current is not null)
        {
            if (current is ScrollViewer scrollViewer && SmoothScrollCompositor.IsActive(scrollViewer))
                return true;

            current = VisualTreeHelper.GetParent(current) ?? LogicalTreeHelper.GetParent(current);
        }

        return false;
    }

    public static void ResetHoveredCards(DependencyObject root)
    {
        foreach (var element in EnumerateMotionElements(root))
        {
            if (CardSurfaceMotionBehavior.GetIsEnabled(element))
                CardSurfaceMotionBehavior.ForceRestHoverState(element);
            if (ChromeHoverMotionBehavior.GetIsEnabled(element))
                ChromeHoverMotionBehavior.ForceRestHoverState(element);
        }
    }

    public static void RestorePointerHoverStates(DependencyObject root)
    {
        foreach (var element in EnumerateMotionElements(root))
        {
            if (!element.IsMouseOver)
                continue;

            if (CardSurfaceMotionBehavior.GetIsEnabled(element))
                CardSurfaceMotionBehavior.SyncPointerState(element);
            if (ChromeHoverMotionBehavior.GetIsEnabled(element))
                ChromeHoverMotionBehavior.SyncPointerState(element);
        }
    }

    /// <summary>
    /// Switches every realized dashboard card into or out of bitmap mode (see
    /// NoteCardControl.IsBitmapMode / NoteCardBitmapCache). While a smooth-scroll session is
    /// active the containers show only their cached per-note bitmap, so recycling them costs a
    /// source swap instead of a full re-rasterization; when the session ends the live template
    /// returns so hover/menu/drag/mass-select behave normally.
    /// </summary>
    public static void SetRealizedCardBitmapMode(IReadOnlyList<DashboardVirtualizationHost> hosts, bool bitmapMode)
    {
        foreach (var host in hosts)
        {
            if (host.Child is not DashboardVirtualizedCardGrid grid)
                continue;

            if (grid.ResolveItemsPanel() is not Panel panel)
                continue;

            foreach (var child in panel.Children)
            {
                if (child is ContentPresenter { Content: NoteCardControl card })
                    card.IsBitmapMode = bitmapMode;
                else if (child is ContentPresenter { Content: DashboardTileHost tileHost })
                    tileHost.IsBitmapMode = bitmapMode;
            }
        }
    }

    /// <summary>
    /// Collapses the nine-slice CardShadowLayer of every realized card during a smooth-scroll
    /// session and restores it afterwards. The shadow layer (8 stretched images + grid + per-card
    /// BitmapCache) is a significant part of each card's scroll-time draw cost.
    /// </summary>
    private const int LiveRestorePerFrame = 8;
    private static readonly Queue<Action> LiveRestore = new();
    private static bool _liveRestoreScheduled;

    /// <summary>Drops a pending post-scroll return to live cards. A new scroll session must
    /// not have a leftover callback flip cards back to the live template mid-glide.</summary>
    public static void CancelStaggeredLiveRestore()
    {
        LiveRestore.Clear();
        _liveRestoreScheduled = false;
    }

    /// <summary>Returns realized cards to the live template a few per frame, the same way
    /// scroll surface caches are released, so settle does not rebuild every preview at once.</summary>
    public static void RestoreRealizedCardsStaggered(IReadOnlyList<DashboardVirtualizationHost> hosts)
    {
        CancelStaggeredLiveRestore();
        foreach (var host in hosts)
        {
            if (host.Child is not DashboardVirtualizedCardGrid grid)
                continue;

            if (grid.ResolveItemsPanel() is not Panel panel)
                continue;

            foreach (var child in panel.Children)
            {
                if (child is ContentPresenter { Content: NoteCardControl card })
                {
                    var captured = card;
                    LiveRestore.Enqueue(() =>
                    {
                        captured.IsBitmapMode = false;
                        captured.SetScrollShadowVisible(true);
                    });
                }
                else if (child is ContentPresenter { Content: DashboardTileHost tileHost })
                {
                    var captured = tileHost;
                    LiveRestore.Enqueue(() => captured.IsBitmapMode = false);
                }
            }
        }

        ScheduleLiveRestore();
    }

    private static void ScheduleLiveRestore()
    {
        if (_liveRestoreScheduled || LiveRestore.Count == 0)
            return;

        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null)
            return;

        _liveRestoreScheduled = true;
        dispatcher.BeginInvoke(RestoreLiveBatch, DispatcherPriority.Background);
    }

    private static void RestoreLiveBatch()
    {
        _liveRestoreScheduled = false;
        var restored = 0;
        while (restored < LiveRestorePerFrame && LiveRestore.Count > 0)
        {
            LiveRestore.Dequeue().Invoke();
            restored++;
        }

        if (LiveRestore.Count > 0)
            ScheduleLiveRestore();
    }

    public static void SetRealizedCardShadowVisibility(IReadOnlyList<DashboardVirtualizationHost> hosts, bool visible)
    {
        foreach (var host in hosts)
        {
            if (host.Child is not DashboardVirtualizedCardGrid grid)
                continue;

            if (grid.ResolveItemsPanel() is not Panel panel)
                continue;

            foreach (var child in panel.Children)
            {
                if (child is ContentPresenter { Content: NoteCardControl card })
                    card.SetScrollShadowVisible(visible);
            }
        }
    }

    private static readonly DependencyProperty CachedMotionCardProperty = DependencyProperty.RegisterAttached(
        "CachedMotionCard", typeof(FrameworkElement), typeof(DashboardScrollRenderGate), new PropertyMetadata(null));

    /// <summary>
    /// Same descendant search as <see cref="FindMotionCard"/>, but resolved once per container
    /// instance and cached — recycled containers reuse a fixed ItemTemplate visual tree, so the
    /// resolved motion-card descendant never changes across item swaps.
    /// Matches CardSurfaceMotionBehavior OR ChromeHoverMotionBehavior; no current dashboard card
    /// template sets ChromeHoverMotionBehavior, so callers that only care about CardSurface cards
    /// must re-check CardSurfaceMotionBehavior.GetIsEnabled on the result themselves.
    /// </summary>
    internal static FrameworkElement? ResolveMotionCard(DependencyObject container)
    {
        if (container.ReadLocalValue(CachedMotionCardProperty) is FrameworkElement cached)
            return cached;

        // Only cache a resolved card, never a miss: a freshly-generated ContentPresenter has no
        // visual children yet at Prepare time (ContentTemplate materializes during Measure), so
        // the very first resolve attempt on a new container legitimately finds nothing. Caching
        // that null would poison the container for its entire lifetime. Leaving misses uncached
        // lets the existing post-layout retries (OnLoaded, ContainersGenerated) resolve it once
        // the visual tree actually exists.
        var card = FindMotionCard(container);
        if (card is not null)
            container.SetValue(CachedMotionCardProperty, card);
        return card;
    }

    private static FrameworkElement? FindMotionCard(DependencyObject root)
    {
        if (root is FrameworkElement element
            && (CardSurfaceMotionBehavior.GetIsEnabled(element)
                || ChromeHoverMotionBehavior.GetIsEnabled(element)))
            return element;

        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            if (FindMotionCard(VisualTreeHelper.GetChild(root, i)) is { } nested)
                return nested;
        }

        return null;
    }

    private static IEnumerable<FrameworkElement> EnumerateMotionElements(DependencyObject root)
    {
        if (root is FrameworkElement element)
        {
            if (CardSurfaceMotionBehavior.GetIsEnabled(element))
                yield return element;
            if (ChromeHoverMotionBehavior.GetIsEnabled(element))
                yield return element;
        }

        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            foreach (var nested in EnumerateMotionElements(VisualTreeHelper.GetChild(root, i)))
                yield return nested;
        }
    }
}