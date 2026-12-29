using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Scriblucent.Animations;

/// <summary>How the app marks the one thing that is chosen, has the keyboard or takes a drop: a fine edge of the
/// accent with its light falling outwards, so that the thing itself keeps its colours. Everything that marks
/// something draws it with this; what takes a drop is filled as well.</summary>
internal static class SelectionLight
{
    /// <summary>How far the light falls, and where the neighbours stand close (rows, answers).</summary>
    internal const double Reach = 7, NearReach = 4;
    // Many cards are chosen at once and stay so while the page moves: the light is made once and drawn as one
    // picture. A large face (a group of a thousand cards) is drawn from the nine parts of a small one.
    private const double WholePicture = 100_000;
    private readonly record struct Look(Size Size, CornerRadius Radius, Thickness Frame, Color Colour, bool Dark, double Reach, bool Fill, double Scale);
    [ThreadStatic] private static Dictionary<Look, BitmapSource>? _pictures;

    /// <summary>For the element that draws the light, once.</summary>
    internal static void Prepare(UIElement element)
    {
        element.IsHitTestVisible = false;
        // The parts of a picture meet on whole pixels, or a seam would show between them.
        RenderOptions.SetEdgeMode(element, EdgeMode.Aliased);
        RenderOptions.SetBitmapScalingMode(element, BitmapScalingMode.Linear);
    }

    internal static void Draw(DrawingContext drawing, FrameworkElement on, Size size, CornerRadius radius, Thickness frame, Brush? brush, double reach = Reach, bool fill = false)
    {
        if (size.Width < 1 || size.Height < 1 || ColourOf(brush) is not { } colour) return;
        var scale = VisualTreeHelper.GetDpi(on).DpiScaleX;
        double Whole(double length) => Math.Ceiling(length * scale) / scale;
        var pad = Whole(reach);
        var corner = Whole(Math.Max(Math.Max(radius.TopLeft, radius.TopRight), Math.Max(radius.BottomLeft, radius.BottomRight)) + 1);
        var whole = size.Width * size.Height <= WholePicture;
        double Made(double side) => whole ? side : Math.Min(side, 2 * corner + 4 / scale);
        var look = new Look(new Size(Made(size.Width), Made(size.Height)), radius, frame, colour, on.TryFindResource("SurfaceMaterialIsDark") is true, reach, fill, scale);
        _pictures ??= [];
        if (!_pictures.TryGetValue(look, out var picture))
        {
            if (_pictures.Count >= 24) _pictures.Clear();
            _pictures[look] = picture = Make(look, pad);
        }
        Span<(double From, double To, int At, int Length)> across = stackalloc (double, double, int, int)[3], down = stackalloc (double, double, int, int)[3];
        Split(size.Width, look.Size.Width, picture.PixelWidth, across); Split(size.Height, look.Size.Height, picture.PixelHeight, down);
        foreach (var x in across)
            foreach (var y in down)
                if (x.Length > 0 && y.Length > 0 && x.To > x.From && y.To > y.From)
                    drawing.DrawImage(x.Length == picture.PixelWidth && y.Length == picture.PixelHeight ? picture : new CroppedBitmap(picture, new Int32Rect(x.At, y.At, x.Length, y.Length)),
                        new Rect(new Point(x.From, y.From), new Point(x.To, y.To)));

        void Split(double side, double made, int pixels, Span<(double, double, int, int)> parts)
        {
            parts.Clear();
            if (made >= side) { parts[0] = (-pad, pixels / scale - pad, 0, pixels); return; }
            var end = (int)Math.Round((pad + corner) * scale);
            parts[0] = (-pad, corner, 0, end);
            parts[1] = (corner, side - corner, end + 1, 1);
            parts[2] = (side - corner, side + pad, pixels - end, end);
        }
    }

    /// <summary>How strong the light is at a distance from the edge, 0 to 1 of the colour.</summary>
    internal static double StrengthAt(double distance, double reach, bool dark)
        => distance >= reach ? 0 : (dark ? .5 : .38) * Math.Pow(1 - distance / reach, 1.8);
    internal const double EdgeStrength = .95;

    /// <summary>The body of a rim brush, or a plain colour.</summary>
    internal static Color? ColourOf(Brush? brush) => brush switch
    {
        SolidColorBrush solid => solid.Color,
        GradientBrush { GradientStops: { Count: > 0 } stops } => stops[stops.Count / 2].Color,
        _ => null
    };

    private static BitmapSource Make(Look look, double pad)
    {
        Brush Ink(double strength) { var brush = new SolidColorBrush(Color.FromArgb((byte)Math.Round(strength * 255), look.Colour.R, look.Colour.G, look.Colour.B)); brush.Freeze(); return brush; }
        Geometry Around(double by)
        {
            var r = look.Radius;
            return SurfaceContour.Create(new Size(look.Size.Width + 2 * by, look.Size.Height + 2 * by),
                new CornerRadius(r.TopLeft + by, r.TopRight + by, r.BottomRight + by, r.BottomLeft + by), look.Frame);
        }
        var step = 1 / look.Scale;
        var visual = new DrawingVisual();
        using (var drawing = visual.RenderOpen())
        {
            for (var at = 0d; at < look.Reach; at += step)
            {
                var by = at + step / 2;
                drawing.PushTransform(new TranslateTransform(pad - by, pad - by));
                drawing.DrawGeometry(null, new Pen(Ink(StrengthAt(at, look.Reach, look.Dark)), step), Around(by));
                drawing.Pop();
            }
            drawing.PushTransform(new TranslateTransform(pad, pad));
            if (look.Fill) drawing.DrawGeometry(Ink(look.Dark ? .17 : .11), null, Around(0));
            drawing.DrawGeometry(Ink(EdgeStrength), null, SurfaceContour.Ring(look.Size, look.Radius, look.Frame, 0, 1));
            drawing.Pop();
        }
        var picture = new RenderTargetBitmap((int)Math.Ceiling((look.Size.Width + 2 * pad) * look.Scale - .01), (int)Math.Ceiling((look.Size.Height + 2 * pad) * look.Scale - .01),
            96 * look.Scale, 96 * look.Scale, PixelFormats.Pbgra32);
        picture.Render(visual); picture.Freeze(); return picture;
    }
}
