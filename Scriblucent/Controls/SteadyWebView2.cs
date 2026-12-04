using System.Runtime.InteropServices;
using System.Windows;
using Microsoft.Web.WebView2.Wpf;

namespace Scriblucent.Controls;

/// <summary>
/// A WebView2 that moves its native window only when its place has changed. WPF tells every
/// native child where it is after each layout pass of its window, and WebView2 answers each time
/// by setting its window's position and the browser's bounds (cross-process): with a note open,
/// any animation that touches layout anywhere in the window (a hover fading, a panel easing
/// open) paid for it every frame. A new or rebuilt window, a change of visibility or DPI, and
/// the browser becoming ready are always placed.
/// </summary>
public class SteadyWebView2 : WebView2
{
    private Rect? _placed;

    public SteadyWebView2()
    {
        IsVisibleChanged += (_, _) => _placed = null;
        Loaded += (_, _) => _placed = null;
        Unloaded += (_, _) => _placed = null;
        CoreWebView2InitializationCompleted += (_, e) =>
        {
            _placed = null;
            if (e.IsSuccess) UpdateWindowPos();
        };
    }

    protected override HandleRef BuildWindowCore(HandleRef hwndParent)
    {
        _placed = null;
        return base.BuildWindowCore(hwndParent);
    }

    protected override void DestroyWindowCore(HandleRef hwnd)
    {
        _placed = null;
        base.DestroyWindowCore(hwnd);
    }

    protected override void OnDpiChanged(System.Windows.DpiScale oldDpi, System.Windows.DpiScale newDpi)
    {
        _placed = null;
        base.OnDpiChanged(oldDpi, newDpi);
    }

    protected override void OnWindowPositionChanged(Rect rcBoundingBox)
    {
        if (_placed == rcBoundingBox) return;
        _placed = rcBoundingBox;
        base.OnWindowPositionChanged(rcBoundingBox);
    }
}
