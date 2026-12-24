using System.Windows;
using System.Windows.Controls;
using Scriblucent.Animations;

namespace Scriblucent.Controls;

/// <summary>The top bar's buttons that only some dashboards have. They come and go as one, and what
/// stands beside them glides to its new place.</summary>
public sealed class DashboardActionStrip : StackPanel
{
    public static readonly DependencyProperty DashboardProperty = DependencyProperty.Register(
        nameof(Dashboard), typeof(string), typeof(DashboardActionStrip), new PropertyMetadata("", (target, _) =>
        {
            if (target is DashboardActionStrip { IsLoaded: true } strip) strip.Apply(true);
        }));
    public string Dashboard { get => (string)GetValue(DashboardProperty); set => SetValue(DashboardProperty, value); }
    private static readonly DependencyProperty SlotWidthProperty = DependencyProperty.Register(
        "SlotWidth", typeof(double), typeof(DashboardActionStrip), new FrameworkPropertyMetadata(double.NaN, FrameworkPropertyMetadataOptions.AffectsMeasure));
    private bool _watching;
    private bool HasActions => Dashboard is "Flashcards" or "Quizzes";
    internal bool IsTransitioning => NativeSurfaceMotion.IsRunning(this, MotionChannel.Layout) || NativeSurfaceMotion.IsRunning(this, MotionChannel.Presence);

    public DashboardActionStrip()
    {
        Orientation = Orientation.Horizontal;
        Visibility = Visibility.Collapsed;
        Loaded += (_, _) =>
        {
            if (!_watching) { MotionPolicy.Changed += Settle; _watching = true; }
            Settle();
        };
        Unloaded += (_, _) =>
        {
            if (_watching) MotionPolicy.Changed -= Settle;
            _watching = false;
            Settle();
        };
    }

    private void Settle() => Apply(false);

    private void Apply(bool animate)
    {
        var show = HasActions;
        IsHitTestVisible = show;
        SurfaceMotion.Stop(this, MotionChannel.Layout);
        SurfaceMotion.Stop(this, MotionChannel.Presence);
        if (!animate || MotionPolicy.Quality == MotionQuality.Off)
        {
            SetValue(SlotWidthProperty, double.NaN);
            Opacity = 1;
            Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            return;
        }
        if (Visibility != Visibility.Visible)
        {
            if (!show) return;
            Visibility = Visibility.Visible; Opacity = 0;
            SetValue(SlotWidthProperty, 0d);
        }
        else SetValue(SlotWidthProperty, ActualWidth);
        SurfaceMotion.AnimateTracks(this, MotionChannel.Presence, [new(this, OpacityProperty, show ? 1 : 0)],
            show ? MotionTokens.Navigation : MotionTokens.Exit, UiMotion.InOutSine);
        SurfaceMotion.AnimateTracks(this, MotionChannel.Layout, [new(this, SlotWidthProperty, show ? NaturalWidth() : 0, true)],
            MotionTokens.Navigation, UiMotion.InOutSine, Settle);
    }

    private double NaturalWidth() => base.MeasureOverride(new Size(double.PositiveInfinity, double.PositiveInfinity)).Width;

    protected override Size MeasureOverride(Size constraint)
    {
        var natural = base.MeasureOverride(constraint);
        return GetValue(SlotWidthProperty) is double width && double.IsFinite(width) ? new Size(width, natural.Height) : natural;
    }
}
