using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using Scriblucent.Icons;
using Scriblucent.Localization;

namespace Scriblucent.Controls;

/// <summary>
/// A page's icon picker: a small card of icons with "Default", in the menu's own card, shown
/// beside the row or card it was asked from.
/// </summary>
internal static class PageIconCard
{
    private static Popup? _open;

    /// <param name="left">From the target's left, where the card's face starts.</param>
    /// <param name="top">From the target's bottom (or top, with <paramref name="below"/> off).</param>
    internal static void Show(FrameworkElement target, double left, double top, Action<AppIconKind?> choose, bool below = true)
    {
        if (_open is not null) _open.IsOpen = false;
        var style = (Style)target.FindResource("PageMiniButtonStyle");
        var grid = new WrapPanel { Width = 8 * 32 };
        Popup? card = null;
        void Choose(AppIconKind? kind)
        {
            card!.IsOpen = false;
            choose(kind);
        }
        foreach (var kind in MindMapNodeIconCatalog.PickerKinds)
        {
            var button = new Button { Style = style, Width = 32, Height = 32, Content = new AppIcon { Kind = kind, Width = 16, Height = 16 }, ToolTip = kind.ToString() };
            button.SetResourceReference(Control.ForegroundProperty, "TextColor");
            button.Click += (_, _) => Choose(kind);
            grid.Children.Add(button);
        }
        var reset = new Button { Style = style, Width = double.NaN, Height = 30, HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(0, 4, 0, 0),
            Content = new TextBlock { Text = LocalizationService.GetString("DefaultIcon"), Margin = new Thickness(8, 0, 8, 0) } };
        reset.Click += (_, _) => Choose(null);
        var stack = new StackPanel { Margin = new Thickness(4) };
        stack.Children.Add(grid); stack.Children.Add(reset);
        var surface = new SurfaceMaterialBorder { BorderThickness = new Thickness(1), Child = stack };
        SurfaceMaterial.SetKind(surface, SurfaceMaterialKind.Raised);
        surface.SetResourceReference(Border.BackgroundProperty, "CardBackground");
        surface.SetResourceReference(Border.BorderBrushProperty, "PopupBorder");
        surface.SetResourceReference(Border.CornerRadiusProperty, "Radius.Card");
        var layers = new Grid { UseLayoutRounding = true };
        layers.Children.Add(new BakedElevationLayer { Kind = BakedElevationLayer.ElevationKind.PopupCard });
        layers.Children.Add(surface);
        // The baked shadow's room (32 around the face) is outside where the card is asked to sit.
        card = new Popup
        {
            Child = new Border { Padding = new Thickness(32), Child = layers }, AllowsTransparency = true, StaysOpen = false,
            PlacementTarget = target, Placement = below ? PlacementMode.Bottom : PlacementMode.Relative, HorizontalOffset = left - 32, VerticalOffset = top - 32,
        };
        card.Closed += (_, _) => { if (ReferenceEquals(_open, card)) _open = null; };
        _open = card;
        card.IsOpen = true;
    }
}
