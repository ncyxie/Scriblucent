using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using Scriblucent.Animations;

namespace Scriblucent.Views;

public partial class AboutPanel : UserControl
{
    protected override System.Windows.Automation.Peers.AutomationPeer OnCreateAutomationPeer() => new Scriblucent.Controls.GroupAutomationPeer(this, System.Windows.Automation.Peers.AutomationControlType.Pane);

    private readonly OverlayPanelAnimator _overlayAnimator;
    private bool _isClosing;
    private int _brandGeneration;

    private sealed record Person(string Name, string Login)
    {
        public string Handle => "@" + Login;
        public string Url => "https://github.com/" + Login;
    }

    private Window? _owner;
    private bool _ambientRunning;

    public AboutPanel()
    {
        InitializeComponent();
        Maintainers.ItemsSource = new Person[] { new("Mantas Gaižutis", "ncyxie"), new("Jaunius Pigaga", "JauniusP") };
        Contributors.ItemsSource = new Person[] { new("Gustas Valaika", "gustas215"), new("Deividas Kepenis", "deikep"),
            new("Mantas Brūžė", "Mantelio626"), new("Rapolas Turauskas", "Rapol05") };
        Loaded += (_, _) =>
        {
            MotionPolicy.DecorationBudgetChanged += DecorationChanged; MotionPolicy.Changed += DecorationChanged;
            _owner = Window.GetWindow(this);
            if (_owner is not null) { _owner.Activated += OwnerActivityChanged; _owner.Deactivated += OwnerActivityChanged; _owner.StateChanged += OwnerActivityChanged; }
            RefreshRays();
            DecorationChanged();
        };
        Unloaded += (_, _) =>
        {
            MotionPolicy.DecorationBudgetChanged -= DecorationChanged; MotionPolicy.Changed -= DecorationChanged;
            if (_owner is not null) { _owner.Activated -= OwnerActivityChanged; _owner.Deactivated -= OwnerActivityChanged; _owner.StateChanged -= OwnerActivityChanged; }
            _owner = null;
            StopAmbient();
        };
        IsVisibleChanged += (_, _) => RefreshAmbient();
        _overlayAnimator = OverlayPanelAnimator.Bind(this, OverlayDim, PanelMotionHost, BackdropSnapshot, ScrimHost, HideAnimated);
        _overlayAnimator.AdditionalEntranceRunning = () =>
            NativeSurfaceMotion.IsRunning(BrandLogoHost, MotionChannel.Showcase)
            || NativeSurfaceMotion.IsRunning(MeshField, MotionChannel.Showcase)
            || NativeSurfaceMotion.IsRunning(SparkleRays, MotionChannel.Showcase)
            || NativeSurfaceMotion.IsRunning(BrandLight, MotionChannel.Showcase);
    }

    private void DecorationChanged()
    {
        MeshField.Visibility = SparkleRays.Visibility = MotionPolicy.Spatial ? Visibility.Visible : Visibility.Hidden;
        RefreshAmbient();
        if (MotionPolicy.ExpressiveExtras) return;
        SurfaceMotion.Stop(MeshField); SurfaceMotion.Stop(SparkleRays); SurfaceMotion.Stop(BrandLight);
        MeshField.Opacity = MeshFieldScale.ScaleX = MeshFieldScale.ScaleY = 1;
        SparkleRays.Opacity = SparkleRaysScale.ScaleX = SparkleRaysScale.ScaleY = 1;
        BrandLight.Opacity = 0;
    }

    public void ShowAnimated()
    {
        RefreshRays();
        if (IsVisible && !_isClosing) return;
        var reversing = _isClosing;
        _isClosing = false;
        RefreshAmbient();
        _overlayAnimator.Show(
            backdropOwner: Window.GetWindow(this), onEntranceStarted: () => PlayBrandEnter(reversing));
    }

    public void HideAnimated()
    {
        if (_isClosing)
            return;

        _isClosing = true;
        PlayBrandExit();
        _overlayAnimator.Hide(afterHidden: () => _isClosing = false);
    }

