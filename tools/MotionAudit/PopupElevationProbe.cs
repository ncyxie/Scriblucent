using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;
using Scriblucent.Controls;

internal static partial class Program
{
    /// <summary>Baked popup nine-slices must read like the live Elevation.Popup blur they replaced.</summary>
    private static void ProbePopupElevation()
    {
        var report = new List<string>();
        foreach (var theme in new[] { "Light", "Dark" })
        {
            LoadNativeControlResources(theme);
            foreach (var (kind, radius) in new[] { (BakedElevationLayer.ElevationKind.Popup, 10d), (BakedElevationLayer.ElevationKind.PopupCard, 14d) })
            {
                FrameworkElement Plate(bool live)
                {
                    var face = new Border
                    {
                        Width = 220, Height = 140, CornerRadius = new CornerRadius(radius), BorderThickness = new Thickness(1),
                        Background = (Brush)Application.Current.FindResource("CardBackground"),
                        BorderBrush = (Brush)Application.Current.FindResource("PopupBorder")
                    };
                    var grid = new Grid { Width = 220, Height = 140 };
                    if (live)
                        grid.Children.Add(new Border
                        {
                            CornerRadius = face.CornerRadius, Background = face.Background,
                            Effect = (Effect)Application.Current.FindResource("Elevation.Popup")
                        });
                    else grid.Children.Add(new BakedElevationLayer { Kind = kind });
                    grid.Children.Add(face);
                    return new Border { Padding = new Thickness(32), Child = grid };
                }

                var live = Plate(true); var baked = Plate(false);
                var row = new StackPanel
                {
                    Orientation = Orientation.Horizontal,
                    Background = (Brush)Application.Current.FindResource("WindowBackground"),
                    Children = { live, baked }
                };
                var window = new Window { SizeToContent = SizeToContent.WidthAndHeight, Content = row, ShowInTaskbar = false };
                try
                {
                    window.Show(); Pump(80);
                    // RenderTargetBitmap keeps a child's offset, so capture the row and compare its halves.
                    var both = Snapshot(row, 1);
                    var half = (int)live.ActualWidth;
                    var a = new CroppedBitmap(both, new Int32Rect(0, 0, half, both.PixelHeight));
                    var b = new CroppedBitmap(both, new Int32Rect(half, 0, half, both.PixelHeight));
                    var difference = MeanDifference(a, b);
                    report.Add($"{theme}/{kind}: mean channel difference live vs baked = {difference:F2}");
                    var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(Snapshot(row, 2)));
                    using (var file = File.Create(Path.Combine(_output, $"popup-elevation-{theme}-{kind}.png"))) encoder.Save(file);
                    Require(difference < 3, $"Baked {kind} shadow drifted from the live Elevation.Popup look ({theme}: {difference:F2}).");
                }
                finally { window.Close(); Pump(20); }
            }
        }
        foreach (var line in report) Console.WriteLine(line);
    }
}
