using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Media.Imaging;

namespace Scriblucent.Animations;

/// <summary>
/// One shared, pre-rendered soft-shadow texture (baked once, frozen) reused as a nine-slice
/// across every card. The blur runs only while baking; card rendering draws the frozen
/// slices without a live effect. The shadow strength is baked into the texture alpha, so
/// resting tiles draw at full opacity without an intermediate surface each. The bake
/// combines centered contact with a downward cast to keep tops readable on light shells.
/// </summary>
internal static class CardShadowAsset
{
    public const double CornerTileSize = 36;

    private const double ShapeCornerRadius = 14;
    private const double BlurRadius = 14;
    private const double EdgeStripThickness = 6;
    private const double SwatchSize = CornerTileSize * 2 + 32;
    private const double RenderScale = 2.0;
    /// <summary>Shadow strength, baked into the texture rather than applied as tile opacity.</summary>
    private const double FullOpacity = .58;
    /// <summary>Resting strength of a hoverable card's shadow, relative to its hover strength.</summary>
    public const double RestStrength = .72;

    private static readonly Lazy<BitmapSource> Swatch = new(() => Bake(FullOpacity));
    private static readonly Lazy<BitmapSource> RestSwatch = new(() => Bake(FullOpacity * RestStrength));

    private const double Far = SwatchSize - CornerTileSize;
    private static readonly Rect[] SliceRects =
    [
        new(0, 0, CornerTileSize, CornerTileSize), new(Far, 0, CornerTileSize, CornerTileSize),
        new(0, Far, CornerTileSize, CornerTileSize), new(Far, Far, CornerTileSize, CornerTileSize),
        new(CornerTileSize, 0, EdgeStripThickness, CornerTileSize), new(CornerTileSize, Far, EdgeStripThickness, CornerTileSize),
        new(0, CornerTileSize, CornerTileSize, EdgeStripThickness), new(Far, CornerTileSize, CornerTileSize, EdgeStripThickness),
    ];
    private static readonly ImageSource[] FullSlices = SliceRects.Select(rect => CreateSlice(Swatch, rect)).ToArray();
    private static readonly Lazy<Dictionary<ImageSource, ImageSource>> RestSlices = new(() =>
        FullSlices.Select((full, i) => (full, rest: CreateSlice(RestSwatch, SliceRects[i]))).ToDictionary(x => x.full, x => x.rest));

    public static ImageSource TopLeft => FullSlices[0];
    public static ImageSource TopRight => FullSlices[1];
    public static ImageSource BottomLeft => FullSlices[2];
    public static ImageSource BottomRight => FullSlices[3];
    public static ImageSource TopEdge => FullSlices[4];
    public static ImageSource BottomEdge => FullSlices[5];
    public static ImageSource LeftEdge => FullSlices[6];
    public static ImageSource RightEdge => FullSlices[7];

    /// <summary>
    /// The same slice baked at <see cref="RestStrength"/>: drawn at Opacity 1 it matches the full
    /// slice at that opacity, so resting cards need no per-tile opacity surface.
    /// </summary>
    public static ImageSource RestSliceFor(ImageSource full) => RestSlices.Value.TryGetValue(full, out var rest) ? rest : full;

    private static ImageSource CreateSlice(Lazy<BitmapSource> swatch, Rect slice)
    {
        var (x, y, width, height) = (slice.X, slice.Y, slice.Width, slice.Height);
        var bitmap = swatch.Value;
        var pixelsPerDip = bitmap.PixelWidth / SwatchSize;
        var rect = new Int32Rect(
            (int)Math.Round(x * pixelsPerDip),
            (int)Math.Round(y * pixelsPerDip),
            Math.Max(1, (int)Math.Round(width * pixelsPerDip)),
            Math.Max(1, (int)Math.Round(height * pixelsPerDip)));

        var cropped = new CroppedBitmap(bitmap, rect);
        cropped.Freeze();
        return cropped;
    }

    private static BitmapSource Bake(double strength)
    {
        var visual = new DrawingVisual
        {
            Effect = new BlurEffect { Radius = BlurRadius, KernelType = KernelType.Gaussian }
        };

        using (var dc = visual.RenderOpen())
        {
            // Ambient (centered) + key (offset down) in one blur pass: top contact stays
            // readable on white section shells while the underside reads as a cast.
            const double castOffsetY = 3;
            var inset = BlurRadius + 3;
            var size = SwatchSize - inset * 2;
            var ambient = new Rect(inset, inset, size, size);
            var key = new Rect(inset, inset + castOffsetY, size, size);
            dc.DrawRoundedRectangle(
                new SolidColorBrush(Color.FromArgb(70, 0, 0, 0)),
                null,
                ambient,
                ShapeCornerRadius,
                ShapeCornerRadius);
            dc.DrawRoundedRectangle(
                new SolidColorBrush(Color.FromArgb(100, 0, 0, 0)),
                null,
                key,
                ShapeCornerRadius,
                ShapeCornerRadius);
        }

        var pixelSize = (int)Math.Round(SwatchSize * RenderScale);
        var dpi = 96.0 * RenderScale;
        var rtb = new RenderTargetBitmap(pixelSize, pixelSize, dpi, dpi, PixelFormats.Pbgra32);
        rtb.Render(visual);
        rtb.Freeze();

        // The face can fade independently during group arrival. Keep its rounded interior
        // transparent in the shared texture, rather than relying on an opaque face to cover it.
        var faceInset = BlurRadius + 3;
        var bounds = new Rect(0, 0, SwatchSize, SwatchSize);
        var face = new Rect(faceInset, faceInset, SwatchSize - faceInset * 2, SwatchSize - faceInset * 2);
        var outsideFace = new CombinedGeometry(GeometryCombineMode.Exclude,
            new RectangleGeometry(bounds), new RectangleGeometry(face, ShapeCornerRadius, ShapeCornerRadius));
        outsideFace.Freeze();
        var cutout = new DrawingVisual();
        using (var dc = cutout.RenderOpen())
        {
            dc.PushClip(outsideFace);
            dc.PushOpacity(strength);
            dc.DrawImage(rtb, bounds);
            dc.Pop();
            dc.Pop();
        }
        var shadowOnly = new RenderTargetBitmap(pixelSize, pixelSize, dpi, dpi, PixelFormats.Pbgra32);
        shadowOnly.Render(cutout);
        shadowOnly.Freeze();
        return shadowOnly;
    }
}