    private void PlayBrandEnter(bool reversing = false)
    {
        if (BrandLogoHost is null)
            return;

        var generation = ++_brandGeneration;
        var (scale, translate) = UiMotion.EnsureScaleTranslateGroup(BrandLogoHost);
        UiMotion.Stop(BrandLogoHost);
        if (!reversing)
        {
            BrandLogoHost.Opacity = 0;
            translate.Y = MotionPolicy.Spatial ? 22 : 0;
            scale.ScaleX = scale.ScaleY = MotionPolicy.Spatial ? .90 : 1;
        }
        Dispatcher.BeginInvoke(() =>
        {
            if (generation != _brandGeneration || _isClosing || !IsVisible) return;
            SurfaceMotion.AnimateTracks(BrandLogoHost, MotionChannel.Showcase,
                [new(BrandLogoHost, UIElement.OpacityProperty, 1, Profile: MotionProfiles.Readable),
                 new(translate, TranslateTransform.YProperty, 0, true, Profile: MotionProfiles.Arrival),
                 new(scale, ScaleTransform.ScaleXProperty, 1, true, 1.025, .997, MotionProfiles.Showcase),
                 new(scale, ScaleTransform.ScaleYProperty, 1, true, 1.025, .997, MotionProfiles.Showcase)],
                420, UiMotion.InOutSine, cache: true, startDelayMs: reversing ? 0 : 70);
            PlayStageLight();
        }, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private void PlayStageLight()
    {
        // The colour field blooms in: settles from a soft over-scale while it fades up,
        // and the sparkle's light opens outward from the mark.
        SurfaceMotion.Stop(MeshField); SurfaceMotion.Stop(SparkleRays);
        if (MotionPolicy.ExpressiveExtras)
        {
            SparkleRays.Opacity = 0;
            SparkleRaysScale.ScaleX = SparkleRaysScale.ScaleY = .6;
            SurfaceMotion.AnimateTracks(SparkleRays, MotionChannel.Showcase,
                [new(SparkleRays, UIElement.OpacityProperty, 1, Profile: MotionProfiles.Readable),
                 new(SparkleRaysScale, ScaleTransform.ScaleXProperty, 1, true, Profile: MotionProfiles.Arrival),
                 new(SparkleRaysScale, ScaleTransform.ScaleYProperty, 1, true, Profile: MotionProfiles.Arrival)],
                900, UiMotion.InOutSine, startDelayMs: 120);
            MeshField.Opacity = 0;
            MeshFieldScale.ScaleX = MeshFieldScale.ScaleY = 1.22;
            SurfaceMotion.AnimateTracks(MeshField, MotionChannel.Showcase,
                [new(MeshField, UIElement.OpacityProperty, 1, Profile: MotionProfiles.Readable),
                 new(MeshFieldScale, ScaleTransform.ScaleXProperty, 1, true, Profile: MotionProfiles.Arrival),
                 new(MeshFieldScale, ScaleTransform.ScaleYProperty, 1, true, Profile: MotionProfiles.Arrival)],
                900, UiMotion.InOutSine);
        }
        SurfaceMotion.Stop(BrandLight);
        BrandLight.Opacity = MotionPolicy.DecorativeMotion ? 1 : 0;
        var sweep = UiMotion.EnsureTranslate(BrandLight); sweep.X = -160;
        if (MotionPolicy.DecorativeMotion)
            SurfaceMotion.AnimateTracks(BrandLight, MotionChannel.Showcase,
                [new(sweep, TranslateTransform.XProperty, 500, true), new(BrandLight, UIElement.OpacityProperty, 0)],
                650, UiMotion.InOutSine);
    }

    private void PlayBrandExit()
    {
        if (BrandLogoHost is null)
            return;

        // Reverse of enter: sink down + fade while the panel closes.
        _brandGeneration++;
        SurfaceMotion.Stop(BrandLogoHost);
        SurfaceMotion.Stop(MeshField); SurfaceMotion.Stop(SparkleRays); SurfaceMotion.Stop(BrandLight);
        BrandLight.Opacity = 0;
        var (_, translate) = UiMotion.EnsureScaleTranslateGroup(BrandLogoHost);
        SurfaceMotion.Animate(BrandLogoHost, 0, 120, UiMotion.InQuad, false,
            translate: translate, toY: MotionPolicy.Spatial ? 8 : 0);
        StopAmbient();
    }

    private void OwnerActivityChanged(object? sender, EventArgs e) => RefreshAmbient();

    // The blurred field slowly swirls around the logo while each blob wanders on its own phase;
    // blobs sit on a ring, so the swirl keeps colour at the edges and the wordmark's centre calm.
    // Compositor-only loops on cached blobs; paused (holding their pose) whenever the panel is not seen.
    // Gated on the Full motion preference only: low GPU tiers still get it, since it is transform-only.
    private void RefreshAmbient()
    {
        var run = MotionPolicy.ExpressiveExtras && IsVisible && IsLoaded && !_isClosing
            && _owner is { IsActive: true } && _owner.WindowState != WindowState.Minimized;
        if (run == _ambientRunning) return;
        if (!run) { StopAmbient(); return; }
        _ambientRunning = true;
        var settle = TimeSpan.FromMilliseconds(600);

        var angle = MeshFieldSpin.Angle % 360;
        MeshFieldSpin.BeginAnimation(RotateTransform.AngleProperty,
            new DoubleAnimation(angle, angle + 360, TimeSpan.FromSeconds(40)) { BeginTime = settle, RepeatBehavior = RepeatBehavior.Forever });

        Drift(BlobBrandDrift, TranslateTransform.XProperty, -20, 20, 9.0, settle);
        Drift(BlobBrandDrift, TranslateTransform.YProperty, -40, 40, 7.0, settle);
        Drift(BlobPeriDrift, TranslateTransform.XProperty, 20, -20, 10.0, settle);
        Drift(BlobPeriDrift, TranslateTransform.YProperty, 40, -40, 8.0, settle);
        Drift(BlobTintDrift, TranslateTransform.XProperty, -20, 20, 11.0, settle);
        Drift(BlobTintDrift, TranslateTransform.YProperty, -40, 40, 7.5, settle);
        Drift(BlobShadeDrift, TranslateTransform.XProperty, 20, -20, 12.0, settle);
        Drift(BlobShadeDrift, TranslateTransform.YProperty, -40, 40, 9.5, settle);
        Drift(BlobDeepDrift, TranslateTransform.XProperty, -40, 40, 13.0, settle);
        Drift(BlobDeepDrift, TranslateTransform.YProperty, 20, -20, 10.5, settle);
        Drift(BlobBrandScale, ScaleTransform.ScaleXProperty, .88, 1.15, 8.5, settle);
        Drift(BlobTintScale, ScaleTransform.ScaleYProperty, .85, 1.18, 9.0, settle);
        Drift(BlobShadeScale, ScaleTransform.ScaleXProperty, 1.15, .88, 10.0, settle);

        // The sparkle's light turns against the field and breathes.
        var rays = SparkleRaysSpin.Angle % 360;
        SparkleRaysSpin.BeginAnimation(RotateTransform.AngleProperty,
            new DoubleAnimation(rays, rays - 360, TimeSpan.FromSeconds(70)) { BeginTime = settle, RepeatBehavior = RepeatBehavior.Forever });
        Drift(SparkleRays, UIElement.OpacityProperty, .6, 1, 5.0, settle);
        Drift(SparkleRaysScale, ScaleTransform.ScaleXProperty, .92, 1.08, 5.0, settle);
        Drift(SparkleRaysScale, ScaleTransform.ScaleYProperty, .92, 1.08, 5.0, settle);
    }

    private static void Drift(IAnimatable target, DependencyProperty property, double from, double to, double seconds, TimeSpan begin)
    {
        // Start from the current value so the loop eases in (or resumes) instead of jumping.
        var rest = (double)((DependencyObject)target).GetValue(property);
        var loop = new DoubleAnimationUsingKeyFrames { BeginTime = begin, RepeatBehavior = RepeatBehavior.Forever };
        var ease = new SineEase { EasingMode = EasingMode.EaseInOut };
        var quarter = seconds / 4;
        loop.KeyFrames.Add(new EasingDoubleKeyFrame(rest, KeyTime.FromTimeSpan(TimeSpan.Zero)));
        loop.KeyFrames.Add(new EasingDoubleKeyFrame(to, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(quarter)), ease));
        loop.KeyFrames.Add(new EasingDoubleKeyFrame(from, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(quarter * 3)), ease));
        loop.KeyFrames.Add(new EasingDoubleKeyFrame(rest, KeyTime.FromTimeSpan(TimeSpan.FromSeconds(seconds)), ease));
        target.BeginAnimation(property, loop);
    }

