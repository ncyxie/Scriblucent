using System.Windows;
using System.Windows.Media;

namespace Scriblucent.Controls;

/// <summary>How well a set of cards is known, as one bar: well known, learning, and not studied yet,
/// each as wide as its share.</summary>
public sealed class StudyLevelBar : FrameworkElement
{
    private const double Gap = 2, Inner = 3, Least = 3;

    public static readonly DependencyProperty WellKnownProperty = Drawn<int>(nameof(WellKnown));
    public int WellKnown { get => (int)GetValue(WellKnownProperty); set => SetValue(WellKnownProperty, value); }
    public static readonly DependencyProperty LearningProperty = Drawn<int>(nameof(Learning));
    public int Learning { get => (int)GetValue(LearningProperty); set => SetValue(LearningProperty, value); }
    public static readonly DependencyProperty NotStudiedProperty = Drawn<int>(nameof(NotStudied));
    public int NotStudied { get => (int)GetValue(NotStudiedProperty); set => SetValue(NotStudiedProperty, value); }

    public static readonly DependencyProperty WellKnownBrushProperty = Drawn<Brush>(nameof(WellKnownBrush));
    public Brush? WellKnownBrush { get => (Brush?)GetValue(WellKnownBrushProperty); set => SetValue(WellKnownBrushProperty, value); }
    public static readonly DependencyProperty LearningBrushProperty = Drawn<Brush>(nameof(LearningBrush));
    public Brush? LearningBrush { get => (Brush?)GetValue(LearningBrushProperty); set => SetValue(LearningBrushProperty, value); }
    public static readonly DependencyProperty NotStudiedBrushProperty = Drawn<Brush>(nameof(NotStudiedBrush));
    public Brush? NotStudiedBrush { get => (Brush?)GetValue(NotStudiedBrushProperty); set => SetValue(NotStudiedBrushProperty, value); }

    private static DependencyProperty Drawn<T>(string name) => DependencyProperty.Register(name, typeof(T), typeof(StudyLevelBar),
        new FrameworkPropertyMetadata(default(T), FrameworkPropertyMetadataOptions.AffectsRender));

    public StudyLevelBar()
    {
        SetResourceReference(WellKnownBrushProperty, "StudyWellKnown");
        SetResourceReference(LearningBrushProperty, "StudyLearning");
        SetResourceReference(NotStudiedBrushProperty, "StudyNotStudied");
    }

    protected override void OnRender(DrawingContext dc)
    {
        var parts = new (int Count, Brush? Brush)[] { (WellKnown, WellKnownBrush), (Learning, LearningBrush), (NotStudied, NotStudiedBrush) }.Where(part => part.Count > 0).ToArray();
        var room = ActualWidth - Gap * (parts.Length - 1);
        if (parts.Length == 0 || room <= Least * parts.Length) return;
        // The smallest share is still seen; what that takes comes off the others.
        double total = parts.Sum(part => part.Count), spread = room - Least * parts.Length, x = 0, end = ActualHeight / 2;
        for (var i = 0; i < parts.Length; i++)
        {
            var width = Least + spread * parts[i].Count / total;
            double left = i == 0 ? end : Inner, right = i == parts.Length - 1 ? end : Inner;
            var shape = new StreamGeometry();
            using (var draw = shape.Open())
            {
                var (h, r) = (ActualHeight, x + width);
                left = Math.Min(left, width / 2); right = Math.Min(right, width / 2);
                draw.BeginFigure(new Point(x + left, 0), true, true);
                draw.LineTo(new Point(r - right, 0), false, false);
                draw.ArcTo(new Point(r, right), new Size(right, right), 0, false, SweepDirection.Clockwise, false, false);
                draw.LineTo(new Point(r, h - right), false, false);
                draw.ArcTo(new Point(r - right, h), new Size(right, right), 0, false, SweepDirection.Clockwise, false, false);
                draw.LineTo(new Point(x + left, h), false, false);
                draw.ArcTo(new Point(x, h - left), new Size(left, left), 0, false, SweepDirection.Clockwise, false, false);
                draw.LineTo(new Point(x, left), false, false);
                draw.ArcTo(new Point(x + left, 0), new Size(left, left), 0, false, SweepDirection.Clockwise, false, false);
            }
            shape.Freeze();
            dc.DrawGeometry(parts[i].Brush, null, shape);
            x += width + Gap;
        }
    }
}
