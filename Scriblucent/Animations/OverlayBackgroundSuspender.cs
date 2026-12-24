using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;

namespace Scriblucent.Animations;

/// <summary>Suspension is scoped to its window; nested overlays cannot resume another window's content.</summary>
internal static class OverlayBackgroundSuspender
{
    private sealed class State
    {
        internal int Depth;
        internal readonly List<(FrameworkElement Element, Visibility Visibility)> Elements = new();
    }
    private static readonly ConditionalWeakTable<Window, State> States = new();
    internal static bool IsSuspended(Window? owner) => owner is not null && States.TryGetValue(owner, out var state) && state.Depth > 0;
    /// <summary>The page behind the panel, while it is on screen.</summary>
    private static IEnumerable<FrameworkElement> PageBehind(FrameworkElement overlayHost) =>
        overlayHost.Parent is not Panel parent ? [] : parent.Children.OfType<FrameworkElement>().Where(element =>
            !ReferenceEquals(element, overlayHost) && Panel.GetZIndex(element) < 200 && element.Visibility == Visibility.Visible);

    /// <summary>Holds the page as one picture while the blur fades in over it: nothing on it changes then, and
    /// drawing all of it again under every step of the fade cost every other picture. Without a graphics card
    /// making that picture costs more than it saves. Release each with <see cref="UiMotion.EndMotionPrep"/>.</summary>
    internal static IReadOnlyList<FrameworkElement> HoldPage(FrameworkElement overlayHost)
    {
        if (MotionPolicy.LightweightRendering) return [];
        var page = PageBehind(overlayHost).ToList();
        foreach (var element in page) UiMotion.BeginMotionPrep(element);
        return page;
    }

    public static void TrySuspend(FrameworkElement overlayHost)
    {
        if (overlayHost.Parent is not Panel || Window.GetWindow(overlayHost) is not { } owner) return;
        var state = States.GetValue(owner, _ => new());
        if (state.Depth == 0)
        {
            state.Elements.Clear();
            foreach (var element in PageBehind(overlayHost).ToList())
            {
                state.Elements.Add((element, element.Visibility));
                element.Visibility = Visibility.Hidden;
            }
        }
        state.Depth++;
    }
    internal static T WithPageVisible<T>(Window? owner, Func<T> action)
    {
        if (owner is null || !States.TryGetValue(owner, out var state) || state.Depth == 0) return action();
        foreach (var (element, visibility) in state.Elements) element.Visibility = visibility;
        try { return action(); }
        finally { foreach (var (element, _) in state.Elements) element.Visibility = Visibility.Hidden; }
    }
    public static void TryResume(FrameworkElement overlayHost)
    {
        if (Window.GetWindow(overlayHost) is not { } owner || !States.TryGetValue(owner, out var state) || state.Depth == 0) return;
        if (--state.Depth > 0) return;
        foreach (var (element, visibility) in state.Elements) element.Visibility = visibility;
        state.Elements.Clear();
        OverlayBackdropCapture.Invalidate(owner);
    }
}