    private void StopAmbient()
    {
        if (!_ambientRunning) return;
        _ambientRunning = false;
        foreach (var (target, property) in new (IAnimatable, DependencyProperty)[]
        {
            (MeshFieldSpin, RotateTransform.AngleProperty),
            (BlobBrandDrift, TranslateTransform.XProperty), (BlobBrandDrift, TranslateTransform.YProperty),
            (BlobPeriDrift, TranslateTransform.XProperty), (BlobPeriDrift, TranslateTransform.YProperty),
            (BlobTintDrift, TranslateTransform.XProperty), (BlobTintDrift, TranslateTransform.YProperty),
            (BlobShadeDrift, TranslateTransform.XProperty), (BlobShadeDrift, TranslateTransform.YProperty),
            (BlobDeepDrift, TranslateTransform.XProperty), (BlobDeepDrift, TranslateTransform.YProperty),
            (BlobBrandScale, ScaleTransform.ScaleXProperty), (BlobTintScale, ScaleTransform.ScaleYProperty),
            (BlobShadeScale, ScaleTransform.ScaleXProperty),
            (SparkleRaysSpin, RotateTransform.AngleProperty), (SparkleRays, UIElement.OpacityProperty),
            (SparkleRaysScale, ScaleTransform.ScaleXProperty), (SparkleRaysScale, ScaleTransform.ScaleYProperty),
        })
        {
            // Hold the current pose so pausing (e.g. the window losing focus) never snaps the field.
            var owner = (DependencyObject)target;
            var pose = owner.GetValue(property);
            target.BeginAnimation(property, null);
            owner.SetValue(property, pose);
        }
    }


