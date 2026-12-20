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
        Root = new Grid { Width = width, Height = height, HorizontalAlignment = System.Windows.HorizontalAlignment.Left, VerticalAlignment = System.Windows.VerticalAlignment.Top };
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
    internal void Resize(double width, double height)
    {
        (Root.Width, Root.Height) = (width, height);
        var scale = _source.CompositionTarget.TransformToDevice;
        SetWindowPos(_source.Handle, 0, 0, 0, (int)Math.Ceiling(width * scale.M11), (int)Math.Ceiling(height * scale.M22), NoMoveZOrderOrActivation);
    }
    public void Dispose() => _source.Dispose();
    private const uint NoMoveZOrderOrActivation = 0x0002 | 0x0004 | 0x0010;
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int width, int height, uint flags);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool ShowWindow(nint hwnd, int command);
}
