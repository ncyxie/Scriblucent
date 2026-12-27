using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Scriblucent.Animations;
using Scriblucent.Controls;
using Scriblucent.Icons;
using Scriblucent.Localization;
using Scriblucent.Models;
using Scriblucent.Services;
using Scriblucent.Services.AI;

namespace Scriblucent.Views;

/// <summary>What is new in the note, offered in the map itself: new branches where they would stand, and what no
/// longer fits marked, each with its answers beside it. Until it is taken nothing of it is part of the map.</summary>
public partial class MindMapPreviewWindow
{
    /// <summary>One thing to look at: the branch offered, or the node that no longer fits.</summary>
    private sealed class Offer(ReviewItem item, MindMapNode? branch, Guid node, Guid parent, FloatingCard plate)
    {
        public ReviewItem Item => item;
        public MindMapNode? Branch => branch;
        public Guid Node => node;
        public Guid Parent => parent;
        public FloatingCard Plate => plate;
        public Button? Note { get; init; }
        public bool Waits => item.IsTaken is null;
    }

    private readonly List<Offer> _offers = [];
    /// <summary>Its plate is there even where it covers something: the next to look at, or the one pointed at.</summary>
    private Offer? _offered;
    private bool _offersChanged, _offersAside;

    IReadOnlyList<SetPiece> IStudySetEditor.Pieces
    {
        get
        {
            var pieces = new List<SetPiece>();
            void Add(MindMapNode parent, string above)
            {
                foreach (var node in parent.Children.Where(node => !node.IsOffered))
                {
                    pieces.Add(new(node.Id, new StudyItem("", node.Text, "", "") { Kind = "NODE" }, above));
                    Add(node, node.Text);
                }
            }
            Add(_root, "");
            return pieces;
        }
    }

    IReadOnlyList<string> IStudySetEditor.Mains => [.. _root.Children.Where(node => !node.IsOffered).Select(node => node.Text)];

    void IStudySetEditor.ShowReview(Review? review)
    {
        if (review is null && _offers.Count == 0) return;
        if (_note?.Shows is ReviewItem) _note.Close();
        PutOffersAside();
        foreach (var offer in _offers) OfferPlates.Children.Remove(offer.Plate);
        _offers.Clear();
        _offered = null;
        if (review is not null)
        {
            InitializeWorkspaceMap();
            foreach (var item in review.Items) _offers.Add(MakeOffer(item));
            BringOffers();
            _offered = _offers.Find(offer => offer.Waits);
        }
        RebuildMap(animate: MapCanvas.IsVisible, moveNodes: true, grows: true);
        ShowOffered();
    }

