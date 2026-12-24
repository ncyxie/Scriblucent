using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Scriblucent.Controls;

/// <summary>The heading of a section or a group: a fold arrow, its colour, its name, how many it holds,
/// its small buttons (the content), and at the far right what belongs to the whole row.</summary>
public sealed class SectionHeading : HeaderedContentControl
{
    public static readonly RoutedUICommand ToggleExpansionCommand = new("Toggle section", nameof(ToggleExpansionCommand), typeof(SectionHeading));
    public static readonly DependencyProperty IsExpandedProperty = DependencyProperty.Register(
        nameof(IsExpanded), typeof(bool), typeof(SectionHeading),
        new FrameworkPropertyMetadata(true, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault));
    public bool IsExpanded { get => (bool)GetValue(IsExpandedProperty); set => SetValue(IsExpandedProperty, value); }
    /// <summary>How many it holds; none tells nothing.</summary>
    public static readonly DependencyProperty ItemCountProperty = DependencyProperty.Register(
        nameof(ItemCount), typeof(int?), typeof(SectionHeading), new PropertyMetadata(null));
    public int? ItemCount { get => (int?)GetValue(ItemCountProperty); set => SetValue(ItemCountProperty, value); }
    public static readonly DependencyProperty GroupBrushProperty = DependencyProperty.Register(
        nameof(GroupBrush), typeof(Brush), typeof(SectionHeading), new PropertyMetadata(null));
    public Brush? GroupBrush { get => (Brush?)GetValue(GroupBrushProperty); set => SetValue(GroupBrushProperty, value); }
    public static readonly DependencyProperty EndProperty = DependencyProperty.Register(
        nameof(End), typeof(object), typeof(SectionHeading), new PropertyMetadata(null, EndChanged));
    public object? End { get => GetValue(EndProperty); set => SetValue(EndProperty, value); }

    // What stands at the end is the heading's own, so it finds the page's names and data.
    private static void EndChanged(DependencyObject target, DependencyPropertyChangedEventArgs e)
    {
        var heading = (SectionHeading)target;
        if (e.OldValue is not null) heading.RemoveLogicalChild(e.OldValue);
        if (e.NewValue is not null) heading.AddLogicalChild(e.NewValue);
    }
    protected override System.Collections.IEnumerator LogicalChildren
    {
        get
        {
            for (var children = base.LogicalChildren; children?.MoveNext() == true;) yield return children.Current;
            if (End is not null) yield return End;
        }
    }

    public SectionHeading()
    {
        CommandBindings.Add(new CommandBinding(ToggleExpansionCommand, (_, e) =>
        {
            SetCurrentValue(IsExpandedProperty, !IsExpanded);
            e.Handled = true;
        }));
    }
}

/// <summary>A heading's row. Its parts follow one another at their own width and the last stands at the far
/// end; when there is too little room, the name alone gives way.</summary>
public sealed class SectionHeadingPanel : Panel
{
    internal const double RowHeight = 36;
    private const int NameSlot = 2;
    private double _nameWidth = double.NaN;

    /// <summary>The name and the count: either changed, the name is measured anew.</summary>
    public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(nameof(Title), typeof(object), typeof(SectionHeadingPanel),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsMeasure, (target, _) => ((SectionHeadingPanel)target)._nameWidth = double.NaN));
    public object? Title { get => GetValue(TitleProperty); set => SetValue(TitleProperty, value); }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    { base.OnDpiChanged(oldDpi, newDpi); _nameWidth = double.NaN; InvalidateMeasure(); }

    protected override Size MeasureOverride(Size available)
    {
        if (InternalChildren.Count <= NameSlot) return default;
        double others = 0;
        for (var i = 0; i < InternalChildren.Count; i++)
        {
            if (i == NameSlot) continue;
            InternalChildren[i].Measure(new Size(double.PositiveInfinity, RowHeight));
            others += InternalChildren[i].DesiredSize.Width;
        }
        // A short name keeps the width it asks for while the sidebar resizes the page, so its text is
        // not formatted again at every width between.
        var name = InternalChildren[NameSlot];
        if (double.IsNaN(_nameWidth) || !name.IsMeasureValid)
        {
            name.Measure(new Size(double.PositiveInfinity, RowHeight));
            // Rounded to whole pixels it can be a fraction too narrow for its last letter.
            _nameWidth = Math.Ceiling(name.DesiredSize.Width) + 1;
        }
        var room = double.IsFinite(available.Width) ? Math.Max(0, available.Width - others) : double.PositiveInfinity;
        name.Measure(new Size(Math.Min(room, _nameWidth), RowHeight));
        return new Size(double.IsFinite(available.Width) ? available.Width : others + name.DesiredSize.Width, RowHeight);
    }

    protected override Size ArrangeOverride(Size size)
    {
        double x = 0;
        for (var i = 0; i < InternalChildren.Count; i++)
        {
            var width = InternalChildren[i].DesiredSize.Width;
            var last = i == InternalChildren.Count - 1 && i > NameSlot;
            InternalChildren[i].Arrange(new Rect(last ? Math.Max(x, size.Width - width) : x, 0, width, size.Height));
            x += width;
        }
        return size;
    }
}
