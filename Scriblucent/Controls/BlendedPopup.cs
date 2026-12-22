using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;

namespace Scriblucent.Controls;

/// <summary>
/// A see-through popup that Windows blends with what is under it. One WPF makes see-through itself
/// (<see cref="Popup.AllowsTransparency"/>) is a layered window, which reaches the screen on every
/// second refresh only (165 Hz: 85 pictures a second scrolling, against 140). It looks the same.
/// </summary>
internal sealed class BlendedPopup : Popup
{
    private const int WmHitTest = 0x0084, HitTransparent = -1;
    private readonly FrameworkElement _content;

    internal BlendedPopup(FrameworkElement content)
    {
        _content = content;
        // Its window is made anew when it opens; this comes before that window is shown.
        PresentationSource.AddSourceChangedHandler(content, (_, e) => { if (e.NewSource is HwndSource source) Blend(source); });
        Child = content;
    }

    private void Blend(HwndSource source)
    {
        if (source.CompositionTarget is not { } target) return;
        target.BackgroundColor = Colors.Transparent;
        // An empty region: nothing is blurred, but Windows heeds how see-through each pixel is.
        var nothing = CreateRectRgn(0, 0, -1, -1);
        var blend = new BlurBehind { Flags = 1 | 2 /* enabled, region */, Enabled = 1, Region = nothing };
        DwmEnableBlurBehindWindow(source.Handle, ref blend);
        DeleteObject(nothing);
        source.RemoveHook(PassThrough);
        source.AddHook(PassThrough);
    }

    // A layered window lets clicks through wherever nothing is drawn; this one is told where.
    private IntPtr PassThrough(IntPtr window, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message != WmHitTest || PresentationSource.FromVisual(_content) is null) return IntPtr.Zero;
        var at = _content.PointFromScreen(new Point((short)(lParam.ToInt64() & 0xFFFF), (short)(lParam.ToInt64() >> 16 & 0xFFFF)));
        if (_content.Opacity > 0 && _content.InputHitTest(at) is not null) return IntPtr.Zero;
        handled = true;
        return new IntPtr(HitTransparent);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BlurBehind { public int Flags, Enabled; public IntPtr Region; public int OnMaximized; }

    [DllImport("dwmapi.dll")] private static extern int DwmEnableBlurBehindWindow(IntPtr window, ref BlurBehind blend);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateRectRgn(int left, int top, int right, int bottom);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr handle);
}
