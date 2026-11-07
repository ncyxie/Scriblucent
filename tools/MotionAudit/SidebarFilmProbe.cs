using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Scriblucent;
using Scriblucent.Animations;
using Scriblucent.Models;
using Scriblucent.Services;
using Scriblucent.ViewModels;

internal static partial class Program
{
    /// <summary>
    /// Films the sidebar's slide on the owner's own library from the screen: how often the
    /// picture changes (the frames that reach the display) and a montage of them, so the
    /// dashboard can be seen following the edge.
    /// </summary>
    private static void ProbeSidebarFilm()
    {
        var store = Path.Combine(_output, "sidebar-film"); Directory.CreateDirectory(store);
        var source = _rapidAddLibrarySource ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Scriblucent");
        File.Copy(Path.Combine(source, "notes.json"), Path.Combine(store, "notes.json"), true);
        var settings = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(Path.Combine(source, "settings.json")))!;
        settings.LastView = "Notes"; settings.EnableAutoSave = false; settings.EnableAiFeatures = false;
        if (Environment.GetCommandLineArgs().Contains("--dark")) settings.Theme = "Dark";
        AppSettingsService.SettingsDirectoryOverride = store;
        typeof(AppSettingsService).GetField("_cachedSettings", BindingFlags.NonPublic | BindingFlags.Static)!.SetValue(null, settings);
        ThemeManager.SetTheme(settings.Theme); LoadNativeControlResources(ThemeManager.CurrentTheme);
        MotionPolicy.Configure(MotionPreference.Full, false);
        var window = new MainWindow(settings) { Width = 1280, Height = 900, Left = 40, Top = 40, WindowStartupLocation = WindowStartupLocation.Manual };
        _app.MainWindow = window;
        var vm = (MainViewModel)window.DataContext; vm.PersistenceDirectoryOverride = store;
        try
        {
            window.Show(); NoteMotionNative.BringToForeground(window);
            var layer = (FrameworkElement)window.FindName("DashboardLoadingLayer");
            WaitLoading(() => vm.IsActiveDashboardReady && layer.Visibility == Visibility.Collapsed, 90000); Pump(1800);
            NoteMotionNative.GetWindowRect(new WindowInteropHelper(window).Handle, out var rect);
            NoteMotionNative.Capture(new Rect(rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top), Path.Combine(_output, "sidebar-film-window.png"));
            var band = new Int32Rect(rect.Left, rect.Top + 160, Math.Min(700, rect.Right - rect.Left), 48);
            for (var run = 0; run < 2; run++)
            {
                var direction = vm.SidebarWidth < 100 ? "expand" : "collapse";
                var shots = new List<(double Ms, byte[] Pixels)>();
                var filming = true; var clock = Stopwatch.StartNew();
                var camera = new Thread(() => { while (Volatile.Read(ref filming)) { shots.Add((clock.Elapsed.TotalMilliseconds, Band(band))); Thread.Yield(); } });
                camera.Start(); Pump(60);
                var start = clock.Elapsed.TotalMilliseconds;
                // The UI thread's side: time between frames, and each frame's layout.
                var frameStarts = new List<double>(); var layouts = new List<double>(); var frameStart = -1.0;
                void OnFrame(object? s, EventArgs e) { frameStart = clock.Elapsed.TotalMilliseconds; frameStarts.Add(frameStart); }
                void OnLayout(object? s, EventArgs e) { if (frameStart >= 0) { layouts.Add(clock.Elapsed.TotalMilliseconds - frameStart); frameStart = -1; } }
                CompositionTarget.Rendering += OnFrame; window.LayoutUpdated += OnLayout;
                vm.ToggleSidebarCommand.Execute(null); Pump(UiMotion.SidebarResizeMs + 500);
                CompositionTarget.Rendering -= OnFrame; window.LayoutUpdated -= OnLayout;
                var slideFrames = frameStarts.Where(f => f - start <= UiMotion.SidebarResizeMs + 20).ToArray();
                var gaps = slideFrames.Zip(slideFrames.Skip(1), (a, b) => b - a).DefaultIfEmpty().ToArray();
                Console.WriteLine(FormattableString.Invariant(
                    $"  UI thread: {slideFrames.Length} frame callbacks, gap avg {gaps.Average():0.0} max {gaps.Max():0.0} ms; frame-to-layout avg {layouts.DefaultIfEmpty().Average():0.0} max {layouts.DefaultIfEmpty().Max():0.0} ms ({layouts.Count})"));
                Volatile.Write(ref filming, false); camera.Join();
                // Changes: shots that differ from the one before; the slide is the span they cover.
                var changes = new List<(double Ms, byte[] Pixels)>();
                for (var i = 1; i < shots.Count; i++)
                    if (!shots[i].Pixels.AsSpan().SequenceEqual(shots[i - 1].Pixels)) changes.Add((shots[i].Ms - start, shots[i].Pixels));
                var during = changes.Where(c => c.Ms <= UiMotion.SidebarResizeMs + 40).Select(c => c.Ms).ToArray();
                var holds = during.Zip(during.Skip(1), (a, b) => b - a).DefaultIfEmpty().ToArray();
                var after = changes.Where(c => c.Ms > UiMotion.SidebarResizeMs + 40).Select(c => c.Ms.ToString("0")).ToArray();
                Console.WriteLine(FormattableString.Invariant(
                    $"{direction}: {shots.Count} shots, {during.Length} distinct frames in the slide (first {during.FirstOrDefault():0} ms, last {during.LastOrDefault():0} ms), longest hold {holds.Max():0.0} ms; at {string.Join(" ", during.Select(d => d.ToString("0")))}; later changes at {string.Join(" ", after.Take(12))}"));
                SaveFilm(changes.Where(c => c.Ms <= UiMotion.SidebarResizeMs + 600).Select(c => c.Pixels).ToList(), band, Path.Combine(_output, $"sidebar-film-{settings.Theme.ToLowerInvariant()}-{direction}.png"));
                Pump(600);
            }
        }
        finally { CloseLoadingWindow(window); }
    }

    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr window);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr window, IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleBitmap(IntPtr dc, int width, int height);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr item);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr item);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern bool BitBlt(IntPtr target, int x, int y, int width, int height, IntPtr source, int sx, int sy, int operation);
    [DllImport("gdi32.dll")] private static extern int GetBitmapBits(IntPtr bitmap, int count, byte[] bits);

    private static byte[] Band(Int32Rect band)
    {
        var screen = GetDC(IntPtr.Zero); var memory = CreateCompatibleDC(screen); var bitmap = CreateCompatibleBitmap(screen, band.Width, band.Height);
        var previous = SelectObject(memory, bitmap);
        try
        {
            BitBlt(memory, 0, 0, band.Width, band.Height, screen, band.X, band.Y, 0x40CC0020);
            var pixels = new byte[band.Width * band.Height * 4];
            GetBitmapBits(bitmap, pixels.Length, pixels);
            return pixels;
        }
        finally { SelectObject(memory, previous); DeleteObject(bitmap); DeleteDC(memory); ReleaseDC(IntPtr.Zero, screen); }
    }

    /// <summary>Every distinct frame, one under another, at half size.</summary>
    private static void SaveFilm(List<byte[]> frames, Int32Rect band, string path)
    {
        if (frames.Count == 0) return;
        var montage = new DrawingVisual();
        using (var context = montage.RenderOpen())
            for (var i = 0; i < frames.Count; i++)
            {
                for (var p = 3; p < frames[i].Length; p += 4) frames[i][p] = 255;
                var image = BitmapSource.Create(band.Width, band.Height, 96, 96, PixelFormats.Bgra32, null, frames[i], band.Width * 4);
                context.DrawImage(image, new Rect(0, i * band.Height / 2.0, band.Width / 2.0, band.Height / 2.0));
            }
        var bitmap = new RenderTargetBitmap(band.Width / 2, frames.Count * band.Height / 2, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(montage);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(path); encoder.Save(file);
    }
}
