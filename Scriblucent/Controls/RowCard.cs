using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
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
    protected override Geometry? GetLayoutClip(Size slot) => GoesOn || _more || LastIsChosen ? null : new RectangleGeometry(new Rect(-Beside, -Beside, RenderSize.Width + 2 * Beside,
        Beside + Math.Min(RenderSize.Height, Math.Max(0, (Child?.DesiredSize.Height ?? 0) - Line))));

    // A chosen row has no line, but light around it, which the cut would take from the last one.
    private bool LastIsChosen => Rows is ListBox { Items.Count: > 0 and var count } list
        && list.ItemContainerGenerator.ContainerFromIndex(count - 1) is ListBoxItem { IsSelected: true };
    private ItemsControl? Rows => (Child is ContentPresenter { Content: ItemsControl inside } ? inside : Child) as ItemsControl;
    // While a list scrolls and more of it follows, the last row is not the one at its foot.
    private bool _more;
    private void Scrolled(object sender, ScrollChangedEventArgs e)
    {
        if (e.OriginalSource is not ScrollViewer scroller || scroller.TemplatedParent is not ItemsControl rows || rows != Rows) return;
        var more = scroller.ScrollableHeight - scroller.VerticalOffset >= 1;
        if (more == _more) return;
        _more = more; InvalidateArrange();
    }
    // The list itself has handled them by then.
    public RowGroup() { AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler(Scrolled)); AddHandler(Selector.SelectedEvent, new RoutedEventHandler(Chosen), true); AddHandler(Selector.UnselectedEvent, new RoutedEventHandler(Chosen), true); }
    private void Chosen(object sender, RoutedEventArgs e) => InvalidateArrange();
}

/// <summary>A row of a list that is drawn as one card (<see cref="RowCard.Part"/>).</summary>
internal abstract record CardRow : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    protected void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        PropertyChanged?.Invoke(this, new(name));
    }

    public CardPart Part { get; private set => Set(ref field, value); }

    public static T[] Join<T>(IEnumerable<T> rows) where T : CardRow
    {
        var card = rows.ToArray();
        for (var i = 0; i < card.Length; i++)
            card[i].Part = card.Length == 1 ? CardPart.Whole : i == 0 ? CardPart.Top : i == card.Length - 1 ? CardPart.Bottom : CardPart.Middle;
        return card;
    }
}

/// <summary>A row of a history: a click opens what it holds right under it.</summary>
internal abstract record OpenableRow : CardRow
{
    public bool IsOpen { get; set => Set(ref field, value); }
    public abstract bool CanOpen { get; }
    /// <summary>Asked for each time it opens.</summary>
    public abstract IEnumerable<CardRow> Inside();
}

/// <summary>A history: what stands over its card, then its rows, and under those that are open what they hold.</summary>
internal sealed class OpenableRows : ObservableCollection<object>
{
    public void Show(IEnumerable<OpenableRow> rows, object? above = null)
    {
        Clear();
        if (above is not null) Add(above);
        foreach (var row in rows) Add(row);
        Join();
    }

    public void Toggle(OpenableRow row)
    {
        if (!row.CanOpen) return;
        var at = IndexOf(row) + 1;
        row.IsOpen = !row.IsOpen;
        if (row.IsOpen) foreach (var held in row.Inside()) Insert(at++, held);
        else while (at < Count && this[at] is not OpenableRow) RemoveAt(at);
        Join();
    }

    /// <summary>The same row with other words; what it holds stays as it is.</summary>
    public void Replace(object before, object after)
    {
        this[IndexOf(before)] = after;
        Join();
    }

    // By what it is, not by what it says: two rows may say the same.
    private new int IndexOf(object item)
    {
        for (var i = 0; i < Count; i++) if (ReferenceEquals(this[i], item)) return i;
        throw new ArgumentException("Not among the rows.", nameof(item));
    }

    private void Join() => CardRow.Join(this.OfType<CardRow>());
}
