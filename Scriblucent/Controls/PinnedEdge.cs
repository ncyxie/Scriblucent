using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Scriblucent.Animations;

namespace Scriblucent.Controls;

/// <summary>
/// The lower edge of what stays in place above a list: the shadow and outline of a card's foot, its sides
/// fading out upwards. There is none until something has gone under it. It lies along the bottom of its
/// place and draws around it, without a size of its own.
/// </summary>
public sealed class PinnedEdge : FrameworkElement
{
    private const double Corner = CardShadowAsset.CornerTileSize, Fringe = 17, Rise = 44, Radius = 14, WholeAfter = 12;

    public static readonly DependencyProperty ListProperty = DependencyProperty.Register(nameof(List), typeof(ScrollViewer), typeof(PinnedEdge),
        new PropertyMetadata(null, (edge, e) => ((PinnedEdge)edge).Watch((ScrollViewer?)e.OldValue, (ScrollViewer?)e.NewValue)));
    /// <summary>The list that goes under it.</summary>
    public ScrollViewer? List { get => (ScrollViewer?)GetValue(ListProperty); set => SetValue(ListProperty, value); }

    private static readonly DependencyProperty OutlineProperty = DependencyProperty.Register("Outline", typeof(Brush), typeof(PinnedEdge),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    /// <summary>What goes under its right corner, when that is not the sheet the bar itself lies on.</summary>
    public static readonly DependencyProperty UnderRightProperty = DependencyProperty.Register("UnderRight", typeof(Brush), typeof(PinnedEdge),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    private static readonly Lazy<ImageSource> LeftEnd = new(() => End(6, 2)), RightEnd = new(() => End(7, 3));

    /// <summary>How much of it shows, 0 to 1.</summary>
    internal double Shown { get; private set; }

    public PinnedEdge()
    {
        IsHitTestVisible = false; Height = 0; VerticalAlignment = VerticalAlignment.Bottom;
        SetResourceReference(OutlineProperty, "NoteCardBorder");
        IsVisibleChanged += (_, _) => { if (List is { } list) ScrollEdgeFade.SetIsTopCovered(list, IsVisible); };
    }

    private void Watch(ScrollViewer? before, ScrollViewer? now)
    {
        if (before is not null) { SmoothScrollCompositor.UnobserveOffset(before, Follow); before.ScrollChanged -= OnScrolled; ScrollEdgeFade.SetIsTopCovered(before, false); }
        if (now is not null) { SmoothScrollCompositor.ObserveOffset(now, Follow); now.ScrollChanged += OnScrolled; ScrollEdgeFade.SetIsTopCovered(now, IsVisible); }
        Follow();
    }

    private void OnScrolled(object sender, ScrollChangedEventArgs e) { if (ReferenceEquals(e.OriginalSource, List)) Follow(); }

    private void Follow()
    {
        var shown = List is null ? 0 : Math.Clamp(SmoothScrollCompositor.GetVisualOffset(List, Orientation.Vertical) / WholeAfter, 0, 1);
        if (shown == Shown) return;
        Shown = shown; InvalidateVisual();
    }

    protected override void OnRender(DrawingContext drawing)
    {
        if (Shown <= 0 || ActualWidth <= 2 * Corner) return;
        if (GetValue(UnderRightProperty) is SolidColorBrush { Color: var under })
        {
            var notch = new StreamGeometry();
            using (var draw = notch.Open())
            {
                draw.BeginFigure(new Point(ActualWidth, -Radius), true, true);
                draw.LineTo(new Point(ActualWidth, 0), false, false);
                draw.LineTo(new Point(ActualWidth - Radius, 0), false, false);
                draw.ArcTo(new Point(ActualWidth, -Radius), new Size(Radius, Radius), 0, false, SweepDirection.Counterclockwise, false, false);
            }
            notch.Freeze();
            var fill = new SolidColorBrush(under) { Opacity = Shown }; fill.Freeze();
            drawing.DrawGeometry(fill, null, notch);
        }
        double right = ActualWidth + Fringe - Corner, top = Fringe - Corner - Rise;
        CardShadowLayer.Draw(drawing, LeftEnd.Value, Shown, new Rect(-Fringe, top, Corner, Rise + Corner));
        CardShadowLayer.Draw(drawing, RightEnd.Value, Shown, new Rect(right, top, Corner, Rise + Corner));
        CardShadowLayer.Draw(drawing, CardShadowAsset.Slice(5, rest: true), Shown, new Rect(Corner - Fringe, Fringe - Corner, right - Corner + Fringe, Corner));

        if (GetValue(OutlineProperty) is not SolidColorBrush { Color: { A: > 0 } color }) return;
        var scale = VisualTreeHelper.GetDpi(this).DpiScaleX; var line = Math.Max(1, Math.Floor(scale)) / scale; var half = line / 2;
        var fade = new LinearGradientBrush(Color.FromArgb(0, color.R, color.G, color.B), color, new Point(0, top), new Point(0, top + Rise))
            { MappingMode = BrushMappingMode.Absolute, Opacity = Shown };
        var pen = new Pen(fade, line); pen.Freeze();
        var path = new StreamGeometry();
        using (var draw = path.Open())
        {
            draw.BeginFigure(new Point(half, top), false, false);
            draw.LineTo(new Point(half, -Radius), true, false);
            draw.ArcTo(new Point(Radius, -half), new Size(Radius - half, Radius - half), 0, false, SweepDirection.Counterclockwise, true, false);
            draw.LineTo(new Point(ActualWidth - Radius, -half), true, false);
            draw.ArcTo(new Point(ActualWidth - half, -Radius), new Size(Radius - half, Radius - half), 0, false, SweepDirection.Counterclockwise, true, false);
            draw.LineTo(new Point(ActualWidth - half, top), true, false);
        }
        path.Freeze();
        drawing.PushGuidelineSet(new GuidelineSet([0, line, ActualWidth - line, ActualWidth], [-line, 0]));
        drawing.DrawGeometry(null, pen, path);
        drawing.Pop();
    }

    // One end of the shadow, its side fading out upwards: painted once, a mask of its own on every picture costs a layer.
    private static ImageSource End(int side, int corner)
    {
        const double scale = 2;
        var fade = new LinearGradientBrush(Colors.Transparent, Colors.Black, new Point(0, 0), new Point(0, Rise)) { MappingMode = BrushMappingMode.Absolute };
        var visual = new DrawingVisual();
        using (var draw = visual.RenderOpen())
        {
            draw.PushOpacityMask(fade);
            draw.DrawImage(CardShadowAsset.Slice(side, rest: true), new Rect(0, 0, Corner, Rise));
            draw.DrawImage(CardShadowAsset.Slice(corner, rest: true), new Rect(0, Rise, Corner, Corner));
        }
        var picture = new RenderTargetBitmap((int)(Corner * scale), (int)((Rise + Corner) * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        picture.Render(visual); picture.Freeze(); return picture;
    }
}
