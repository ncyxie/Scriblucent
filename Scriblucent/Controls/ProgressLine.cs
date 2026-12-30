using System.Windows;
using System.Windows.Media;

namespace Scriblucent.Controls;

/// <summary>How far something has come, as a thin line. It is drawn at its real length, so both ends
/// are round from the first step on, and it keeps its share when the window changes its width.</summary>
public sealed class ProgressLine : FrameworkElement
{
    private static DependencyProperty Drawn<T>(string name, T value) => DependencyProperty.Register(name, typeof(T), typeof(ProgressLine), new FrameworkPropertyMetadata(value, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty BackgroundProperty = Drawn<Brush?>(nameof(Background), null);
    public static readonly DependencyProperty FillProperty = Drawn<Brush?>(nameof(Fill), null);
    public static readonly DependencyProperty ValueProperty = Drawn(nameof(Value), 0d);

    public Brush? Background { get => (Brush?)GetValue(BackgroundProperty); set => SetValue(BackgroundProperty, value); }
    public Brush? Fill { get => (Brush?)GetValue(FillProperty); set => SetValue(FillProperty, value); }
    /// <summary>From 0 to 1.</summary>
    public double Value { get => (double)GetValue(ValueProperty); set => SetValue(ValueProperty, value); }

    public ProgressLine() => SetResourceReference(SurfaceMaterial.DarkProperty, "SurfaceMaterialIsDark");

    protected override void OnRender(DrawingContext drawing)
    {
        double height = ActualHeight, round = height / 2;
        drawing.DrawRoundedRectangle(Background, null, new Rect(RenderSize), round, round);
        if (Value <= 0 || ActualWidth <= height) return;
        var fill = SurfaceMaterial.Paint(Fill, SurfaceMaterialKind.Data, SurfaceMaterial.IsDark(this))?.Fill ?? Fill;
        drawing.DrawRoundedRectangle(fill, null, new Rect(0, 0, Math.Max(height, ActualWidth * Value), height), round, round);
    }
}
