using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Scriblucent.Animations;
using Scriblucent.Behaviors;

namespace Scriblucent.Controls;

/// <summary>
/// A row of cards that scrolls sideways. As many as fit share its whole width, and it comes to rest only
/// where a card begins, so none stands cut off at an end; left in between, it glides to the nearest.
/// </summary>
public sealed class RecentRow : Panel
{
    private const double Gap = 16, LeastWidth = 142;
    /// <summary>Room beside the first and the last card, for their shadows.</summary>
    internal const double Room = 8;

    private static readonly DependencyProperty RowProperty = DependencyProperty.RegisterAttached("Row", typeof(RecentRow), typeof(RecentRow));
    private readonly DispatcherTimer _rest = new(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(140) };
    private ScrollViewer? _viewer;
    private readonly ScaleTransform _follow = new();
    private IReadOnlyList<FrameworkElement> _pictures = [];
    private double _step, _heldWidth, _first;
    private int _across;

    public RecentRow()
    {
        RenderTransform = _follow;
        _rest.Tick += (_, _) => Rest();
        Loaded += (_, _) => Attach();
        Unloaded += (_, _) => _rest.Stop();
    }

    /// <summary>The row a scroll area shows.</summary>
    internal static RecentRow? In(ScrollViewer viewer) => (RecentRow?)viewer.GetValue(RowProperty);

    /// <summary>How many cards stand side by side in a scroll area this wide, and how wide each is.</summary>
    internal static (int Across, double Width) Fit(double width)
    {
        var room = Math.Max(LeastWidth, width - 2 * Room) + Gap;
        var across = (int)((room + .5) / (LeastWidth + Gap));
        return (across, room / across - Gap);
    }

    internal static double Step(double width) => width + Gap;

    private void Attach()
    {
        if (_viewer is not null) return;
        for (DependencyObject? parent = this; parent is not null && _viewer is null; parent = VisualTreeHelper.GetParent(parent)) _viewer = parent as ScrollViewer;
        if (_viewer is null) return;
        _viewer.SetValue(RowProperty, this);
        _viewer.SizeChanged += (_, e) => { if (!e.WidthChanged) return; if (_heldWidth > 0) Follow(); else InvalidateMeasure(); };
        _viewer.ScrollChanged += (_, e) => { if (e.HorizontalChange != 0) { _rest.Stop(); _rest.Start(); } };
        InvalidateMeasure();
    }

    protected override Size MeasureOverride(Size available)
    {
        var (across, width) = Fit(_heldWidth > 0 ? _heldWidth : _viewer?.ActualWidth ?? 0);
        double height = 0;
        foreach (UIElement card in InternalChildren) { card.Measure(new Size(width, available.Height)); height = Math.Max(height, card.DesiredSize.Height); }
        var count = InternalChildren.Count; var step = Step(width);
        if (_viewer is not null && (step != _step || across != _across))
        {
            // The same card stays first, wherever it now begins.
            var first = _step > 0 ? Math.Round(_viewer.HorizontalOffset / _step) : 0;
            _step = step; _across = across;
            SmoothScrollBehavior.SetStep(_viewer, step);
            if (first > 0) _viewer.ScrollToHorizontalOffset(first * step);
        }
        return new Size(count == 0 ? 0 : 2 * Room + count * step - Gap, height);
    }

    protected override Size ArrangeOverride(Size size)
    {
        for (var i = 0; i < InternalChildren.Count; i++) InternalChildren[i].Arrange(new Rect(Room + i * _step, 0, Math.Max(0, _step - Gap), size.Height));
        return size;
    }

    /// <summary>Turns to the next cards or the ones before, a whole row of them.</summary>
    internal void Turn(int direction)
    {
        if (_viewer is null || _step <= 0) return;
        var first = Math.Round(SmoothScrollBehavior.Destination(_viewer) / _step);
        SmoothScrollBehavior.ScrollTo(_viewer, (first + direction * _across) * _step, Orientation.Horizontal);
    }

    private void Rest()
    {
        _rest.Stop();
        if (_viewer is null || _step <= 0) return;
        if (_heldWidth > 0 || SmoothScrollBehavior.IsGliding(_viewer) || Mouse.Captured is not null) { _rest.Start(); return; }
        var place = Math.Min(_viewer.ScrollableWidth, Math.Round(_viewer.HorizontalOffset / _step) * _step);
        if (Math.Abs(place - _viewer.HorizontalOffset) > 1) SmoothScrollBehavior.ScrollTo(_viewer, place, Orientation.Horizontal);
    }

    /// <summary>For a slide that changes the width by this much: lays the cards out once, for the width it
    /// ends at, and holds them as pictures drawn at the width of the moment. When another number of them
    /// fits there, they glide to their new places. Held already, it goes on from there. Null lets go.</summary>
    internal void Hold(double? change)
    {
        if (_viewer is null) return;
        if (change is not { } by)
        {
            if (_heldWidth <= 0) return;
            foreach (var card in _pictures) UiMotion.EndMotionPrep(card);
            _pictures = []; _heldWidth = 0; _follow.ScaleX = 1;
            InvalidateMeasure(); UpdateLayout();
            _viewer.ScrollToHorizontalOffset(_first * _step);
            return;
        }
        if (!IsVisible || _step <= 0) return;
        var list = ItemsControl.GetItemsOwner(this)!;
        if (_heldWidth <= 0) _first = Math.Round(SmoothScrollBehavior.Destination(_viewer) / _step);
        _heldWidth = _viewer.ActualWidth + by;
        var before = Fit(_heldWidth).Across != _across ? LayoutFlipTransition.Capture(list) : [];
        InvalidateMeasure(); UpdateLayout();
        if (_heldWidth <= 0) return;
        Follow();
        var last = _pictures;
        _pictures = [.. InternalChildren.Cast<FrameworkElement>().Skip((int)_first).Take(_across + 1)];
        foreach (var card in _pictures) UiMotion.BeginMotionPrep(card);
        foreach (var card in last) UiMotion.EndMotionPrep(card);
        LayoutFlipTransition.Play(list, before);
    }

    private void Follow() { _follow.CenterX = _viewer!.HorizontalOffset; _follow.ScaleX = _viewer.ActualWidth / _heldWidth; }
}
