using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using Scriblucent.Animations;

namespace Scriblucent.Controls;

/// <summary>
/// A card's baked shadow, drawn around its sibling face by one element: eight shared slices, no
/// tree of pictures and grid cells per card. It never takes part in the face's layout.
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
        const double corner = CardShadowAsset.CornerTileSize;
        double right = Math.Max(corner, RenderSize.Width - corner), bottom = Math.Max(corner, RenderSize.Height - corner);
        void Slice(int index, double x, double y, double width, double height)
        {
            if (width <= 0 || height <= 0) return;
            // Each slice fades by itself; they do not overlap, and the whole card needs no surface.
            if (opacity < 1) drawing.PushOpacity(opacity);
            drawing.DrawImage(CardShadowAsset.Slice(index, rest), new Rect(x, y, width, height));
            if (opacity < 1) drawing.Pop();
        }
        Slice(0, 0, 0, corner, corner); Slice(1, right, 0, corner, corner);
        Slice(2, 0, bottom, corner, corner); Slice(3, right, bottom, corner, corner);
        Slice(4, corner, 0, right - corner, corner); Slice(5, corner, bottom, right - corner, corner);
        Slice(6, 0, corner, corner, bottom - corner); Slice(7, right, corner, corner, bottom - corner);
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
