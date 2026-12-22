using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Scriblucent.Animations;

namespace Scriblucent.Controls;

/// <summary>
/// A card's baked shadow, drawn around its sibling face by one element. It never takes part in the
/// face's layout. Cards of one size share one picture made from the eight slices: the renderer
/// draws a shadow as one image on every frame a page moves, where eight images cost a page of cards
/// a whole frame now and then. A size of one card alone (a recent note's width follows its title)
/// and a size not yet settled (a card or window being resized) draw the slices.
/// </summary>
public sealed class CardShadowLayer : FrameworkElement
{
    // Purely visual: kept out of the UI Automation tree.
    protected override System.Windows.Automation.Peers.AutomationPeer OnCreateAutomationPeer() => new DecorativeAutomationPeer(this);

    private static readonly DependencyProperty FaceOpacityProperty = DependencyProperty.Register(
        "FaceOpacity", typeof(double), typeof(CardShadowLayer), new FrameworkPropertyMetadata(1d, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>
    /// Shadow strength: <see cref="CardShadowAsset.RestStrength"/> for a resting hoverable card, 1 on
    /// hover. Use this rather than <see cref="UIElement.Opacity"/>, which renders the whole layer
    /// through an intermediate surface on every frame the card is redrawn (scrolling, reflow).
    /// </summary>
    public static readonly DependencyProperty StrengthProperty = DependencyProperty.Register(
        nameof(Strength), typeof(double), typeof(CardShadowLayer), new FrameworkPropertyMetadata(1d, FrameworkPropertyMetadataOptions.AffectsRender));
    public double Strength
    {
        get => (double)GetValue(StrengthProperty);
        set => SetValue(StrengthProperty, value);
    }

    /// <summary>The dependency property that drives an elevation plate's strength.</summary>
    internal static DependencyProperty StrengthPropertyFor(DependencyObject plate) =>
        plate is CardShadowLayer ? StrengthProperty : OpacityProperty;

    internal bool FollowsFace { get; private set; }

    private readonly record struct PictureKey(double Width, double Height, bool Rest, double ScaleX, double ScaleY);
    private readonly record struct Picture(BitmapSource Image, long Drawn);
    // A few sizes at a time (note cards share one); when full, the one drawn longest ago makes
    // room, so going between pages keeps theirs. One store per thread: a page printed on a thread
    // of its own keeps its pictures there.
    private const int PictureLimit = 8;
    [ThreadStatic] private static Dictionary<PictureKey, Picture>? _pictures;
    [ThreadStatic] private static long _draws;
    [ThreadStatic] private static Dictionary<PictureKey, List<WeakReference<CardShadowLayer>>>? _waiting;
    [ThreadStatic] private static DispatcherTimer? _settle;
    private static Dictionary<PictureKey, Picture> Pictures => _pictures ??= [];
    private static Dictionary<PictureKey, List<WeakReference<CardShadowLayer>>> Waiting => _waiting ??= [];

    static CardShadowLayer()
    {
        IsHitTestVisibleProperty.OverrideMetadata(typeof(CardShadowLayer), new UIPropertyMetadata(false));
        MarginProperty.OverrideMetadata(typeof(CardShadowLayer), new FrameworkPropertyMetadata(new Thickness(-17)));
    }
    public CardShadowLayer()
    {
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.Fant);
        Loaded += OnLoaded;
    }

    protected override void OnRender(DrawingContext drawing)
    {
        // Up to the resting strength, the slices baked at that strength draw as they are. Above it
        // (a hover in progress) the full ones fade in from the same pixels.
        var strength = Math.Clamp(Strength * (double)GetValue(FaceOpacityProperty), 0, 1);
        if (strength <= 0 || RenderSize.Width <= 0 || RenderSize.Height <= 0) return;
        var rest = strength <= CardShadowAsset.RestStrength + 1e-6;
        var opacity = rest ? strength / CardShadowAsset.RestStrength : strength;
        var dpi = VisualTreeHelper.GetDpi(this);
        var key = new PictureKey(RenderSize.Width, RenderSize.Height, rest, dpi.DpiScaleX, dpi.DpiScaleY);
        if (Pictures.TryGetValue(key, out var picture))
        {
            Pictures[key] = picture with { Drawn = ++_draws };
            Fade(drawing, opacity, () => drawing.DrawImage(picture.Image, new Rect(RenderSize)));
        }
        else
        {
            DrawSlices(drawing, RenderSize, rest, opacity);
            WaitForPicture(key);
        }
    }

    // Each image fades by itself: an opacity around several would render the whole shadow
    // through an intermediate surface on every frame it is redrawn.
    private static void Fade(DrawingContext drawing, double opacity, Action draw)
    {
        if (opacity < 1) drawing.PushOpacity(opacity);
        draw();
        if (opacity < 1) drawing.Pop();
    }

    private static void DrawSlices(DrawingContext drawing, Size size, bool rest, double opacity = 1)
    {
        const double corner = CardShadowAsset.CornerTileSize;
        double right = Math.Max(corner, size.Width - corner), bottom = Math.Max(corner, size.Height - corner);
        void Slice(int index, double x, double y, double width, double height)
        {
            if (width > 0 && height > 0) Fade(drawing, opacity, () => drawing.DrawImage(CardShadowAsset.Slice(index, rest), new Rect(x, y, width, height)));
        }
        Slice(0, 0, 0, corner, corner); Slice(1, right, 0, corner, corner);
        Slice(2, 0, bottom, corner, corner); Slice(3, right, bottom, corner, corner);
        Slice(4, corner, 0, right - corner, corner); Slice(5, corner, bottom, right - corner, corner);
        Slice(6, 0, corner, corner, bottom - corner); Slice(7, right, corner, corner, bottom - corner);
    }

    // The picture is made once its size has gone unchanged for a moment, so a resize makes none per frame.
    private void WaitForPicture(PictureKey key)
    {
        if (!Waiting.TryGetValue(key, out var layers)) Waiting[key] = layers = [];
        if (!layers.Exists(waiting => waiting.TryGetTarget(out var layer) && layer == this)) layers.Add(new(this));
        _settle ??= new DispatcherTimer(TimeSpan.FromMilliseconds(200), DispatcherPriority.Background, (_, _) => MakeWaitingPictures(), Dispatcher);
        _settle.Stop();
        _settle.Start();
    }

    /// <summary>Makes the pictures still waiting now, for a page that is settled but not yet shown:
    /// waiting out the moment would make them in its first motion.</summary>
    internal static void MakeWaitingPictures()
    {
        _settle?.Stop();
        foreach (var (key, layers) in Waiting)
        {
            if (layers.Count(waiting => waiting.TryGetTarget(out _)) < 2) continue;
            if (Pictures.Count >= PictureLimit) Pictures.Remove(Pictures.MinBy(stored => stored.Value.Drawn).Key);
            Pictures[key] = new(MakePicture(key), ++_draws);
        }
        // Only those whose picture is there are drawn again; the rest keep what they drew.
        foreach (var (key, layers) in Waiting)
            if (Pictures.ContainsKey(key))
                foreach (var waiting in layers)
                    if (waiting.TryGetTarget(out var layer)) layer.InvalidateVisual();
        Waiting.Clear();
    }

    private static BitmapSource MakePicture(PictureKey key)
    {
        var size = new Size(key.Width, key.Height);
        var visual = new DrawingVisual();
        RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.Fant);
        using (var drawing = visual.RenderOpen()) DrawSlices(drawing, size, key.Rest);
        var picture = new RenderTargetBitmap((int)Math.Round(size.Width * key.ScaleX), (int)Math.Round(size.Height * key.ScaleY),
            96 * key.ScaleX, 96 * key.ScaleY, PixelFormats.Pbgra32);
        picture.Render(visual);
        picture.Freeze();
        return picture;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        Loaded -= OnLoaded;
        if (Parent is Panel panel && panel.Children.OfType<Border>().FirstOrDefault() is { } face)
        {
            // The symmetric fringe keeps the center equal to the face's center, including entry scale.
            SetBinding(RenderTransformProperty, new Binding(nameof(RenderTransform)) { Source = face });
            SetBinding(RenderTransformOriginProperty, new Binding(nameof(RenderTransformOrigin)) { Source = face });
            SetBinding(FaceOpacityProperty, new Binding(nameof(Opacity)) { Source = face });
            FollowsFace = true;
        }
    }
}
