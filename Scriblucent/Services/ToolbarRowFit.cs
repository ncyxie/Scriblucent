using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Scriblucent.Localization;

namespace Scriblucent.Services;

/// <summary>
/// Keeps each row of a toolbar of named groups to one line. When a row's groups do not fit, every
/// row drops its group names together; each control's tool tip still names it. The names return
/// once all rows have room for them again.
/// </summary>
internal sealed class ToolbarRowFit
{
    private readonly Panel[] _rows;

    /// <param name="rows">Each row's panel of groups, which fills the row's width.</param>
    internal ToolbarRowFit(params Panel[] rows)
    {
        _rows = rows;
        foreach (var row in rows)
        {
            row.SizeChanged += (_, _) => Fit();
            foreach (var group in row.Children.OfType<FrameworkElement>()) group.SizeChanged += (_, _) => Fit();
        }
        // A hidden name keeps its group's size, so a language change is followed directly, while
        // the toolbar is on the screen.
        var first = rows[0];
        first.Loaded += (_, _) => { LocalizationService.CultureChanged -= OnCultureChanged; LocalizationService.CultureChanged += OnCultureChanged; };
        first.Unloaded += (_, _) => LocalizationService.CultureChanged -= OnCultureChanged;
    }

    private void OnCultureChanged(object? sender, EventArgs e) => Fit();

    private void Fit()
    {
        var named = _rows.All(Fits);
        foreach (var label in _rows.SelectMany(Labels))
            label.Visibility = named ? Visibility.Visible : Visibility.Collapsed;
    }

    private bool Fits(Panel row)
    {
        if (!row.IsVisible || row.ActualWidth <= 0) return true;
        // The groups as they are, without the names they show, plus every name at its full width:
        // the same answer whether the names are showing or not, so it never flips back and forth.
        var needed = Shown(row).Sum(Width)
            - Labels(row).Where(l => l.Visibility == Visibility.Visible).Sum(Width)
            + Labels(row).Sum(NaturalWidth);
        return needed <= row.ActualWidth;
    }

    private static IEnumerable<Panel> Shown(Panel row)
        => row.Children.OfType<Panel>().Where(g => g.Visibility == Visibility.Visible);

    // A group's name is its own text, not a control's.
    private static IEnumerable<TextBlock> Labels(Panel row) => Shown(row).SelectMany(g => g.Children.OfType<TextBlock>());

    private static double Width(FrameworkElement element) => element.ActualWidth + element.Margin.Left + element.Margin.Right;

    // Asked for on every step of a resize: a name is measured anew only when it reads or looks otherwise.
    private readonly Dictionary<TextBlock, (object Look, double Width)> _natural = new();

    private double NaturalWidth(TextBlock label)
    {
        object look = (label.Text, label.FontFamily, label.FontSize, label.FontWeight, label.FontStyle, label.FontStretch, label.FlowDirection, label.Margin, VisualTreeHelper.GetDpi(label).PixelsPerDip);
        if (_natural.TryGetValue(label, out var known) && known.Look.Equals(look)) return known.Width;
        var text = new FormattedText(label.Text, CultureInfo.CurrentUICulture, label.FlowDirection,
            new Typeface(label.FontFamily, label.FontStyle, label.FontWeight, label.FontStretch), label.FontSize,
            Brushes.Black, VisualTreeHelper.GetDpi(label).PixelsPerDip);
        // Layout rounds each name up to whole pixels.
        var width = Math.Ceiling(text.WidthIncludingTrailingWhitespace) + label.Margin.Left + label.Margin.Right;
        _natural[label] = (look, width);
        return width;
    }
}
