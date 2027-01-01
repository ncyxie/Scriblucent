using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

/// <summary>
/// Real input for probes, without the user's mouse or keyboard: window messages posted to the
/// window an element lives in, so WPF hit-tests, hovers, captures and clicks exactly as it does for
/// a person. Nothing reaches the screen people work on (the pointer never moves), so this runs on a
/// private desktop too. Points are in the element's own coordinates. For the probe process only:
/// the system cursor it reads is the one posted here.
/// </summary>
internal sealed class PostedInput
{
    private const int WM_MOUSEMOVE = 0x0200, WM_LBUTTONDOWN = 0x0201, WM_LBUTTONUP = 0x0202,
        WM_RBUTTONDOWN = 0x0204, WM_RBUTTONUP = 0x0205, WM_MBUTTONDOWN = 0x0207, WM_MBUTTONUP = 0x0208,
        WM_MOUSEWHEEL = 0x020A, WM_KEYDOWN = 0x0100, WM_KEYUP = 0x0101, WM_CHAR = 0x0102;
    private const int MK_LBUTTON = 0x1, MK_RBUTTON = 0x2, MK_SHIFT = 0x4, MK_CONTROL = 0x8, MK_MBUTTON = 0x10;

    [DllImport("user32.dll", EntryPoint = "PostMessageW")] private static extern bool Post(IntPtr window, int message, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] private static extern uint MapVirtualKey(uint code, uint type);
    [StructLayout(LayoutKind.Sequential)] private struct NativePoint { public int X, Y; }
    [DllImport("user32.dll")] private static extern bool ScreenToClient(IntPtr window, ref NativePoint point);
    [DllImport("user32.dll")] private static extern bool ClientToScreen(IntPtr window, ref NativePoint point);

    private readonly Action<int> _pump;
    private int _buttons;
    private IntPtr _last;
    private NativePoint _lastClient;

    [DllImport("user32.dll")] private static extern bool GetKeyboardState(byte[] state);
    [DllImport("user32.dll")] private static extern bool SetKeyboardState(byte[] state);
    private ModifierKeys _modifiers;

    /// <summary>Held as a real keyboard would hold it, for clicks and drags (Ctrl or Shift click).
    /// WPF reads modifiers from this thread's key state, which is set here; it is the probe's own
    /// thread only and never the keyboard people type on.</summary>
    public ModifierKeys Modifiers
    {
        get => _modifiers;
        set { _modifiers = value; if (RealPointer) HoldRealKeys(); else HoldKeys(); }
    }

    /// <summary>Buttons and modifiers as WPF asks for them: from this thread's key state.</summary>
    private void HoldKeys()
    {
        var state = new byte[256]; GetKeyboardState(state);
        void Hold(int key, bool down) => state[key] = (byte)(down ? 0x80 : 0);
        Hold(0x10, _modifiers.HasFlag(ModifierKeys.Shift)); Hold(0xA0, _modifiers.HasFlag(ModifierKeys.Shift));
        Hold(0x11, _modifiers.HasFlag(ModifierKeys.Control)); Hold(0xA2, _modifiers.HasFlag(ModifierKeys.Control));
        Hold(0x12, _modifiers.HasFlag(ModifierKeys.Alt)); Hold(0xA4, _modifiers.HasFlag(ModifierKeys.Alt));
        Hold(0x01, (_buttons & MK_LBUTTON) != 0); Hold(0x02, (_buttons & MK_RBUTTON) != 0); Hold(0x04, (_buttons & MK_MBUTTON) != 0);
        SetKeyboardState(state);
    }

    /// <summary>
    /// --real-pointer: on the desktop people work on, the real pointer moves and its buttons press
    /// (SetCursorPos, mouse_event), and Shift and Ctrl are held on the real keyboard, so the probe
    /// meets what a hand meets there: the screen's scale, the real cursor, Windows' own moves.
    /// Keys and text are still posted to the window.
    /// </summary>
    public static bool RealPointer;
    [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] private static extern void mouse_event(uint flags, int dx, int dy, int data, UIntPtr extra);
    [DllImport("user32.dll")] private static extern void keybd_event(byte key, byte scan, uint flags, UIntPtr extra);
    private ModifierKeys _held;

