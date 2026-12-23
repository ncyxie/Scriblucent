using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Scriblucent.Animations;
using Scriblucent.Controls;

internal static partial class Program
{
    private static void ProbeButtonHoverEdge(bool corners = false)
    {
        var checks = new List<string>();
        foreach (var theme in new[] { "Light", "Dark" })
        {
            LoadNativeControlResources(theme); MotionPolicy.Configure(MotionPreference.Full, false);
            var root = new Grid { Width = corners ? 240 : 160, Height = 100, HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Top, Background = theme == "Light" ? Brushes.White : (Brush)_app.FindResource("WindowBackground") };
            var button = new Button { Width = corners ? 180 : 100, Height = 40, Content = corners ? "Add flashcard" : "Close", FontSize = 14,
                Style = (Style)_app.FindResource("DialogPrimaryButtonStyle") };
            root.Children.Add(button);
            var window = HostSurfaceFixture(root, corners ? 320 : 240, 180);
            try
            {
                Pump(80); window.UpdateLayout();
                var face = (InteractionSurface)button.Template.FindName("ButtonBorder", button);
                face.AnimateState(true, false, false); window.UpdateLayout();
                SaveControlCapture(root, $"{(corners ? "hover-corners" : "hover-edge")}-{theme}");
                checks.Add($"{theme}: production {button.Width} x 40 DIP {button.Content} button, settled hover, 100/125/150/200% captures.");
            }
            finally { window.Close(); Pump(40); }
        }
        Require(!RenderTransitionClock.IsAnyRunning, "Hover edge fixture left motion observers behind.");
        File.WriteAllLines(Path.Combine(_output, "checks.txt"), checks);
        foreach (var check in checks) Console.WriteLine(check);
    }
}
