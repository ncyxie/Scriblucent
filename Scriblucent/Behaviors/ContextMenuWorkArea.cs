using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;

namespace Scriblucent.Behaviors;

/// <summary>
/// Every context menu kept where it can be read. WPF keeps a popup on the screen, not out of the
/// taskbar's way: a long menu opened low ran on under the taskbar, out of reach. Opened, a menu
/// is moved into the monitor's work area; one taller than that is held to its height and scrolls
/// (the menu's template has a scroller). Its own offsets and height come back when it closes.
/// </summary>
internal static class ContextMenuWorkArea
{
    /// <summary>The card's transparent margin around the menu, where its baked shadow fades (App.xaml).</summary>
    private const double ShadowRoom = 32;

    private sealed record Kept(object Horizontal, object Vertical, object MaxHeight);

    private static readonly DependencyProperty KeptProperty = DependencyProperty.RegisterAttached(
        "Kept", typeof(Kept), typeof(ContextMenuWorkArea), new PropertyMetadata(null));

    private static bool _registered;

    internal static void Register()
    {
        if (_registered) return;
        _registered = true;
        EventManager.RegisterClassHandler(typeof(ContextMenu), ContextMenu.OpenedEvent, new RoutedEventHandler(Opened));
        EventManager.RegisterClassHandler(typeof(ContextMenu), ContextMenu.ClosedEvent, new RoutedEventHandler(Closed));
    }

    private static void Opened(object sender, RoutedEventArgs e)
    {
        if (sender is not ContextMenu menu || !ReferenceEquals(e.OriginalSource, menu)) return;
        if (menu.GetValue(KeptProperty) is null)
            menu.SetValue(KeptProperty, new Kept(menu.ReadLocalValue(ContextMenu.HorizontalOffsetProperty),
                menu.ReadLocalValue(ContextMenu.VerticalOffsetProperty), menu.ReadLocalValue(FrameworkElement.MaxHeightProperty)));
        menu.Dispatcher.BeginInvoke(() => Fit(menu, 0), DispatcherPriority.Loaded);
    }

    private static void Closed(object sender, RoutedEventArgs e)
    {
        if (sender is not ContextMenu menu || !ReferenceEquals(e.OriginalSource, menu) || menu.GetValue(KeptProperty) is not Kept kept) return;
        menu.ClearValue(KeptProperty);
        Put(menu, ContextMenu.HorizontalOffsetProperty, kept.Horizontal);
        Put(menu, ContextMenu.VerticalOffsetProperty, kept.Vertical);
        Put(menu, FrameworkElement.MaxHeightProperty, kept.MaxHeight);
    }

    private static void Put(DependencyObject target, DependencyProperty property, object value)
    {
        if (value == DependencyProperty.UnsetValue) target.ClearValue(property); else target.SetValue(property, value);
    }

