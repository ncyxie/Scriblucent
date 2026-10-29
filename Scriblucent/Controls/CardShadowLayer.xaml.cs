using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using Scriblucent.Animations;

namespace Scriblucent.Controls;

public partial class CardShadowLayer : UserControl
{
    // Purely visual: keep the slice images out of the UI Automation tree.
    protected override System.Windows.Automation.Peers.AutomationPeer OnCreateAutomationPeer() => new DecorativeAutomationPeer(this);

    private static readonly DependencyProperty FaceOpacityProperty = DependencyProperty.Register(
        "FaceOpacity", typeof(double), typeof(CardShadowLayer), new PropertyMetadata(1d, FaceOpacityChanged));

    private static void FaceOpacityChanged(DependencyObject target, DependencyPropertyChangedEventArgs args) =>
        ((CardShadowLayer)target).UpdateTiles();

    /// <summary>
    /// Shadow strength: <see cref="CardShadowAsset.RestStrength"/> for a resting hoverable card, 1 on
    /// hover. Use this rather than <see cref="UIElement.Opacity"/>, which renders the whole layer
    /// through an intermediate surface on every frame the card is redrawn (scrolling, reflow).
    /// </summary>
    public static readonly DependencyProperty StrengthProperty = DependencyProperty.Register(
        nameof(Strength), typeof(double), typeof(CardShadowLayer), new PropertyMetadata(1d, (target, _) => ((CardShadowLayer)target).UpdateTiles()));
    public double Strength
    {
        get => (double)GetValue(StrengthProperty);
        set => SetValue(StrengthProperty, value);
    }

    /// <summary>The dependency property that drives an elevation plate's strength.</summary>
    internal static DependencyProperty StrengthPropertyFor(DependencyObject plate) =>
        plate is CardShadowLayer ? StrengthProperty : OpacityProperty;

    private Image[]? _tiles;
    private ImageSource[]? _fullSources;
    private bool _usesRestSlices;

    private void UpdateTiles()
    {
        _tiles ??= ShadowRoot.Children.OfType<Image>().ToArray();
        _fullSources ??= _tiles.Select(tile => tile.Source).ToArray();
        var opacity = Strength * (double)GetValue(FaceOpacityProperty);
        // Up to the resting strength, the slices baked at that strength draw at Opacity 1 (no
        // surface). Above it (a hover in progress) the full slices fade in from the same pixels.
        var rest = opacity <= CardShadowAsset.RestStrength + 1e-6;
        if (rest != _usesRestSlices)
        {
            _usesRestSlices = rest;
            for (var i = 0; i < _tiles.Length; i++)
                _tiles[i].Source = rest ? CardShadowAsset.RestSliceFor(_fullSources[i]) : _fullSources[i];
        }
        // Fade each nonoverlapping slice; opacity on the entire layer would create a full-card surface.
        var tileOpacity = rest ? opacity / CardShadowAsset.RestStrength : opacity;
        foreach (var tile in _tiles) tile.Opacity = tileOpacity;
    }

    internal bool FollowsFace { get; private set; }
    public CardShadowLayer()
    {
        InitializeComponent();
        Loaded += OnLoaded;
    }

    // Shadow tiles paint outside a sibling face; their fixed corners must not enlarge its layout.
    protected override Size MeasureOverride(Size availableSize)
    {
        if (Content is UIElement child) child.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        return new Size();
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
