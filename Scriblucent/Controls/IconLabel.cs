using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using Scriblucent.Icons;

namespace Scriblucent.Controls;

/// <summary>A button's icon with its word beside it, both in the button's own colour. In a bar that has
/// become narrow only the icon is left, unless the word is what the button is known by.</summary>
public sealed class IconLabel : StackPanel
{
    private readonly AppIcon _icon = new() { Width = 16, Height = 16, Margin = new Thickness(0, 0, 7, 0), VerticalAlignment = VerticalAlignment.Center };

    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(
        nameof(Text), typeof(string), typeof(IconLabel), new PropertyMetadata(string.Empty));

    public string Text { get => (string)GetValue(TextProperty); set => SetValue(TextProperty, value); }
    public AppIconKind Kind { get => _icon.Kind; set => _icon.Kind = value; }

    public bool KeepsWord { get; set; }

    /// <summary>The word is left out where there is no room for all of it.</summary>
    public bool FoldsToFit { get; set; }

    protected override Size MeasureOverride(Size constraint)
    {
        if (!FoldsToFit) return base.MeasureOverride(constraint);
        ShowWord(true);
        var size = base.MeasureOverride(constraint);
        if (size.Width <= constraint.Width) return size;
        ShowWord(false);
        return base.MeasureOverride(constraint);
    }

    private readonly TextBlock _word = new() { VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };

    internal void ShowWord(bool shown)
    {
        if (KeepsWord) return;
        _word.Visibility = shown ? Visibility.Visible : Visibility.Collapsed;
        _icon.Margin = new Thickness(0, 0, shown ? 7 : 0, 0);
    }

    public IconLabel()
    {
        Orientation = Orientation.Horizontal;
        _word.SetBinding(TextBlock.TextProperty, new Binding(nameof(Text)) { Source = this });
        foreach (var (part, property) in new (FrameworkElement, DependencyProperty)[] { (_icon, AppIcon.ForegroundProperty), (_word, TextBlock.ForegroundProperty) })
            part.SetBinding(property, new Binding(nameof(Control.Foreground)) { RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor, typeof(Control), 1) });
        Children.Add(_icon);
        Children.Add(_word);
    }
}