    /// <summary>Moves the open menu's card into the work area (a few passes: WPF places it anew
    /// after each change, and may have flipped it).</summary>
    private static void Fit(ContextMenu menu, int pass)
    {
        if (pass > 3 || !menu.IsOpen || PresentationSource.FromVisual(menu) is not HwndSource { CompositionTarget: { } target } source || source.Handle == IntPtr.Zero) return;
        if (!WindowRect(source.Handle, out var window)) return;
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(MonitorFromWindow(source.Handle, 2 /* nearest */), ref info)) return;
        double sx = target.TransformToDevice.M11, sy = target.TransformToDevice.M22;
        // Where the card can be: clear of the taskbar, and with room for its shadow inside the
        // screen (WPF keeps a popup's whole window on the screen).
        var screen = info.Screen;
        var work = Rect.Intersect(info.Work, new Rect(screen.Left + ShadowRoom * sx, screen.Top + ShadowRoom * sy,
            Math.Max(0, screen.Width - ShadowRoom * sx * 2), Math.Max(0, screen.Height - ShadowRoom * sy * 2)));
        if (work.IsEmpty) return;
        double left = window.Left + ShadowRoom * sx, right = window.Right - ShadowRoom * sx;
        double top = window.Top + ShadowRoom * sy, bottom = window.Bottom - ShadowRoom * sy;
        // Taller than the work area: held to it, it scrolls; placed again once it has shrunk.
        if (bottom - top > work.Bottom - work.Top + 1)
        {
            menu.MaxHeight = (work.Bottom - work.Top) / sy + ShadowRoom * 2;
            Remeasure(menu, source);
            menu.Dispatcher.BeginInvoke(() => Fit(menu, pass + 1), DispatcherPriority.Loaded);
            return;
        }
        double dx = 0, dy = 0;
        if (bottom > work.Bottom) dy = work.Bottom - bottom;
        else if (top < work.Top) dy = work.Top - top;
        if (right > work.Right) dx = work.Right - right;
        else if (left < work.Left) dx = work.Left - left;
        // Cut short where it was asked for (WPF gives a popup only the room left below it): it
        // moves up as far as it needs, to show all it holds or as much as the work area does.
        if (Math.Abs(dy) < 1 && ScrollerOf(menu) is { ScrollableHeight: > .5 } scroller && top > work.Top + 1)
            dy = -Math.Min(scroller.ScrollableHeight * sy, top - work.Top);
        if (Math.Abs(dx) < 1 && Math.Abs(dy) < 1) return;
        if (Math.Abs(dx) >= 1) menu.HorizontalOffset += dx / sx;
        if (Math.Abs(dy) >= 1) menu.VerticalOffset += dy / sy;
        // WPF sized it to the room it had where it opened: measured again, it takes the room it has now.
        Remeasure(menu, source);
        menu.Dispatcher.BeginInvoke(() => Check(menu, pass, dx, dy, window), DispatcherPriority.Loaded);
    }

    /// <summary>A flipped menu takes its offsets the other way: if the move went wrong, it is
    /// turned round once.</summary>
    private static void Check(ContextMenu menu, int pass, double dx, double dy, Rect before)
    {
        if (!menu.IsOpen || PresentationSource.FromVisual(menu) is not HwndSource { CompositionTarget: { } target } source || !WindowRect(source.Handle, out var now)) return;
        double sx = target.TransformToDevice.M11, sy = target.TransformToDevice.M22;
        if (Math.Abs(dy) >= 1 && Math.Sign(now.Top - before.Top) == -Math.Sign(dy)) menu.VerticalOffset -= 2 * dy / sy;
        if (Math.Abs(dx) >= 1 && Math.Sign(now.Left - before.Left) == -Math.Sign(dx)) menu.HorizontalOffset -= 2 * dx / sx;
        menu.Dispatcher.BeginInvoke(() => Fit(menu, pass + 1), DispatcherPriority.Loaded);
    }

    private static void Remeasure(ContextMenu menu, HwndSource source)
    {
        for (DependencyObject? at = menu; at is not null; at = System.Windows.Media.VisualTreeHelper.GetParent(at))
            (at as UIElement)?.InvalidateMeasure();
        (source.RootVisual as UIElement)?.InvalidateMeasure();
    }

    private static ScrollViewer? ScrollerOf(DependencyObject root)
    {
        for (var i = 0; i < System.Windows.Media.VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
            if (child is ScrollViewer found) return found;
            if (ScrollerOf(child) is { } deeper) return deeper;
        }
        return null;
    }

    [StructLayout(LayoutKind.Sequential)] private struct NativeRect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct MonitorInfo { public int Size; public NativeRect Monitor; public NativeRect WorkArea; public int Flags; public readonly Rect Work => new(WorkArea.Left, WorkArea.Top, WorkArea.Right - WorkArea.Left, WorkArea.Bottom - WorkArea.Top); public readonly Rect Screen => new(Monitor.Left, Monitor.Top, Monitor.Right - Monitor.Left, Monitor.Bottom - Monitor.Top); }
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr window, out NativeRect rect);
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr window, int flags);
    [DllImport("user32.dll")] private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

    private static bool WindowRect(IntPtr window, out Rect rect)
    {
        var ok = GetWindowRect(window, out NativeRect native);
        rect = ok ? new Rect(native.Left, native.Top, native.Right - native.Left, native.Bottom - native.Top) : Rect.Empty;
        return ok;
    }
}
