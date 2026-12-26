using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using Scriblucent.Animations;

namespace Scriblucent.Controls;

/// <summary>Where the next card or question will stand while AI is still making them.</summary>
internal sealed class ComingCard : Grid
{
    private readonly StackPanel _lines = new() { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };

    public ComingCard()
    {
        IsHitTestVisible = false;
        var edge = new Rectangle { RadiusX = 14, RadiusY = 14, StrokeThickness = 1.5, StrokeDashArray = [4, 3], SnapsToDevicePixels = false };
        edge.SetResourceReference(Shape.StrokeProperty, "ScrollBarThumbBackground");
        Children.Add(edge);
        foreach (var width in new[] { 190d, 114 })
        {
            var line = new Border { Width = width, Height = 10, CornerRadius = new CornerRadius(5), Margin = new Thickness(0, 5, 0, 5) };
            line.SetResourceReference(Border.BackgroundProperty, "ProgressTrackBackground");
            _lines.Children.Add(line);
        }
        Children.Add(_lines);
        Loaded += (_, _) => Breath.Start(_lines);
        Unloaded += (_, _) => Breath.Stop(_lines);
    }
}

/// <summary>Something AI works on breathes slowly. So slow a change needs few pictures a second.</summary>
internal static class Breath
{
    internal static void Start(UIElement element)
    {
        if (!MotionPolicy.Enabled) { Stop(element); return; }
        var breath = new DoubleAnimation(1, .4, TimeSpan.FromMilliseconds(800)) { AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever, EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut } };
        Timeline.SetDesiredFrameRate(breath, 20);
        element.BeginAnimation(UIElement.OpacityProperty, breath);
    }

    internal static void Stop(UIElement element) => element.BeginAnimation(UIElement.OpacityProperty, null);
}
