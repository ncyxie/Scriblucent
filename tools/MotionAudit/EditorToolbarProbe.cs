using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using Scriblucent;
using Scriblucent.Animations;
using Scriblucent.Localization;
using Scriblucent.Models;
using Scriblucent.Services;
using Scriblucent.ViewModels;

internal static partial class Program
{
    private static void ProbeEditorToolbar()
    {
        var checks = new List<string>();
        foreach (var theme in new[] { "Light", "Dark" })
        foreach (var language in new[] { "en", "lt" })
        {
            LoadNativeControlResources(theme); LocalizationService.SetCulture(language); MotionPolicy.Configure(MotionPreference.Off, false);
            ProbeWorkspaceTabs(theme, language, checks);
            Console.WriteLine($"PASS editor tabs scroll {theme}/{language}");
        }
        File.WriteAllLines(Path.Combine(_output, "toolbar-checks.txt"), checks);
    }

    private static void SaveLocalControlCapture(FrameworkElement control, string name)
    {
        // A nested selector's parent offset can lie outside its own bitmap bounds.
        // Capture its local visual bounds rather than the original parent position.
        var drawing = new System.Windows.Media.DrawingVisual();
        using (var context = drawing.RenderOpen())
        {
            var bounds = new Rect(control.RenderSize);
            context.DrawRectangle((System.Windows.Media.Brush)_app.FindResource("WindowBackground"), null, bounds);
            // A header may draw only at its left edge. Auto viewbox would stretch
            // that small drawing across the entire layout slot and distort icons.
            context.DrawRectangle(new System.Windows.Media.VisualBrush(control)
            {
                ViewboxUnits = System.Windows.Media.BrushMappingMode.Absolute, Viewbox = bounds,
                ViewportUnits = System.Windows.Media.BrushMappingMode.Absolute, Viewport = bounds
            }, null, bounds);
        }
        foreach (var scale in new[] { 1d, 1.25, 1.5, 2d })
        {
            var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap((int)(control.ActualWidth * scale),
                (int)(control.ActualHeight * scale), scale * 96, scale * 96, System.Windows.Media.PixelFormats.Pbgra32);
            bitmap.Render(drawing);
            var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
            encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
            using var file = File.Create(Path.Combine(_output, $"{name}-{(int)(scale * 100)}.png"));
            encoder.Save(file);
        }
    }
}
