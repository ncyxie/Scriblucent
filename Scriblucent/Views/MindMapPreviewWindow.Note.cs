using System.Windows;
using System.Windows.Controls;
using Scriblucent.Animations;
using Scriblucent.Controls;
using Scriblucent.Models;

namespace Scriblucent.Views;

/// <summary>The place a branch comes from: asked for at the branch, shown beside the map, which it then
/// follows from branch to branch.</summary>
public partial class MindMapPreviewWindow
{
    private const double PlateGap = 10;
    private NotePanel? _note;
    private MindMapNode? _plateNode;

    /// <summary>The one branch chosen, when it has a note to show.</summary>
    private MindMapNode? NodeWithNote => !_nodeSelectionMode && _selectedNodes.Count == 1 && _selectedNode is { } node && Bar.NoteFor(node.LinkedNoteId) is not null ? node : null;

    private void ShowInNote_Click(object sender, RoutedEventArgs e)
    {
        ShowInNote();
        // Its button goes away, and would take the keyboard along.
        MapScrollViewer.Focus();
    }

    private void ShowInNote()
    {
        if (NodeWithNote is not { } node) return;
        var above = FindParentNode(_root, node)?.Text ?? "";
        _ = MakeNote().ShowAsync(new(node.Id, places => places.FindBranch(node.Text, above, node.Children.Count > 0), node.LinkedNoteId, note =>
        {
            PushUndoSnapshot();
            node.LinkedNoteId = note;
            RebuildMap();
        }));
    }

    private NotePanel MakeNote()
    {
        if (_note is not null) return _note;
        _note = new NotePanel(Bar, ContentRoot, ListEdge, row: 2);
        _note.Changed += SyncNodeNote;
        _note.Changed += PlaceOffers;
        _note.Left += () => MapScrollViewer.Focus();
        return _note;
    }

    /// <summary>The chosen branch changed, or the note was opened or closed.</summary>
    private void SyncNodeNote()
    {
        if (_note is { IsOpen: true } && NodeWithNote is { } node && !node.Id.Equals(_note.Shows)) ShowInNote();
        var plate = _note is { IsOpen: true } || _isDraggingNode ? null : NodeWithNote;
        if (plate is null) { NodePlate.Visibility = Visibility.Collapsed; _plateNode = null; return; }
        var comes = !ReferenceEquals(_plateNode, plate);
        _plateNode = plate;
        PlaceNodePlate();
        if (!comes || NodePlate.Visibility != Visibility.Visible) return;
        NodePlate.Opacity = 0;
        UiMotion.Fade(NodePlate, 1, UiMotion.OpenMs, UiMotion.OutQuad);
    }

    /// <summary>The note takes its room from the map: a chosen branch that was in sight moves along with the edge.</summary>
    private void KeepNodeInSight(double before, double now)
    {
        if (ResizeHold.IsTrying || _note is not { IsOpen: true } || _selectedNode is null || !_layouts.TryGetValue(_selectedNode, out var at)) return;
        var right = (at.X + at.Width) * MapScaleTransform.ScaleX - MapScrollViewer.HorizontalOffset;
        if (right <= before && right + CanvasPadding > now) MapScrollViewer.ScrollToHorizontalOffset(MapScrollViewer.HorizontalOffset + right + CanvasPadding - now);
    }

    /// <summary>Beside its branch where no other branch is, as large at any zoom.</summary>
    private void PlaceNodePlate()
    {
        PlaceOffers();
        if (_plateNode is null || !_layouts.TryGetValue(_plateNode, out var at) || _zooming) { NodePlate.Visibility = Visibility.Collapsed; return; }
        NodePlate.Visibility = Visibility.Visible;
        NodePlate.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        var (size, view) = (NodePlate.DesiredSize, CurrentMapView);
        var node = Seen(at, view);
        var sight = new Rect(0, 0, MapScrollViewer.ViewportWidth, MapScrollViewer.ViewportHeight);
        if (!sight.IntersectsWith(node)) { NodePlate.Visibility = Visibility.Collapsed; return; }
        var spot = PlateBeside(node, at.Direction, size, sight, [.. _layouts.Values.Select(layout => Seen(layout, view)).Where(sight.IntersectsWith)], orOver: true)!.Value;
        (NodePlatePlace.X, NodePlatePlace.Y) = (Math.Round(spot.X), Math.Round(spot.Y));
    }

    private static Rect Seen(NodeLayout layout, MapView view) => new(layout.X * view.Zoom - view.OffsetX, layout.Y * view.Zoom - view.OffsetY, layout.Width * view.Zoom, layout.Height * view.Zoom);

    /// <summary>A place for a plate at one of its node's sides, where it covers none of what is there.</summary>
    /// <param name="orOver">Without such a place it covers something, rather than being left out.</param>
    private static Rect? PlateBeside(Rect node, int direction, Size size, Rect sight, List<Rect> taken, bool orOver)
    {
        var middle = node.Y + (node.Height - size.Height) / 2;
        var centre = node.X + (node.Width - size.Width) / 2;
        Point[] places = [new(node.Right + PlateGap, middle), new(node.X - PlateGap - size.Width, middle), new(centre, node.Bottom + PlateGap), new(centre, node.Y - PlateGap - size.Height)];
        if (direction < 0) (places[0], places[1]) = (places[1], places[0]);
        foreach (var place in places)
            if (new Rect(place, size) is var plate && sight.Contains(plate) && !taken.Exists(plate.IntersectsWith)) return plate;
        return orOver ? new Rect(new(Math.Clamp(places[0].X, 0, Math.Max(0, sight.Width - size.Width)), Math.Clamp(places[0].Y, 0, Math.Max(0, sight.Height - size.Height))), size) : null;
    }
}
