using System.Windows.Controls;
using System.Windows.Interop;

namespace Scriblucent.Controls;

/// <summary>A shown, nonactivating native host: WebView2 cannot initialize in a hidden window.</summary>
internal sealed class WebEditorParkingHost : IDisposable
{
    internal Grid Root { get; }
    private readonly HwndSource _source;
    internal WebEditorParkingHost(string name, double width, double height)
    {
        Root = new Grid { Width = width, Height = height };
        _source = new HwndSource(new HwndSourceParameters(name)
        {
            WindowStyle = unchecked((int)0x80000000),
            ExtendedWindowStyle = 0x80 | 0x08000000,
            PositionX = -32000,
            PositionY = -32000,
            Width = (int)Math.Ceiling(width),
            Height = (int)Math.Ceiling(height)
        })
        { RootVisual = Root };
        ShowWindow(_source.Handle, 4);
    }
    public void Dispose() => _source.Dispose();
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool ShowWindow(nint hwnd, int command);
}
