using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Scriblucent.Services;

namespace Scriblucent.Controls;

/// <summary>
/// An invisible window over part of another, for the clicks there: a native page beneath tells the
/// app nothing of its own. Not a popup, which WPF trims to three quarters of the screen's area.
/// </summary>
internal sealed class ClickCatcher : IDisposable
{
    private const uint NoSize = 0x0001, NoMove = 0x0002, NoOrder = 0x0004, NoActivate = 0x0010, Show = 0x0040;

    private readonly HwndSource _source;
    private bool _shown;

    internal ClickCatcher(IntPtr owner, Action<Point, MouseButton> clicked)
    {
        Surface = new Border { Background = Brushes.Transparent };
        Surface.MouseDown += (_, e) => { e.Handled = true; clicked(Surface.PointToScreen(e.GetPosition(Surface)), e.ChangedButton); };
        _source = new HwndSource(new HwndSourceParameters(nameof(ClickCatcher), 0, 0)
        {
            ParentWindow = owner,
            WindowStyle = unchecked((int)0x80000000) /* popup: owned, no frame */,
            ExtendedWindowStyle = 0x08000000 | 0x80 /* never active, not in Alt+Tab */
        });
        WindowBlending.Blend(_source, Surface);
        _source.RootVisual = Surface;
    }

    internal Border Surface { get; }

    /// <summary>Off, clicks go through to what is beneath.</summary>
    internal bool Catches { set => Surface.IsHitTestVisible = value; }

    /// <summary>Over this part of the screen, in pixels.</summary>
    internal void Place(Rect at)
    {
        SetWindowPos(_source.Handle, IntPtr.Zero, (int)Math.Round(at.X), (int)Math.Round(at.Y), (int)Math.Round(at.Width), (int)Math.Round(at.Height),
            NoOrder | NoActivate | (_shown ? 0 : Show));
        _shown = true;
    }

    internal void PutUnder(IntPtr window) => SetWindowPos(_source.Handle, window, 0, 0, 0, 0, NoSize | NoMove | NoActivate);

    public void Dispose() => _source.Dispose();

    [DllImport("user32.dll")] private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
}
