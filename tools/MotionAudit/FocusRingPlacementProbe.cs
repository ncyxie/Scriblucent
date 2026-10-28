using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Scriblucent.Animations;
using Scriblucent.Behaviors;

internal static partial class Program
{
    /// <summary>Captures focus rings on plain, nested, scrolled and transformed fields for pixel comparison.</summary>
    private static void ProbeFocusRingPlacement()
    {
        LoadNativeControlResources("Light");
        MotionPolicy.Configure(MotionPreference.Off, false);
        TextBox Field()
        {
            var box = new TextBox { Width = 180, Text = "Focus ring", Margin = new Thickness(6) };
            FieldFocusRingBehavior.SetIsEnabled(box, true);
            return box;
        }
        var cases = new (string Name, Func<TextBox, FrameworkElement> Host)[]
        {
            ("plain", f => f),
            ("nested", f => new Border { Padding = new Thickness(23, 11, 0, 0), Child = new Grid { Margin = new Thickness(7, 3, 0, 0), Children = { f } } }),
            ("scrolled", f =>
            {
                var stack = new StackPanel();
                for (var i = 0; i < 6; i++) stack.Children.Add(new Border { Height = 40 });
                stack.Children.Add(f);
                var scroll = new ScrollViewer { Height = 120, Content = stack };
                scroll.Loaded += (_, _) => scroll.ScrollToVerticalOffset(150);
                return scroll;
            }),
            ("transformed", f => new Border { RenderTransform = new TranslateTransform(17.5, 9.25), Child = f }),
        };
        foreach (var (name, host) in cases)
        {
            var field = Field();
            var window = new Window
            {
                Width = 320, Height = 220, ShowInTaskbar = false, WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize,
                Content = new Grid { Background = Brushes.White, Children = { host(field) } }
            };
            try
            {
                window.Show(); window.Activate(); Pump(120);
                field.Focus(); System.Windows.Input.Keyboard.Focus(field); Pump(400);
                var image = new RenderTargetBitmap((int)window.ActualWidth, (int)window.ActualHeight, 96, 96, PixelFormats.Pbgra32);
                image.Render(window);
                var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(image));
                using var file = File.Create(Path.Combine(_output, $"focus-ring-{name}.png")); encoder.Save(file);
                Console.WriteLine($"{name}: focused={field.IsKeyboardFocusWithin}");
            }
            finally { window.Close(); Pump(30); }
        }
    }
}
