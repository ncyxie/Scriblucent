using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Scriblucent.Animations;
using Scriblucent.Controls;
using Scriblucent.Rendering;

namespace Scriblucent.Views;

/// <summary>
/// Zooming the map. Each step lays the live map out at the new zoom at once, unseen behind
/// <see cref="MapZoomPicture"/>, which glides there; the live map is back the moment it arrives. A picture
/// is never quite the live map (text, snapped edges), which shows once it stands still.
/// </summary>
public partial class MindMapPreviewWindow
{
    private const int ZoomRestMs = 350, ScrollRestMs = 150;
    private readonly Guid _mapPictureId = Guid.NewGuid();
    private int _mapRevision;
    private MindMapTileSnapshot? _mapSnapshot;
    private string? _mapSnapshotTheme;
    private DispatcherTimer? _zoomRest, _scrollRest;
    private int _settling;
    private bool _mapPictureQueued, _mapClosed;
    private bool _zooming, _placingZoom, _zoomToRoot;
    private bool _sharpening, _sharpenAgain;
    private Point? _zoomAnchor;

    /// <summary>Where the map really stands: layout rounds the scrolled position to whole pixels.</summary>
    private MapView CurrentMapView
    {
        get
        {
            var at = MapCanvas.TransformToAncestor(MapScrollViewer).Transform(new Point());
            return new(MapScaleTransform.ScaleX, -at.X, -at.Y);
        }
    }

    private const double MinZoom = .45, MaxZoom = 1.8;

    /// <summary>How large the map is drawn.</summary>
    internal double Zoom
    {
        get;
        set
        {
            value = Math.Clamp(value, MinZoom, MaxZoom);
            if (value == field) return;
            field = value;
            ShowZoom(value);
        }
    } = 1;

    private void ResetZoom()
    {
        _zoomToRoot = true;
        try { Zoom = 1; }
        finally { _zoomToRoot = false; }
        CenterViewOnRoot();
    }

    private void MapScrollViewer_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        var ctrlHeld = (Keyboard.Modifiers & ModifierKeys.Control) == ModifierKeys.Control
            || Keyboard.IsKeyDown(Key.LeftCtrl)
            || Keyboard.IsKeyDown(Key.RightCtrl);
        if (!ctrlHeld)
        {
            EndZoom();
            return;
        }

