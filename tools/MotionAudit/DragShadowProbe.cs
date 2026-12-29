using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Scriblucent.Animations;
using Scriblucent.Controls;
using Scriblucent.Models;
using Scriblucent.ViewModels;
using Scriblucent.Views;

internal static partial class Program
{
    /// <summary>
    /// The label carried while dragging, as it is baked: its face covers its shadow, nothing leaks
    /// past its edge and the shadow is not cut off. A picture of each on the window's own colour.
    /// </summary>
    private static void ProbeDragShadows()
    {
        static object? Ghost(string name, params object?[] args) =>
            typeof(DashboardDragGhost).GetMethod(name, BindingFlags.NonPublic | BindingFlags.Static)!.Invoke(null, args);
        var checks = new List<string>();
        var question = new QuizPreviewWindow.QuizPreviewQuestion(1, new QuizQuestion { Question = "Which part?" });
        foreach (var theme in new[] { "Light", "Dark" })
        {
            LoadNativeControlResources(theme);
            var window = new Window { Width = 800, Height = 500, ShowActivated = false, ShowInTaskbar = false };
            window.Show(); Pump(100);
            foreach (var (name, item, count) in new (string, object, int)[]
            {
                ("note", new NoteCardViewModel(new NoteDocument { Title = "The cell cycle" }), 1),
                ("long", new FlashcardSetViewModel(new FlashcardSetDocument { Title = "Everything about photosynthesis, respiration and the way energy moves through a living cell, part two" }), 1),
                ("several", new QuizViewModel(new QuizDocument { Title = "Genetics quiz" }), 12),
                ("answer", new QuizPreviewWindow.QuizPreviewOption(question, "The mitochondrion", true), 1),
                ("answer-empty", new QuizPreviewWindow.QuizPreviewOption(question, "", false), 1)
            })
            {
                var label = ItemReorderPreview.Create(window, item, count);
                var ghost = Ghost("BakeGhostVisual", Ghost("Picture", label), new Point(48, 34), window, label)!;
                var bitmap = (BitmapSource)ghost.GetType().GetProperty("Image")!.GetValue(ghost)!;
                var (w, h) = (bitmap.PixelWidth, bitmap.PixelHeight); var pixels = new byte[w * h * 4]; bitmap.CopyPixels(pixels, w * 4, 0);
                int Alpha(int x, int y) => pixels[(y * w + x) * 4 + 3];
                for (var x = 0; x < w; x++) Require(Alpha(x, 0) == 0 && Alpha(x, h - 1) == 0, $"{name}: the shadow is cut off above or below.");
                for (var y = 0; y < h; y++) Require(Alpha(0, y) == 0 && Alpha(w - 1, y) == 0, $"{name}: the shadow is cut off at a side.");
                var (sx, sy) = (bitmap.DpiX / 96, bitmap.DpiY / 96);
                var face = new Rect(40 * sx, 49 * sy, label.ActualWidth * sx, label.ActualHeight * sy);
                // Well inside, away from the rounded corners: a face drawn too small would show its shadow there.
                foreach (var (x, y) in new[] { (face.Right - 8 * sx, face.Top + face.Height / 2), (face.Left + face.Width / 2, face.Bottom - 6 * sy) })
                    Require(Alpha((int)x, (int)y) >= 250, $"{name}: the face does not cover its shadow ({Alpha((int)x, (int)y)} of 255).");
                face.Inflate(2 * sx, 2 * sy); var peak = 0;
                for (var y = 0; y < h; y++) for (var x = 0; x < w; x++) if (!face.Contains(new Point(x + .5, y + .5))) peak = Math.Max(peak, Alpha(x, y));
                Require(peak is > 0 and <= 44, $"{name}: what is outside the face is no soft shadow ({peak} of 255).");
                checks.Add($"{theme}/{name}: {label.ActualWidth:F0}x{label.ActualHeight:F0}, shadow at most {peak} of 255"); Console.WriteLine(checks[^1]);

                var drawing = new DrawingVisual(); var bounds = new Rect(0, 0, bitmap.Width, bitmap.Height);
                using (var context = drawing.RenderOpen()) { context.DrawRectangle((Brush)_app.FindResource("WindowBackground"), null, bounds); context.DrawImage(bitmap, bounds); }
                var picture = new RenderTargetBitmap(w, h, bitmap.DpiX, bitmap.DpiY, PixelFormats.Pbgra32); picture.Render(drawing);
                var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(picture));
                using var stream = File.Create(Path.Combine(_output, $"{theme}-{name}.png")); encoder.Save(stream);
            }
            window.Close();
        }
        File.WriteAllLines(Path.Combine(_output, "checks.txt"), checks);
    }
}
