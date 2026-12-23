using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Scriblucent.Animations;
using Scriblucent.Controls;

namespace Scriblucent;

/// <summary>
/// The pages as a floating card over the workspace, from the window's left edge: the app's raised card,
/// as its menus and drop-down panels (App.xaml ContextMenu), inset by the stage's own gaps. It is a popup,
/// the one surface WPF draws above the native page. When and why it shows is its window's to decide.
/// One card is one showing: WPF places a reopened popup from what it kept of its last showing, not from
/// where it is told (it stood 21.6 above its place), so it is taken apart when it goes.
/// </summary>
internal sealed class PagesCard
{
    /// <summary>The stage's gaps to the window (Workspace.FrameInset), kept by the card.</summary>
    internal static readonly Thickness Inset = new(10, 6, 10, 10);
    private const double Bleed = 32;
    private const double WindowCornerRadius = 8;

    private readonly Window _window;
    private readonly Panel _host;
    private readonly FrameworkElement _side, _pages;
    private readonly Func<double> _width;
    private readonly Action<Point, MouseButton> _clickedBeside;
    private readonly BlendedPopup _popup;

    /// <param name="host">Holds the popup: a logical child of the window, so the dialogs of what is on the
    /// card (rename, move, delete) are owned by the window, centred on it and kept above it.</param>
    /// <param name="side">The docked panel's place, which the card stands over.</param>
    internal PagesCard(Window window, Panel host, FrameworkElement side, FrameworkElement pages, Func<double> width, Action<Point, MouseButton> clickedBeside)
    {
        (_window, _host, _side, _pages, _width, _clickedBeside) = (window, host, side, pages, width, clickedBeside);
        Face = new Border { CornerRadius = new CornerRadius(14) };
        Behaviors.RoundedClipBehavior.SetIsEnabled(Face, true);
        var surface = new SurfaceMaterialBorder { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(14), Child = Face, SnapsToDevicePixels = true };
        SurfaceMaterial.SetKind(surface, SurfaceMaterialKind.Raised);
        surface.SetResourceReference(Border.BackgroundProperty, "CardBackground");
        surface.SetResourceReference(Border.BorderBrushProperty, "PopupBorder");
        // Room around it for the shadow's whole falloff (it may rise into the title bar).
        Body = new Grid
        {
            Margin = new Thickness(Inset.Left, Bleed + Inset.Top, Bleed, 0),
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, UseLayoutRounding = true
        };
        Body.Children.Add(new BakedElevationLayer { Kind = BakedElevationLayer.ElevationKind.PopupCard, IsHitTestVisible = false });
        Body.Children.Add(surface);
        Root = new Grid { ClipToBounds = true, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
        Root.Children.Add(Body);
        Root.SizeChanged += (_, _) => Clip();
        _popup = new BlendedPopup(Root)
        {
            // It stays while the app works with it (dialogs, menus); the window decides
            // when it goes: a click beside it, Escape, a page chosen, another app in front.
            StaysOpen = true, Placement = PlacementMode.Relative, PlacementTarget = side,
            VerticalOffset = -Bleed, PopupAnimation = PopupAnimation.None
        };
        // WPF raises a popup above every window as it shows it; once shown, it is put back in
        // the window's own order.
        _popup.Opened += (_, _) => _window.Dispatcher.BeginInvoke(KeepInWindowOrder, DispatcherPriority.ApplicationIdle);
        _host.Children.Add(_popup);
    }

    /// <summary>Everything the popup shows: the card and the room for its shadow.</summary>
    internal Grid Root { get; }
    /// <summary>The card with its shadow, which arrives and leaves as one.</summary>
    internal Grid Body { get; }
    /// <summary>What holds the pages.</summary>
    internal Border Face { get; }
    /// <summary>Over the rest of the window beside the card: a click there puts the card away.</summary>
    internal ClickCatcher? Beside { get; private set; }
    internal bool IsOpen => _popup.IsOpen;

    /// <summary>The popup was closed by something other than its window.</summary>
    internal event Action? ClosedByItself;
    private void PopupClosed(object? sender, EventArgs e) => ClosedByItself?.Invoke();

    /// <summary>Opens with the pages on it, at its place but not yet arrived (<see cref="Arrive"/>) or
    /// standing there (<see cref="StandStill"/>).</summary>
    internal void Open()
    {
        Face.Child = _pages;
        // Sized and placed before it shows, so nothing about it changes while it arrives.
        Fit();
        _popup.Closed -= PopupClosed;
        _popup.IsOpen = true;
        _popup.Closed += PopupClosed;
        KeepInWindowOrder();
        Place();
    }

    /// <summary>In place without motion (a resize, or where its picture stands), whatever was leaving.</summary>
    internal void StandStill()
    {
        _popup.Opened -= Slide;
        UiMotion.Stop(Body); Body.Opacity = 1;
        if (Body.RenderTransform is TranslateTransform rest) rest.X = 0;
    }

    internal void Arrive()
    {
        _popup.Opened -= Slide;
        Body.RenderTransform = Body.RenderTransform as TranslateTransform ?? new TranslateTransform();
        Body.Opacity = MotionPolicy.Enabled ? 0 : 1;
        // WPF makes a popup's window only after the frame it was asked to open in, and making it
        // takes 15-30 ms: begun before, the motion would spend its first frames where nothing shows.
        if (PresentationSource.FromVisual(Body) is null) _popup.Opened += Slide;
        else Slide(null, EventArgs.Empty);
    }

    /// <summary>The card arrives from the window's edge, as the side panel would. It is still while it
    /// moves, so it moves as a picture (as when it leaves): drawn part by part, it came at half the
    /// screen's rate.</summary>
    private void Slide(object? sender, EventArgs e)
    {
        _popup.Opened -= Slide;
        if (Body.RenderTransform is not TranslateTransform slide) return;
        UiMotion.RunComposited(Body,
        [
            UiMotion.Track(120, UiMotion.OutSine, 0, 1, value => Body.Opacity = value),
            UiMotion.Track(UiMotion.OpenMs, UiMotion.OutCubic, MotionPolicy.Spatial ? -24 : 0, 0, value => slide.X = value)
        ], glides: true);
    }

    /// <summary>Slides back out the way it came, or is gone at once.</summary>
    internal void Leave(bool animate, Action gone)
    {
        _popup.Closed -= PopupClosed;
        if (!animate || !MotionPolicy.Enabled || !_popup.IsOpen) { gone(); return; }
        var back = Body.RenderTransform as TranslateTransform ?? new TranslateTransform();
        Body.RenderTransform = back;
        UiMotion.RunComposited(Body,
        [
            UiMotion.Track(140, UiMotion.InSine, Body.Opacity, 0, value => Body.Opacity = value),
            UiMotion.Track(160, UiMotion.InCubic, back.X, MotionPolicy.Spatial ? -24 : 0, value => back.X = value)
        ], gone, glides: true);
    }

    internal void TakeApart()
    {
        UiMotion.Stop(Body);
        _popup.Closed -= PopupClosed;
        // The pages leave the card first, and the pointer is told while they are nowhere: a row's
        // name card (tooltip) still showing lets go. Moved along with them it kept measuring
        // against the card's window, gone by then, which WPF answers with a fault.
        Face.Child = null;
        Mouse.Synchronize();
        _popup.IsOpen = false;
        _popup.Child = null;
        _host.Children.Remove(_popup);
        Beside?.Dispose(); Beside = null;
    }

    internal bool Contains(Point screen) => Body.IsVisible && new Rect(Body.RenderSize).Contains(Body.PointFromScreen(screen));

    // ---- Its place ---------------------------------------------------------------------------

    /// <summary>Keeps the card on the window's edge as the window moves, resizes or maximizes
    /// (a popup is its own window and keeps its place unless told), and inside the window's
    /// rounded corners.</summary>
    internal void Place()
    {
        if (!_popup.IsOpen) return;
        Fit();
        Root.UpdateLayout();
        Clip();
        _popup.HorizontalOffset += .01; _popup.HorizontalOffset -= .01;
        KeepInWindowOrder();
    }

    /// <summary>The card is ordered as the window's own: above it, below its dialogs and below
    /// other apps, not always on top as a popup would be. Windows keeps it there only while it is
    /// owned: without that, a dialog closing brought the window up over the card, hiding it.</summary>
    internal void KeepInWindowOrder()
    {
        if (!_popup.IsOpen || PresentationSource.FromVisual(Root) is not HwndSource { Handle: var card } || card == IntPtr.Zero) return;
        var window = new WindowInteropHelper(_window).Handle;
        if (window != IntPtr.Zero && GetWindow(card, 4 /* its owner */) != window) SetWindowLongPtr(card, -8 /* its owner */, window);
        SetWindowPos(card, new IntPtr(-2) /* not topmost */, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010 /* no size, move, activate */);
        Beside?.PutUnder(card);
    }

    /// <summary>Fits the popup to what of the window is on the screen. WPF moves a popup that would
    /// cross the screen's usable area (a window reaching under the taskbar or past an edge), which set
    /// the card above or beside its place; fitted, it is never moved. The card keeps the stage's gaps
    /// to the window, or to the usable area where the window runs past it, and its shadow rises into
    /// the title bar only as far as the screen allows. The popup is no larger than the card and its
    /// shadow: over the whole window it passed the three quarters of the screen WPF allows a popup,
    /// and lost its lower end.</summary>
    private void Fit()
    {
        if (_side.ActualHeight <= 0) return;
        if (PresentationSource.FromVisual(_window) is not HwndSource { CompositionTarget: { } target } source) return;
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(MonitorFromWindow(source.Handle, 2 /* nearest */), ref info)) return;
        var toDip = target.TransformFromDevice;
        var workTop = toDip.Transform(new Point(info.Work.Left, info.Work.Top));
        var workEnd = toDip.Transform(new Point(info.Work.Right, info.Work.Bottom));
        var side = toDip.Transform(_side.PointToScreen(new Point()));
        var windowRight = side.X + (_window.Content is FrameworkElement content ? content.ActualWidth - _side.TranslatePoint(new Point(), content).X : _window.ActualWidth);
        var rise = Math.Clamp(side.Y - workTop.Y, 0, Bleed);
        var shift = Math.Max(0, workTop.X - side.X);
        var bottom = Math.Min(side.Y + _side.ActualHeight, workEnd.Y);
        var right = Math.Min(windowRight, workEnd.X);
        _popup.VerticalOffset = -rise;
        _popup.HorizontalOffset = shift;
        Body.Margin = new Thickness(Inset.Left, rise + Inset.Top, Bleed, 0);
        _pages.Width = _width();
        Face.Height = Math.Max(120, bottom - Inset.Bottom - (side.Y + Inset.Top) - 2);
        Root.Height = Math.Max(0, bottom - (side.Y - rise));
        Root.Width = Inset.Left + _pages.Width + 2 + Bleed;
        var left = side.X + shift;
        Beside ??= new ClickCatcher(source.Handle, _clickedBeside);
        Beside.Place(Rect.Transform(new Rect(left, side.Y, Math.Max(0, right - left), Math.Max(0, bottom - side.Y)), target.TransformToDevice));
    }

