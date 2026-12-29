using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;

namespace Scriblucent.Animations;

/// <summary>The area that takes what is carried when it is let go there: a group, a card, a topic of a map.
/// Marked as anything chosen is (<see cref="SelectionLight"/>) and filled pale. One at a time is. An exact
/// place between others is <see cref="Controls.DropLine"/>'s to show.</summary>
internal static class DropArea
{
    private static readonly ConditionalWeakTable<FrameworkElement, Light> Lights = new();
    [ThreadStatic] private static FrameworkElement? _lit;

    internal static bool IsAnyLit => _lit is not null;
    internal static bool IsLit(FrameworkElement area) => ReferenceEquals(_lit, area);

    /// <summary>Lights the area and puts out the one lit before; null, only that.</summary>
    internal static void Show(FrameworkElement? area)
    {
        if (ReferenceEquals(_lit, area)) return;
        if (area is not null && !Lights.TryGetValue(area, out _))
        {
            var made = new Light { Opacity = 0 };
            // Under what lies on the area, over its own face.
            if (!made.Attach(area, -1)) return;
            Lights.Add(area, made);
            // Only what is loaded fades: without this the first light on an area would jump in.
            made.Loaded += (_, _) => { if (IsLit(area)) Appear(made); };
        }
        if (_lit is { } before)
        {
            before.Unloaded -= Gone;
            if (Lights.TryGetValue(before, out var fading)) SurfaceMotion.Animate(fading, 0, 140, UiMotion.OutSine, false);
        }
        _lit = area;
        if (area is null || !Lights.TryGetValue(area, out var light)) return;
        area.Unloaded += Gone;
        light.InvalidateVisual();
        if (light.IsLoaded) Appear(light);
    }

    private static void Appear(Light light) => SurfaceMotion.Animate(light, 1, 160, UiMotion.OutSine, false);

    /// <summary>Puts the area out if it is the one lit.</summary>
    internal static void Leave(FrameworkElement area) { if (IsLit(area)) Show(null); }

    private static void Gone(object sender, RoutedEventArgs e)
    {
        var area = (FrameworkElement)sender;
        Leave(area);
        if (Lights.TryGetValue(area, out var light)) { SurfaceMotion.Stop(light); light.Opacity = 0; }
    }

    private sealed class Light : SurfacePaint
    {
        public Light() => SelectionLight.Prepare(this);
        protected override void DrawSurface(DrawingContext drawing)
        {
            var (size, radius, frame) = FaceShape;
            SelectionLight.Draw(drawing, this, size, radius, frame, TryFindResource("AccentRimBrush") as Brush, fill: true);
        }
    }
}
