using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Scriblucent.Animations;
using Scriblucent.Views;

internal static partial class Program
{
    /// <summary>Captures the About brand stage over time and proves the ambient colour field keeps moving.</summary>
    private static void ProbeAboutStage()
    {
        var report = new List<string>();
        foreach (var theme in new[] { "Dark", "Light" })
        {
            LoadNativeControlResources(theme);
            MotionPolicy.Configure(MotionPreference.Full, false);
            var about = new AboutPanel();
            var window = new Window { Width = 900, Height = 900, Content = about, ShowInTaskbar = false, UseLayoutRounding = true };
            try
            {
                window.Show(); window.Activate(); about.ShowAnimated(); Pump(1500);
                var stage = (FrameworkElement)about.FindName("BrandStage");
                var logo = (FrameworkElement)about.FindName("BrandLogoHost");
                var mark = logo.TransformToVisual(stage).TransformBounds(new Rect(logo.RenderSize));
                var frames = new List<BitmapSource>();
                double darkest = 1, brightest = 0;
                for (var i = 0; i < 24; i++)
                {
                    frames.Add(Snapshot(stage, 1));
                    // What sits behind the wordmark: capture the field with the mark hidden.
                    logo.Visibility = Visibility.Hidden;
                    var behind = MeanLuminance(Snapshot(stage, 1), mark);
                    logo.Visibility = Visibility.Visible;
                    darkest = Math.Min(darkest, behind); brightest = Math.Max(brightest, behind);
                    Pump(500);
                }
                SaveGif(frames, $"about-stage-{theme}");
                for (var i = 0; i < frames.Count; i += 8)
                {
                    var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(frames[i]));
                    using var file = File.Create(Path.Combine(_output, $"about-stage-{theme}-{i:00}.png")); encoder.Save(file);
                }
                if (((System.Windows.Controls.Image)about.FindName("SparkleRays")).Source is BitmapSource rays)
                {
                    var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(rays));
                    using var file = File.Create(Path.Combine(_output, $"about-rays-{theme}.png")); encoder.Save(file);
                }
                var change = MeanDifference(frames[0], frames[^1]);
                report.Add($"{theme}: active={window.IsActive}; mean pixel change over 12s={change:F2}; " +
                    $"luminance behind wordmark {darkest:F3}..{brightest:F3}; mark={mark}");
                Require(change > 2, $"About stage colour field is not visibly moving ({theme}).");
                // The blue half of the wordmark needs a calm ground: dark stays dark, light stays light.
                Require(theme == "Dark" ? brightest <= .10 : darkest >= .72,
                    $"About stage field washes out the wordmark ({theme}: {darkest:F3}..{brightest:F3}).");
            }
            finally { window.Close(); Pump(30); }
        }
        foreach (var line in report) Console.WriteLine(line);
    }

    private static double MeanLuminance(BitmapSource image, Rect area)
    {
        int stride = image.PixelWidth * 4;
        var pixels = new byte[stride * image.PixelHeight];
        image.CopyPixels(pixels, stride, 0);
        static double Linear(byte c) { var v = c / 255.0; return v <= .04045 ? v / 12.92 : Math.Pow((v + .055) / 1.055, 2.4); }
        double total = 0; var count = 0;
        for (var y = Math.Max(0, (int)area.Top); y < Math.Min(image.PixelHeight, (int)area.Bottom); y++)
        for (var x = Math.Max(0, (int)area.Left); x < Math.Min(image.PixelWidth, (int)area.Right); x++)
        {
            var i = y * stride + x * 4;
            total += .0722 * Linear(pixels[i]) + .7152 * Linear(pixels[i + 1]) + .2126 * Linear(pixels[i + 2]);
            count++;
        }
        return count == 0 ? 0 : total / count;
    }

    private static double MeanDifference(BitmapSource a, BitmapSource b)
    {
        int stride = a.PixelWidth * 4;
        var pa = new byte[stride * a.PixelHeight]; var pb = new byte[pa.Length];
        a.CopyPixels(pa, stride, 0); b.CopyPixels(pb, stride, 0);
        long total = 0;
        for (var i = 0; i < pa.Length; i++) total += Math.Abs(pa[i] - pb[i]);
        return (double)total / pa.Length;
    }
}
