using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Scriblucent.Animations;

namespace Scriblucent.Services;

/// <summary>
/// Opens a window with a fade over its finished first frame. Windows' own fade starts on a window
/// WPF has not drawn yet, so its first step is an empty box (and, with the note editor, its browser
/// view alone). Instead the window stays hidden from the screen (cloaked) until WPF has drawn it,
/// then fades in as a whole, browser view included, while its entrance motion plays.
/// </summary>
internal static class WindowReveal
{
    private const int Cloak = 13;
    private const int ExtendedStyle = -20;
    private const int Layered = 0x80000;
    private const uint AlphaOnly = 2;
    // As quick as Windows' own opening fade: nine tenths opaque within about 80 ms.
    private const double FadeMs = 110;
    private static readonly TimeSpan Deadline = TimeSpan.FromMilliseconds(1500);
    // Work that waits for a hidden window to appear, such as its entrance motion.
    private static readonly ConditionalWeakTable<Window, List<Action>> Waiting = new();

    /// <summary>Runs <paramref name="action"/> when the window appears, if it is still hidden.
    /// Returns false when the window is already shown.</summary>
    internal static bool WhenShown(Window window, Action action)
    {
        if (!Waiting.TryGetValue(window, out var actions)) return false;
        actions.Add(action);
        return true;
    }

    internal static void Show(Window window)
    {
        var handle = new WindowInteropHelper(window).EnsureHandle();
        if (!SetCloaked(handle, true))
        {
            window.Show();
            return;
        }
        Waiting.AddOrUpdate(window, []);
        // Show builds and lays out the content; a frame WPF draws while it runs can still be
        // empty. The window appears after the first frame drawn once Show has finished.
        window.Show();
        var frames = 0;
        var deadline = new DispatcherTimer(DispatcherPriority.Normal, window.Dispatcher) { Interval = Deadline };
        void Frame(object? sender, EventArgs e)
        {
            // Rendering runs before each frame: at the second, the first frame has been drawn.
            if (sender is not DispatcherTimer && ++frames < 2) return;
            CompositionTarget.Rendering -= Frame;
            deadline.Stop();
            Reveal(window, handle);
        }
        CompositionTarget.Rendering += Frame;
        deadline.Tick += Frame;
        deadline.Start();
    }

    private static async void Reveal(Window window, IntPtr handle)
    {
        var fade = !UiMotion.IsMotionDisabled && BeginFade(handle);
        // The note editor's browser view cannot move and fade in step with the window; a picture
        // of it does, taken now while the window is still off the screen.
        await WindowMotion.BeforeRevealAsync(window);
        // The screen shows the window as last drawn: it appears once drawn at its entrance's start.
        await Frames(2);
        SetCloaked(handle, false);
        if (Waiting.TryGetValue(window, out var actions))
        {
            Waiting.Remove(window);
            foreach (var action in actions) action();
        }
        if (!fade) return;
        // The whole window fades, browser view included, as Windows' own opening fade does.
        var clock = Stopwatch.StartNew();
        void Step(object? sender, EventArgs e)
        {
            var progress = Math.Min(1, clock.Elapsed.TotalMilliseconds / FadeMs);
            var eased = 1 - (1 - progress) * (1 - progress);
            SetLayeredWindowAttributes(handle, 0, (byte)Math.Round(eased * 255), AlphaOnly);
            if (progress < 1) return;
            CompositionTarget.Rendering -= Step;
            EndFade(handle);
        }
        CompositionTarget.Rendering += Step;
    }

    private static Task Frames(int count)
    {
        var done = new TaskCompletionSource();
        void Frame(object? sender, EventArgs e)
        {
            if (--count > 0) return;
            CompositionTarget.Rendering -= Frame;
            done.SetResult();
        }
        CompositionTarget.Rendering += Frame;
        return done.Task;
    }

    /// <summary>Makes the window fully transparent until the fade. Returns whether it can fade.</summary>
    private static bool BeginFade(IntPtr handle)
    {
        // WPF removes the layered style from windows that do not draw their own transparency;
        // this one keeps it, so Windows can fade the window whole.
        if (HwndSource.FromHwnd(handle) is not { } source) return false;
        source.AddHook(KeepLayered);
        var style = GetWindowLong(handle, ExtendedStyle);
        SetWindowLong(handle, ExtendedStyle, style | Layered);
        if (SetLayeredWindowAttributes(handle, 0, 0, AlphaOnly)) return true;
        source.RemoveHook(KeepLayered);
        SetWindowLong(handle, ExtendedStyle, style);
        return false;
    }

    /// <summary>An ordinary window again, which Windows animates as it closes.</summary>
    private static void EndFade(IntPtr handle)
    {
        HwndSource.FromHwnd(handle)?.RemoveHook(KeepLayered);
        SetWindowLong(handle, ExtendedStyle, GetWindowLong(handle, ExtendedStyle) & ~Layered);
    }

    private const int StyleChanging = 0x007C;

    private static IntPtr KeepLayered(IntPtr window, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message != StyleChanging || wParam.ToInt32() != ExtendedStyle) return IntPtr.Zero;
        // STYLESTRUCT: the old style, then the new one.
        var requested = Marshal.ReadInt32(lParam, sizeof(int));
        Marshal.WriteInt32(lParam, sizeof(int), requested | Layered);
        handled = true;
        return IntPtr.Zero;
    }

    private static bool SetCloaked(IntPtr handle, bool cloaked)
    {
        var value = cloaked ? 1 : 0;
        return DwmSetWindowAttribute(handle, Cloak, ref value, sizeof(int)) == 0;
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")]
    private static extern int GetWindowLong(IntPtr window, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongW")]
    private static extern int SetWindowLong(IntPtr window, int index, int value);
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetLayeredWindowAttributes(IntPtr window, uint key, byte alpha, uint flags);
}
