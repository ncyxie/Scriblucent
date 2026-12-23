using System.Windows;
using System.Windows.Media;
using Scriblucent.Animations;

namespace Scriblucent.Controls;

/// <summary>Where a mind map stands in its viewport: a point of the map is shown at point * Zoom - Offset.</summary>
internal readonly record struct MapView(double Zoom, double OffsetX, double OffsetY);

/// <summary>
/// What a mind map shows while it zooms: pictures of the map laid over its viewport, gliding from the old
/// view to the new one. The live map is laid out at the new zoom once, out of sight, so a glide costs no layout.
/// The part in view is drawn at full detail; the whole map, coarser, stands in around it.
/// </summary>
internal sealed class MapZoomPicture : FrameworkElement
{
    private readonly DrawingVisual _drawing = new();
    private readonly ScaleTransform _scale = new();
    private readonly TranslateTransform _move = new();
    private ImageSource? _whole, _sharp;
    private Rect _wholeBounds, _sharpBounds;

    public MapZoomPicture()
    {
        ClipToBounds = true;
        IsHitTestVisible = false;
        _drawing.Transform = new TransformGroup { Children = { _scale, _move } };
        AddVisualChild(_drawing);
    }

    protected override int VisualChildrenCount => 1;
    protected override Visual GetVisualChild(int index) => _drawing;

    public bool HasPicture => _whole is not null;

    /// <summary>The part of the map on screen now, also in the middle of a glide.</summary>
    public Rect Seen => new(-_move.X / _scale.ScaleX, -_move.Y / _scale.ScaleY,
        ActualWidth / _scale.ScaleX, ActualHeight / _scale.ScaleY);

    public void SetWhole(ImageSource image, Rect bounds) { _whole = image; _wholeBounds = bounds; Draw(); }
    public void SetSharp(ImageSource image, Rect bounds) { _sharp = image; _sharpBounds = bounds; Draw(); }
    public void Clear() { _whole = _sharp = null; Draw(); }

    public void Place(MapView view)
    {
        SurfaceMotion.Stop(this, MotionChannel.Navigation);
        _scale.ScaleX = _scale.ScaleY = view.Zoom;
        _move.X = -view.OffsetX;
        _move.Y = -view.OffsetY;
    }

    /// <summary>Size and position share one easing, so the point that both views have in common stands still.</summary>
    public void GlideTo(MapView view, Action arrived) => SurfaceMotion.AnimateTracks(this, MotionChannel.Navigation,
    [
        new(_scale, ScaleTransform.ScaleXProperty, view.Zoom, true),
        new(_scale, ScaleTransform.ScaleYProperty, view.Zoom, true),
        new(_move, TranslateTransform.XProperty, -view.OffsetX, true),
        new(_move, TranslateTransform.YProperty, -view.OffsetY, true),
    ], MotionTokens.Navigation, UiMotion.OutCubic, arrived);

    private void Draw()
    {
        using var context = _drawing.RenderOpen();
        if (_whole is not null)
        {
            // Never both on one spot: lines are partly see-through and would come out darker.
            if (_sharp is not null)
                context.PushClip(new GeometryGroup { Children = { new RectangleGeometry(_wholeBounds), new RectangleGeometry(_sharpBounds) } });
            context.DrawImage(_whole, _wholeBounds);
            if (_sharp is not null) context.Pop();
        }
        if (_sharp is not null) context.DrawImage(_sharp, _sharpBounds);
    }
}
