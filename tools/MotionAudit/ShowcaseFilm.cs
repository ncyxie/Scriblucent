using System.Collections.Concurrent;
using System.IO;
using System.IO.Compression;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;

/// <summary>Films a window picture by picture. Time in this process stands still and goes on by a
/// sixtieth of a second for each picture, so every motion is met at its exact place, however long a
/// picture takes: nothing depends on how fast the computer is, or on a screen. `frames.bin` holds
/// the pictures (BGRX, each compressed), `frames.txt` a line for each: where the pointer is, whether
/// it presses, and the step it belongs to.</summary>
internal sealed class ShowcaseFilm(IntPtr window, string folder)
{
    [StructLayout(LayoutKind.Sequential)] private struct Edges { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct Header { public int Size, Width, Height; public short Planes, Bits; public int Compression, ImageSize, X, Y, Used, Important; }
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr window, int attribute, out Edges value, int size);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr window, out Edges rect);
    [DllImport("user32.dll")] private static extern int GetDpiForSystem();
    [DllImport("user32.dll")] private static extern bool PrintWindow(IntPtr window, IntPtr dc, uint flags);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateDIBSection(IntPtr dc, ref Header header, uint usage, out IntPtr bits, IntPtr section, uint offset);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr item);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr item);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
    [DllImport("kernel32.dll")] private static extern IntPtr VirtualAlloc(IntPtr at, UIntPtr size, uint kind, uint protect);
    [DllImport("kernel32.dll")] private static extern bool QueryPerformanceCounter(out long value);
    [DllImport("kernel32.dll")] private static extern bool QueryPerformanceFrequency(out long value);

    /// <summary>The film is made at 160 dots an inch, whatever the screen has: a window 1152 wide is a picture 1920 wide.</summary>
    public const int Dpi = 160;
    public Point Pointer;
    public bool IsDown;
    public string Step = "";
    private readonly List<Task<byte[]>> _packed = [];
    private readonly List<(int Frame, string Line)> _lines = [];
    private readonly ConcurrentBag<byte[]> _spare = [];
    private byte[]? _last;
    private int _cleared;
    private IntPtr _dc, _image, _bits, _old;
    private Edges _whole;

    /// <summary>Where a window is seen, in device pixels, without the unseen edge it is resized by.</summary>
    public static Rect Seen(IntPtr window)
    {
        if (DwmGetWindowAttribute(window, 9, out var r, 16) != 0) GetWindowRect(window, out r);
        return new Rect(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top);
    }

    private static IntPtr Code(params byte[][] parts)
    {
        var code = parts.SelectMany(p => p).ToArray(); var at = VirtualAlloc(IntPtr.Zero, 4096, 0x3000, 0x40);
        Marshal.Copy(code, 0, at, code.Length); return at;
    }
    private static byte[] Address(IntPtr at) => BitConverter.GetBytes(at.ToInt64());

    /// <summary>Before WPF asks: the app takes its scale from the system once, when it starts.</summary>
    [ModuleInitializer]
    internal static void Enlarge()
    {
        if (!Environment.GetCommandLineArgs().Contains("--film")) return;
        // Text without the coloured edges made for one kind of screen: a film is shown at many sizes. The notes' pages are told here, the windows in Start.
        Environment.SetEnvironmentVariable("WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS", Environment.GetEnvironmentVariable("WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS") + " --disable-lcd-text");
        // The pages ask the screen themselves for its scale: what is missing, they are enlarged by.
        var zoom = (double)Dpi / GetDpiForSystem(); EventManager.RegisterClassHandler(typeof(Microsoft.Web.WebView2.Wpf.WebView2), FrameworkElement.LoadedEvent, new RoutedEventHandler((page, _) => ((Microsoft.Web.WebView2.Wpf.WebView2)page).ZoomFactor = zoom));
        NativeLibrary.Load("user32.dll"); var dpi = BitConverter.GetBytes(Dpi); var always = Code([0xB8], dpi, [0xC3]);
        foreach (var name in new[] { "GetDpiForSystem", "GetDpiForWindow" }) PostedInput.VirtualCursor.Redirect("user32.dll", name, always);
        NativeLibrary.Load("shcore.dll"); PostedInput.VirtualCursor.Redirect("shcore.dll", "GetDpiForMonitor", Code([0x41, 0xC7, 0x00], dpi, [0x41, 0xC7, 0x01], dpi, [0x31, 0xC0, 0xC3]));
        // LOGPIXELSX and LOGPIXELSY are ours. For the rest the function goes on as it did: its first three instructions, which ours take the place of, then what follows them.
        var real = NativeLibrary.GetExport(NativeLibrary.Load("gdi32.dll"), "GetDeviceCaps"); byte[] first = [0x48, 0x89, 0x5C, 0x24, 0x10, 0x48, 0x89, 0x74, 0x24, 0x18, 0x48, 0x89, 0x4C, 0x24, 0x08]; var there = new byte[first.Length]; Marshal.Copy(real, there, 0, there.Length);
        if (!there.AsSpan().SequenceEqual(first)) throw new NotSupportedException("GetDeviceCaps of this Windows begins differently: the film cannot set its scale.");
        PostedInput.VirtualCursor.Redirect("gdi32.dll", "GetDeviceCaps", Code([0x83, 0xFA, 88, 0x74, 34, 0x83, 0xFA, 90, 0x74, 29], first, [0xFF, 0x25, 0, 0, 0, 0], Address(real + first.Length), [0xB8], dpi, [0xC3]));
    }

    // The two clocks of the process: the fine one motions run on, and the one timers run on.
    private static IntPtr _fine, _coarse;
    private static long _fineStart, _coarseStart, _perSecond, _beats;
    private static void StopTime()
    {
        _fine = Marshal.AllocHGlobal(8); _coarse = Marshal.AllocHGlobal(8); QueryPerformanceFrequency(out _perSecond); QueryPerformanceCounter(out _fineStart); _coarseStart = Environment.TickCount64;
        Marshal.WriteInt64(_fine, _fineStart); Marshal.WriteInt64(_coarse, _coarseStart);
        // Each time it is asked, the fine clock gives a ten-millionth of a second: .NET and WPF measure short waits by asking until time has passed.
        PostedInput.VirtualCursor.Redirect("ntdll.dll", "RtlQueryPerformanceCounter", Code([0x48, 0xB8], Address(_fine), [0xBA, 1, 0, 0, 0, 0xF0, 0x48, 0x0F, 0xC1, 0x10, 0x48, 0x89, 0x11, 0xB8, 1, 0, 0, 0, 0xC3]));
        var ticks = Code([0x48, 0xB8], Address(_coarse), [0x48, 0x8B, 0x00, 0xC3]);
        foreach (var module in new[] { "kernelbase.dll", "kernel32.dll" }) foreach (var name in new[] { "GetTickCount64", "GetTickCount" }) PostedInput.VirtualCursor.Redirect(module, name, ticks);
    }

    private static readonly Type Media = typeof(System.Windows.Media.CompositionTarget).Assembly.GetType("System.Windows.Media.MediaContext")!;
    private static readonly MethodInfo Draw = Media.GetMethod("RenderMessageHandler", BindingFlags.Instance | BindingFlags.NonPublic)!, Finish = Media.GetMethod("CompleteRender", BindingFlags.Instance | BindingFlags.NonPublic)!;
    private readonly object _media = Media.GetMethod("From", BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, [Dispatcher.CurrentDispatcher])!;

    /// <summary>Lets the app do what waits to be done. What waits for time to pass has to wait for the next picture, so this ends after 40 real ms at most.</summary>
    public static void Settle()
    {
        var turn = new DispatcherFrame(); var app = Dispatcher.CurrentDispatcher; void End() => turn.Continue = false;
        app.BeginInvoke(End, DispatcherPriority.ContextIdle); using var done = new ManualResetEventSlim();
        var limit = Task.Run(() => { for (var i = 0; i < 20 && !done.IsSet; i++) Thread.Sleep(2); if (!done.IsSet) app.BeginInvoke(End, DispatcherPriority.Send); });
        Dispatcher.PushFrame(turn); done.Set(); limit.Wait();
    }

    /// <summary>Time goes on by one picture, and the app draws itself as it is then.</summary>
    private void Beat()
    {
        _beats++; Marshal.WriteInt64(_fine, Math.Max(Marshal.ReadInt64(_fine), _fineStart + _beats * _perSecond / 60)); Marshal.WriteInt64(_coarse, _coarseStart + _beats * 1000 / 60);
        Settle(); Draw.Invoke(_media, [null]); Settle(); Finish.Invoke(_media, null); Thread.Sleep(12);
    }

    public void Start(string step)
    {
        var shown = (Window)System.Windows.Interop.HwndSource.FromHwnd(window).RootVisual; var scale = System.Windows.Media.VisualTreeHelper.GetDpi(shown).PixelsPerInchX; GetWindowRect(window, out _whole);
        if (scale != Dpi || Math.Abs(_whole.Right - _whole.Left - shown.ActualWidth * Dpi / 96) > 2) throw new InvalidOperationException($"The window is drawn at {scale} dots an inch and {_whole.Right - _whole.Left} wide, not at {Dpi}: the film would have to be enlarged.");
        System.Windows.Media.TextOptions.SetTextRenderingMode(shown, System.Windows.Media.TextRenderingMode.Grayscale);
        Step = step; Directory.CreateDirectory(folder);
        var header = new Header { Size = 40, Width = _whole.Right - _whole.Left, Height = _whole.Top - _whole.Bottom, Planes = 1, Bits = 32 };
        _dc = CreateCompatibleDC(IntPtr.Zero); _image = CreateDIBSection(_dc, ref header, 0, out _bits, IntPtr.Zero, 0); _old = SelectObject(_dc, _image);
        // To clear its memory .NET stops every thread by the clock, and never would while it stands still: that waits until the film is made.
        GC.TryStartNoGCRegion(1L << 30); _cleared = GC.CollectionCount(0); StopTime();
        for (var i = 0; i < 12; i++) Beat();   // the window has only just got its size: the film begins once it is drawn whole
        Play(1);
    }

    /// <summary>So many milliseconds of film, to the nearest picture.</summary>
    public void Play(int ms)
    {
        for (var left = Math.Max(1, (int)Math.Round(ms * .06)); left > 0; left--)
        {
            Beat(); PrintWindow(window, _dc, 2);
            var pixels = _spare.TryTake(out var used) ? used : new byte[(_whole.Right - _whole.Left) * (_whole.Bottom - _whole.Top) * 4]; Marshal.Copy(_bits, pixels, 0, pixels.Length);
            if (_last is not null && pixels.AsSpan().SequenceEqual(_last)) _spare.Add(pixels);
            else
            {
                var before = _packed.LastOrDefault(); var old = _last; _last = pixels;
                _packed.Add(Task.Run(() => { using var to = new MemoryStream(); using (var zip = new ZLibStream(to, CompressionLevel.Fastest, true)) zip.Write(pixels); return to.ToArray(); }));
                if (old is not null) before!.ContinueWith(_ => _spare.Add(old));
            }
            _lines.Add((_packed.Count - 1, FormattableString.Invariant($"{Pointer.X - _whole.Left:0.00} {Pointer.Y - _whole.Top:0.00} {(IsDown ? 1 : 0)} {Step}")));
        }
    }

    public void Save()
    {
        SelectObject(_dc, _old); DeleteObject(_image); DeleteDC(_dc); var seen = Seen(window);
        using var store = File.Create(Path.Combine(folder, "frames.bin")); var ends = _packed.Select(p => { store.Write(p.Result); return store.Position; }).ToList();
        File.WriteAllLines(Path.Combine(folder, "frames.txt"), [$"{_whole.Right - _whole.Left} {_whole.Bottom - _whole.Top} {(int)seen.X - _whole.Left} {(int)seen.Y - _whole.Top} {(int)seen.Width} {(int)seen.Height}", .. _lines.Select(l => $"{l.Frame} {ends[l.Frame]} {l.Line}")]);
        Console.WriteLine($"filmed {_lines.Count} beats, {_packed.Count} different pictures, memory cleared {GC.CollectionCount(0) - _cleared} times");
    }
}