        // Zoom toward the pointer, not the middle of the view.
        _zoomAnchor = e.GetPosition(MapScrollViewer);
        try { Zoom += e.Delta > 0 ? 0.1 : -0.1; }
        finally { _zoomAnchor = null; }
        e.Handled = true;
    }

    private void ShowZoom(double zoom)
    {
        var from = CurrentMapView;
        var anchor = _zoomAnchor ?? new Point(MapScrollViewer.ViewportWidth / 2, MapScrollViewer.ViewportHeight / 2);
        BeginZoom(from);
        _placingZoom = true;
        try
        {
            MapScaleTransform.ScaleX = MapScaleTransform.ScaleY = zoom;
            UpdateMapCanvasSize();
            MapScrollViewer.UpdateLayout();
            if (_zoomToRoot) CenterViewOnRoot();
            else ScrollMapTo((from.OffsetX + anchor.X) / from.Zoom * zoom - anchor.X,
                (from.OffsetY + anchor.Y) / from.Zoom * zoom - anchor.Y);
            MapScrollViewer.UpdateLayout();
        }
        finally { _placingZoom = false; }

        if (ZoomPicture.Visibility != Visibility.Visible)
            return;
        SharpenMapPicture();
        ZoomPicture.GlideTo(CurrentMapView, arrived: MotionPolicy.Spatial ? SettleLiveMap : EndZoom);
    }

    private void ScrollMapTo(double x, double y)
    {
        MapScrollViewer.ScrollToHorizontalOffset(Math.Clamp(x, 0, Math.Max(0, MapScrollViewer.ScrollableWidth)));
        MapScrollViewer.ScrollToVerticalOffset(Math.Clamp(y, 0, Math.Max(0, MapScrollViewer.ScrollableHeight)));
    }

    private void MapScrollViewer_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (_placingZoom || !ReferenceEquals(e.OriginalSource, MapScrollViewer)
            || e.HorizontalChange == 0 && e.VerticalChange == 0 && e.ViewportWidthChange == 0 && e.ViewportHeightChange == 0)
            return;

        // The picture stands over the viewport and does not scroll: moving the map ends the zoom.
        EndZoom();
        PlaceNodePlate();
        _scrollRest = Restart(_scrollRest, ScrollRestMs, SharpenMapPicture);
    }

    private static DispatcherTimer Restart(DispatcherTimer? timer, int delayMs, Action elapsed)
    {
        if (timer is null)
        {
            timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(delayMs) };
            timer.Tick += (_, _) => { timer.Stop(); elapsed(); };
        }
        timer.Stop();
        timer.Start();
        return timer;
    }

    private void BeginZoom(MapView from)
    {
        if (!_zooming)
        {
            _zooming = true;
            PlaceNodePlate();
            // Before its first picture is drawn a map zooms live, in steps.
            if (ZoomPicture.HasPicture && _mapSnapshotTheme == ThemeManager.CurrentTheme)
            {
                ZoomPicture.Width = MapScrollViewer.ViewportWidth;
                ZoomPicture.Height = MapScrollViewer.ViewportHeight;
                ZoomPicture.Visibility = Visibility.Visible;
                ZoomPicture.Place(from);
            }
        }
        StopSettling();
        // Unseen but laid out and under the pointer still: a card keeps its hover through the glide.
        if (ZoomPicture.Visibility == Visibility.Visible) MapViewport.Opacity = 0;
        // A glide cut short tells nothing of its end.
        _zoomRest = Restart(_zoomRest, ZoomRestMs, EndZoom);
    }

    /// <summary>Text not drawn for a while stands up to half a pixel off for its first frame. The live map draws
    /// that one under the picture, too faint to see, and takes over once its text stands still.</summary>
    private void SettleLiveMap()
    {
        MapViewport.Opacity = .01;
        _settling = 3;
        CompositionTarget.Rendering += Settle;
    }

    private void Settle(object? sender, EventArgs e)
    {
        if (--_settling == 0) EndZoom();
    }

    private void StopSettling()
    {
        _settling = 0;
        CompositionTarget.Rendering -= Settle;
    }

    private void EndZoom()
    {
        if (!_zooming)
            return;

        _zooming = false;
        StopSettling();
        _zoomRest?.Stop();
        MapViewport.Opacity = 1;
        ZoomPicture.Visibility = Visibility.Collapsed;
        ZoomPicture.Place(CurrentMapView);
        PlaceNodePlate();
    }

    /// <summary>The map looks different now: what was drawn of it no longer counts.</summary>
    private void DropMapPicture()
    {
        _mapRevision++;
        _mapSnapshot = null;
        ZoomPicture.Clear();
        EndZoom();
    }

    private void InvalidateMapSnapshot()
    {
        DropMapPicture();
        if (_mapPictureQueued || _mapClosed) return;
        _mapPictureQueued = true;
        Dispatcher.BeginInvoke(() =>
        {
            _mapPictureQueued = false;
            if (!_isDraggingNode) DrawMapPicture();
        }, DispatcherPriority.Loaded);
    }

    /// <summary>Draws the map ahead of time, off the UI thread, so a zoom starts with its picture ready.</summary>
    private void DrawMapPicture()
    {
        if (_mapClosed || _zooming || BuildTileSnapshot() is not { } snapshot)
            return;

        _mapSnapshot = snapshot;
        _mapSnapshotTheme = ThemeManager.CurrentTheme;
        SkiaMindMapSnapshotCache.Request(snapshot, 1, MapDpi, result =>
        {
            if (result is not null && IsCurrent(snapshot))
                ZoomPicture.SetWhole(result.Image, new Rect(0, 0, snapshot.CanvasWidthDip, snapshot.CanvasHeightDip));
        });
        SharpenMapPicture();
    }

    private float MapDpi => (float)VisualTreeHelper.GetDpi(ContentRoot).PixelsPerDip;

    private bool IsCurrent(MindMapTileSnapshot snapshot)
        => !_mapClosed && ReferenceEquals(snapshot, _mapSnapshot) && _mapSnapshotTheme == ThemeManager.CurrentTheme;

    /// <summary>Draws the part in view at the current zoom, pixel for pixel as the live map shows it. One at a
    /// time and always for the latest view, so quick zooming keeps getting sharper instead of waiting for a pause.</summary>
    private void SharpenMapPicture()
    {
        if (_mapSnapshot is not { } snapshot || !IsCurrent(snapshot)
            || MapScrollViewer.ViewportWidth <= 0 || MapScrollViewer.ViewportHeight <= 0)
            return;
        if (_sharpening) { _sharpenAgain = true; return; }

        var part = PartToSharpen(CurrentMapView, MapDpi);
        _sharpening = true;
        _sharpenAgain = false;
        SkiaMindMapSnapshotCache.Request(snapshot, (float)part.Scale / MapDpi, MapDpi, result =>
        {
            _sharpening = false;
            if (result is not null && IsCurrent(snapshot))
                ZoomPicture.SetSharp(result.Image, new Rect(part.X, part.Y, part.PixelWidth / part.Scale, part.PixelHeight / part.Scale));
            if (_sharpenAgain) SharpenMapPicture();
        }, part);
    }

    /// <summary>The viewport of <paramref name="view"/> and, in a zoom, what is still on screen around it, up to
    /// half a viewport each way. Its corner lies on a screen pixel, so the picture at rest is not resampled.</summary>
    private MindMapPart PartToSharpen(MapView view, double dpi)
    {
        var width = MapScrollViewer.ViewportWidth;
        var height = MapScrollViewer.ViewportHeight;
        var area = new Rect(0, 0, width, height);
        if (_zooming)
        {
            var seen = ZoomPicture.Seen;
            area.Union(new Rect(seen.X * view.Zoom - view.OffsetX, seen.Y * view.Zoom - view.OffsetY,
                seen.Width * view.Zoom, seen.Height * view.Zoom));
            area.Intersect(new Rect(-width / 2, -height / 2, width * 2, height * 2));
        }
        var corner = PresentationSource.FromVisual(MapScrollViewer)?.RootVisual is { } root
            ? MapScrollViewer.TransformToAncestor(root).Transform(new Point()) : new Point();
        var (offX, offY) = (corner.X * dpi % 1, corner.Y * dpi % 1);
        var left = Math.Floor(area.Left * dpi + offX) - offX;
        var top = Math.Floor(area.Top * dpi + offY) - offY;
        return new MindMapPart((view.OffsetX + left / dpi) / view.Zoom, (view.OffsetY + top / dpi) / view.Zoom,
            (int)Math.Ceiling(area.Right * dpi - left), (int)Math.Ceiling(area.Bottom * dpi - top), view.Zoom * dpi);
    }

    private void CloseMapPicture()
    {
        _mapClosed = true;
        StopSettling();
        _zoomRest?.Stop();
        _scrollRest?.Stop();
    }
}
