using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Scriblucent.Services;
using Scriblucent.Services.WebEditor;

namespace Scriblucent.Controls;

/// <summary>
/// One prepared editor, parked without taking focus. A foreground opening can reserve its
/// in-flight initialization; the controller stays in its parking window until that finishes.
/// </summary>
internal static class WebEditorSpare
{
    private static WebEditorParkingHost? _parking;
    private static Grid? _parkingRoot;
    private static WebEditorSurface? _spare;
    private static bool _shutdown;
    private static Size _pageSize = new(996, 432);
    private static DispatcherTimer? _timer;

    internal static bool IsReady => _spare?.IsBrowserInitialized == true;

    /// <summary>Makes a spare once the app has been idle for <paramref name="delay"/>.</summary>
    internal static void Schedule(TimeSpan delay)
    {
        if (_shutdown || _spare is not null || Application.Current?.Dispatcher is not { HasShutdownStarted: false } dispatcher) return;
        _timer ??= new DispatcherTimer(DispatcherPriority.Background, dispatcher);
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
        if (_shutdown || _spare is not null || !WebEditorHost.IsRuntimeAvailable()) return;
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
            EnsureParking();
            PrepareWhenIdle();
            return;
        }
        var spare = new WebEditorSurface();
        _parkingRoot!.Children.Add(spare);
        _spare = spare;
        _ = PrepareAsync(spare);
    }

    /// <summary>Yield between preparation steps so input and rendering take precedence.</summary>
    private static void PrepareWhenIdle() => Schedule(TimeSpan.Zero);

    private static async Task PrepareAsync(WebEditorSurface spare)
    {
        spare.Failed += _ => { if (ReferenceEquals(_spare, spare)) Discard(); };
        try
        {
            await spare.InitializeAsync(Colors.Transparent);
            // Keep the next-needed view warm. Low memory priority can discard its caches.
        }
        catch (Exception error)
        {
            if (!_shutdown && !spare.IsDisposed) CrashLog.Append("WebEditorSpare", error);
            if (ReferenceEquals(_spare, spare)) _spare = null;
            ReleaseParking(spare);
            spare.Dispose();
        }
    }

    /// <summary>Reserve the spare or create an on-demand view. Its new owner loads its note there,
    /// then calls ReleaseParking and attaches it to the visible editor.</summary>
    internal static WebEditorSurface Take()
    {
        if (_shutdown) throw new ObjectDisposedException(nameof(WebEditorSpare));
        var spare = _spare;
        _spare = null;
        _timer?.Stop();
        if (spare is null)
        {
            // An immediately superseded tab may never be loaded into the visible window.
            // Every new controller initializes in a shown host, even when no spare is ready.
            EnsureParking();
            spare = new WebEditorSurface();
            _parkingRoot!.Children.Add(spare);
        }
        return spare;
    }

    private static void EnsureParking()
    {
        if (_parking is not null) return;
        _parking = new WebEditorParkingHost("Scriblucent editor preparation", _pageSize.Width, _pageSize.Height);
        _parkingRoot = _parking.Root;
    }

    /// <summary>Waiting pages have the size of the last note's, so a note drawn there fits its window as it is.
    /// Only the size a note settles at matters: resized on every frame of a panel sliding open or of the
    /// window being dragged larger, the waiting page's native window cost 10-15 ms a frame.</summary>
    internal static Size PageSize
    {
        set
        {
            if (value == _pageSize || value.Width < 1 || value.Height < 1) return;
            _pageSize = value;
            if (_parking is null) return;
            _settled ??= new DispatcherTimer(TimeSpan.FromMilliseconds(300), DispatcherPriority.Background,
                (_, _) => { _settled!.Stop(); _parking?.Resize(_pageSize.Width, _pageSize.Height); }, Dispatcher.CurrentDispatcher);
            _settled.Stop();
            _settled.Start();
        }
    }
    private static DispatcherTimer? _settled;

    internal static bool IsParking(Visual? root) => root is not null && ReferenceEquals(root, _parkingRoot);

    internal static void ReleaseParking(WebEditorSurface surface)
    {
        if (ReferenceEquals(surface.Parent, _parkingRoot)) _parkingRoot?.Children.Remove(surface);
    }

    internal static void Discard()
    {
        if (_spare is not { } spare) return;
        _spare = null;
        ReleaseParking(spare);
        spare.Dispose();
    }

    internal static void Shutdown()
    {
        _shutdown = true;
        _timer?.Stop();
        foreach (var surface in _parkingRoot?.Children.OfType<WebEditorSurface>().ToArray() ?? []) surface.Dispose();
        _spare = null;
        _parking?.Dispose();
        _parking = null;
        _parkingRoot = null;
    }
}