    private Offer MakeOffer(ReviewItem item)
    {
        var line = new StackPanel { Orientation = Orientation.Horizontal };
        var plate = new FloatingCard { Content = line, Padding = new Thickness(3), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, RenderTransform = new TranslateTransform(), Visibility = Visibility.Collapsed };
        void Word(string key, bool taken)
        {
            var button = new Button { Content = LocalizationService.GetString(key) };
            button.SetResourceReference(StyleProperty, "QuietWordButtonStyle");
            if (!taken) button.SetResourceReference(Control.ForegroundProperty, "TextColorSecondary");
            button.Click += (_, _) => Decide(item, taken);
            line.Children.Add(button);
        }
        Button? note = null;
        void InNote(MindMapNode? above)
        {
            if (Bar.NoteFor(null) is null) return;
            note = new Button { Content = new AppIcon { Kind = AppIconKind.Notes, Width = 16, Height = 16 }, ToolTip = LocalizationService.GetString("ShowInNote"), Width = 32, Padding = new Thickness(0) };
            note.SetResourceReference(StyleProperty, "ShowInNoteButtonStyle");
            System.Windows.Automation.AutomationProperties.SetName(note, LocalizationService.GetString("ShowInNote"));
            note.Click += (_, _) =>
            {
                // The note follows the chosen branch, and this is another.
                ClearSelectedNodes();
                ApplyNodeSelectionVisuals();
                MakeNote().Toggle(NoteQuestion.Of(item, above?.Text ?? ""));
            };
            line.Children.Add(note);
        }

        Offer offer;
        if (item.Finding.Update is { Old: { } old } update)
        {
            var says = new TextBlock { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 4, 6, 4), MaxWidth = 260, TextWrapping = TextWrapping.Wrap };
            says.SetResourceReference(TextBlock.FontSizeProperty, "Type.Body");
            says.SetResourceReference(TextBlock.ForegroundProperty, "TextColor");
            says.Inlines.Add(LocalizationService.GetString("NewsNoteSays") + " ");
            says.Inlines.Add(new System.Windows.Documents.Run(update.Item.Answer) { FontWeight = FontWeights.SemiBold });
            line.Children.Add(says);
            Word("NewsUpdate", true); Word("NewsKeep", false);
            InNote(FindNodeById(_root, old.Id) is { } node ? FindParentNode(_root, node) : null);
            offer = new(item, null, old.Id, Guid.Empty, plate) { Note = note };
        }
        else
        {
            var more = item.Finding.Branch!;
            MindMapNode Made(string text, IEnumerable<MindMapNode> children) => new() { Text = text, IsOffered = true, Children = [.. children] };
            var ideas = more.Ideas.Select(idea => Made(idea.Text, idea.Details.Select(detail => Made(detail, [])))).ToList();
            var branch = more.Under is null ? Made(more.Main, ideas) : ideas[0];
            Word("Add", true); Word("NewsSkip", false);
            InNote(null);
            offer = new(item, branch, branch.Id, more.Under ?? Guid.Empty, plate) { Note = note };
        }
        item.PropertyChanged += (_, _) => QueueOffers();
        plate.MouseEnter += (_, _) => { _offered = offer; PlaceOffers(); };
        OfferPlates.Children.Add(plate);
        return offer;
    }

    private void Decide(ReviewItem item, bool taken)
    {
        item.Decide(taken);
        // Its plate goes away, and would take the keyboard along.
        MapScrollViewer.Focus();
        if (taken) return;
        var text = item.Finding.Update?.Old!.Item.Answer ?? _offers.Find(offer => offer.Item == item)?.Branch?.Text ?? "";
        Undone.Show(LocalizationService.GetString(item.Finding.Update is null ? "NewsSkipped" : "NewsKept"), text, () => item.Decide(null));
    }

    Action IStudySetEditor.Take(ReviewItem item)
    {
        PushUndoSnapshot();
        if (item.Finding.Update is { } update)
        {
            if (FindNodeById(_root, update.Old!.Id) is not { } node) return () => { };
            var was = node.Text;
            node.Text = update.Item.Answer;
            NotifyEdited();
            return () => { if (FindNodeById(_root, node.Id) is { } there) { PushUndoSnapshot(); there.Text = was; NotifyEdited(); } };
        }
        var branch = _offers.Find(offer => offer.Item == item)!.Branch!;
        foreach (var node in EnumerateAllNodes(branch)) node.IsOffered = false;
        NotifyEdited();
        return () =>
        {
            if (FindNodeById(_root, branch.Id) is not { } there) return;
            PushUndoSnapshot();
            FindParentNode(_root, there)?.Children.Remove(there);
            foreach (var node in EnumerateAllNodes(branch)) node.IsOffered = true;
            NotifyEdited();
        };
    }

    /// <summary>Branches still offered stand in the map, those left do not. After an undo the map is made of
    /// new nodes, which they join again.</summary>
    private void BringOffers()
    {
        foreach (var offer in _offers)
        {
            if (offer.Branch is not { IsOffered: true } branch) continue;
            if ((offer.Parent == Guid.Empty ? _root : FindNodeById(_root, offer.Parent)) is not { } parent) continue;
            var there = parent.Children.Contains(branch);
            if (offer.Waits && !there)
            {
                parent.Children.Add(branch);
                ExpandPathTo(_root, branch);
            }
            else if (!offer.Waits && there) parent.Children.Remove(branch);
        }
    }

    private void PutOffersAside()
    {
        foreach (var node in EnumerateAllNodes(_root).ToList()) node.Children.RemoveAll(child => child.IsOffered);
    }

    /// <summary>The map as it is, for a file.</summary>
    private IDisposable? WithoutOffers()
    {
        if (_offers.Count == 0) return null;
        _offersAside = true;
        PutOffersAside();
        RebuildMap(animate: false);
        return new Deferred(() => { BringOffers(); _offersAside = false; RebuildMap(animate: false); });
    }

    private sealed class Deferred(Action action) : IDisposable { public void Dispose() => action(); }

    /// <summary>All of them taken at once are drawn once.</summary>
    private void QueueOffers()
    {
        if (_offersChanged) return;
        _offersChanged = true;
        Dispatcher.BeginInvoke(() =>
        {
            _offersChanged = false;
            if (_workspaceDisposed || _offers.Count == 0) return;
            BringOffers();
            if (_offered is not { Waits: true })
            {
                var next = _offers.FindIndex(offer => offer == _offered);
                _offered = _offers.Skip(next + 1).Concat(_offers).FirstOrDefault(offer => offer.Waits);
            }
            RebuildMap(animate: MapCanvas.IsVisible, moveNodes: true, grows: true);
            ShowOffered();
        }, DispatcherPriority.Render);
    }

    /// <summary>The map moves only when the next one is out of sight.</summary>
    private void ShowOffered() => Dispatcher.BeginInvoke(() =>
    {
        if (_offered is { Waits: true } offer && NodeOf(offer) is { } node && _layouts.TryGetValue(node, out var at))
        {
            var view = CurrentMapView;
            var seen = Seen(at, view);
            if (seen.X < 0 || seen.Y < 0 || seen.Right > MapScrollViewer.ViewportWidth || seen.Bottom > MapScrollViewer.ViewportHeight) CenterViewOnLayout(at);
        }
        PlaceOffers();
    }, DispatcherPriority.Loaded);

    private MindMapNode? NodeOf(Offer offer) => offer.Branch ?? FindNodeById(_root, offer.Node);

    /// <summary>Beside their nodes, each where it covers nothing; without such a place only the one looked at
    /// shows its answers, and the others when they are pointed at.</summary>
    private void PlaceOffers()
    {
        if (_offers.Count == 0 || _offersAside) return;
        var view = CurrentMapView;
        var sight = new Rect(0, 0, MapScrollViewer.ViewportWidth, MapScrollViewer.ViewportHeight);
        var taken = _zooming || _isDraggingNode ? [] : _layouts.Values.Select(layout => Seen(layout, view)).Where(sight.IntersectsWith).ToList();
        foreach (var offer in _offers.OrderBy(offer => offer != _offered))
        {
            // The person took the branch it is about away.
            if (offer.Waits && FindNodeById(_root, offer.Node) is null) offer.Item.Decide(false);
            offer.Note?.Tag = ReferenceEquals(_note?.Shows, offer.Item);
            var at = default(Rect?);
            if (offer.Waits && !_zooming && !_isDraggingNode && NodeOf(offer) is { } node && _layouts.TryGetValue(node, out var layout) && Seen(layout, view) is var seen && sight.IntersectsWith(seen))
            {
                offer.Plate.Visibility = Visibility.Visible;
                offer.Plate.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                at = PlateBeside(seen, layout.Direction, offer.Plate.DesiredSize, sight, taken, orOver: offer == _offered);
            }
            offer.Plate.Visibility = at is null ? Visibility.Collapsed : Visibility.Visible;
            if (at is not { } place) continue;
            Panel.SetZIndex(offer.Plate, offer == _offered ? 1 : 0);
            var spot = (TranslateTransform)offer.Plate.RenderTransform;
            (spot.X, spot.Y) = (Math.Round(place.X), Math.Round(place.Y));
            taken.Add(place);
        }
    }

    private bool IsOutdated(MindMapNode node) => _offers.Exists(offer => offer.Branch is null && offer.Waits && offer.Node == node.Id);

    /// <summary>A branch only offered: a dashed rim, and nothing can be done to it but take or leave it.</summary>
    private void MarkOffered(Border border, Grid content, MindMapNode node)
    {
        border.BorderBrush = Brushes.Transparent;
        border.SetResourceReference(Border.BackgroundProperty, "AccentPrimarySubtle");
        border.Cursor = null;
        var radius = Math.Min(border.CornerRadius.TopLeft, border.Height / 2);
        var rim = new Rectangle
        {
            StrokeThickness = 1.5, StrokeDashArray = [4, 3], RadiusX = radius, RadiusY = radius, IsHitTestVisible = false,
            Margin = new Thickness(-CardPaddingX - 1, -CardPaddingY - 1, -CardPaddingX - 1, -CardPaddingY - 1)
        };
        rim.SetResourceReference(Shape.StrokeProperty, "AccentRimBrush");
        Grid.SetRowSpan(rim, 2);
        content.Children.Add(rim);
        border.MouseEnter += (_, _) => PointAt(node);
    }

    private void PointAt(MindMapNode node)
    {
        if (_offers.Find(offer => offer.Waits && (offer.Node == node.Id || offer.Branch is { } branch && EnumerateAllNodes(branch).Contains(node))) is not { } offer || offer == _offered) return;
        _offered = offer;
        PlaceOffers();
    }
}
