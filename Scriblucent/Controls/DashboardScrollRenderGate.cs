using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Scriblucent.Animations;
using Scriblucent.Behaviors;

namespace Scriblucent.Controls;

/// <summary>
/// Tells whether a list glides under the pointer, and keeps its cards from answering it meanwhile.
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