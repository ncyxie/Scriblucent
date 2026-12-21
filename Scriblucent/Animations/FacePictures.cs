using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;

namespace Scriblucent.Animations;

/// <summary>
/// A face kept as one picture (a ClearType BitmapCache) is meant to be still. While something inside it
/// moves or paints, the picture is set aside and the face is drawn live: WPF would otherwise draw the
/// picture again on every frame, and text inside it loses ClearType under an eased fade (for good) or
/// under a clip. Once everything inside is at rest, the face is a picture again, drawn afresh.
/// </summary>
internal static class FacePictures
{
    private static readonly ConditionalWeakTable<UIElement, StrongBox<int>> Aside = new();

    /// <summary>The picture holding the element, if it is inside one.</summary>
    internal static UIElement? Holding(DependencyObject element)
    {
        for (var node = VisualTreeHelper.GetParent(element); node is not null; node = VisualTreeHelper.GetParent(node))
            if (node is UIElement picture && (Aside.TryGetValue(picture, out _) || picture.CacheMode is BitmapCache { EnableClearType: true }))
                return picture;
        return null;
    }

    internal static void SetAside(UIElement picture)
    {
        if (Aside.TryGetValue(picture, out var count)) { count.Value++; return; }
        Aside.Add(picture, new StrongBox<int>(1));
        picture.SetCurrentValue(UIElement.CacheModeProperty, null);
    }

    internal static void PutBack(UIElement picture)
    {
        if (!Aside.TryGetValue(picture, out var count) || --count.Value > 0) return;
        Aside.Remove(picture);
        // Drops only the value set aside above; whatever the face's own value is now comes back.
        picture.InvalidateProperty(UIElement.CacheModeProperty);
    }
}
