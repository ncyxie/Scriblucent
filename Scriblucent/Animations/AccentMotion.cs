using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Scriblucent.Animations;

/// <summary>The mark of a chosen face, in the face's own tree and never part of its layout. A button face cuts all it
/// holds to its corners: there an <see cref="Controls.AccentRim"/> stands beside it in the template.</summary>
internal static class AccentMotion
{
    private static readonly ConditionalWeakTable<FrameworkElement, Outline> Outlines = new();
    internal static void Set(FrameworkElement element, bool selected, Brush? brush, double reach = SelectionLight.Reach, bool animate = true)
    {
        if (!Outlines.TryGetValue(element, out var outline))
        {
            if (!selected) return;
            outline = new Outline { Opacity = 0 };
            if (!outline.Attach(element, 50)) return;
            Outlines.Add(element, outline);
            element.Unloaded += OnUnloaded;
            // Only what is loaded fades: without this a first mark would jump in.
            var first = outline; first.Loaded += (_, _) => { if (first.Lit && first.Opacity < 1) SurfaceMotion.Animate(first, 1, 140, UiMotion.OutSine, false); };
        }
        outline.Lit = selected;
        var resource = new[] { "NoteCardSelectionBorder", "AccentRimBrush", "MindMapSearchMatchBorderBrush",
            "MindMapSearchActiveBorderBrush" }
            .FirstOrDefault(key => brush is not null && ReferenceEquals(brush, element.TryFindResource(key)));
        if (resource is not null) outline.SetResourceReference(Outline.BrushProperty, resource);
        else outline.SetValue(Outline.BrushProperty, brush);
        outline.Reach = reach;
        outline.InvalidateVisual();
        if (animate && !outline.IsLoaded) return;
        if (animate) SurfaceMotion.Animate(outline, selected ? 1 : 0, 140, UiMotion.OutSine, false);
        else { SurfaceMotion.Stop(outline); outline.Opacity = selected ? 1 : 0; }
    }
    private static void OnUnloaded(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement element) Clear(element);
    }
    internal static void Clear(FrameworkElement element)
    {
        element.Unloaded -= OnUnloaded;
        if (!Outlines.TryGetValue(element, out var outline)) return;
        SurfaceMotion.Stop(outline);
        (outline.Parent as Panel)?.Children.Remove(outline);
        Outlines.Remove(element);
    }
    private sealed class Outline : SurfacePaint
    {
        internal static readonly DependencyProperty BrushProperty = DependencyProperty.Register("Brush", typeof(Brush), typeof(Outline),
            new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
        internal double Reach;
        internal bool Lit;
        public Outline() => SelectionLight.Prepare(this);
        protected override void DrawSurface(DrawingContext dc)
        {
            var (size, radius, frame) = FaceShape;
            SelectionLight.Draw(dc, this, size, radius, frame, GetValue(BrushProperty) as Brush, Reach);
        }
    }
}
