using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace Scriblucent.Services;

/// <summary>
/// See-through windows that Windows blends with what is under them. One WPF makes see-through
/// itself (AllowsTransparency) is a layered window: unless it draws very little, it reaches the
/// screen on every second refresh only (at 165 Hz some 85 pictures a second instead of 140). They
/// look the same. A dialog asks for it with <c>IsBlended</c>, a popup is a BlendedPopup.
/// </summary>
internal static class WindowBlending
{
    private const int WmHitTest = 0x0084, HitTransparent = -1;
    private const int TransitionsOff = 3, CornerPreference = 33, CornersSquare = 1;

    public static readonly DependencyProperty IsBlendedProperty = DependencyProperty.RegisterAttached(
        "IsBlended", typeof(bool), typeof(WindowBlending), new PropertyMetadata(false, IsBlendedChanged));
    public static bool GetIsBlended(DependencyObject window) => (bool)window.GetValue(IsBlendedProperty);
    public static void SetIsBlended(DependencyObject window, bool value) => window.SetValue(IsBlendedProperty, value);

    private static void IsBlendedChanged(DependencyObject target, DependencyPropertyChangedEventArgs e)
    {
        if (target is not Window window || e.NewValue is not true) return;
        window.SourceInitialized += (_, _) =>
        {
            if (PresentationSource.FromVisual(window) is not HwndSource source || window.Content is not FrameworkElement content) return;
            Blend(source, content);
            // It arrives, leaves and is shaped as the app draws it: Windows adds nothing of its own.
            Set(source.Handle, TransitionsOff, 1);
            Set(source.Handle, CornerPreference, CornersSquare);
        };
    }

    /// <summary>To be called before the window is first shown.</summary>
    internal static void Blend(HwndSource source, FrameworkElement content)
    {
        if (source.CompositionTarget is not { } target) return;
        target.BackgroundColor = Colors.Transparent;
        // An empty region: nothing is blurred, but Windows heeds how see-through each pixel is.
        var nothing = CreateRectRgn(0, 0, -1, -1);
        var blend = new BlurBehind { Flags = 1 | 2 /* enabled, region */, Enabled = 1, Region = nothing };
        DwmEnableBlurBehindWindow(source.Handle, ref blend);
        DeleteObject(nothing);
        // A layered window lets clicks through wherever nothing is drawn; this one is told where.
        source.AddHook((IntPtr _, int message, IntPtr _, IntPtr at, ref bool handled) =>
        {
            if (message != WmHitTest || PresentationSource.FromVisual(content) is null) return IntPtr.Zero;
            var point = content.PointFromScreen(new Point((short)(at.ToInt64() & 0xFFFF), (short)(at.ToInt64() >> 16 & 0xFFFF)));
            if (content.Opacity > 0 && content.InputHitTest(point) is not null) return IntPtr.Zero;
            handled = true;
            return new IntPtr(HitTransparent);
        });
    }

    private static void Set(IntPtr window, int attribute, int value) => DwmSetWindowAttribute(window, attribute, ref value, sizeof(int));

    [StructLayout(LayoutKind.Sequential)]
    private struct BlurBehind { public int Flags, Enabled; public IntPtr Region; public int OnMaximized; }

    [DllImport("dwmapi.dll")] private static extern int DwmEnableBlurBehindWindow(IntPtr window, ref BlurBehind blend);
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateRectRgn(int left, int top, int right, int bottom);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr handle);
}
