using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using Scriblucent.Animations;

namespace Scriblucent.Controls;

/// <summary>The mark of what is chosen or has the keyboard, standing beside its face in a template: it follows the
/// face, also as it is pressed in (or, without one, its own place and corners), and takes no part in the layout.</summary>
public sealed class AccentRim : FrameworkElement
{
    public static readonly DependencyProperty SurfaceProperty = DependencyProperty.Register(nameof(Surface), typeof(FrameworkElement), typeof(AccentRim), new PropertyMetadata(null, Changed));
    public static readonly DependencyProperty IsActiveProperty = DependencyProperty.Register(nameof(IsActive), typeof(bool), typeof(AccentRim), new PropertyMetadata(false, Changed));
    public static readonly DependencyProperty BrushProperty = DependencyProperty.Register(nameof(Brush), typeof(Brush), typeof(AccentRim), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    /// <summary>How far the light falls: less where the neighbours stand close.</summary>
    public static readonly DependencyProperty ReachProperty = DependencyProperty.Register(nameof(Reach), typeof(double), typeof(AccentRim), new FrameworkPropertyMetadata(SelectionLight.Reach, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty CornerRadiusProperty = DependencyProperty.Register(nameof(CornerRadius), typeof(CornerRadius), typeof(AccentRim), new FrameworkPropertyMetadata(new CornerRadius(10), FrameworkPropertyMetadataOptions.AffectsRender));
    private static readonly DependencyProperty FrameProperty = DependencyProperty.Register("Frame", typeof(Thickness), typeof(AccentRim), new FrameworkPropertyMetadata(new Thickness(), FrameworkPropertyMetadataOptions.AffectsRender));
    /// <summary>The face's own movement, drawn live: it moves the mark without drawing it again.</summary>
    private static readonly DependencyProperty MovementProperty = DependencyProperty.Register("Movement", typeof(Transform), typeof(AccentRim), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender | FrameworkPropertyMetadataOptions.SubPropertiesDoNotAffectRender));
    public FrameworkElement? Surface { get => (FrameworkElement?)GetValue(SurfaceProperty); set => SetValue(SurfaceProperty, value); }
    public bool IsActive { get => (bool)GetValue(IsActiveProperty); set => SetValue(IsActiveProperty, value); }
    public Brush? Brush { get => (Brush?)GetValue(BrushProperty); set => SetValue(BrushProperty, value); }
    public double Reach { get => (double)GetValue(ReachProperty); set => SetValue(ReachProperty, value); }
    public CornerRadius CornerRadius { get => (CornerRadius)GetValue(CornerRadiusProperty); set => SetValue(CornerRadiusProperty, value); }
    private Border? _face;
    private readonly SurfacePlacement _placement;
    public AccentRim()
    {
        _placement = new(this, () => _face);
        SelectionLight.Prepare(this); Focusable = false; Opacity = 0;
        SetResourceReference(BrushProperty, "AccentRimBrush");
        Loaded += (_, _) => { BindFace(); SetCurrentValue(OpacityProperty, IsActive ? 1d : 0d); };
        Unloaded += (_, _) => SurfaceMotion.Stop(this);
    }
    private static void Changed(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var rim = (AccentRim)d;
        if (e.Property == SurfaceProperty) { if (rim.IsLoaded) rim.BindFace(); return; }
        if (!rim.IsLoaded) { rim.Opacity = rim.IsActive ? 1 : 0; return; }
        // Give keyboard focus an immediate readable foothold, then let the light arrive.
        if (rim.IsActive && rim.Opacity < .35) rim.SetCurrentValue(OpacityProperty, .35d);
        SurfaceMotion.Animate(rim, rim.IsActive ? 1 : 0, rim.IsActive ? 160 : 130, UiMotion.OutSine, false);
    }
    private void BindFace()
    {
        if (Surface is Control control) control.ApplyTemplate();
        _face = Surface as Border ?? (Surface is null ? null : SurfacePaint.FindBorder(Surface));
        if (_face is null) return;
        SetBinding(CornerRadiusProperty, new Binding(nameof(Border.CornerRadius)) { Source = _face });
        SetBinding(FrameProperty, new Binding(nameof(Border.BorderThickness)) { Source = _face });
        SetBinding(MovementProperty, new Binding(nameof(RenderTransform)) { Source = _face });
        InvalidateVisual();
    }
    protected override Size MeasureOverride(Size availableSize) => new();
    protected override Size ArrangeOverride(Size finalSize) { _placement.Arm(); return base.ArrangeOverride(finalSize); }
    protected override void OnRender(DrawingContext drawing)
    {
        var radius = CornerRadius;
        var frame = _face is null ? (Thickness)GetValue(FrameProperty) : SurfaceContour.EffectiveFrame(_face);
        var bounds = _face?.RenderSize ?? RenderSize;
        drawing.PushTransform(_placement.Transform);
        var moves = _face is not null && GetValue(MovementProperty) is Transform;
        if (moves)
        {
            var origin = _face!.RenderTransformOrigin; var (x, y) = (origin.X * bounds.Width, origin.Y * bounds.Height);
            drawing.PushTransform(new TranslateTransform(x, y)); drawing.PushTransform((Transform)GetValue(MovementProperty)); drawing.PushTransform(new TranslateTransform(-x, -y));
        }
        SelectionLight.Draw(drawing, this, bounds, radius, frame, Brush, Reach);
        if (moves) { drawing.Pop(); drawing.Pop(); drawing.Pop(); }
        drawing.Pop();
    }
    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    { base.OnDpiChanged(oldDpi, newDpi); InvalidateVisual(); }
}