    private void HoldRealKeys()
    {
        var before = _held;
        foreach (var (modifier, key) in new[] { (ModifierKeys.Shift, (byte)0x10), (ModifierKeys.Control, (byte)0x11), (ModifierKeys.Alt, (byte)0x12) })
        {
            bool want = _modifiers.HasFlag(modifier), have = _held.HasFlag(modifier);
            if (want == have) continue;
            keybd_event(key, 0, want ? 0u : 2u, UIntPtr.Zero);
            _held = want ? _held | modifier : _held & ~modifier;
        }
        // A real key waits in the input queue, which Windows serves after posted messages: let it
        // arrive before a key posted next would be read without it.
        if (_held != before) _pump(60);
    }

    private void SendReal(int message, int settle)
    {
        HoldRealKeys();
        var screen = _lastClient; ClientToScreen(_last, ref screen);
        SetCursorPos(screen.X, screen.Y);
        uint flags = message switch
        {
            WM_LBUTTONDOWN => 0x2, WM_LBUTTONUP => 0x4, WM_RBUTTONDOWN => 0x8, WM_RBUTTONUP => 0x10,
            WM_MBUTTONDOWN => 0x20, WM_MBUTTONUP => 0x40, _ => 0,
        };
        if (flags != 0) mouse_event(flags, 0, 0, 0, UIntPtr.Zero);
        _pump(settle);
    }

    public PostedInput(Action<int> pump) { _pump = pump; if (!RealPointer) VirtualCursor.Install(); }

    /// <summary>
    /// WPF reads where the pointer is from the system cursor (GetCursorPos), not from the message,
    /// and drops a move the cursor says is elsewhere. In this process only, the cursor is the one
    /// these messages carry: GetCursorPos answers with it. The real pointer is never moved or read.
    /// </summary>
    internal static class VirtualCursor
    {
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate int Reader(IntPtr point);
        [DllImport("kernel32.dll")] private static extern bool VirtualProtect(IntPtr address, UIntPtr size, uint protect, out uint old);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandle(string name);
        [DllImport("kernel32.dll", CharSet = CharSet.Ansi)] private static extern IntPtr GetProcAddress(IntPtr module, string name);
        [DllImport("kernel32.dll")] private static extern IntPtr GetCurrentProcess();
        [DllImport("kernel32.dll")] private static extern bool FlushInstructionCache(IntPtr process, IntPtr address, UIntPtr size);
        private static Reader? _reader;
        public static int X, Y;

        private static int Read(IntPtr point)
        {
            if (point == IntPtr.Zero) return 0;
            Marshal.WriteInt32(point, X); Marshal.WriteInt32(point, 4, Y);
            return 1;
        }

        public static void Install()
        {
            if (_reader is not null) return;
            _reader = Read;
            var target = Marshal.GetFunctionPointerForDelegate(_reader);
            foreach (var name in new[] { "GetCursorPos", "GetPhysicalCursorPos" }) Redirect("user32.dll", name, target);
        }

        /// <summary>In this process only, a system function answers with one of ours.</summary>
        public static void Redirect(string module, string name, IntPtr target)
        {
            var entry = GetProcAddress(GetModuleHandle(module), name);
            if (entry == IntPtr.Zero) return;
            // mov rax, target; jmp rax
            var jump = new byte[12]; jump[0] = 0x48; jump[1] = 0xB8;
            BitConverter.GetBytes(target.ToInt64()).CopyTo(jump, 2); jump[10] = 0xFF; jump[11] = 0xE0;
            VirtualProtect(entry, (UIntPtr)jump.Length, 0x40, out var old);
            Marshal.Copy(jump, 0, entry, jump.Length);
            VirtualProtect(entry, (UIntPtr)jump.Length, old, out _);
            FlushInstructionCache(GetCurrentProcess(), entry, (UIntPtr)jump.Length);
        }
    }

    /// <summary>
    /// Windows' own drag loop waits for a real button, which no one holds here: it would spin for
    /// good. In this process only, a drag ends as it begins, cancelled, and is counted.
    /// </summary>
    public static int SystemDrags => DragStub.Count;
    public static void EndSystemDragsAtOnce() => DragStub.Install();

    private static class DragStub
    {
        [UnmanagedFunctionPointer(CallingConvention.Winapi)] private delegate int Dragger(IntPtr data, IntPtr source, int allowed, IntPtr effect);
        private static Dragger? _dragger;
        public static int Count;

        private static int Drag(IntPtr data, IntPtr source, int allowed, IntPtr effect)
        {
            Count++;
            if (effect != IntPtr.Zero) Marshal.WriteInt32(effect, 0);
            return 0x00040101; // DRAGDROP_S_CANCEL
        }

