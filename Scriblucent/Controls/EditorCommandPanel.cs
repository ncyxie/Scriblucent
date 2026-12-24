using System.Windows;
using System.Windows.Controls;

namespace Scriblucent.Controls;

/// <summary>A row of commands: on one line, or on more when it is given less room than it needs.
/// A divider only stands between two commands: one that would open a line is left out.</summary>
public sealed class EditorCommandPanel : Panel
{
    /// <summary>The words beside its icons are left out (<see cref="IconLabel"/>).</summary>
    public bool IsCompact { set => EditorChromeContext.SetIsCompact(this, value); }

    protected override Size MeasureOverride(Size available)
    {
        double x = 0, y = 0, height = 0, width = 0;
        foreach (UIElement child in InternalChildren)
        {
            child.Measure(new Size(double.PositiveInfinity, available.Height));
            var size = child.DesiredSize;
            if (x > 0 && x + size.Width > available.Width + .5) { width = Math.Max(width, x); x = 0; y += height; height = 0; }
            x += x > 0 ? size.Width : size.Width - DividerRoom(child); height = Math.Max(height, size.Height);
        }
        return new Size(Math.Max(width, x), y + height);
    }
    protected override Size ArrangeOverride(Size available)
    {
        double x = 0, y = 0, height = 0;
        var row = new List<(UIElement Child, double X, Size Size)>();
        void ArrangeRow()
        {
            foreach (var item in row)
                item.Child.Arrange(new Rect(item.X, y + (height - item.Size.Height) / 2, item.Size.Width, item.Size.Height));
            row.Clear(); y += height; x = 0; height = 0;
        }
        foreach (UIElement child in InternalChildren)
        {
            var size = child.DesiredSize;
            if (x > 0 && x + size.Width > available.Width + .5) ArrangeRow();
            if (OpeningDivider(child) is { } divider) divider.Opacity = x > 0 ? 1 : 0;
            if (x <= 0) x = -DividerRoom(child);
            row.Add((child, x, size));
            x += size.Width; height = Math.Max(height, size.Height);
        }
        ArrangeRow();
        return available;
    }

    /// <summary>The line a command, or a group of them, begins with.</summary>
    private static UIElement? OpeningDivider(UIElement child) => child switch
    {
        Border { Width: 1 } => child,
        StackPanel { Children: [Border { Width: 1 } divider, ..] } => divider,
        _ => null
    };

    private static double DividerRoom(UIElement child) =>
        child.DesiredSize.Width > 0 && OpeningDivider(child) is { } divider ? divider.DesiredSize.Width : 0;
}
