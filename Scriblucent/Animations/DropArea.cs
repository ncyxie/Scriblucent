using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Scriblucent.Controls;
using Scriblucent.Rendering;

namespace Scriblucent.Animations;

/// <summary>The area that takes what is carried when it is let go there: a group, a card, a topic of a map.
/// It is lit as the buttons are: a pale plate that glows from its edges, with a fine edge of its own colour.
/// One at a time is. An exact place between others is <see cref="DropLine"/>'s to show.</summary>
internal static class DropArea
{
    private static readonly ConditionalWeakTable<FrameworkElement, Light> Lights = new();
    [ThreadStatic] private static FrameworkElement? _lit;

    internal static bool IsLit(FrameworkElement area) => ReferenceEquals(_lit, area);

    /// <summary>Lights the area and puts out the one lit before; null, only that.</summary>
    internal static void Show(FrameworkElement? area)
    {
        if (ReferenceEquals(_lit, area)) return;
        if (area is not null && !Lights.TryGetValue(area, out _))
        {
            var made = new Light(area) { Opacity = 0 };
            // Under what lies on the area, over its own face.
            if (!made.Attach(area, -1)) return;
            Lights.Add(area, made);
            // Only what is loaded fades: without this the first light on an area would jump in.
            made.Loaded += (_, _) => { if (IsLit(area)) Appear(made); };
        }
        if (_lit is { } before)
        {
            before.Unloaded -= Gone;
            if (Lights.TryGetValue(before, out var fading)) SurfaceMotion.Animate(fading, 0, 140, UiMotion.OutSine, false);
        }
        _lit = area;
        if (area is null || !Lights.TryGetValue(area, out var light)) return;
        area.Unloaded += Gone;
        light.InvalidateVisual();
        if (light.IsLoaded) Appear(light);
    }

    private static void Appear(Light light) => SurfaceMotion.Animate(light, 1, 160, UiMotion.OutSine, false);

    /// <summary>Puts the area out if it is the one lit.</summary>
    internal static void Leave(FrameworkElement area) { if (IsLit(area)) Show(null); }

    private static void Gone(object sender, RoutedEventArgs e)
    {
        var area = (FrameworkElement)sender;
        Leave(area);
        if (Lights.TryGetValue(area, out var light)) { SurfaceMotion.Stop(light); light.Opacity = 0; }
    }

    private sealed class Light : SurfacePaint
    {
        private const double Depth = 16;
        // A card is carried over the light on every frame, and an area may hold a thousand cards: the glow is made once,
        // no larger than its corners need, and drawn from its nine parts.
        private readonly record struct Look(Size Size, CornerRadius Radius, Thickness Frame, Color Colour, bool Dark, double Scale);
        [ThreadStatic] private static Dictionary<Look, BitmapSource>? _pictures;

        private readonly FrameworkElement _area;
        public Light(FrameworkElement area)
        {
            _area = area;
            // Their edges meet on whole pixels, or a seam would show between them.
            RenderOptions.SetEdgeMode(this, EdgeMode.Aliased);
            RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.Linear);
        }

        protected override void DrawSurface(DrawingContext drawing)
        {
            var (size, radius, frame) = FaceShape;
            if (size.Width < 1 || size.Height < 1) return;
            var scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
            var corner = Math.Ceiling((Math.Max(Math.Max(radius.TopLeft, radius.TopRight), Math.Max(radius.BottomLeft, radius.BottomRight)) + Depth) * scale) / scale;
            // A side too short for two corners is made as long as it is, and nothing of it is stretched.
            double Made(double side) => Math.Min(side, 2 * corner + 4 / scale);
            // On a ground too near the blue (a topic someone made blue or red) the light is white.
            var (colour, dark) = ((Color)FindResource("AccentRimBodyColor"), SurfaceMaterial.IsDark(this));
            if (_area is Border { Background: SolidColorBrush { Color: { A: 255 } ground } } && SurfaceMaterialPalette.Contrast(ground, colour) < 1.6) (colour, dark) = (Colors.White, true);
            var look = new Look(new Size(Made(size.Width), Made(size.Height)), radius, frame, colour, dark, scale);
            _pictures ??= [];
            if (!_pictures.TryGetValue(look, out var picture))
            {
                if (_pictures.Count >= 16) _pictures.Clear();
                _pictures[look] = picture = Make(look);
            }
            Span<(double From, double To, int At, int Length)> across = stackalloc[] { default((double, double, int, int)), default, default }, down = stackalloc[] { default((double, double, int, int)), default, default };
            Split(size.Width, look.Size.Width, picture.PixelWidth, across); Split(size.Height, look.Size.Height, picture.PixelHeight, down);
            foreach (var x in across)
                foreach (var y in down)
                    if (x.Length > 0 && y.Length > 0 && x.To > x.From && y.To > y.From)
                        drawing.DrawImage(new CroppedBitmap(picture, new Int32Rect(x.At, y.At, x.Length, y.Length)), new Rect(new Point(x.From, y.From), new Point(x.To, y.To)));

            void Split(double side, double made, int pixels, Span<(double, double, int, int)> parts)
            {
                if (made >= side) { parts[0] = (0, side, 0, pixels); return; }
                var end = (int)Math.Round(corner * scale);
                parts[0] = (0, corner, 0, end);
                parts[1] = (corner, side - corner, end + 1, 1);
                parts[2] = (side - corner, side, pixels - end, end);
            }
        }

        private static BitmapSource Make(Look look)
        {
            Brush Ink(double strength) { var brush = new SolidColorBrush(Color.FromArgb((byte)Math.Round(strength * 255), look.Colour.R, look.Colour.G, look.Colour.B)); brush.Freeze(); return brush; }
            var (plate, glow, edge) = look.Dark ? (.13, .42, .72) : (.07, .32, .58);
            var step = 1 / look.Scale; var depth = Math.Min(Depth, Math.Min(look.Size.Width, look.Size.Height) / 3);
            var visual = new DrawingVisual();
            using (var drawing = visual.RenderOpen())
            {
                drawing.DrawGeometry(Ink(plate), null, SurfaceContour.Create(look.Size, look.Radius, look.Frame));
                for (var at = step; at < depth; at += step)
                    drawing.DrawGeometry(Ink(glow * Math.Pow(1 - at / depth, 2.2)), null, SurfaceContour.Ring(look.Size, look.Radius, look.Frame, at, step));
                drawing.DrawGeometry(Ink(edge), null, SurfaceContour.Ring(look.Size, look.Radius, look.Frame, 0, step));
            }
            var picture = new RenderTargetBitmap(Math.Max(1, (int)Math.Round(look.Size.Width * look.Scale)), Math.Max(1, (int)Math.Round(look.Size.Height * look.Scale)),
                96 * look.Scale, 96 * look.Scale, PixelFormats.Pbgra32);
            picture.Render(visual); picture.Freeze(); return picture;
        }
    }
}
