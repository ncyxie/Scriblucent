using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;

namespace Scriblucent.Controls;

/// <summary>The rows of a long list whose rows differ in height. The panel alone guesses from how many rows fitted
/// last time which ones it no longer needs: scrolling up, it threw one out and made it again with every picture.
/// As rows always stand ready on both sides, the list can glide as a picture (SmoothScrollCompositor).</summary>
public sealed class SteadyStackPanel : VirtualizingStackPanel
{
    // How far the list has gone since its rows were last put in their places.
    private double _moved;

    // WPF readies one row ahead, however low: a glide between two layouts went past it, and showed nothing there.
    // This is more than a glide's 200 pixels. Held by the type, as an ItemsControl hands its own values to its panel.
    static SteadyStackPanel()
    {
        var ahead = new VirtualizationCacheLength(300);
        CacheLengthProperty.OverrideMetadata(typeof(SteadyStackPanel), new FrameworkPropertyMetadata(ahead, null, (_, _) => ahead));
        CacheLengthUnitProperty.OverrideMetadata(typeof(SteadyStackPanel),
            new FrameworkPropertyMetadata(VirtualizationCacheLengthUnit.Pixel, null, (_, _) => VirtualizationCacheLengthUnit.Pixel));
    }

    protected override void OnViewportOffsetChanged(Vector oldViewportOffset, Vector newViewportOffset)
    {
        _moved += newViewportOffset.Y - oldViewportOffset.Y;
        base.OnViewportOffsetChanged(oldViewportOffset, newViewportOffset);
    }

    protected override Size MeasureOverride(Size constraint)
    {
        var size = base.MeasureOverride(constraint);
        // Every row is placed as wide as the widest one, and a row kept ready out of sight still asks for the width
        // the list had when it was last looked at: in a list grown narrower it pushed them all past the edge.
        foreach (UIElement row in InternalChildren)
            if (row.DesiredSize.Width > constraint.Width) row.Measure(new Size(constraint.Width, double.PositiveInfinity));
        return size;
    }

    protected override Size ArrangeOverride(Size arrangeSize)
    {
        _moved = 0;
        return base.ArrangeOverride(arrangeSize);
    }

    protected override void OnCleanUpVirtualizedItem(CleanUpVirtualizedItemEventArgs e)
    {
        // The first row of a page holds its figures and charts: made again on the way back up, it held the list for 60-90 ms.
        if (ItemsControl.GetItemsOwner(this) is { Items.Count: > 0 } list && ReferenceEquals(e.Value, list.Items[0])) e.Cancel = true;
        var row = LayoutInformation.GetLayoutSlot((FrameworkElement)e.UIElement);
        // It keeps rows ready a screen above and a screen below.
        if (row.Top - _moved < 2 * ViewportHeight && row.Bottom - _moved > -ViewportHeight) e.Cancel = true;
        base.OnCleanUpVirtualizedItem(e);
    }
}
