using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using Scriblucent;
using Scriblucent.Animations;
using Scriblucent.Localization;
using Scriblucent.Models;
using Scriblucent.Services;
using Scriblucent.ViewModels;

internal static partial class Program
{
    /// <summary>
    /// Frame pacing while a note window opens, a second note opens as a tab, a tab closes and the
    /// window closes, plus screenshots during both closes. Uses only APIs the RichTextBox editor
    /// also had, so the same probe measures the old build for comparison.
    /// </summary>
    private static void ProbeNoteMotion()
    {
        var settings = new AppSettings { EnableAutoSave = false, EnableAiFeatures = false, EnableSpellCheck = false };
        typeof(AppSettingsService).GetField("_cachedSettings", BindingFlags.Static | BindingFlags.NonPublic)!.SetValue(null, settings);
        var theme = Environment.GetEnvironmentVariable("SCRIBLUCENT_PROBE_THEME") ?? "Light"; LoadNativeControlResources(theme); ThemeManager.SetTheme(theme); LocalizationService.SetCulture("en"); MotionPolicy.Configure(MotionPreference.Full, false);
        var store = Path.Combine(_output, "store"); Directory.CreateDirectory(store);
        var vm = new MainViewModel(settings, loadPersistedContent: false, applyThemeAndCulture: false) { PersistenceDirectoryOverride = store };
        vm.TrySaveNotes(); vm.EnsureEditorStoreLoaded(EditorDocumentKind.Note);
        var wait = Stopwatch.StartNew();
        while (!vm.IsNotesDashboardReady && wait.ElapsedMilliseconds < 5000) Pump(25);
        var dashboard = new Window { DataContext = vm, Content = new TextBlock { Text = "Motion probe" }, Width = 900, Height = 700, ShowInTaskbar = false };
        _app.MainWindow = dashboard; dashboard.Show(); Pump(300);
        var service = new EditorWorkspaceService(dashboard, vm);
        var lines = new List<string>();
        void Line(string text) { lines.Add(text); Console.WriteLine(text); }
        var body = string.Join("\n", Enumerable.Range(0, 60).Select(i => $"Paragraph {i}: an ordinary line of note text, long enough to wrap across the editor at its usual width."));
        NoteCardViewModel Note(string title) => vm.AddNoteFromDocument(new NoteDocument { Title = title, Content = body });

        void Measure(string label, Action action, int motionMs, int totalMs)
        {
            var times = new List<double>(); var clock = Stopwatch.StartNew();
            var slide = new List<(double At, double Y)>();
            var renderTime = TimeSpan.MinValue;
            var sizes = new HashSet<(int, int)>(); var moves = new HashSet<(int, int)>();
            EventHandler frame = (_, args) =>
            {
                if (args is RenderingEventArgs re && re.RenderingTime == renderTime) return;
                if (args is RenderingEventArgs rendered) renderTime = rendered.RenderingTime;
                times.Add(clock.Elapsed.TotalMilliseconds);
                // The entrance slides the window's content up from 18 px.
                if (service.Window?.FindName("EditorTabs") is UIElement { RenderTransform: TransformGroup group }
                    && group.Children.OfType<TranslateTransform>().FirstOrDefault() is { } move)
                    slide.Add((clock.Elapsed.TotalMilliseconds, move.Y));
                if (service.Window is { } window)
                    foreach (var host in ControlTree(window).OfType<HwndHost>())
                        if (host.Handle != IntPtr.Zero && NoteMotionNative.GetWindowRect(host.Handle, out var r))
                        { sizes.Add((r.Right - r.Left, r.Bottom - r.Top)); moves.Add((r.Left, r.Top)); }
            };
            CompositionTarget.Rendering += frame;
            clock.Restart(); action(); Pump(totalMs);
            CompositionTarget.Rendering -= frame;
            // The motion is measured from the first frame after the action, which may come late.
            var first = times.Count > 0 ? times[0] : -1;
            var window = times.Where(t => t <= first + motionMs).ToList();
            var gaps = window.Zip(window.Skip(1), (x, y) => y - x).OrderBy(g => g).ToList();
            var report = gaps.Count == 0 ? $"{times.Count} frames at {string.Join(", ", times.Take(12).Select(t => t.ToString("F0")))}" :
                $"first frame {first:F0} ms, then {window.Count} frames in {motionMs} ms, median {gaps[gaps.Count / 2]:F1}, p95 {gaps[(int)(gaps.Count * .95)]:F1}, max {gaps[^1]:F1} ms, gaps >20 ms {gaps.Count(g => g > 20)}, >33 ms {gaps.Count(g => g > 33)}";
            Line($"{label}: {report}; native child sizes {sizes.Count}, positions {moves.Count}");
            var moving = slide.Where(p => p.Y > .05 && p.Y < 17.95).ToList();
            if (moving.Count > 0)
                Line($"  slide: starts {moving[0].At:F0} ms at {moving[0].Y:F1} px, ends {moving[^1].At:F0} ms, {moving.Count} frames in motion");
        }

        try
        {
            var a = Note("First"); var b = Note("Second");
            // What is on screen while the UI thread builds the window: small frames copied from
            // another thread every 5 ms, saved afterwards.
            var frames = new List<(long At, byte[] Pixels)>();
            var filmstrip = new Thread(() =>
            {
                var clock = Stopwatch.StartNew();
                while (clock.ElapsedMilliseconds < 1100)
                {
                    frames.Add((clock.ElapsedMilliseconds, NoteMotionNative.SmallScreen()));
                    Thread.Sleep(4);
                }
            }) { IsBackground = true };
            // As when the owner clicks a note: the app is in the foreground when the window opens.
            NoteMotionNative.BringToForeground(dashboard); Pump(300);
            object? pageCore = null;
            Measure("open first note (new window)", () =>
            {
                filmstrip.Start(); service.OpenNote(a);
                // Inside the page: its own frame times and the text column's width while the window enters.
                var opened = service.Window!.Sessions.Single(s => s.Key.Id == a.Document.Id).Editor;
                pageCore = opened.GetType().GetProperty("WebEditor", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(opened) is { } surface
                    ? surface.GetType().GetProperty("Core", BindingFlags.Instance | BindingFlags.NonPublic)?.GetValue(surface) : null;
                pageCore?.GetType().GetMethod("ExecuteScriptAsync")!.Invoke(pageCore, ["(() => { const out = []; const start = performance.now(); const surface = () => document.querySelector('.note-surface'); "
                    + "function frame(now) { out.push([Math.round(now - start), surface()?.offsetWidth ?? 0, innerWidth]); if (now - start < 700) requestAnimationFrame(frame); else window.__entrance = out; } requestAnimationFrame(frame); return 1; })()"]);
            }, 350, 1500);
            filmstrip.Join();
            if (pageCore is not null)
            {
                var read = (Task<string>)pageCore.GetType().GetMethod("ExecuteScriptAsync")!.Invoke(pageCore, ["JSON.stringify(window.__entrance ?? [])"])!;
                while (!read.IsCompleted) Pump(5);
                var samples = System.Text.Json.JsonSerializer.Deserialize<string>(read.Result) is { } json ? System.Text.Json.JsonSerializer.Deserialize<double[][]>(json)! : [];
                var gaps = samples.Zip(samples.Skip(1), (x, y) => y[0] - x[0]).OrderBy(g => g).ToList();
                var widths = samples.Select(p => p[1]).Distinct().Count();
                var viewports = samples.Select(p => p[2]).Distinct().Count();
                Line(gaps.Count == 0 ? "page frames: none" : $"page frames {samples.Length}, median gap {gaps[gaps.Count / 2]:F0} ms, max {gaps[^1]:F0} ms; viewport widths {viewports}, text column widths {widths}");
            }
            byte[]? previous = null;
            foreach (var (at, pixels) in frames)
            {
                // Only frames that differ from the one before.
                if (previous is not null && pixels.AsSpan().SequenceEqual(previous)) continue;
                previous = pixels;
                NoteMotionNative.SaveSmall(pixels, Path.Combine(_output, $"open-{at:0000}ms.png"));
            }
            service.Window!.ShowInTaskbar = false; Pump(2500);
            Measure("open second note (tab)", () => service.OpenNote(b), 350, 1500);
            Pump(2500);
            var window = service.Window!;
            var second = window.Sessions.Single(s => s.Key.Id == b.Document.Id);
            Measure("close tab", () => window.CloseDocument(second.Key), 250, 800);
            Pump(1000);
            Measure("close window", () => window.Close(), 250, 800);
            RespondToWorkspaceDialogs(ModernDialogResult.Primary);
            Pump(1500);

            // The same closes again, photographed while they animate.
            service.OpenNote(a); Pump(2500); service.OpenNote(b); Pump(2500);
            window = service.Window!;
            // The probe's own main window comes forward as the note window closes; keep it out of the pictures.
            dashboard.Left = -20000; window.Activate(); Pump(300);
            var scale = PresentationSource.FromVisual(window)!.CompositionTarget!.TransformToDevice;
            var bounds = new Rect(window.Left * scale.M11, window.Top * scale.M22, window.ActualWidth * scale.M11, window.ActualHeight * scale.M22);
            second = window.Sessions.Single(s => s.Key.Id == b.Document.Id);
            window.CloseDocument(second.Key);
            foreach (var at in new[] { 40, 80, 120 }) { Pump(40); NoteMotionNative.Capture(bounds, Path.Combine(_output, $"close-tab-{at}ms.png")); }
            Pump(1200); window.Activate(); Pump(300);
            window.Close();
            foreach (var at in new[] { 25, 50, 75, 100 }) { Pump(25); NoteMotionNative.Capture(bounds, Path.Combine(_output, $"close-window-{at}ms.png")); }
            RespondToWorkspaceDialogs(ModernDialogResult.Primary);
            Pump(500);
        }
        finally
        {
            RespondToWorkspaceDialogs(ModernDialogResult.Primary, ModernDialogResult.Primary);
            WindowCloseCascade.TryCloseOwnedWindows(dashboard); dashboard.Close(); Pump(200);
            File.WriteAllLines(Path.Combine(_output, "note-motion.txt"), lines);
        }
    }
}

internal static partial class Program
{
    /// <summary>A note opened from the real dashboard window, with the owner's own settings and
    /// theme, the app in the foreground, filmed every 5 ms. The note store is isolated.</summary>
    private static void ProbeRealNoteOpen()
    {
        var store = Path.Combine(_output, "store"); Directory.CreateDirectory(store);
        var source = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Scriblucent");
        var settings = System.Text.Json.JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(Path.Combine(source, "settings.json")))!;
        settings.EnableAutoSave = false; settings.EnableAiFeatures = false;
        AppSettingsService.SettingsDirectoryOverride = store;
        typeof(AppSettingsService).GetField("_cachedSettings", BindingFlags.NonPublic | BindingFlags.Static)!.SetValue(null, settings);
        var light = Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) is int value && value != 0;
        var theme = settings.Theme == "System" ? light ? "Light" : "Dark" : settings.Theme;
        ThemeManager.SetTheme(theme); LoadNativeControlResources(theme);
        var window = new MainWindow(settings) { Width = 1400, Height = 950, ShowInTaskbar = false };
        _app.MainWindow = window;
        var vm = (MainViewModel)window.DataContext; vm.PersistenceDirectoryOverride = store;
        try
        {
            window.Show(); window.Activate();
            WaitLoading(() => vm.IsActiveDashboardReady, 15000);
            var body = string.Join(Environment.NewLine, Enumerable.Range(0, 60).Select(i => $"Paragraph {i}: an ordinary line of note text, long enough to wrap across the editor at its usual width."));
            Pump(2500);
            // A photo-sized picture near the top: it should arrive with the text, not after it.
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                dc.DrawRectangle(new LinearGradientBrush(Colors.SteelBlue, Colors.Goldenrod, 30), null, new Rect(0, 0, 2400, 1600));
                for (var i = 0; i < 400; i++) dc.DrawEllipse(new SolidColorBrush(Color.FromRgb((byte)(i * 37), (byte)(i * 91), (byte)(i * 53))), null, new Point(i * 211 % 2400, i * 97 % 1600), 40 + i % 60, 30 + i % 45);
            }
            var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap(2400, 1600, 96, 96, PixelFormats.Pbgra32); bitmap.Render(visual);
            var jpeg = new System.Windows.Media.Imaging.JpegBitmapEncoder { QualityLevel = 92 }; jpeg.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
            using var photo = new MemoryStream(); jpeg.Save(photo);
            foreach (var run in new[] { "first", "second", "picture" })
            {
                var note = vm.AddNoteFromDocument(run == "picture"
                    ? new NoteDocument { Title = "Real open picture", Content = "Before ￼ after." + Environment.NewLine + body,
                        Images = [new NoteImageAttachment { Id = Guid.NewGuid(), Data = Convert.ToBase64String(photo.ToArray()), Width = 420, Height = 280, WrapMode = NoteImageWrapMode.Inline, InlineAnchorOffset = 7 }] }
                    : new NoteDocument { Title = "Real open " + run, Content = body });
                Pump(2500);
                NoteMotionNative.BringToForeground(window); Pump(400);
                var frames = new List<(long At, byte[] Pixels)>();
                var strips = new List<(long At, byte[] Pixels)>();
                var filmstrip = new Thread(() =>
                {
                    var clock = Stopwatch.StartNew();
                    for (var i = 0; clock.ElapsedMilliseconds < 1300; i++)
                    {
                        // A full-resolution strip through the window's middle often; the whole screen now and then.
                        if (i % 10 == 0) frames.Add((clock.ElapsedMilliseconds, NoteMotionNative.SmallScreen()));
                        strips.Add((clock.ElapsedMilliseconds, NoteMotionNative.Strip()));
                        Thread.Sleep(1);
                    }
                }) { IsBackground = true };
                filmstrip.SetApartmentState(ApartmentState.STA);
                // The window's zoom on each frame it draws: a stall shows as a long gap mid-entrance.
                var zooms = new List<(long At, double Zoom)>(); ScaleTransform? zoom = null; var clock = Stopwatch.StartNew();
                EventHandler onFrame = (_, _) =>
                {
                    if (zoom is null && window.EditorWorkspace.Window is { } opened) zoom = FindZoom(opened);
                    if (zoom is not null && (zooms.Count == 0 || zooms[^1].At != clock.ElapsedMilliseconds)) zooms.Add((clock.ElapsedMilliseconds, zoom.ScaleX));
                };
                static ScaleTransform? FindZoom(DependencyObject node)
                {
                    if (node is UIElement { RenderTransform: TransformGroup group } && group.Children.OfType<ScaleTransform>().FirstOrDefault() is { } found) return found;
                    for (var i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++) if (FindZoom(VisualTreeHelper.GetChild(node, i)) is { } inner) return inner;
                    return null;
                }
                CompositionTarget.Rendering += onFrame;
                // Filming takes screen time of its own; without it the frame timing is the app's alone.
                var filming = Environment.GetEnvironmentVariable("SCRIBLUCENT_PROBE_NOFILM") is null;
                if (filming) filmstrip.Start();
                window.OpenNoteEditor(note); Pump(1500);
                if (filming) filmstrip.Join();
                CompositionTarget.Rendering -= onFrame;
                var first = zooms.FindLastIndex(z => Math.Abs(z.Zoom - .985) < 1e-4);
                var last = first < 0 ? -1 : zooms.FindIndex(first, z => z.Zoom == 1);
                if (last > first)
                {
                    var gaps = zooms.Skip(first).Take(last - first + 1).Zip(zooms.Skip(first + 1).Take(last - first), (a, b) => b.At - a.At).ToArray();
                    Console.WriteLine($"{run} entrance: {gaps.Length} frames, stalls over 20 ms: {gaps.Count(g => g > 20)}, longest {gaps.Max()} ms");
                }
                byte[]? previous = null;
                foreach (var (at, pixels) in frames)
                {
                    if (previous is not null && pixels.AsSpan().SequenceEqual(previous)) continue;
                    previous = pixels;
                    NoteMotionNative.SaveSmall(pixels, Path.Combine(_output, $"{run}-{at:0000}ms.png"));
                }
                previous = null;
                foreach (var (at, pixels) in strips)
                {
                    if (previous is not null && pixels.AsSpan().SequenceEqual(previous)) continue;
                    previous = pixels;
                    NoteMotionNative.SaveStrip(pixels, Path.Combine(_output, $"strip-{run}-{at:0000}ms.png"));
                }
                if (run == "first" && window.EditorWorkspace.Window is { } opened)
                {
                    // A dialog over the note: the editor shows, blurred, behind its dim layer.
                    var scale = PresentationSource.FromVisual(opened)!.CompositionTarget!.TransformToDevice;
                    var bounds = new Rect(opened.Left * scale.M11, opened.Top * scale.M22, opened.ActualWidth * scale.M11, opened.ActualHeight * scale.M22);
                    List<(long At, byte[] Pixels)> opening = [], closing = [];
                    Thread Camera(List<(long At, byte[] Pixels)> film, int ms) => new(() =>
                    {
                        var clock = Stopwatch.StartNew();
                        while (clock.ElapsedMilliseconds < ms) { film.Add((clock.ElapsedMilliseconds, NoteMotionNative.Strip())); Thread.Sleep(1); }
                    }) { IsBackground = true };
                    var camera = Camera(closing, 700);
                    var openingCamera = Camera(opening, 800);
                    var shot = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(900) };
                    shot.Tick += (_, _) =>
                    {
                        shot.Stop();
                        NoteMotionNative.Capture(bounds, Path.Combine(_output, "dialog-open.png"));
                        camera.Start();
                        if (_app.Windows.OfType<Scriblucent.Views.ModernMessageDialog>().FirstOrDefault(w => w.IsVisible) is { } dialog)
                            ((Button)dialog.FindName("PrimaryButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    };
                    shot.Start();
                    openingCamera.Start();
                    ModernDialog.ShowInfo(opened, "Probe dialog", "The note shows, blurred, behind this dialog.");
                    // The live editor returns in place of its picture, with no empty frame between.
                    foreach (var at in Enumerable.Range(1, 15).Select(i => i * 20)) { Pump(20); NoteMotionNative.Capture(bounds, Path.Combine(_output, $"dialog-closed-{at:000}ms.png")); }
                    camera.Join(); openingCamera.Join();
                    foreach (var (film, name) in new[] { (opening, "open"), (closing, "close") })
                    {
                        byte[]? shown = null;
                        foreach (var (at, pixels) in film)
                        {
                            if (shown is not null && pixels.AsSpan().SequenceEqual(shown)) continue;
                            shown = pixels;
                            NoteMotionNative.SaveStrip(pixels, Path.Combine(_output, $"strip-dialog-{name}-{at:0000}ms.png"));
                        }
                    }
                    var frozen = typeof(Scriblucent.Controls.WebEditorSurface).GetField("_frozen", BindingFlags.NonPublic | BindingFlags.Instance)!;
                    static Scriblucent.Controls.WebEditorSurface? Surface(DependencyObject node)
                    {
                        if (node is Scriblucent.Controls.WebEditorSurface found) return found;
                        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++) if (Surface(VisualTreeHelper.GetChild(node, i)) is { } inner) return inner;
                        return null;
                    }
                    Console.WriteLine("editor live after the dialog: " + (Surface(opened) is { } surface && !(bool)frozen.GetValue(surface)!));
                }
                window.EditorWorkspace.Window?.Close();
                RespondToWorkspaceDialogs(ModernDialogResult.Primary, ModernDialogResult.Primary);
                Pump(1500);
            }
        }
        finally { CloseLoadingWindow(window); }
    }
}

