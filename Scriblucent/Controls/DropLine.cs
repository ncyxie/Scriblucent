using System.Windows;
using System.Windows.Media;
using Scriblucent.Animations;

namespace Scriblucent.Controls;

/// <summary>The one line that shows where something carried will land, on every list and in the page tree:
/// a rounded accent bar with a soft edge. It grows in, glides to the next gap of its row or list, and fades out.
/// Drawn once per length; it moves by transforms and opacity alone.</summary>
public sealed class DropLine : FrameworkElement
{
    private const double Thickness = 4, SoftEdge = 3, GrowFrom = .4;
    private readonly ScaleTransform _stretch = new();
    private readonly TranslateTransform _at = new();
    private object? _place;
    private bool _horizontal;
    private Action? _gone;
    internal bool IsShown { get; private set; }
    internal Point Centre { get; private set; }
    internal double Length { get; private set; }

    public DropLine()
    {
        IsHitTestVisible = false; Visibility = Visibility.Collapsed;
        RenderTransform = new TransformGroup { Children = { _stretch, _at } };
        // An adorner is loaded only after its first layout, and nothing can move before that.
        Loaded += (_, _) => { if (IsShown) Appear(); };
        Unloaded += (_, _) => Finish();
    }

    /// <summary>Shows the line, or moves it there. The same <paramref name="place"/> at another point has only
    /// been scrolled, and the line stays with it.</summary>
    internal void Show(object place, Point centre, double length, bool horizontal)
    {
        var same = Equals(place, _place); _place = place;
        if (IsShown && centre == Centre && length == Length && horizontal == _horizontal) return;
        // Between cards it glides along their row; into another row it would fly across cards, so it grows in there.
        var glides = IsShown && IsLoaded && horizontal == _horizontal && (same || horizontal || Math.Abs(centre.Y - Centre.Y) < 1);
        SurfaceMotion.Stop(this, MotionChannel.Layout);
        var visible = Length * Stretch;
        var redraw = length != Length || horizontal != _horizontal;
        (Centre, Length, _horizontal, IsShown, _gone) = (centre, length, horizontal, true, null);
        Visibility = Visibility.Visible;
        if (redraw) InvalidateVisual();
        if (!glides) { Appear(); return; }
        Stretch = length > 0 ? visible / length : 1;
        Settle(instant: same);
    }

    internal void Hide(Action? gone = null)
    {
        if (!IsShown) { gone?.Invoke(); return; }
        IsShown = false; _place = null; _gone = gone;
        SurfaceMotion.AnimateTracks(this, MotionChannel.Layout, [new(this, OpacityProperty, 0)], MotionTokens.Exit, UiMotion.OutCubic, Finish);
    }

    private double Stretch
    {
        get => _horizontal ? _stretch.ScaleX : _stretch.ScaleY;
        set { _stretch.ScaleX = _horizontal ? value : 1; _stretch.ScaleY = _horizontal ? 1 : value; }
    }

    private void Appear()
    {
        SurfaceMotion.Stop(this, MotionChannel.Layout);
        (_at.X, _at.Y, Stretch, Opacity) = (Centre.X, Centre.Y, GrowFrom, 0);
        Settle();
    }

    private void Settle(bool instant = false) => SurfaceMotion.AnimateTracks(this, MotionChannel.Layout,
        [new(_at, TranslateTransform.XProperty, Centre.X, true), new(_at, TranslateTransform.YProperty, Centre.Y, true),
         new(_stretch, _horizontal ? ScaleTransform.ScaleXProperty : ScaleTransform.ScaleYProperty, 1, true), new(this, OpacityProperty, 1)],
        MotionTokens.InteractionIn, UiMotion.OutCubic, instant: instant);

    private void Finish()
    {
        if (IsShown) return;
        Visibility = Visibility.Collapsed;
        var gone = _gone; _gone = null; gone?.Invoke();
    }

    protected override void OnRender(DrawingContext drawing)
    {
        if (Length <= 0 || TryFindResource(_horizontal ? "AccentGuideHorizontalBrush" : "AccentRimBrush") is not Brush accent) return;
        var bar = _horizontal ? new Rect(-Length / 2, -Thickness / 2, Length, Thickness) : new Rect(-Thickness / 2, -Length / 2, Thickness, Length);
        var soft = accent.Clone(); soft.Opacity = .22; soft.Freeze();
        var edge = Rect.Inflate(bar, SoftEdge, SoftEdge);
        drawing.DrawRoundedRectangle(soft, null, edge, Thickness / 2 + SoftEdge, Thickness / 2 + SoftEdge);
        drawing.DrawRoundedRectangle(accent, null, bar, Thickness / 2, Thickness / 2);
    }
}
