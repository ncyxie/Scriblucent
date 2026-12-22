using System.Windows;
using System.Windows.Media;

namespace Scriblucent.Animations;

/// <summary>Accounts the temporary motion textures. One may be as large as the screen, never larger: a
/// fixed limit held a dashboard as a picture or not by how large its window happened to be.</summary>
internal static class MotionCacheBudget
{
    internal static readonly double PerSurfacePixels = Math.Max(2_000_000, GetSystemMetrics(78) * (double)GetSystemMetrics(79) /* all screens */);
    internal static readonly double TotalPixels = Math.Max(8_000_000, PerSurfacePixels * 3);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
    private static double _reserved;
    private static readonly object Gate = new();
    internal static double ReservedPixels { get { lock (Gate) return _reserved; } }
    internal static double TryReserve(FrameworkElement element)
    {
        if (!MotionPolicy.Spatial || element.CacheMode is not null) return 0;
        var dpi = VisualTreeHelper.GetDpi(element);
        var pixels = Math.Ceiling(element.ActualWidth * dpi.DpiScaleX) * Math.Ceiling(element.ActualHeight * dpi.DpiScaleY);
        return TryReservePixels(pixels);
    }
    internal static double TryReservePixels(double pixels, bool requireSpatial = true)
    {
        lock (Gate)
        {
            if ((requireSpatial && !MotionPolicy.Spatial) || !double.IsFinite(pixels) || pixels <= 0 || pixels > PerSurfacePixels || _reserved + pixels > TotalPixels) return 0;
            _reserved += pixels;
            return pixels;
        }
    }
    internal static void Release(double pixels) { lock (Gate) _reserved = Math.Max(0, _reserved - pixels); }
}
