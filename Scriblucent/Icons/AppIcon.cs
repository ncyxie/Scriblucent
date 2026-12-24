using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Scriblucent.Icons;

/// <summary>
/// Thin Lucide vector icon for app chrome. Prefer this over emoji / system symbol fonts.
/// Each kind's path data is parsed once into a frozen <see cref="StreamGeometry"/> (see
/// <see cref="LucideGeometryCache"/>) and drawn with WPF vector rendering in OnRender, so
/// icons stay crisp at any DPI, layout size, or ancestor scale (editor zoom) — no bitmaps,
/// no Skia, no pixel snapping required.
/// </summary>
public class AppIcon : Control
{
    public static readonly DependencyProperty KindProperty =
        DependencyProperty.Register(
            nameof(Kind),
            typeof(AppIconKind),
            typeof(AppIcon),
            new FrameworkPropertyMetadata(AppIconKind.None, FrameworkPropertyMetadataOptions.AffectsRender));

    public static readonly DependencyProperty StrokeThicknessProperty =
        DependencyProperty.Register(
            nameof(StrokeThickness),
            typeof(double),
            typeof(AppIcon),
            new FrameworkPropertyMetadata(1.75, FrameworkPropertyMetadataOptions.AffectsRender));

    static AppIcon()
    {
        DefaultStyleKeyProperty.OverrideMetadata(
            typeof(AppIcon),
            new FrameworkPropertyMetadata(typeof(AppIcon)));

        FocusableProperty.OverrideMetadata(
            typeof(AppIcon),
            new FrameworkPropertyMetadata(false));

        WidthProperty.OverrideMetadata(
            typeof(AppIcon),
            new FrameworkPropertyMetadata(16.0));

        HeightProperty.OverrideMetadata(
            typeof(AppIcon),
            new FrameworkPropertyMetadata(16.0));
    }

    public AppIcon()
    {
        HorizontalAlignment = HorizontalAlignment.Center;
        VerticalAlignment = VerticalAlignment.Center;
        IsHitTestVisible = false;
        SnapsToDevicePixels = true;
    }

    public AppIconKind Kind
    {
        get => (AppIconKind)GetValue(KindProperty);
        set => SetValue(KindProperty, value);
    }

    public double StrokeThickness
    {
        get => (double)GetValue(StrokeThicknessProperty);
        set => SetValue(StrokeThicknessProperty, value);
    }

    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.Property == ForegroundProperty)
            InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        base.OnRender(dc);

        DrawGlyph(dc, Kind, new Rect(RenderSize), Foreground);
    }

    /// <summary>What a full icon spans of the outlines' 1000 units: 20 of Lucide's 24, and its line.</summary>
    private const double FullExtent = 22 * 1000 / 24d;

    internal static void DrawGlyph(DrawingContext dc, AppIconKind kind, Rect frame, Brush? foreground)
    {
        var width = frame.Width;
        var height = frame.Height;
        if (width <= 0 || height <= 0)
            return;

        var geometry = LucideGeometryCache.Get(kind);
        if (geometry is null)
            return;

        // One scale for every kind, so that an arrow, a plus and a page are drawn with lines equally thick:
        // the size is that of a full icon, and a small shape stays as small beside it as it was designed.
        var bounds = geometry.Bounds;
        // Small rasters make the 1.75-unit stroke land at ~1.1-1.3px, which anti-aliases into
        // a soft gray smear (thin/thick-looking strokes). Grow the glyph optically below 18 DIPs
        // so the stroke stays >= ~1.4px; the icon's internal padding absorbs the growth.
        var minSize = Math.Min(width, height);
        var opticalGrow = minSize < 18 ? Math.Min(1.15, 18.0 / minSize) : 1.0;
        var scale = minSize / FullExtent * opticalGrow;

        // The Lucide path data is authored Y-up; WPF is Y-down, so mirror the Y axis while
        // scaling, then translate so the scaled bounds center in the control.
        var matrix = new Matrix(
            scale, 0, 0, -scale,
            frame.X + width / 2 - (bounds.Left + bounds.Width / 2) * scale,
            frame.Y + height / 2 + (bounds.Top + bounds.Height / 2) * scale);

        dc.PushTransform(new MatrixTransform(matrix));
        dc.DrawGeometry(foreground, null, geometry);
        dc.Pop();
    }
}

/// <summary>
/// Markup: Content="{icons:Icon Search}" or Content="{icons:Icon Kind=Search, Size=14}"
/// </summary>
public sealed class IconExtension : System.Windows.Markup.MarkupExtension
{
    public IconExtension()
    {
    }

    public IconExtension(AppIconKind kind)
    {
        Kind = kind;
    }

    public AppIconKind Kind { get; set; }

    public double Size { get; set; } = 15;

    public double StrokeThickness { get; set; } = 1.75;

    public Brush? Foreground { get; set; }

    public override object ProvideValue(IServiceProvider serviceProvider)
    {
        var icon = new AppIcon
        {
            Kind = Kind,
            Width = Size,
            Height = Size,
            StrokeThickness = StrokeThickness
        };

        if (Foreground is not null)
            icon.Foreground = Foreground;

        return icon;
    }
}
