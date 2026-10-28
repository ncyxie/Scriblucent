using System.Windows;
using Scriblucent.Animations;

namespace Scriblucent.Controls;

public partial class BakedElevationLayer
{
    // Purely visual: keep the slice images out of the UI Automation tree.
    protected override System.Windows.Automation.Peers.AutomationPeer OnCreateAutomationPeer() => new DecorativeAutomationPeer(this);

    public enum ElevationKind
    {
        Button,
        ButtonCard,
        Dialog,
        Paper,
        Popup,
        PopupCard
    }

    public static readonly DependencyProperty KindProperty = DependencyProperty.Register(
        nameof(Kind),
        typeof(ElevationKind),
        typeof(BakedElevationLayer),
        new PropertyMetadata(ElevationKind.Button, (d, _) => ((BakedElevationLayer)d).Apply()));

    public ElevationKind Kind
    {
        get => (ElevationKind)GetValue(KindProperty);
        set => SetValue(KindProperty, value);
    }

    public BakedElevationLayer()
    {
        InitializeComponent();
        Apply();
    }

    /// <summary>
    /// The nine-slice is a shadow painted outside the sibling face. Reporting a size here
    /// made accent buttons and empty-dashboard actions grow to fit the corner tiles.
    /// </summary>
    protected override Size MeasureOverride(Size availableSize)
    {
        if (Content is UIElement child)
            child.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));

        return new Size(0, 0);
    }

    private void Apply()
    {
        var profile = Kind switch
        {
            ElevationKind.Button => BakedElevationAsset.Button,
            ElevationKind.ButtonCard => BakedElevationAsset.ButtonCard,
            ElevationKind.Paper => BakedElevationAsset.Paper,
            ElevationKind.Dialog => BakedElevationAsset.Dialog,
            ElevationKind.Popup => BakedElevationAsset.Popup,
            ElevationKind.PopupCard => BakedElevationAsset.PopupCard,
            _ => BakedElevationAsset.Button
        };

        var tile = profile.CornerTileSize;
        LeftColumn.Width = new GridLength(tile);
        RightColumn.Width = new GridLength(tile);
        TopRow.Height = new GridLength(tile);
        BottomRow.Height = new GridLength(tile);
        Margin = new Thickness(
            -profile.BleedTop,
            -profile.BleedTop,
            -profile.BleedTop,
            -profile.BleedBottom);

        if (ReadLocalValue(OpacityProperty) == DependencyProperty.UnsetValue)
            Opacity = profile.Opacity;

        TopLeft.Source = BakedElevationAsset.Slice(profile, BakedElevationAsset.SlicePart.TopLeft);
        TopEdge.Source = BakedElevationAsset.Slice(profile, BakedElevationAsset.SlicePart.TopEdge);
        TopRight.Source = BakedElevationAsset.Slice(profile, BakedElevationAsset.SlicePart.TopRight);
        LeftEdge.Source = BakedElevationAsset.Slice(profile, BakedElevationAsset.SlicePart.LeftEdge);
        RightEdge.Source = BakedElevationAsset.Slice(profile, BakedElevationAsset.SlicePart.RightEdge);
        BottomLeft.Source = BakedElevationAsset.Slice(profile, BakedElevationAsset.SlicePart.BottomLeft);
        BottomEdge.Source = BakedElevationAsset.Slice(profile, BakedElevationAsset.SlicePart.BottomEdge);
        BottomRight.Source = BakedElevationAsset.Slice(profile, BakedElevationAsset.SlicePart.BottomRight);
    }
}