    private static readonly Dictionary<Color, BitmapSource> RayBakes = new();

    // Theme switches swap the ray colour; bakes are cached per colour, so this is cheap to repeat.
    private void RefreshRays() =>
        SparkleRays.Source = BakedRays(TryFindResource("AboutStageRays") is SolidColorBrush rays ? rays.Color : Colors.Transparent);

    /// <summary>
    /// Bakes the sparkle's ray burst once per theme colour: 12 tapered wedges alternating long/short like
    /// the logo's rays, fading with distance, blurred and rendered at half size so scaling up softens it further.
    /// </summary>
    private static BitmapSource BakedRays(Color color)
    {
        if (RayBakes.TryGetValue(color, out var cached)) return cached;
        const double size = 180, centre = size / 2, inner = 7;
        var rays = new StreamGeometry();
        using (var context = rays.Open())
        {
            for (var i = 0; i < 12; i++)
            {
                var angle = i * Math.PI / 6;
                var reach = i % 2 == 0 ? centre * .8 : centre * .5;
                var spread = i % 2 == 0 ? .075 : .06;
                Point At(double a, double r) => new(centre + Math.Cos(a) * r, centre + Math.Sin(a) * r);
                context.BeginFigure(At(angle - spread * 1.6, inner), true, true);
                context.LineTo(At(angle - spread * .35, reach), false, false);
                context.LineTo(At(angle + spread * .35, reach), false, false);
                context.LineTo(At(angle + spread * 1.6, inner), false, false);
            }
        }
        rays.Freeze();
        var fill = new RadialGradientBrush
        {
            MappingMode = BrushMappingMode.Absolute, Center = new(centre, centre), GradientOrigin = new(centre, centre),
            RadiusX = centre, RadiusY = centre,
            GradientStops =
            {
                // Clear over the mark's own sparkle, brightest just beyond it, then fading out.
                new(Color.FromArgb(0, color.R, color.G, color.B), .08), new(color, .2),
                new(Color.FromArgb((byte)(color.A * .5), color.R, color.G, color.B), .5),
                new(Color.FromArgb(0, color.R, color.G, color.B), 1)
            }
        };
        var drawing = new DrawingVisual();
        using (var context = drawing.RenderOpen()) context.DrawGeometry(fill, null, rays);
        var host = new ContainerVisual { Effect = new System.Windows.Media.Effects.BlurEffect { Radius = 5 } };
        host.Children.Add(drawing);
        var bitmap = new RenderTargetBitmap((int)size, (int)size, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(host);
        bitmap.Freeze();
        return RayBakes[color] = bitmap;
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e)
    {
        HideAnimated();
    }

    private void OverlayDim_MouseDown(object sender, MouseButtonEventArgs e)
    {
        HideAnimated();
    }

    private void Link_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: string url } || string.IsNullOrWhiteSpace(url))
            return;

        try
        {
            Process.Start(new ProcessStartInfo
            {
                FileName = url,
                UseShellExecute = true
            });
        }
        catch
        {
            // Ignore launch failures (no browser / restricted environment).
        }
    }
}
