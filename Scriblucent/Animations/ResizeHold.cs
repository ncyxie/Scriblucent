using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Shapes;

namespace Scriblucent.Animations;

/// <summary>
/// A stage resized on every frame lays itself out for real, but most of what is on it (buttons, tabs,
/// labels) keeps its size and only moves. Those parts are held as pictures while it lasts, so a frame
/// draws only what really changes: the frames, fields and cards that grow or shrink. A held part that
/// does change is simply drawn again.
/// </summary>
internal sealed class ResizeHold
{
    private readonly List<FrameworkElement> _held = [];

    /// <summary>The stage is laid out only to see what will change: nothing on it is to follow.</summary>
    internal static bool IsTrying { get; private set; }

    /// <param name="stage">What is resized.</param>
    /// <param name="layOut">Lays the stage out as it will be at the end (true) or as it is now (false).</param>
    internal static ResizeHold Begin(FrameworkElement stage, Action<bool> layOut)
    {
        var hold = new ResizeHold();
        var sizes = new Dictionary<UIElement, Size>();
        IsTrying = true;
        try
        {
            layOut(true);
            Measure(stage, sizes);
            layOut(false);
        }
        finally { IsTrying = false; }
        hold.Collect(stage, sizes);
        foreach (var part in hold._held) UiMotion.BeginMotionPrep(part);
        return hold;
    }

    internal void Release()
    {
        foreach (var part in _held) UiMotion.EndMotionPrep(part);
        _held.Clear();
    }

    private static void Measure(DependencyObject at, Dictionary<UIElement, Size> sizes)
    {
        if (at is UIElement element)
        {
            if (!element.IsVisible) return;
            sizes[element] = element.RenderSize;
        }
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(at); i++) Measure(VisualTreeHelper.GetChild(at, i), sizes);
    }

    private void Collect(DependencyObject at, Dictionary<UIElement, Size> sizes)
    {
        if (at is UIElement { IsVisible: false } or AdornerLayer or System.Windows.Interop.HwndHost) return;
        if (at is FrameworkElement { ActualWidth: > 0, ActualHeight: > 0 } part && sizes.TryGetValue(part, out var size)
            && size == part.RenderSize && KeepsSize(part, sizes))
        {
            // Bare lines and faces are cheaper drawn than kept.
            if (part is not (Shape or ScrollBar) && VisualTreeHelper.GetChildrenCount(part) > 0 || part is TextBlock) _held.Add(part);
            return;
        }
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(at); i++) Collect(VisualTreeHelper.GetChild(at, i), sizes);
    }

    /// <summary>Nothing in it changes size either, nor is it a native view, which no picture holds.</summary>
    private static bool KeepsSize(DependencyObject at, Dictionary<UIElement, Size> sizes)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(at); i++)
        {
            var child = VisualTreeHelper.GetChild(at, i);
            if (child is UIElement { IsVisible: false }) continue;
            if (child is System.Windows.Interop.HwndHost) return false;
            if (child is UIElement element && (!sizes.TryGetValue(element, out var size) || size != element.RenderSize)) return false;
            if (!KeepsSize(child, sizes)) return false;
        }
        return true;
    }
}
