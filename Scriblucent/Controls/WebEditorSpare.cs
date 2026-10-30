using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Scriblucent.Services;
using Scriblucent.Services.WebEditor;

namespace Scriblucent.Controls;

/// <summary>
/// One editor view made ahead of time, its page loaded, parked in a window off the screen.
/// Making a view and loading its page takes about half a second (well over a second for the
/// first, which starts the browser), so a note that takes the spare only loads its own text.
/// A new spare is made when the app is idle again.
/// </summary>
internal static class WebEditorSpare
{
    private static HwndSource? _parking;
    private static Grid? _parkingRoot;
    private static WebEditorSurface? _spare;
    private static bool _prepared;
    private static DispatcherTimer? _timer;

    internal static bool IsReady => _prepared && _spare?.IsReady == true;

    /// <summary>Makes a spare once the app has been idle for <paramref name="delay"/>.</summary>
    internal static void Schedule(TimeSpan delay)
    {
        if (_spare is not null || Application.Current?.Dispatcher is not { HasShutdownStarted: false } dispatcher) return;
        _timer ??= new DispatcherTimer(DispatcherPriority.ApplicationIdle, dispatcher);
        _timer.Stop();
        _timer.Interval = delay;
        _timer.Tick -= OnTick;
        _timer.Tick += OnTick;
        _timer.Start();
    }

    private static void OnTick(object? sender, EventArgs e)
    {
        _timer!.Stop();
        Prepare();
    }

    private static void Prepare()
    {
        if (_spare is not null || !NoteEditorWindow.WebEditorRequested || !WebEditorHost.IsRuntimeAvailable()) return;
        // The first spare's one-time costs (starting the browser environment, making the parking
        // window) take a frame or so each, so each runs in an idle moment of its own.
        if (!WebEditorHost.IsEnvironmentStarted)
        {
            WebEditorHost.Warm();
            PrepareWhenIdle();
            return;
        }
        if (_parking is null)
        {
            // The browser makes a view only inside a shown window. This one is a plain native
            // window, not an app Window: off the screen, a tool window that never takes the focus,
            // so Alt+Tab and the taskbar never list it.
            _parkingRoot = new Grid { Width = 800, Height = 600 };
            _parking = new HwndSource(new HwndSourceParameters("Scriblucent editor spare")
            {
                WindowStyle = WsPopup,
                ExtendedWindowStyle = WsExToolWindow | WsExNoActivate,
                PositionX = -32000,
                PositionY = -32000,
                Width = 800,
                Height = 600,
            })
            { RootVisual = _parkingRoot };
            ShowWindow(_parking.Handle, SwShowNoActivate);
            PrepareWhenIdle();
            return;
        }
        var spare = new WebEditorSurface();
        _parkingRoot!.Children.Add(spare);
        _spare = spare;
        _prepared = false;
        _ = PrepareAsync(spare);
    }

    /// <summary>The next step, a few frames later, so frames are drawn between the steps.</summary>
    private static void PrepareWhenIdle() => Schedule(TimeSpan.FromMilliseconds(100));

    private static async Task PrepareAsync(WebEditorSurface spare)
    {
        try
        {
            await spare.InitializeAsync(Colors.Transparent);
            spare.SetActive(false);
            _prepared = true;
        }
        catch (Exception error)
        {
            CrashLog.Append("WebEditorSpare", error);
            if (ReferenceEquals(_spare, spare)) _spare = null;
            _parkingRoot!.Children.Remove(spare);
        }
    }

    private const int WsPopup = unchecked((int)0x80000000);
    private const int SwShowNoActivate = 4;
    private const int WsExToolWindow = 0x80;
    private const int WsExNoActivate = 0x08000000;

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool ShowWindow(nint hwnd, int command);

    /// <summary>The ready spare, taken out of its parking window, or null when there is none
    /// yet (the caller makes its own view). Another spare follows when the app is idle.</summary>
    internal static WebEditorSurface? Take()
    {
        // Page-ready precedes the initialization continuation. Reparenting before it finishes
        // can let PrepareAsync put an already-active editor back into background mode.
        if (!_prepared || _spare is not { IsReady: true } spare) return null;
        _spare = null;
        _prepared = false;
        _parkingRoot!.Children.Remove(spare);
        spare.SetActive(true);
        return spare;
    }
}