        public static void Install()
        {
            if (_dragger is not null) return;
            _dragger = Drag;
            VirtualCursor.Redirect("ole32.dll", "DoDragDrop", Marshal.GetFunctionPointerForDelegate(_dragger));
        }
    }

    private const int WM_MOUSELEAVE = 0x02A3;
    private readonly HashSet<IntPtr> _hooked = new();
    private bool _leaving;

    /// <summary>Windows tracks hover with the real pointer, which is nowhere near these windows, and
    /// would report it gone at once; only the leaves posted here (<see cref="Leave"/>) count.</summary>
    private void Hook(HwndSource source)
    {
        if (!_hooked.Add(source.Handle)) return;
        source.AddHook((IntPtr _, int message, IntPtr _, IntPtr _, ref bool handled) =>
        {
            if (message == WM_MOUSELEAVE && !_leaving) handled = true;
            return IntPtr.Zero;
        });
    }

    /// <summary>The pointer leaves the window it was over (as moving onto another app would).</summary>
    public void Leave(int settle = 60)
    {
        if (_last == IntPtr.Zero) return;
        if (RealPointer)
        {
            // Off the window, to its left (as onto another app).
            var outside = new NativePoint { X = -40, Y = 40 }; ClientToScreen(_last, ref outside);
            SetCursorPos(outside.X, outside.Y); _last = IntPtr.Zero; _pump(settle); return;
        }
        _leaving = true;
        try { SendMessage(_last, WM_MOUSELEAVE, IntPtr.Zero, IntPtr.Zero); }
        finally { _leaving = false; }
        VirtualCursor.X = VirtualCursor.Y = -32000;
        _last = IntPtr.Zero; _pump(settle);
    }

    [DllImport("user32.dll", EntryPoint = "SendMessageW")] private static extern IntPtr SendMessage(IntPtr window, int message, IntPtr w, IntPtr l);

    private (IntPtr Window, NativePoint Client) Locate(Visual element, Point point)
    {
        var source = PresentationSource.FromVisual(element) as HwndSource ?? throw new InvalidOperationException("The element is not shown in a window.");
        Hook(source);
        var screen = element.PointToScreen(point);
        var client = new NativePoint { X = (int)Math.Round(screen.X), Y = (int)Math.Round(screen.Y) };
        ScreenToClient(source.Handle, ref client);
        return (source.Handle, client);
    }

    private IntPtr Keys()
    {
        var keys = _buttons;
        if (Modifiers.HasFlag(ModifierKeys.Shift)) keys |= MK_SHIFT;
        if (Modifiers.HasFlag(ModifierKeys.Control)) keys |= MK_CONTROL;
        return (IntPtr)keys;
    }

    private static IntPtr Pack(NativePoint p) => (IntPtr)((p.Y << 16) | (p.X & 0xFFFF));

    private void Send(int message, int settle)
    {
        if (RealPointer) { SendReal(message, settle); return; }
        HoldKeys(); Post(_last, message, Keys(), Pack(_lastClient)); _pump(settle);
        // A menu or a list closed by a posted click can be left holding the mouse: letting go is Windows' doing,
        // for a real button, and with a real pointer (--real-pointer) it always does.
        // Its own window is gone by then, so it is let go through one that is still there.
        if (Mouse.Captured is System.Windows.Controls.ContextMenu { IsOpen: false }
            or System.Windows.Controls.ComboBox { IsDropDownOpen: false }
            or FrameworkElement { Parent: System.Windows.Controls.Primitives.Popup { IsOpen: false } })
        {
            foreach (Window open in Application.Current.Windows) if (open is { IsActive: true, IsVisible: true }) { Mouse.Capture(open); break; }
            Mouse.Capture(null); _pump(30);
        }
    }

    /// <summary>The pointer arrives at a point, in steps from where it was when both points are in the
    /// same window (as a hand moves it), so hover, drag thresholds and edge scrolling see the path.</summary>
    public void Move(Visual element, Point point, int steps = 1, int settle = 16)
    {
        var (window, client) = Locate(element, point);
        if (window == _last && steps > 1)
        {
            var from = _lastClient;
            for (var i = 1; i < steps; i++)
            {
                _lastClient = new NativePoint { X = from.X + (client.X - from.X) * i / steps, Y = from.Y + (client.Y - from.Y) * i / steps };
                if (RealPointer) { SendReal(WM_MOUSEMOVE, settle); continue; }
                var onScreen = _lastClient; ClientToScreen(_last, ref onScreen);
                VirtualCursor.X = onScreen.X; VirtualCursor.Y = onScreen.Y;
                Post(_last, WM_MOUSEMOVE, Keys(), Pack(_lastClient)); _pump(settle);
            }
        }
        _last = window; _lastClient = client;
        var screen = element.PointToScreen(point);
        VirtualCursor.X = (int)Math.Round(screen.X); VirtualCursor.Y = (int)Math.Round(screen.Y);
        Send(WM_MOUSEMOVE, settle);
    }

