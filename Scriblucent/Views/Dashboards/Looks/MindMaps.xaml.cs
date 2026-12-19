using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Scriblucent.Animations;

namespace Scriblucent.Views.Dashboards.Looks;

/// <summary>A mind map card's preview opens beside the pointer, and follows it over the card.</summary>
public partial class MindMaps : ResourceDictionary
{
    private const double HoverPreviewCursorGap = 12;
    private const double HoverPreviewShadowPadLeft = 28;
    private const double HoverPreviewShadowPadTop = 28;
    private const double HoverPreviewMoveThreshold = 2;

    private Point? _lastHoverPreviewMousePosition;

    private void HoverPreview_Opened(object? sender, EventArgs e)
    {
        if (sender is not Popup { PlacementTarget: FrameworkElement target, Child: FrameworkElement child } popup)
            return;

        MoveHoverPreview(popup, target);

        if (TryGetHoverPreviewShadowPlate(child) is Border shadowPlate)
            UiMotion.BeginMotionPrep(shadowPlate, suppressEffect: false);

        UiMotion.AttachPopupOpenAnimation(popup);
    }

    private void HoverPreview_Closed(object? sender, EventArgs e)
    {
        _lastHoverPreviewMousePosition = null;

        if (sender is Popup { Child: FrameworkElement child })
        {
            if (TryGetHoverPreviewShadowPlate(child) is Border shadowPlate)
                UiMotion.EndMotionPrep(shadowPlate);

            UiMotion.PreparePopupOpenVisual(child);
        }
    }

    private void ContentPreview_MouseMove(object sender, MouseEventArgs e)
    {
        if (sender is not FrameworkElement border
            || FindHoverPreviewPopup(border) is not { IsOpen: true } popup)
            return;

        var position = e.GetPosition(border);
        if (_lastHoverPreviewMousePosition is { } last
            && Math.Abs(position.X - last.X) < HoverPreviewMoveThreshold
            && Math.Abs(position.Y - last.Y) < HoverPreviewMoveThreshold)
            return;

        _lastHoverPreviewMousePosition = position;
        MoveHoverPreview(popup, border, position);
    }

    private static void MoveHoverPreview(
        Popup popup,
        FrameworkElement anchor,
        Point? positionOnAnchor = null)
    {
        var position = positionOnAnchor ?? Mouse.GetPosition(anchor);
        var offsetX = position.X + HoverPreviewCursorGap - HoverPreviewShadowPadLeft;
        var offsetY = position.Y + HoverPreviewCursorGap - HoverPreviewShadowPadTop;

        if (popup.Child is FrameworkElement root)
            ClampHoverPreviewToWorkArea(anchor, root, ref offsetX, ref offsetY);

        popup.Placement = PlacementMode.Relative;
        popup.PlacementTarget = anchor;
        popup.HorizontalOffset = offsetX;
        popup.VerticalOffset = offsetY;
    }

    private static void ClampHoverPreviewToWorkArea(
        FrameworkElement anchor,
        FrameworkElement popupRoot,
        ref double offsetX,
        ref double offsetY)
    {
        popupRoot.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var popupSize = popupRoot.DesiredSize;
        if (popupSize.Width <= 0 || popupSize.Height <= 0)
            return;

        var workArea = SystemParameters.WorkArea;
        var screen = anchor.PointToScreen(new Point(offsetX, offsetY));

        var x = screen.X;
        var y = screen.Y;

        if (x + popupSize.Width > workArea.Right)
            x = workArea.Right - popupSize.Width;
        if (y + popupSize.Height > workArea.Bottom)
            y = workArea.Bottom - popupSize.Height;
        if (x < workArea.Left)
            x = workArea.Left;
        if (y < workArea.Top)
            y = workArea.Top;

        var local = anchor.PointFromScreen(new Point(x, y));
        offsetX = local.X;
        offsetY = local.Y;
    }

    private static Popup? FindHoverPreviewPopup(FrameworkElement previewBorder)
    {
        var current = LogicalTreeHelper.GetParent(previewBorder) as DependencyObject
                      ?? VisualTreeHelper.GetParent(previewBorder);
        while (current is not null)
        {
            if (current is Grid grid)
            {
                for (var i = 0; i < grid.Children.Count; i++)
                {
                    if (grid.Children[i] is Popup popup)
                        return popup;
                }
            }

            current = LogicalTreeHelper.GetParent(current) ?? VisualTreeHelper.GetParent(current);
        }

        return null;
    }

    private static Border? TryGetHoverPreviewShadowPlate(DependencyObject? popupChild)
    {
        if (popupChild is not Border
            || VisualTreeHelper.GetChild(popupChild, 0) is not Grid grid
            || grid.Children.Count == 0
            || grid.Children[0] is not Border shadowPlate)
            return null;

        return shadowPlate;
    }
}
