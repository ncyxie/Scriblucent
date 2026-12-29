using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Scriblucent.Controls;

/// <summary>A whole card, or one row's piece of a card that a long list draws row by row.</summary>
public enum CardPart { Whole, Top, Middle, Bottom }

/// <summary>The dashboard's card, holding rows or fields: what every page of the app puts them on.
/// A dialog is one card already and holds its rows in a <see cref="RowGroup"/>.</summary>
public sealed class RowCard : ContentControl
{
    static RowCard()
    {
        DefaultStyleKeyProperty.OverrideMetadata(typeof(RowCard), new FrameworkPropertyMetadata(typeof(RowCard)));
        FocusableProperty.OverrideMetadata(typeof(RowCard), new FrameworkPropertyMetadata(false));
    }

    public static readonly DependencyProperty PartProperty = DependencyProperty.Register(nameof(Part), typeof(CardPart), typeof(RowCard));
    public CardPart Part { get => (CardPart)GetValue(PartProperty); set => SetValue(PartProperty, value); }

    /// <summary>Its content ends in a row's hairline, which is cut off. Not so for a chart: words under a cut lose
    /// ClearType in a card kept as a picture.</summary>
    public static readonly DependencyProperty EndsInLineProperty = DependencyProperty.Register(nameof(EndsInLine), typeof(bool), typeof(RowCard), new PropertyMetadata(true));
    public bool EndsInLine { get => (bool)GetValue(EndsInLineProperty); set => SetValue(EndsInLineProperty, value); }
}

/// <summary>What lies over the page for a while (the selection's bar, a message) stands on this card.</summary>
public sealed class FloatingCard : ContentControl
{
    static FloatingCard()
    {
        DefaultStyleKeyProperty.OverrideMetadata(typeof(FloatingCard), new FrameworkPropertyMetadata(typeof(FloatingCard)));
        FocusableProperty.OverrideMetadata(typeof(FloatingCard), new FrameworkPropertyMetadata(false));
    }
}

/// <summary>Rows that each draw a hairline under themselves: the last one's is left out, whichever
/// row is last at the moment.</summary>
public sealed class RowGroup : Decorator
{
    private const double Beside = 20;

    /// <summary>More rows of the same card follow: the line stays.</summary>
    public static readonly DependencyProperty GoesOnProperty = DependencyProperty.Register(nameof(GoesOn), typeof(bool), typeof(RowGroup),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.AffectsMeasure));
    public bool GoesOn { get => (bool)GetValue(GoesOnProperty); set => SetValue(GoesOnProperty, value); }
    /// <summary>The hairline as thick as it is drawn, in whole pixels of the screen.</summary>
    private double Line
    {
        get
        {
            if (GoesOn) return 0;
            var scale = VisualTreeHelper.GetDpi(this).DpiScaleY;
            return Math.Max(1, Math.Round(scale)) / scale;
        }
    }

    protected override Size MeasureOverride(Size constraint)
    {
        if (Child is not { } rows) return default;
        rows.Measure(new Size(constraint.Width, constraint.Height + Line));
        return new Size(rows.DesiredSize.Width, Math.Max(0, rows.DesiredSize.Height - Line));
    }

    protected override Size ArrangeOverride(Size size)
    {
        Child?.Arrange(new Rect(0, 0, size.Width, size.Height + Line));
        return size;
    }

    // Only the line under the last row goes; hover plates and focus rings reach out at the sides.
    // Measured from the rows: a stretched group is taller than they are.
    protected override Geometry? GetLayoutClip(Size slot) => GoesOn ? null : new RectangleGeometry(new Rect(-Beside, -Beside, RenderSize.Width + 2 * Beside,
        Beside + Math.Min(RenderSize.Height, Math.Max(0, (Child?.DesiredSize.Height ?? 0) - Line))));
}

/// <summary>A row of a list that is drawn as one card (<see cref="RowCard.Part"/>).</summary>
internal abstract record CardRow
{
    public CardPart Part { get; private set; }

    public static T[] Join<T>(IEnumerable<T> rows) where T : CardRow
    {
        var card = rows.ToArray();
        for (var i = 0; i < card.Length; i++)
            card[i].Part = card.Length == 1 ? CardPart.Whole : i == 0 ? CardPart.Top : i == card.Length - 1 ? CardPart.Bottom : CardPart.Middle;
        return card;
    }
}
