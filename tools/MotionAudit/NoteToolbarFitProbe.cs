using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Scriblucent;
using Scriblucent.Animations;
using Scriblucent.Localization;
using Scriblucent.Models;
using Scriblucent.Services;
using Scriblucent.ViewModels;

internal static partial class Program
{
    /// <summary>The note editor's formatting toolbar keeps to its two rows at the window's default
    /// and narrowest widths, in each language, whichever selection tools it shows; its group names
    /// show at the default width.</summary>
    private static void ProbeNoteToolbarFit()
    {
        var settings = new AppSettings { EnableAutoSave = false, EnableAiFeatures = false, EnableSpellCheck = false };
        typeof(AppSettingsService).GetField("_cachedSettings", BindingFlags.Static | BindingFlags.NonPublic)!.SetValue(null, settings);
        var theme = Environment.GetCommandLineArgs().Contains("--dark") ? "Dark" : "Light";
        ThemeManager.SetTheme(theme); LoadNativeControlResources(theme); MotionPolicy.Configure(MotionPreference.Full, false);
        var store = Path.Combine(_output, "store"); Directory.CreateDirectory(store);
        var vm = new MainViewModel(settings, loadPersistedContent: false, applyThemeAndCulture: false) { PersistenceDirectoryOverride = store };
        Require(vm.TrySaveNotes(), "Could not initialize the isolated note store."); vm.EnsureEditorStoreLoaded(EditorDocumentKind.Note);
        var clock = System.Diagnostics.Stopwatch.StartNew(); while (!vm.IsNotesDashboardReady && clock.ElapsedMilliseconds < 5000) Pump(25);
        var dashboard = new Window { DataContext = vm, Content = new TextBlock { Text = "Toolbar probe" }, Width = 800, Height = 600, ShowInTaskbar = false };
        _app.MainWindow = dashboard; dashboard.Show();
        var lines = new List<string>(); var failures = new List<string>();
        try
        {
            foreach (var language in new[] { "en", "lt" })
            {
                LocalizationService.SetCulture(language);
                var service = new EditorWorkspaceService(dashboard, vm);
                service.OpenNote(vm.AddNoteFromDocument(new NoteDocument { Title = "Toolbar " + language, Content = "A note.", IsEditorFontPanelOpen = true }));
                Pump(1500);
                var window = service.Window!;
                var editor = (NoteEditorWindow)window.Sessions.Single().Editor;
                T Named<T>(string name) where T : class => (T)editor.FindName(name)!;
                var rows = new[] { Named<WrapPanel>("FormattingGroups"), Named<WrapPanel>("StructureGroups") };
                var slots = new[] { "ClearFormattingSlot", "ListActionsSlot", "CaptionActionsSlot" };
                // The tools a selection can show together: a selected picture shows only its own.
                var states = new[] { Array.Empty<string>(), ["ClearFormattingSlot"], ["ListActionsSlot"], ["CaptionActionsSlot"],
                    ["ClearFormattingSlot", "ListActionsSlot"] };
                var normal = window.Width;
                foreach (var width in new[] { normal, window.MinWidth })
                {
                    window.Width = width; Pump(300);
                    foreach (var shown in states)
                    {
                        foreach (var slot in slots) EditorToolbarReveal.SetVisible(Named<Border>(slot), shown.Contains(slot), animate: false);
                        editor.UpdateSelectionToolsGroup();
                        Pump(300); window.UpdateLayout();
                        var report = new List<string>();
                        for (var r = 0; r < rows.Length; r++)
                        {
                            var wrap = rows[r];
                            var visible = wrap.Children.OfType<FrameworkElement>().Where(c => c.Visibility == Visibility.Visible).ToArray();
                            var tops = visible.Select(c => Math.Round(c.TranslatePoint(default, wrap).Y)).Distinct().Count();
                            var used = visible.Sum(c => c.ActualWidth);
                            report.Add($"row {r + 1}: {tops} line(s), groups {string.Join("+", visible.Select(c => c.ActualWidth.ToString("0")))} = {used:0} of {wrap.ActualWidth:0}");
                            if (tops > 1) failures.Add($"{language} {width:0} [{string.Join(",", shown)}] row {r + 1} wraps");
                        }
                        var named = editor.FindName("FontToolsGroup") is Panel font && font.Children.OfType<TextBlock>().All(t => t.Visibility == Visibility.Visible);
                        if (width == normal && !named) failures.Add($"{language} {width:0} [{string.Join(",", shown)}] hides the group names");
                        lines.Add($"{language} {width:0} [{string.Join(",", shown)}]: {string.Join("; ", report)}; names {(named ? "shown" : "hidden")}");
                        var pictured = string.Join(",", shown) switch
                        {
                            "" => "plain", "ClearFormattingSlot,ListActionsSlot" => "text", "CaptionActionsSlot" => "picture", _ => null
                        };
                        if (pictured is not null)
                        {
                            var panel = (FrameworkElement)editor.FindName("FontPanel")!;
                            var dpi = VisualTreeHelper.GetDpi(panel);
                            var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap((int)Math.Ceiling(panel.ActualWidth * dpi.DpiScaleX),
                                (int)Math.Ceiling(panel.ActualHeight * dpi.DpiScaleY), dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
                            // Drawn through a brush: rendering the panel itself would shift it by its margin.
                            var picture = new DrawingVisual();
                            using (var context = picture.RenderOpen()) context.DrawRectangle(new VisualBrush(panel), null, new Rect(panel.RenderSize));
                            bitmap.Render(picture);
                            var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder(); encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
                            using var file = File.Create(Path.Combine(_output, $"toolbar-{theme.ToLowerInvariant()}-{language}-{width:0}-{pictured}.png")); encoder.Save(file);
                        }
                    }
                }
                if (language == "en")
                {
                    window.Width = normal; Pump(300);
                    FilmSelectionGroup(editor, Named<Border>, theme.ToLowerInvariant(), failures, lines);
                }
                window.Close(); RespondToWorkspaceDialogs(ModernDialogResult.Primary, ModernDialogResult.Primary); Pump(500);
            }
        }
        finally
        {
            WindowCloseCascade.TryCloseOwnedWindows(dashboard); dashboard.Close(); Pump(100);
            foreach (var line in lines) Console.WriteLine(line);
            File.WriteAllLines(Path.Combine(_output, "note-toolbar-fit.txt"), lines.Concat(failures.Select(f => "FAIL " + f)));
        }
        foreach (var failure in failures) Console.WriteLine("FAIL " + failure);
        Require(failures.Count == 0, $"The note toolbar wraps beyond its two rows in {failures.Count} cases.");
        Console.WriteLine("PASS the note toolbar keeps to two rows at the default and narrowest widths, in English and Lithuanian, with every selection tool, its names showing at the default width.");
    }

    /// <summary>Films the selection group's changes frame by frame: its arrival, a tool leaving,
    /// a swap of tools and its exit. Its width moves one way through each change and its opacity
    /// never jumps.</summary>
    private static void FilmSelectionGroup(NoteEditorWindow editor, Func<string, Border> named, string theme, List<string> failures, List<string> lines)
    {
        var group = (FrameworkElement)editor.FindName("SelectionToolsGroup")!;
        var panel = (FrameworkElement)editor.FindName("FontPanel")!;
        var slots = new[] { "ClearFormattingSlot", "ListActionsSlot", "CaptionActionsSlot" };
        void Show(params string[] shown)
        {
            foreach (var slot in slots) EditorToolbarReveal.SetVisible(named(slot), shown.Contains(slot));
            editor.UpdateSelectionToolsGroup();
        }
        Show(); Pump(400);
        var changes = new (string Name, string[] Shown)[]
        {
            ("arrive", ["ClearFormattingSlot", "ListActionsSlot"]), ("leave-one", ["ListActionsSlot"]),
            ("swap", ["CaptionActionsSlot"]), ("exit", [])
        };
        foreach (var (name, shown) in changes)
        {
            var frames = new List<(double Width, double Opacity, System.Windows.Media.Imaging.BitmapSource Picture)>();
            void OnFrame(object? sender, EventArgs e)
            {
                panel.UpdateLayout();
                var width = group.Visibility == Visibility.Visible ? group.ActualWidth : 0;
                frames.Add((width, group.Visibility == Visibility.Visible ? group.Opacity : 0, Picture(panel)));
            }
            CompositionTarget.Rendering += OnFrame;
            Show(shown); Pump(400);
            CompositionTarget.Rendering -= OnFrame;
            var widths = frames.Select(f => f.Width).ToArray();
            var steps = widths.Zip(widths.Skip(1), (a, b) => b - a).Where(d => Math.Abs(d) > 0.5).ToArray();
            if (steps.Any(d => d > 0) && steps.Any(d => d < 0)) failures.Add($"{name}: the group's width went both ways");
            var opacities = frames.Select(f => f.Opacity).ToArray();
            var jump = opacities.Zip(opacities.Skip(1), (a, b) => Math.Abs(b - a)).DefaultIfEmpty().Max();
            if (jump > 0.5) failures.Add($"{name}: the group's opacity jumped by {jump:0.00}");
            lines.Add($"film {name}: {frames.Count} frames, widths {string.Join(" ", widths.Select(w => w.ToString("0")))}, opacity {string.Join(" ", opacities.Select(o => o.ToString("0.00")))}");
            SaveMontage(frames.Select(f => f.Picture).ToList(), Path.Combine(_output, $"selection-{theme}-{name}.png"));
        }
    }

    private static System.Windows.Media.Imaging.BitmapSource Picture(FrameworkElement element)
    {
        var dpi = VisualTreeHelper.GetDpi(element);
        var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap((int)Math.Ceiling(element.ActualWidth * dpi.DpiScaleX),
            (int)Math.Ceiling(element.ActualHeight * dpi.DpiScaleY), dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        // Drawn through a brush: rendering the element itself would shift it by its margin.
        var picture = new DrawingVisual();
        using (var context = picture.RenderOpen()) context.DrawRectangle(new VisualBrush(element), null, new Rect(element.RenderSize));
        bitmap.Render(picture);
        bitmap.Freeze();
        return bitmap;
    }

    private static void SaveMontage(List<System.Windows.Media.Imaging.BitmapSource> frames, string path)
    {
        if (frames.Count == 0) return;
        // The row's right half, where the group sits, one frame under another.
        var first = frames[0];
        var crop = new Int32Rect(first.PixelWidth / 2, first.PixelHeight / 2, first.PixelWidth / 2, first.PixelHeight / 2);
        var montage = new DrawingVisual();
        using (var context = montage.RenderOpen())
            for (var i = 0; i < frames.Count; i++)
                context.DrawImage(new System.Windows.Media.Imaging.CroppedBitmap(frames[i], crop), new Rect(0, i * crop.Height, crop.Width, crop.Height));
        var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap(crop.Width, crop.Height * frames.Count, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(montage);
        var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder(); encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
        using var file = File.Create(path); encoder.Save(file);
    }
}
