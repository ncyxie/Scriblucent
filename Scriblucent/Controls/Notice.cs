using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Scriblucent.Animations;

namespace Scriblucent.Controls;

/// <summary>A small card that comes by itself, says something and goes: it fades in as it rises a little.</summary>
public class Notice : UserControl
{
    protected override System.Windows.Automation.Peers.AutomationPeer OnCreateAutomationPeer() => new GroupAutomationPeer(this, System.Windows.Automation.Peers.AutomationControlType.Group);

    private readonly TranslateTransform _translation = new();
    private bool _shown;

    public Notice()
    {
        RenderTransform = _translation;
        Visibility = Visibility.Collapsed;
        Loaded += (_, _) => MotionPolicy.Changed += FinishMotion;
        Unloaded += (_, _) => { MotionPolicy.Changed -= FinishMotion; FinishMotion(); };
    }

    public void SetShown(bool shown)
    {
        if (_shown == shown) return;
        _shown = shown;
        IsHitTestVisible = shown;
        var from = Visibility == Visibility.Visible ? Opacity : 0;
        BeginAnimation(OpacityProperty, null);
        _translation.BeginAnimation(TranslateTransform.YProperty, null);
        var duration = MotionPolicy.FadeDuration(shown ? UiMotion.OpenMs : UiMotion.CloseMs);
        if (duration == 0) { FinishMotion(); return; }
        Visibility = Visibility.Visible;
        Opacity = shown ? 1 : 0;
        var fade = new DoubleAnimation(from, shown ? 1 : 0, TimeSpan.FromMilliseconds(duration))
        {
            EasingFunction = UiMotion.OutSine, FillBehavior = FillBehavior.Stop
        };
        fade.Completed += (_, _) => { if (_shown == shown) FinishMotion(); };
        BeginAnimation(OpacityProperty, fade);
        if (shown && MotionPolicy.Spatial)
            _translation.BeginAnimation(TranslateTransform.YProperty,
                new DoubleAnimation(4, 0, TimeSpan.FromMilliseconds(duration))
                { EasingFunction = UiMotion.OutSine, FillBehavior = FillBehavior.Stop });
    }

    private void FinishMotion()
    {
        BeginAnimation(OpacityProperty, null);
        _translation.BeginAnimation(TranslateTransform.YProperty, null);
        _translation.Y = 0;
        Opacity = 1;
        Visibility = _shown ? Visibility.Visible : Visibility.Collapsed;
    }
}