internal static partial class Program
{
    /// <summary>Dialogs opening over a note, filmed every few milliseconds through the note's middle,
    /// with the owner's own settings and theme: the note dims and blurs without a dark flash.</summary>
    private static void ProbeNoteDialogFilm()
    {
        var store = Path.Combine(_output, "store"); Directory.CreateDirectory(store);
        var source = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Scriblucent");
        var settings = System.Text.Json.JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(Path.Combine(source, "settings.json")))!;
        settings.EnableAutoSave = false; settings.EnableAiFeatures = false;
        AppSettingsService.SettingsDirectoryOverride = store;
        typeof(AppSettingsService).GetField("_cachedSettings", BindingFlags.NonPublic | BindingFlags.Static)!.SetValue(null, settings);
        var light = Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) is int value && value != 0;
        var theme = settings.Theme == "System" ? light ? "Light" : "Dark" : settings.Theme;
        ThemeManager.SetTheme(theme); LoadNativeControlResources(theme);
        var window = new MainWindow(settings) { Width = 1400, Height = 950, ShowInTaskbar = false };
        _app.MainWindow = window;
        var vm = (MainViewModel)window.DataContext; vm.PersistenceDirectoryOverride = store;
        try
        {
            window.Show(); window.Activate();
            WaitLoading(() => vm.IsActiveDashboardReady, 15000);
            Pump(2000);
            var body = string.Join(Environment.NewLine, Enumerable.Range(0, 60).Select(i => $"Paragraph {i}: an ordinary line of note text, long enough to wrap across the editor at its usual width."));
            window.OpenNoteEditor(vm.AddNoteFromDocument(new NoteDocument { Title = "Dialog film", Content = body }));
            Pump(2500);
            var opened = window.EditorWorkspace.Window!;
            NoteMotionNative.BringToForeground(opened); Pump(400);
            var picture = new System.Windows.Media.Imaging.RenderTargetBitmap(320, 200, 96, 96, PixelFormats.Pbgra32);
            var drawing = new DrawingVisual(); using (var dc = drawing.RenderOpen()) dc.DrawRectangle(Brushes.SteelBlue, null, new Rect(0, 0, 320, 200));
            picture.Render(drawing);
            var png = new System.Windows.Media.Imaging.PngBitmapEncoder(); png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(picture));
            using var pngBytes = new MemoryStream(); png.Save(pngBytes);
            var dialogs = new (string Name, Action Show, Action Close)[]
            {
                ("message", () => ModernDialog.ShowInfo(opened, "Probe dialog", "The note shows, blurred, behind this dialog."),
                    () => { if (_app.Windows.OfType<Scriblucent.Views.ModernMessageDialog>().FirstOrDefault(w => w.IsVisible) is { } d)
                        ((Button)d.FindName("PrimaryButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); }),
                ("sketch", () => new Scriblucent.Views.SketchDialog(pngBytes.ToArray()) { Owner = opened }.ShowDialog(),
                    () => _app.Windows.OfType<Scriblucent.Views.SketchDialog>().FirstOrDefault()?.Close()),
                ("save", () => new Microsoft.Win32.SaveFileDialog { FileName = "probe.txt" }.ShowDialog(opened),
                    NoteMotionNative.CloseNativeDialog),
            };
            foreach (var (name, show, close) in dialogs)
            {
                var film = new List<(long At, byte[] Pixels)>();
                var camera = new Thread(() =>
                {
                    var clock = Stopwatch.StartNew();
                    while (clock.ElapsedMilliseconds < 900) { film.Add((clock.ElapsedMilliseconds, NoteMotionNative.Strip())); Thread.Sleep(1); }
                }) { IsBackground = true };
                var closer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1100) };
                closer.Tick += (_, _) => { closer.Stop(); close(); };
                closer.Start(); camera.Start();
                show();
                camera.Join(); Pump(800);
                byte[]? shown = null;
                foreach (var (at, pixels) in film)
                {
                    if (shown is not null && pixels.AsSpan().SequenceEqual(shown)) continue;
                    shown = pixels;
                    NoteMotionNative.SaveStrip(pixels, Path.Combine(_output, $"strip-{name}-{at:0000}ms.png"));
                }
                Console.WriteLine($"{name}: {film.Count} frames filmed");
            }
            opened.Close(); RespondToWorkspaceDialogs(ModernDialogResult.Primary, ModernDialogResult.Primary); Pump(800);
        }
        finally { CloseLoadingWindow(window); }
    }
}

