using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Scriblucent.Rendering;

namespace Scriblucent.Controls;

/// <summary>Small background-matched veils over the edges a list ends at with nothing covering it; never masks the scrolling content tree.</summary>
public sealed class ScrollEdgeFade : FrameworkElement
{
    public static readonly DependencyProperty ViewerProperty = DependencyProperty.Register(nameof(Viewer), typeof(ScrollViewer),
        typeof(ScrollEdgeFade), new PropertyMetadata(null, ViewerChanged));
    public ScrollViewer? Viewer { get => (ScrollViewer?)GetValue(ViewerProperty); set => SetValue(ViewerProperty, value); }
    /// <summary>The way the list scrolls. One that scrolls down goes under the pinned part at its top, so only its foot is veiled.</summary>
    public Orientation Orientation { get; set; } = Orientation.Horizontal;
    private bool Down => Orientation == Orientation.Vertical;
    private static readonly DependencyProperty BackdropProperty = DependencyProperty.Register("Backdrop", typeof(Brush),
        typeof(ScrollEdgeFade), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    private static readonly DependencyProperty MaterialProperty = DependencyProperty.Register("Material", typeof(SurfaceMaterialKind),
        typeof(ScrollEdgeFade), new FrameworkPropertyMetadata(SurfaceMaterialKind.None, FrameworkPropertyMetadataOptions.AffectsRender));
    private static readonly Brush LeftMask = CreateMask(new(0, 0), new(1, 0)), RightMask = CreateMask(new(1, 0), new(0, 0)),
        BottomMask = CreateMask(new(0, 1), new(0, 0));
    private readonly WorkspaceGradientTexture.Fill _workspace = new();
    private FrameworkElement? _surface;
    private ScrollViewer? _observed;
    private Point _origin;
    private Size _surfaceSize;
    private ImageSource? _start, _end;
    private double FullFade => Math.Min(12, Math.Max(0, (Down ? ActualHeight : ActualWidth) / 3));
    private void Repaint() { _start = _end = null; InvalidateVisual(); }
    internal double StartFade { get; private set; }
    internal double EndFade { get; private set; }

    public ScrollEdgeFade()
    {
        IsHitTestVisible = false;
        SetResourceReference(SurfaceMaterial.DarkProperty, "SurfaceMaterialIsDark");
        Loaded += (_, _) => Attach(); Unloaded += (_, _) => Detach();
        SizeChanged += (_, e) => { UpdateEdges(); if (!Down || e.HeightChanged) Repaint(); };
    }
    private static void ViewerChanged(DependencyObject target, DependencyPropertyChangedEventArgs e)
    { if (target is ScrollEdgeFade fade && fade.IsLoaded) fade.Attach(); }
    private void Attach()
    {
        Detach(); _observed = Viewer;
        if (_observed is null) return;
        _observed.ScrollChanged += Scrolled; _observed.LayoutUpdated += LayoutChanged;
        SmoothScrollCompositor.ObserveOffset(_observed, UpdateEdges);
        for (var parent = VisualTreeHelper.GetParent(this); parent is not null; parent = VisualTreeHelper.GetParent(parent))
        {
            var brush = parent switch { Border border => border.Background, Panel panel => panel.Background, Control control => control.Background, _ => null };
            if (brush is null or SolidColorBrush { Color.A: 0 } || parent is not FrameworkElement surface) continue;
            _surface = surface;
            SetBinding(BackdropProperty, new Binding("Background") { Source = surface });
            SetBinding(MaterialProperty, new Binding { Source = surface, Path = new PropertyPath(SurfaceMaterial.KindProperty) });
            break;
        }
        UpdateEdges(); Repaint();
    }
    private void Detach()
    {
        if (_observed is not null)
        {
            _observed.ScrollChanged -= Scrolled; _observed.LayoutUpdated -= LayoutChanged;
            SmoothScrollCompositor.UnobserveOffset(_observed, UpdateEdges);
        }
        _observed = null; _surface = null;
        BindingOperations.ClearBinding(this, BackdropProperty); BindingOperations.ClearBinding(this, MaterialProperty);
    }
    private void Scrolled(object sender, ScrollChangedEventArgs e)
    { if (ReferenceEquals(e.OriginalSource, _observed)) UpdateEdges(); }
    private void UpdateEdges()
    {
        var limit = FullFade;
        var offset = _observed is null ? 0 : SmoothScrollCompositor.GetVisualOffset(_observed, Orientation);
        // A row resting where a card begins has none cut off, so nothing to veil.
        if (_observed is not null && !Down && Behaviors.SmoothScrollBehavior.GetStep(_observed) is > 0 and var step)
            limit = Math.Min(limit, Math.Max(0, Math.Abs(offset - Math.Round(offset / step) * step) - 1));
        var start = _observed is null || Down ? 0 : Math.Min(limit, Math.Max(0, offset));
        var end = _observed is null ? 0 : Math.Min(limit, Math.Max(0, (Down ? _observed.ScrollableHeight : _observed.ScrollableWidth) - offset));
        if (start == StartFade && end == EndFade) return;
        StartFade = start; EndFade = end; InvalidateVisual();
    }
    private void LayoutChanged(object? sender, EventArgs e)
    {
        if (_surface is null || StartFade + EndFade == 0) return;
        var origin = TranslatePoint(new Point(), _surface);
        if (origin.Y == _origin.Y && _surface.RenderSize.Height == _surfaceSize.Height && (Down || origin == _origin && _surface.RenderSize == _surfaceSize)) return;
        _origin = origin; _surfaceSize = _surface.RenderSize; Repaint();
    }
    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    { base.OnDpiChanged(oldDpi, newDpi); Repaint(); }
    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.Property == SurfaceMaterial.DarkProperty || e.Property == BackdropProperty || e.Property == MaterialProperty) Repaint();
    }
    protected override void OnRender(DrawingContext drawing)
    {
        if (_surface is null || ActualWidth <= 0 || ActualHeight <= 0 || StartFade + EndFade == 0) return;
        var background = (Brush?)GetValue(BackdropProperty);
        if (background is null) return;
        var kind = (SurfaceMaterialKind)GetValue(MaterialProperty);
        var material = SurfaceMaterial.Paint(background, kind, SurfaceMaterial.IsDark(this), SurfaceMaterial.GetForeground(_surface));
        var fill = material is null ? background : kind == SurfaceMaterialKind.Workspace
            ? _workspace.Get(material.Colors, _surface.ActualHeight, VisualTreeHelper.GetDpi(_surface)) : material.Fill;
        var backdrop = new DrawingGroup();
        using (var context = backdrop.Open()) context.DrawRectangle(fill, null, new Rect(_surface.RenderSize));
        if (backdrop.CanFreeze) backdrop.Freeze();
        _origin = TranslatePoint(new Point(), _surface); _surfaceSize = _surface.RenderSize;
        // The workspace repeats the same few columns sideways: across a wide list one tile of them is enough,
        // and the list can change its width without painting it again.
        var deep = FullFade; var tile = Math.Min(ActualWidth, WorkspaceGradientTexture.Width / VisualTreeHelper.GetDpi(this).DpiScaleX);
        // Cover fractional-pixel content clipping too. The extra two DIPs stay
        // inside the viewport's existing six-DIP padding and match its background.
        if (Down)
        {
            _end ??= Veil(new Rect(0, ActualHeight - deep, tile, deep), BottomMask); var height = EndFade + 2;
            var brush = new ImageBrush(_end) { TileMode = TileMode.Tile, Stretch = Stretch.Fill, ViewportUnits = BrushMappingMode.Absolute, Viewport = new Rect(0, ActualHeight - EndFade, tile, height) };
            brush.Freeze(); drawing.DrawRectangle(brush, null, new Rect(0, ActualHeight - EndFade, ActualWidth, height));
        }
        else
        {
            if (StartFade > 0) drawing.DrawImage(_start ??= Veil(new Rect(0, 0, deep, ActualHeight), LeftMask), new Rect(-2, 0, StartFade + 2, ActualHeight));
            if (EndFade > 0) drawing.DrawImage(_end ??= Veil(new Rect(ActualWidth - deep, 0, deep, ActualHeight), RightMask), new Rect(ActualWidth - EndFade, 0, EndFade + 2, ActualHeight));
        }

        // Painted once and kept: blended anew under every step of a scroll, it made more of them late.
        ImageSource Veil(Rect bounds, Brush mask)
        {
            var dpi = VisualTreeHelper.GetDpi(this); var visual = new DrawingVisual();
            using (var context = visual.RenderOpen())
            {
                context.PushTransform(new TranslateTransform(-bounds.X, -bounds.Y));
                context.PushOpacityMask(mask);
                context.DrawRectangle(new DrawingBrush(backdrop)
                {
                    ViewboxUnits = BrushMappingMode.Absolute, Stretch = Stretch.Fill,
                    Viewbox = new Rect(_origin.X + bounds.X, _origin.Y + bounds.Y, bounds.Width, bounds.Height)
                }, null, bounds);
            }
            var picture = new RenderTargetBitmap(Math.Max(1, (int)Math.Ceiling(bounds.Width * dpi.DpiScaleX)), Math.Max(1, (int)Math.Ceiling(bounds.Height * dpi.DpiScaleY)),
                dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
            picture.Render(visual); picture.Freeze(); return picture;
        }
    }
    private static Brush CreateMask(Point edge, Point inward)
    {
        var brush = new LinearGradientBrush { StartPoint = edge, EndPoint = inward };
        brush.GradientStops.Add(new(Colors.Black, 0));
        // Whole over the edge's own pixel and the two outside it, or a trace of the hard cut stays.
        brush.GradientStops.Add(new(Colors.Black, .2));
        brush.GradientStops.Add(new(Color.FromArgb(213, 0, 0, 0), .4));
        brush.GradientStops.Add(new(Color.FromArgb(55, 0, 0, 0), .75));
        brush.GradientStops.Add(new(Colors.Transparent, 1));
        brush.Freeze(); return brush;
    }
}