    /// <summary>Windows 11 rounds a window's lower corners (not while maximized); the card's popup, a
    /// window of its own over the left one, is rounded with it so it never pokes past it.</summary>
    private void Clip()
    {
        if (Root is not { ActualWidth: > 0, ActualHeight: > 0 }) return;
        double w = Root.ActualWidth, h = Root.ActualHeight;
        var r = _window.WindowState == WindowState.Maximized || Environment.OSVersion.Version.Build < 22000 ? 0 : WindowCornerRadius;
        var shape = new StreamGeometry();
        using (var path = shape.Open())
        {
            path.BeginFigure(new Point(0, 0), true, true);
            path.LineTo(new Point(w, 0), false, false);
            path.LineTo(new Point(w, h), false, false);
            path.LineTo(new Point(r, h), false, false);
            if (r > 0) path.ArcTo(new Point(0, h - r), new Size(r, r), 0, false, SweepDirection.Clockwise, false, false);
        }
        shape.Freeze();
        Root.Clip = shape;
    }

    // ---- While a dialog or a panel covers the window -----------------------------------------

    /// <summary>A picture of the card to stand in its place on <paramref name="host"/>, blurred and dimmed
    /// with the rest of the window (none while it does not show).</summary>
    internal Image? Picture(Visual host)
    {
        if (!_popup.IsOpen || Root is not { ActualWidth: > 0, ActualHeight: > 0 }
            || PresentationSource.FromVisual(Root) is null || PresentationSource.FromVisual(host) is null) return null;
        var size = Root.RenderSize;
        var dpi = VisualTreeHelper.GetDpi(Root);
        var drawing = new DrawingVisual();
        using (var context = drawing.RenderOpen())
            context.DrawRectangle(new VisualBrush(Root) { ViewboxUnits = BrushMappingMode.Absolute, Viewbox = new Rect(size), Stretch = Stretch.Fill }, null, new Rect(size));
        // Blurred, it needs no more detail than the backdrop has, and is drawn in a fraction of the time.
        var detail = MotionPolicy.BackdropBlur ? .5 : 1;
        var picture = new RenderTargetBitmap((int)Math.Ceiling(size.Width * dpi.DpiScaleX * detail), (int)Math.Ceiling(size.Height * dpi.DpiScaleY * detail),
            dpi.PixelsPerInchX * detail, dpi.PixelsPerInchY * detail, PixelFormats.Pbgra32);
        picture.Render(drawing);
        picture.Freeze();
        var at = host.PointFromScreen(Root.PointToScreen(new Point()));
        return new Image
        {
            Source = picture, Stretch = Stretch.Fill, Width = size.Width, Height = size.Height, IsHitTestVisible = false,
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
            // Its far edges may pass the host's: never squeezed to fit.
            Margin = new Thickness(at.X, at.Y, -size.Width, -size.Height)
        };
    }

    /// <summary>Out of sight and touch, but still there: it would stand sharp above the cover.</summary>
    internal void Veil(bool instant)
    {
        if (Beside is { } beside) beside.Catches = false;
        if (instant) { UiMotion.Stop(Root); Root.Opacity = 0; } else UiMotion.Fade(Root, 0, 160);
    }

    internal void Unveil()
    {
        UiMotion.Stop(Root); Root.Opacity = 1;
        if (Beside is { } beside) beside.Catches = true;
    }

    [StructLayout(LayoutKind.Sequential)] private struct ScreenRect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct MonitorInfo { public int Size; public ScreenRect Monitor, Work; public uint Flags; }
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr window, uint flags);
    [DllImport("user32.dll")] private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr window, uint which);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] private static extern IntPtr SetWindowLongPtr(IntPtr window, int index, IntPtr value);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
}