internal static class NoteMotionNative
{
    private delegate bool EnumWindowsProc(IntPtr window, IntPtr parameter);
    [DllImport("user32.dll")] private static extern bool EnumThreadWindows(uint thread, EnumWindowsProc callback, IntPtr parameter);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr window, System.Text.StringBuilder name, int size);
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);

    /// <summary>Closes this thread's open Windows common dialog, as its Cancel would.</summary>
    internal static void CloseNativeDialog()
    {
        EnumThreadWindows(GetCurrentThreadId(), (window, _) =>
        {
            var name = new System.Text.StringBuilder(64); GetClassName(window, name, name.Capacity);
            if (name.ToString() == "#32770") PostMessage(window, 0x0010, IntPtr.Zero, IntPtr.Zero);
            return true;
        }, IntPtr.Zero);
    }

    [StructLayout(LayoutKind.Sequential)] internal struct Rect32 { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] internal static extern bool GetWindowRect(IntPtr window, out Rect32 rect);
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, IntPtr process);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] private static extern bool AttachThreadInput(uint attach, uint to, bool join);
    [DllImport("user32.dll")] private static extern bool BringWindowToTop(IntPtr window);

    /// <summary>Takes the foreground, as a real click in the app would, by briefly sharing input
    /// with the window that has it.</summary>
    internal static void BringToForeground(Window window)
    {
        var handle = new WindowInteropHelper(window).Handle;
        var foreground = GetWindowThreadProcessId(GetForegroundWindow(), IntPtr.Zero);
        var current = GetCurrentThreadId();
        AttachThreadInput(current, foreground, true);
        try { BringWindowToTop(handle); SetForegroundWindow(handle); }
        finally { AttachThreadInput(current, foreground, false); }
        Console.WriteLine($"foreground is the probe: {GetForegroundWindow() == handle}");
    }
    internal static int ScreenWidth => GetSystemMetrics(0);
    internal static int ScreenHeight => GetSystemMetrics(1);
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr window);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr window, IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleBitmap(IntPtr dc, int width, int height);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr item);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr item);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern bool BitBlt(IntPtr target, int x, int y, int width, int height, IntPtr source, int sx, int sy, int operation);

    [DllImport("gdi32.dll")] private static extern bool StretchBlt(IntPtr target, int x, int y, int width, int height, IntPtr source, int sx, int sy, int sw, int sh, int operation);
    [DllImport("gdi32.dll")] private static extern int SetStretchBltMode(IntPtr dc, int mode);
    [DllImport("gdi32.dll")] private static extern int GetBitmapBits(IntPtr bitmap, int count, byte[] bits);
    internal const int SmallWidth = 480, SmallHeight = 300;

    /// <summary>The whole screen at a quarter size, as raw pixels.</summary>
    internal static byte[] SmallScreen()
    {
        var screen = GetDC(IntPtr.Zero); var memory = CreateCompatibleDC(screen); var bitmap = CreateCompatibleBitmap(screen, SmallWidth, SmallHeight);
        var previous = SelectObject(memory, bitmap);
        try
        {
            SetStretchBltMode(memory, 4);
            StretchBlt(memory, 0, 0, SmallWidth, SmallHeight, screen, 0, 0, ScreenWidth, ScreenHeight, 0x00CC0020);
            var pixels = new byte[SmallWidth * SmallHeight * 4];
            GetBitmapBits(bitmap, pixels.Length, pixels);
            return pixels;
        }
        finally { SelectObject(memory, previous); DeleteObject(bitmap); DeleteDC(memory); ReleaseDC(IntPtr.Zero, screen); }
    }

    internal const int StripWidth = 160;

    /// <summary>A full-resolution vertical strip through the middle of the screen.</summary>
    internal static byte[] Strip()
    {
        var height = ScreenHeight;
        var screen = GetDC(IntPtr.Zero); var memory = CreateCompatibleDC(screen); var bitmap = CreateCompatibleBitmap(screen, StripWidth, height);
        var previous = SelectObject(memory, bitmap);
        try
        {
            BitBlt(memory, 0, 0, StripWidth, height, screen, ScreenWidth / 2 - StripWidth / 2, 0, 0x40CC0020);
            var pixels = new byte[StripWidth * height * 4];
            GetBitmapBits(bitmap, pixels.Length, pixels);
            return pixels;
        }
        finally { SelectObject(memory, previous); DeleteObject(bitmap); DeleteDC(memory); ReleaseDC(IntPtr.Zero, screen); }
    }

    internal static void SaveStrip(byte[] pixels, string path)
    {
        for (var i = 3; i < pixels.Length; i += 4) pixels[i] = 255;
        var image = System.Windows.Media.Imaging.BitmapSource.Create(StripWidth, pixels.Length / 4 / StripWidth, 96, 96, PixelFormats.Bgra32, null, pixels, StripWidth * 4);
        var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
        encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(image));
        using var file = File.Create(path);
        encoder.Save(file);
    }

    internal static void SaveSmall(byte[] pixels, string path)
    {
        for (var i = 3; i < pixels.Length; i += 4) pixels[i] = 255;
        var image = System.Windows.Media.Imaging.BitmapSource.Create(SmallWidth, SmallHeight, 96, 96, PixelFormats.Bgra32, null, pixels, SmallWidth * 4);
        var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
        encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(image));
        using var file = File.Create(path);
        encoder.Save(file);
    }

    /// <summary>Desktop pixels where the window was (device pixels), even while it animates closed.</summary>
    internal static void Capture(Rect bounds, string path)
    {
        int x = (int)bounds.X, y = (int)bounds.Y, width = (int)bounds.Width, height = (int)bounds.Height;
        var screen = GetDC(IntPtr.Zero); var memory = CreateCompatibleDC(screen); var bitmap = CreateCompatibleBitmap(screen, width, height);
        var previous = SelectObject(memory, bitmap);
        try
        {
            BitBlt(memory, 0, 0, width, height, screen, x, y, 0x40CC0020);
            var image = Imaging.CreateBitmapSourceFromHBitmap(bitmap, IntPtr.Zero, Int32Rect.Empty, System.Windows.Media.Imaging.BitmapSizeOptions.FromEmptyOptions());
            var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
            encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(image));
            using var file = File.Create(path);
            encoder.Save(file);
        }
        finally { SelectObject(memory, previous); DeleteObject(bitmap); DeleteDC(memory); ReleaseDC(IntPtr.Zero, screen); }
    }
}