    public void Down(int settle = 16) { _buttons |= MK_LBUTTON; Send(WM_LBUTTONDOWN, settle); }
    public void Up(int settle = 16) { _buttons &= ~MK_LBUTTON; Send(WM_LBUTTONUP, settle); }

    public void Click(Visual element, Point point, int settle = 60)
    {
        Move(element, point); Down(); Up(settle);
    }

    public void MiddleClick(Visual element, Point point, int settle = 60)
    {
        Move(element, point);
        _buttons |= MK_MBUTTON; Send(WM_MBUTTONDOWN, 16);
        _buttons &= ~MK_MBUTTON; Send(WM_MBUTTONUP, settle);
    }

    public void RightDown(int settle = 16) { _buttons |= MK_RBUTTON; Send(WM_RBUTTONDOWN, settle); }
    public void RightUp(int settle = 16) { _buttons &= ~MK_RBUTTON; Send(WM_RBUTTONUP, settle); }

    public void RightClick(Visual element, Point point, int settle = 120)
    {
        Move(element, point); RightDown(); RightUp(settle);
    }

    /// <summary>Press at one point, carry to another in steps, let go there.</summary>
    public void Drag(Visual element, Point from, Point to, int steps = 12, int settle = 16, Action? beforeRelease = null)
    {
        Move(element, from); Down();
        Move(element, to, steps, settle);
        beforeRelease?.Invoke();
        Up(60);
    }

    /// <summary>One notch of the wheel is 120; positive scrolls up. The point is where the pointer is.</summary>
    public void Wheel(Visual element, Point point, int delta, int settle = 60)
    {
        var (window, _) = Locate(element, point);
        var screen = element.PointToScreen(point);
        if (RealPointer)
        {
            SetCursorPos((int)Math.Round(screen.X), (int)Math.Round(screen.Y)); _pump(16);
            mouse_event(0x0800, 0, 0, delta, UIntPtr.Zero); _pump(settle); return;
        }
        var l = (IntPtr)(((int)Math.Round(screen.Y) << 16) | ((int)Math.Round(screen.X) & 0xFFFF));
        Post(window, WM_MOUSEWHEEL, (IntPtr)((delta << 16) | (_buttons & 0xFFFF)), l); _pump(settle);
    }

    /// <summary>A key pressed and let go in the window that holds the keyboard (or the given one).</summary>
    public void Key(Visual element, Key key, int settle = 40)
    {
        var window = (PresentationSource.FromVisual(element) as HwndSource)?.Handle ?? throw new InvalidOperationException("The element is not shown in a window.");
        var code = (uint)KeyInterop.VirtualKeyFromKey(key);
        var scan = MapVirtualKey(code, 0);
        Post(window, WM_KEYDOWN, (IntPtr)code, (IntPtr)(1 | (scan << 16)));
        Post(window, WM_KEYUP, (IntPtr)code, unchecked((IntPtr)(int)(1 | (scan << 16) | 0xC0000000)));
        _pump(settle);
    }

    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();

    /// <summary>--real-pointer only: Ctrl and a key on the real keyboard, for a page's text (a
    /// browser, which posted keys do not reach). Only while that window is the one in front: a
    /// real key goes to whatever is.</summary>
    public bool RealCtrl(IntPtr window, Key key, int settle = 40)
    {
        if (!RealPointer || GetForegroundWindow() != window) return false;
        var code = (byte)KeyInterop.VirtualKeyFromKey(key); var scan = (byte)MapVirtualKey(code, 0);
        keybd_event(0x11, 0x1D, 0, UIntPtr.Zero);
        keybd_event(code, scan, 0, UIntPtr.Zero); keybd_event(code, scan, 2, UIntPtr.Zero);
        keybd_event(0x11, 0x1D, 2, UIntPtr.Zero);
        _pump(settle); return true;
    }

    public void Type(Visual element, string text, int settle = 40)
    {
        var window = (PresentationSource.FromVisual(element) as HwndSource)?.Handle ?? throw new InvalidOperationException("The element is not shown in a window.");
        foreach (var c in text) Post(window, WM_CHAR, (IntPtr)c, (IntPtr)1);
        _pump(settle);
    }
}
