using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Scriblucent.Rendering;

namespace Scriblucent.Controls;

/// <summary>
/// Where a list goes under what stands above or below it, it fades into what it lies on: slowly on a whole page, over less
/// in a small menu. Where its sheet itself ends the list just runs off. A veil in the sheet's colour, never a mask on the content.
/// </summary>
public sealed class ScrollEdgeFade : FrameworkElement
{
    public static readonly DependencyProperty ViewerProperty = DependencyProperty.Register(nameof(Viewer), typeof(ScrollViewer),
        typeof(ScrollEdgeFade), new PropertyMetadata(null, ViewerChanged));
    public ScrollViewer? Viewer { get => (ScrollViewer?)GetValue(ViewerProperty); set => SetValue(ViewerProperty, value); }
    /// <summary>The way the list scrolls.</summary>
    public Orientation Orientation { get; set; } = Orientation.Horizontal;
    private bool Down => Orientation == Orientation.Vertical;
    /// <summary>Set on a list by the <see cref="PinnedEdge"/> it goes under: its shadow ends the list there, no veil does.</summary>
    public static readonly DependencyProperty IsTopCoveredProperty = DependencyProperty.RegisterAttached("IsTopCovered", typeof(bool),
        typeof(ScrollEdgeFade), new PropertyMetadata(false));
    public static bool GetIsTopCovered(DependencyObject viewer) => (bool)viewer.GetValue(IsTopCoveredProperty);
    public static void SetIsTopCovered(DependencyObject viewer, bool value) => viewer.SetValue(IsTopCoveredProperty, value);
    private static readonly DependencyProperty BackdropProperty = DependencyProperty.Register("Backdrop", typeof(Brush),
        typeof(ScrollEdgeFade), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    private static readonly DependencyProperty MaterialProperty = DependencyProperty.Register("Material", typeof(SurfaceMaterialKind),
        typeof(ScrollEdgeFade), new FrameworkPropertyMetadata(SurfaceMaterialKind.None, FrameworkPropertyMetadataOptions.AffectsRender));
    private static readonly Brush LeftMask = CreateMask(new(0, 0), new(1, 0)), RightMask = CreateMask(new(1, 0), new(0, 0)),
        TopMask = CreateMask(new(0, 0), new(0, 1)), BottomMask = CreateMask(new(0, 1), new(0, 0));
    private readonly WorkspaceGradientTexture.Fill _workspace = new();
    private FrameworkElement? _surface;
    private ScrollViewer? _observed;
    private FrameworkElement? _content;
    private Point _origin;
    private Size _surfaceSize;
    private ImageSource? _start, _end;
    private double FullFade => Down ? Math.Clamp(ActualHeight / 10, Math.Min(12, ActualHeight / 3), 48) : Math.Min(12, ActualWidth / 3);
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
        // What also scrolls sideways is a canvas, and in a field the veil would lie over the line being written.
        Detach(); _observed = Down && Viewer is { HorizontalScrollBarVisibility: not ScrollBarVisibility.Disabled } or { TemplatedParent: TextBoxBase } ? null : Viewer;
        if (_observed is null) return;
        _observed.ScrollChanged += Scrolled; _observed.LayoutUpdated += LayoutChanged;
        SmoothScrollCompositor.ObserveOffset(_observed, UpdateEdges);
        if (Down && _observed.Template?.FindName("PART_ScrollContentPresenter", _observed) is FrameworkElement content)
        { _content = content; content.RequestBringIntoView += BringPastTheFade; }
        if (Under() is { } surface)
        {
            _surface = surface;
            SetBinding(BackdropProperty, new Binding("Background") { Source = surface });
            SetBinding(MaterialProperty, new Binding { Source = surface, Path = new PropertyPath(SurfaceMaterial.KindProperty) });
        }
        UpdateEdges(); Repaint();
    }
    /// <summary>What the list lies on: the nearest face around it, or a sheet put behind it in the same place.</summary>
    private FrameworkElement? Under()
    {
        static bool Shows(Brush? brush) => brush is not (null or SolidColorBrush { Color.A: 0 });
        DependencyObject at = this;
        while (VisualTreeHelper.GetParent(at) is { } parent)
        {
            if (parent is Panel panel)
                for (var i = panel.Children.IndexOf((UIElement)at) - 1; i >= 0; i--)
                    if (panel.Children[i] is Border { IsVisible: true } sheet && Shows(sheet.Background)
                        // Rows in a card reach past its foot by the last one's hairline.
                        && Rect.Inflate(new Rect(sheet.RenderSize), 2, 2).Contains(new Rect((Point)(PlaceIn(panel) - VisualTreeHelper.GetOffset(sheet)), RenderSize))) return sheet;
            if (parent is FrameworkElement face && Shows(parent switch { Border border => border.Background, Panel area => area.Background, Control control => control.Background, _ => null })) return face;
            at = parent;
        }
        return null;
    }
    private void Detach()
    {
        if (_observed is not null)
        {
            _observed.ScrollChanged -= Scrolled; _observed.LayoutUpdated -= LayoutChanged;
            SmoothScrollCompositor.UnobserveOffset(_observed, UpdateEdges);
        }
        if (_content is not null) _content.RequestBringIntoView -= BringPastTheFade;
        _observed = null; _surface = null; _content = null;
        BindingOperations.ClearBinding(this, BackdropProperty); BindingOperations.ClearBinding(this, MaterialProperty);
    }
    /// <summary>What the arrows or Tab go to stands clear of the veils. Not what is clicked: it would move away under the pointer.</summary>
    private void BringPastTheFade(object sender, RequestBringIntoViewEventArgs e)
    {
        if (_observed is null || InputManager.Current.MostRecentInputDevice is not KeyboardDevice || e.TargetObject is not UIElement part) return;
        var place = part.TransformToVisual(this).TransformBounds(e.TargetRect.IsEmpty ? new Rect(part.RenderSize) : e.TargetRect);
        double above = GetIsTopCovered(this) ? 0 : FullFade, room = ActualHeight - above - (RunsOff() ? 0 : FullFade);
        // What is taller than the clear part is left to the list's own ways, and so is what stands in it already.
        var by = place.Height > room ? 0 : Math.Min(place.Top - above, 0) + Math.Max(place.Bottom - above - room, 0);
        if (by == 0) return;
        e.Handled = true;
        _observed.ScrollToVerticalOffset(SmoothScrollCompositor.GetVisualOffset(_observed, Orientation.Vertical) + by);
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
        var start = _observed is null || Down && GetIsTopCovered(this) ? 0 : Math.Min(limit, Math.Max(0, offset));
        var end = _observed is null || Down && RunsOff() ? 0 : Math.Min(limit, Math.Max(0, (Down ? _observed.ScrollableHeight : _observed.ScrollableWidth) - offset));
        if (start == StartFade && end == EndFade) return;
        StartFade = start; EndFade = end; InvalidateVisual();
    }
    /// <summary>By the layout: a page still sliding in is where it will stand.</summary>
    private Vector PlaceIn(DependencyObject ancestor)
    {
        var place = new Vector();
        for (DependencyObject at = this; at is Visual part && at != ancestor; at = VisualTreeHelper.GetParent(at)) place += VisualTreeHelper.GetOffset(part);
        return place;
    }
    /// <summary>Whether the list reaches the foot of its sheet; not of a card, which ends in the middle of one.</summary>
    private bool RunsOff()
    {
        if (_surface is null || _surface.TemplatedParent is RowCard || VisualTreeHelper.GetParent(_surface) is not { } around) return false;
        return PlaceIn(around).Y + ActualHeight >= VisualTreeHelper.GetOffset(_surface).Y + _surface.ActualHeight - 2;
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
        if (e.Property == IsTopCoveredProperty) UpdateEdges();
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
            // Rows fill their card to its line: the veil keeps inside that, in whole pixels as it is drawn, and inside the round corners.
            var card = _surface as Border is { TemplatedParent: RowCard } held ? held : null;
            if (card is not null)
            {
                var scale = VisualTreeHelper.GetDpi(this).DpiScaleY; var line = Math.Max(1, Math.Round(scale)) / scale; var round = card.CornerRadius.TopLeft - line;
                drawing.PushClip(new RectangleGeometry(new Rect(line - _origin.X, line - _origin.Y, card.ActualWidth - 2 * line, card.ActualHeight - 2 * line), round, round));
            }
            if (StartFade > 0) Band(_start ??= Veil(new Rect(0, 0, tile, deep), TopMask), -2, StartFade + 2);
            if (EndFade > 0) Band(_end ??= Veil(new Rect(0, ActualHeight - deep, tile, deep), BottomMask), ActualHeight - EndFade, EndFade + 2);
            if (card is not null) drawing.Pop();
        }
        else
        {
            if (StartFade > 0) drawing.DrawImage(_start ??= Veil(new Rect(0, 0, deep, ActualHeight), LeftMask), new Rect(-2, 0, StartFade + 2, ActualHeight));
            if (EndFade > 0) drawing.DrawImage(_end ??= Veil(new Rect(ActualWidth - deep, 0, deep, ActualHeight), RightMask), new Rect(ActualWidth - EndFade, 0, EndFade + 2, ActualHeight));
        }

        void Band(ImageSource veil, double top, double height)
        {
            var brush = new ImageBrush(veil) { TileMode = TileMode.Tile, Stretch = Stretch.Fill, ViewportUnits = BrushMappingMode.Absolute, Viewport = new Rect(0, top, tile, height) };
            brush.Freeze(); drawing.DrawRectangle(brush, null, new Rect(0, top, ActualWidth, height));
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
        brush.GradientStops.Add(new(Colors.Black, .12));
        brush.GradientStops.Add(new(Color.FromArgb(204, 0, 0, 0), .35));
        brush.GradientStops.Add(new(Color.FromArgb(107, 0, 0, 0), .6));
        brush.GradientStops.Add(new(Color.FromArgb(33, 0, 0, 0), .82));
        brush.GradientStops.Add(new(Colors.Transparent, 1));
        brush.Freeze(); return brush;
    }
}
