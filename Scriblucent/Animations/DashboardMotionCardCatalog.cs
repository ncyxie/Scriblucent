using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Scriblucent.Behaviors;
using Scriblucent.Controls;
using Scriblucent.Library;
using Scriblucent.Services;
using Scriblucent.ViewModels;

namespace Scriblucent.Animations;

internal static class DashboardMotionCardCatalog
{
    public static bool TryGetItemId(FrameworkElement element, out Guid id)
    {
        id = Guid.Empty;
        if (TryGetIdFromObject(element.Tag, out id))
            return true;

        return TryGetIdFromObject(element.DataContext, out id);
    }

    public static bool TryGetItemIdFromGridItem(object? item, DashboardMotionScope scope, out Guid id)
    {
        return TryGetIdFromObject(item, out id) && ((ILibraryItem)item!).Kind.Scope() == scope;
    }

    private static bool TryGetIdFromObject(object? value, out Guid id)
    {
        id = (value as ILibraryItem)?.Document.Id ?? Guid.Empty;
        return value is ILibraryItem;
    }

    public static bool MatchesScope(FrameworkElement element, DashboardMotionScope scope)
        => (element.DataContext as ILibraryItem)?.Kind.Scope() == scope;

    public static FrameworkElement? ResolveLayoutRoot(FrameworkElement element, DashboardMotionScope scope)
    {
        DependencyObject? current = element;
        while (current is not null and not LibraryCard) current = VisualTreeHelper.GetParent(current);
        return current is LibraryCard card && MatchesScope(card, scope) ? card : null;
    }

    public static FrameworkElement ResolveMotionSurface(FrameworkElement layoutRoot)
        => (layoutRoot as LibraryCard)?.Face ?? layoutRoot;

    public static bool TryResolveCard(
        FrameworkElement element,
        DashboardMotionScope scope,
        out FrameworkElement layoutRoot,
        out FrameworkElement motionSurface,
        out Guid itemId)
    {
        layoutRoot = null!;
        motionSurface = null!;
        itemId = Guid.Empty;

        var resolved = ResolveLayoutRoot(element, scope);
        if (resolved is null || !TryGetItemId(resolved, out itemId))
            return false;

        layoutRoot = resolved;
        motionSurface = ResolveMotionSurface(layoutRoot);
        return true;
    }

    public static (double Width, double MinHeight) GetListingLayoutDefaults(DashboardMotionScope scope, bool grouped = false)
        => scope switch
        {
            DashboardMotionScope.Flashcards => grouped ? (236, 112) : (320, 184),
            DashboardMotionScope.Quizzes => grouped ? (236, 112) : (320, 174),
            DashboardMotionScope.MindMaps => grouped ? (236, 136) : (350, 204),
            _ => grouped ? (236, 112) : (220, 140)
        };

    public static IEnumerable<FrameworkElement> EnumerateLayoutRoots(DependencyObject root, DashboardMotionScope scope)
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is LibraryCard card)
            {
                if (MatchesScope(card, scope)) yield return card;
                continue;
            }

            foreach (var nested in EnumerateLayoutRoots(child, scope))
                yield return nested;
        }
    }
}