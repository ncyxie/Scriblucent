using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Scriblucent.Animations;
using Scriblucent.Icons;
using Scriblucent.Library;
using Scriblucent.Localization;
using Scriblucent.ViewModels;

namespace Scriblucent.Controls.PageTree;

public partial class PageTreeView
{
    // ---- Under the pointer -------------------------------------------------------------------
    // A hovered row shows the sidebar button's face (a real one: its fills, timings and pointer
    // light), and a page its fold chevron in place of its icon and its actions in place of its
    // count. Two of each are shared by every row: the row hovered, and the row just left fading.

    private sealed class Slot
    {
        public required Button Face;
        public required Grid Tools;
        public required Grid ToolsBody;
        public required Button Chevron;
        public required RotateTransform Turn;
        public required FrameworkElement Actions;
        public required Button More, Add;
        public PageRow? Row;
        public bool ShowsTools;
        /// <summary>The row's own parts this slot dimmed (given back when it leaves).</summary>
        public readonly List<FrameworkElement> Dimmed = [];
        /// <summary>The row's title, kept clear of the actions while they show.</summary>
        public FrameworkElement? Narrowed;
        public FrameworkElement? Pressed;
    }

    private Slot[] _slots = [];
    private Slot? _hover;

    private Slot MakeSlot(string faceName)
    {
        var face = (Button)List.Template.FindName(faceName, List);
        face.Visibility = Visibility.Collapsed;
        var style = (Style)FindResource("PageMiniButtonStyle");
        var turn = new RotateTransform();
        var chevron = new Button { Style = style, Content = new AppIcon { Kind = AppIconKind.ChevronDown, Width = 12, Height = 12, RenderTransformOrigin = new Point(.5, .5), RenderTransform = turn } };
        var more = new Button { Style = style, Content = new AppIcon { Kind = AppIconKind.MoreHorizontal, Width = 14, Height = 14 }, ToolTip = LocalizationService.GetString("MassSelectMoreActions") };
        var add = new Button { Style = style, Content = new AppIcon { Kind = AppIconKind.Plus, Width = 14, Height = 14 }, Margin = new Thickness(2, 0, 0, 0), ToolTip = LocalizationService.GetString("NewSubpage") };
        var actions = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) };
        actions.Children.Add(more); actions.Children.Add(add);
        var body = new Grid();
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(48) });
        body.ColumnDefinitions.Add(new ColumnDefinition());
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        body.Children.Add(chevron);
        Grid.SetColumn(actions, 2); body.Children.Add(actions);
        var tools = new Grid { Height = 32, Visibility = Visibility.Collapsed };
        tools.Children.Add(body);
        _over!.Children.Add(tools);
        var slot = new Slot { Face = face, Tools = tools, ToolsBody = body, Chevron = chevron, Turn = turn, Actions = actions, More = more, Add = add };
        chevron.Click += (_, e) => { e.Handled = true; if (slot.Row is { } row) Toggle(row); };
        more.Click += (_, e) =>
        {
            e.Handled = true;
            if (slot.Row is not { } row) return;
            if (row.Kind == PageRowKind.Group) OpenGroupMenu(row, more); else OpenMenu(row, more, PlacementMode.Bottom);
        };
        add.Click += (_, e) =>
        {
            e.Handled = true;
            if (slot.Row is not { } row) return;
            if (row.Kind == PageRowKind.Group) AddInGroup(row); else OpenNew(() => _vm!.Notes.CreateSubpage(row.Id));
        };
        return slot;
    }

    private static InteractionSurface? Surface(Button face)
    {
        face.ApplyTemplate();
        return face.Template?.FindName("SidebarButtonBorder", face) as InteractionSurface;
    }

    /// <summary>Shows a row as hovered (<paramref name="tools"/>: with its chevron and actions).</summary>
    /// <param name="takes">It is what the carried pages would go into: marked as such instead.</param>
    private void ShowHover(PageRow row, bool animate, bool tools = true, bool takes = false)
    {
        if (_slots.Length == 0 || _model is null) return;
        // Pages, and groups (as Notion's sections): a page or a group made, and their menus.
        var wantsTools = tools && (row.IsPage || row.Kind == PageRowKind.Group) && !_model.IsSelecting && _drag is null;
        if (_hover is { } same && ReferenceEquals(same.Row, row))
        {
            if (same.ShowsTools != wantsTools || (wantsTools && same.Turn.Angle != (row.Expanded ? 0 : -90)))
            { Reset(same); Take(same, row, wantsTools, animate: false); }
            return;
        }
        var leaving = _hover;
        var slot = ReferenceEquals(leaving, _slots[0]) ? _slots[1] : _slots[0];
        if (leaving is not null) Release(leaving, animate);
        Reset(slot);
        Take(slot, row, wantsTools, animate, takes);
    }

    private void Take(Slot slot, PageRow row, bool tools, bool animate, bool takes = false)
    {
        if (!Lay(slot.Face, row, _under)) { _hover = null; return; }
        _hover = slot; slot.Row = row; slot.ShowsTools = tools;
        slot.Face.Visibility = Visibility.Visible;
        if (takes) DropArea.Show(Surface(slot.Face)); else Surface(slot.Face)?.AnimateState(true, false, animate);
        var item = Container(row);
        var tracks = new List<RenderTransitionClock.Track>();
        void Fade(FrameworkElement element, double to)
        {
            var from = element.Opacity;
            if (animate && MotionPolicy.Enabled) tracks.Add(UiMotion.Track(140, UiMotion.OutCubic, from, to, value => element.Opacity = value));
            else element.Opacity = to;
        }
        if (tools && Lay(slot.Tools, row, _over))
        {
            var indent = row.Kind == PageRowKind.Page ? Math.Min(row.Depth, 12) * 16 : 0;
            slot.ToolsBody.Margin = new Thickness(indent, 0, 14, 0);
            // Only pages have others under them: to fold away, or to add.
            var folds = row.Kind == PageRowKind.Page && _model!.Nests;
            slot.Chevron.Visibility = folds ? Visibility.Visible : Visibility.Collapsed;
            slot.Turn.Angle = row.Expanded ? 0 : -90;
            slot.Tools.Visibility = Visibility.Visible;
            // A group's + makes a page in it; Ungrouped has no menu (it is no group to rename).
            var group = row.Kind == PageRowKind.Group;
            slot.Add.ToolTip = LocalizationService.GetString(group ? Kind.NewKey() : "NewSubpage");
            slot.Add.Visibility = group || _model!.Nests ? Visibility.Visible : Visibility.Collapsed;
            slot.More.Visibility = group && row.Id == Guid.Empty ? Visibility.Collapsed : Visibility.Visible;
            slot.More.ToolTip = LocalizationService.GetString(group ? "GroupOptions" : "MassSelectMoreActions");
            slot.Chevron.Opacity = 0; slot.Actions.Opacity = 0;
            if (folds) Fade(slot.Chevron, 1);
            Fade(slot.Actions, 1);
            if (folds && Part<FrameworkElement>(item, "Icon") is { } icon) { slot.Dimmed.Add(icon); Fade(icon, 0); }
            var room = 0.0;
            foreach (var name in (ReadOnlySpan<string>)["Count", "Due"])
                if (Part<FrameworkElement>(item, name) is { Visibility: Visibility.Visible } count)
                { slot.Dimmed.Add(count); Fade(count, 0); room += count.ActualWidth + count.Margin.Left + count.Margin.Right; }
            // The actions stand where the count was, and are wider: the title ends before them
            // (cut short, its ellipsis shows clear of them, not under them).
            slot.Actions.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            if (Part<FrameworkElement>(item, "Title") is { } title && slot.Actions.DesiredSize.Width > room)
            {
                var margin = title.Margin;
                title.Margin = new Thickness(margin.Left, margin.Top, slot.Actions.DesiredSize.Width - room, margin.Bottom);
                slot.Narrowed = title;
            }
        }
        if (row.IsHeader && Part<FrameworkElement>(item, "Chevron") is { } chevron)
        { slot.Dimmed.Add(chevron); Fade(chevron, 1); }
        if (tracks.Count > 0) UiMotion.Run(slot, tracks);
    }

    /// <summary>The pointer left a row: its face and tools fade, its own parts come back.</summary>
    private void Release(Slot slot, bool animate)
    {
        if (_hover == slot) _hover = null;
        Press(slot, false);
        Surface(slot.Face)?.AnimateState(false, false, animate && MotionPolicy.Enabled);
        if (!animate || !MotionPolicy.Enabled) { Reset(slot); return; }
        // The face fades on its own clock for as long; the slot is put away when both are done.
        var tracks = new List<RenderTransitionClock.Track> { UiMotion.Track(180, UiMotion.OutSine, 0, 1, _ => { }) };
        void Fade(FrameworkElement element, double to)
        { var from = element.Opacity; tracks.Add(UiMotion.Track(180, UiMotion.OutSine, from, to, value => element.Opacity = value)); }
        if (slot.Tools.Visibility == Visibility.Visible) { Fade(slot.Chevron, 0); Fade(slot.Actions, 0); }
        foreach (var part in slot.Dimmed) Fade(part, Rest(part));
        UiMotion.Run(slot, tracks, () => Reset(slot));
        slot.Row = null;
    }

    /// <summary>A slot put away at once: nothing of it shows, and the parts it dimmed are back.</summary>
    private void Reset(Slot slot)
    {
        UiMotion.Stop(slot);
        if (!ReferenceEquals(_hover, slot)) { slot.Face.Visibility = Visibility.Collapsed; slot.Row = null; }
        slot.Tools.Visibility = Visibility.Collapsed; slot.ShowsTools = false;
        foreach (var part in slot.Dimmed) part.ClearValue(OpacityProperty);
        slot.Dimmed.Clear();
        slot.Narrowed?.ClearValue(MarginProperty); slot.Narrowed = null;
    }

    /// <summary>The opacity an element has of its own (its style and triggers), apart from ours.</summary>
    private static double Rest(FrameworkElement element)
    {
        var now = element.Opacity; element.ClearValue(OpacityProperty);
        var rest = element.Opacity; element.Opacity = now; return rest;
    }

    private void HideHover(bool animate) { if (_hover is { } slot) Release(slot, animate); }

    /// <summary>A row's chevron and actions go (the row is folding, opening or being chosen).</summary>
    private void HideHoverTools()
    {
        if (_hover is not { ShowsTools: true } slot || slot.Row is not { } row) return;
        Reset(slot); Take(slot, row, tools: false, animate: false);
    }

    /// <summary>A pressed row: its face takes the sidebar's press, its content the same small give.</summary>
    private void Press(Slot slot, bool pressed)
    {
        if (pressed == (slot.Pressed is not null)) return;
        Surface(slot.Face)?.AnimateState(true, pressed);
        var content = pressed ? Part<FrameworkElement>(Container(slot.Row!), "Content") : slot.Pressed;
        slot.Pressed = pressed ? content : null;
        if (content is null || !MotionPolicy.Spatial) return;
        var scale = UiMotion.EnsureScale(content);
        double from = scale.ScaleX, to = pressed ? .985 : 1;
        UiMotion.Run(content, [UiMotion.Track(pressed ? 80 : 140, UiMotion.OutSine, from, to, value => scale.ScaleX = scale.ScaleY = value)]);
    }

    // ---- Pointer -----------------------------------------------------------------------------

    private sealed record Pressing(PageRow Row, Point At, Rect Bounds);
    private Pressing? _press;
    private PageRow? _otherPress;

    private bool InTools(object? source)
    {
        for (var node = source as DependencyObject; node is not null; node = node is Visual ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node))
        {
            if (ReferenceEquals(node, List)) return false;
            if (node is Button && _slots.Any(s => s.Tools.IsAncestorOf(node))) return true;
            if (_renameField is not null && ReferenceEquals(node, _renameField)) return true;
        }
        return false;
    }

    private void PointerDown(object sender, MouseButtonEventArgs e)
    {
        if (_model is null || InTools(e.OriginalSource)) return;
        EndRename(commit: true);
        var point = e.GetPosition(List);
        if (RowAt(point, gaps: false) is not { } hit || hit.Row.Kind == PageRowKind.Empty) { _press = null; return; }
        Keyboard.Focus(List); HideKeyRim(); _keyRow = hit.Row;
        _press = new Pressing(hit.Row, point, hit.Bounds);
        List.CaptureMouse();
        ShowHover(hit.Row, animate: true);
        if (_hover is { } slot) Press(slot, true);
        e.Handled = true;
    }

    private void PointerMove(object sender, MouseEventArgs e)
    {
        if (_model is null) return;
        var point = e.GetPosition(List);
        if (_drag is not null) { DragTo(point); return; }
        if (_press is { } press)
        {
            if (e.LeftButton == MouseButtonState.Pressed && press.Row.IsPage && (point - press.At).Length >= 6) BeginDrag(press, point);
            return;
        }
        if (e.LeftButton == MouseButtonState.Pressed) return;
        if (RowAt(point, gaps: false) is { } hit && hit.Row.Kind != PageRowKind.Empty) ShowHover(hit.Row, animate: true);
        else HideHover(animate: true);
    }

    private void PointerUp(object sender, MouseButtonEventArgs e)
    {
        var point = e.GetPosition(List);
        if (_drag is not null) { e.Handled = true; DropCarried(); return; }
        if (_press is not { } press) return;
        _press = null;
        if (_hover is { } slot) Press(slot, false);
        List.ReleaseMouseCapture();
        e.Handled = true;
        if (RowAt(point, gaps: false)?.Row is not { } over || !ReferenceEquals(over, press.Row)) return;
        Click(press.Row);
    }

    /// <summary>A click on a row: Shift chooses a range, Ctrl opens in a new tab behind; while
    /// choosing a click toggles; otherwise a page opens and a section folds.</summary>
    private void Click(PageRow row)
    {
        if (_model is null) return;
        var modifiers = Keyboard.Modifiers;
        if (row.IsHeader) { Toggle(row); return; }
        if (!row.IsPage) return;
        if (modifiers.HasFlag(ModifierKeys.Shift)) { _model.SelectRange(row.Id); return; }
        if (_model.IsSelecting) { _model.ToggleSelected(row.Id); return; }
        Activate(row, background: modifiers.HasFlag(ModifierKeys.Control));
    }

    private void OtherButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left || _model is null || InTools(e.OriginalSource)) return;
        _otherPress = RowAt(e.GetPosition(List), gaps: false)?.Row;
        if (e.ChangedButton == MouseButton.Middle && _otherPress is not null) e.Handled = true;
    }

    private void OtherButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left || _model is null) return;
        var row = RowAt(e.GetPosition(List), gaps: false)?.Row;
        var pressed = _otherPress; _otherPress = null;
        if (row is null || !ReferenceEquals(row, pressed)) return;
        if (e.ChangedButton == MouseButton.Middle && row.IsPage) { Activate(row, background: true); e.Handled = true; }
        else if (e.ChangedButton == MouseButton.Right && row.IsPage && _drag is null)
        { _keyRow = row; OpenMenu(row, List, PlacementMode.MousePoint); e.Handled = true; }
        else if (e.ChangedButton == MouseButton.Right && row.Kind == PageRowKind.Group && row.Id != Guid.Empty && _drag is null && _vm is not null)
        {
            UiMotion.OpenContextMenu(GroupActionMenu.Build(_vm, Kind, row.Id, Window.GetWindow(this)), List, PlacementMode.MousePoint);
            e.Handled = true;
        }
    }

    private void PointerLeft(object sender, MouseEventArgs e)
    {
        if (_press is null && _drag is null) HideHover(animate: true);
    }

    private void CaptureLost(object sender, MouseEventArgs e)
    {
        if (_drag is not null) CancelDrag();
        if (_press is not null) { _press = null; if (_hover is { } slot) Press(slot, false); }
    }

    // ---- Carrying pages ----------------------------------------------------------------------

    private sealed class Carrying
    {
        public required List<Guid> Pages;
        public bool FromFavorites;
        public required Border Ghost;
        public Vector Grip;
        public PageDrop Drop = PageDrop.None;
        public Behaviors.ItemDragScroll? Scroll;
        public DispatcherTimer? Unfold;
        public PageRow? UnfoldRow;
        /// <summary>Every carried page is a favorite already: said on the ghost over Favorites.</summary>
        public bool AllFavorite;
        public TextBlock? AlreadyFavorite;
        public TextBlock? Count;
        public double Width;
        public bool OverTrash;
    }

    /// <summary>The panel's Trash button: carried onto it, pages go to the trash.</summary>
    internal Button? TrashTarget { get; set; }

    private bool IsOverTrash(Point point)
        => TrashTarget is { IsVisible: true } trash && new Rect(trash.RenderSize).Contains(List.TranslatePoint(point, trash));

    /// <summary>Over Trash, its button is marked as taking it,
    /// the list holds still and the carried row is seen past the list's edge.</summary>
    private void ShowOverTrash(Carrying drag, bool over)
    {
        if (drag.OverTrash == over) return;
        drag.OverTrash = over;
        if (drag.Scroll is { } scroll) scroll.Paused = over;
        if (_over is not null) _over.ClipToBounds = !over;
        Canvas.SetZIndex(this, over ? 1 : 0);
        if (TrashTarget is { } trash) DropArea.Show(over ? Surface(trash) : null);
    }

    private Carrying? _drag;

    private void BeginDrag(Pressing press, Point point)
    {
        if (_model is null || _over is null) return;
        _press = null;
        if (_hover is { } pressed) Press(pressed, false);
        HideHover(animate: false);
        EndRename(commit: true);
        var fromFavorites = press.Row.Kind == PageRowKind.Favorite;
        var pages = new List<Guid> { press.Row.Id };
        if (!fromFavorites && _model.IsSelecting && _model.Selected.Contains(press.Row.Id))
        {
            // The chosen pages go together, in the order they are listed.
            var chosen = _model.Selected.ToHashSet();
            pages.AddRange(_model.Rows.Where(r => r.Kind == PageRowKind.Page && r.Id != press.Row.Id && chosen.Remove(r.Id)).Select(r => r.Id));
            pages.AddRange(chosen.Where(id => id != press.Row.Id));
        }
        var ghost = Ghost(press.Row, pages.Count, press.Bounds.Width);
        _over.Children.Add(ghost);
        var grid = (Grid)ghost.Child;
        _drag = new Carrying { Pages = pages, FromFavorites = fromFavorites, Ghost = ghost, Grip = press.At - press.Bounds.TopLeft,
            AllFavorite = !fromFavorites && pages.All(id => _model.Page(id)?.IsPinned == true),
            AlreadyFavorite = grid.Children.OfType<TextBlock>().FirstOrDefault(t => t.Name == "AlreadyFavorite"),
            Count = grid.Children.OfType<TextBlock>().FirstOrDefault(t => t.Name == "Count"), Width = ghost.Width };
        if (_viewer is not null)
            _drag.Scroll = new Behaviors.ItemDragScroll(_viewer, screen => { if (_drag is not null) DragTo(List.PointFromScreen(screen)); });
        Dispatcher.BeginInvoke(() => { if (_drag is not null) DragTo(Mouse.GetPosition(List)); }, DispatcherPriority.Loaded);
        DragTo(point);
    }

    /// <summary>A small copy of the carried row (with how many, when several) under the pointer.</summary>
    private Border Ghost(PageRow row, int count, double width)
    {
        var grid = new Grid { Height = 32 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(48) });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var icon = new AppIcon { Kind = row.Icon is string name && Enum.TryParse<AppIconKind>(name, out var kind) ? kind : AppIconKind.Notes };
        icon.SetResourceReference(StyleProperty, "SidebarNavIconStyle"); icon.SetResourceReference(ForegroundProperty, "TextColor");
        var title = new TextBlock { Text = row.Title, TextTrimming = TextTrimming.CharacterEllipsis };
        title.SetResourceReference(StyleProperty, "SidebarLabelTextStyle"); title.SetResourceReference(ForegroundProperty, "TextColor");
        Grid.SetColumn(title, 1);
        grid.Children.Add(icon); grid.Children.Add(title);
        if (count > 1)
        {
            var more = new TextBlock { Name = "Count", Text = count.ToString(), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 12, 0) };
            more.SetResourceReference(TextBlock.FontSizeProperty, "Type.Caption"); more.SetResourceReference(ForegroundProperty, "TextColorSecondary");
            Grid.SetColumn(more, 2); grid.Children.Add(more);
        }
        // Over Favorites, a page already in it says so (DragTo shows it).
        var already = new TextBlock { Name = "AlreadyFavorite", Text = LocalizationService.GetString("PageAlreadyFavorite"), VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(6, 0, 12, 0), Visibility = Visibility.Collapsed };
        already.SetResourceReference(TextBlock.FontSizeProperty, "Type.Caption"); already.SetResourceReference(ForegroundProperty, "TextColorSecondary");
        Grid.SetColumn(already, 2); grid.Children.Add(already);
        var ghost = new Border { Child = grid, Width = Math.Min(width, 220), Height = 32, Opacity = .8, IsHitTestVisible = false };
        ghost.SetResourceReference(Border.BackgroundProperty, "IconButtonHoverBackground");
        ghost.SetResourceReference(Border.CornerRadiusProperty, "Radius.Card");
        return ghost;
    }

    private void DragTo(Point point)
    {
        if (_drag is not { } drag || _model is null || _over is null) return;
        // Favorites, when empty, shows itself to take a page only once the page is carried to the
        // top of the list: shown at once it would push every row down under the pointer.
        if (!drag.FromFavorites && !_model.ShowsFavoritesDropZone && point.Y < 28 && (_viewer?.VerticalOffset ?? 0) <= 0)
        {
            _model.SetCarrying(true);
            Dispatcher.BeginInvoke(() => { if (_drag is not null) DragTo(Mouse.GetPosition(List)); }, DispatcherPriority.Loaded);
        }
        ShowOverTrash(drag, IsOverTrash(point));
        // The carried row trails the pointer, below and to its right, so the row it is over (and
        // the line or tint on it) stays in sight.
        // Over Trash, the panel's last row, it stands above the pointer: below is the window's edge.
        var at = List.TranslatePoint(new Point(point.X + 14, drag.OverTrash ? point.Y - 12 - drag.Ghost.Height : point.Y + 12), _over);
        Canvas.SetTop(drag.Ghost, at.Y);
        PageDrop drop = PageDrop.None;
        if (drag.OverTrash) { }
        else if (RowAt(point, gaps: true) is { } hit) drop = _model.ResolveDrop(_model.Rows.IndexOf(hit.Row), hit.Fraction, drag.Pages, drag.FromFavorites);
        else if (_model.Rows.Count > 0 && Bounds(_model.Rows[^1]) is { } last && point.Y >= last.Bottom)
            drop = _model.ResolveDrop(-1, 0, drag.Pages, drag.FromFavorites);
        else if (drag.FromFavorites) drop = new PageDrop(PageDropKind.Unfavorite);
        drag.Drop = drop;
        // Carried over Favorites when it is there already: said on the ghost, and its row there lit.
        var already = drag.AllFavorite && drop.Kind == PageDropKind.Favorite;
        if (drag.AlreadyFavorite is { } note && (note.Visibility == Visibility.Visible) != already)
        {
            note.Visibility = already ? Visibility.Visible : Visibility.Collapsed;
            if (drag.Count is { } count) count.Visibility = already ? Visibility.Collapsed : Visibility.Visible;
            drag.Ghost.Width = already ? Math.Max(drag.Width, 260) : drag.Width;
        }
        ShowDrop(drop, already ? _model.Rows.FirstOrDefault(r => r.Kind == PageRowKind.Favorite && r.Id == drag.Pages[0]) : null);
        // Kept inside the panel, so all it says can be read.
        Canvas.SetLeft(drag.Ghost, Math.Max(0, Math.Min(at.X, List.ActualWidth - drag.Ghost.Width - 8)));
        // Held over a folded page, it unfolds to take the page among its subpages.
        var folded = drop.Kind == PageDropKind.Nest && drop.RowIndex >= 0 && _model.Rows[drop.RowIndex] is { Kind: PageRowKind.Page, Expanded: false, ChildCount: > 0 } row ? row : null;
        if (!ReferenceEquals(folded, drag.UnfoldRow))
        {
            drag.Unfold?.Stop(); drag.UnfoldRow = folded; drag.Unfold = null;
            if (folded is not null)
            {
                drag.Unfold = new DispatcherTimer(TimeSpan.FromMilliseconds(600), DispatcherPriority.Input, (_, _) =>
                {
                    drag.Unfold?.Stop(); drag.Unfold = null;
                    if (!ReferenceEquals(_drag, drag) || !ReferenceEquals(drag.UnfoldRow, folded)) return;
                    _model.SetExpanded(folded, true);
                    if (MotionPolicy.Enabled) Dispatcher.BeginInvoke(() => SettleIn(folded), DispatcherPriority.Loaded);
                    Dispatcher.BeginInvoke(() => { if (_drag is not null) DragTo(Mouse.GetPosition(List)); }, DispatcherPriority.Loaded);
                }, Dispatcher);
                drag.Unfold.Start();
            }
        }
    }

    /// <summary>The one sign of where carried pages land: a line in the gap, indented to where
    /// they will sit, or the row they go into, marked. Nothing where they cannot go.</summary>
    private void ShowDrop(PageDrop drop, PageRow? lit = null)
    {
        if (_model is null || _dropLine is null || _over is null) return;
        var row = drop.RowIndex >= 0 && drop.RowIndex < _model.Rows.Count ? _model.Rows[drop.RowIndex] : null;
        if (drop.ShowsLine && row is not null && Bounds(row) is { } bounds)
        {
            var y = drop.LineBelow ? bounds.Bottom + 5 : bounds.Top - 5;
            var left = bounds.Left + 12 + Math.Min(drop.LineDepth, 12) * 16;
            var length = Math.Max(24, bounds.Right - 10 - left);
            _dropLine.Show((row, drop.LineBelow, drop.LineDepth), List.TranslatePoint(new Point(left + length / 2, y), _over), length, horizontal: true);
        }
        else _dropLine.Hide();
        if (!drop.TintsRow && _drag?.OverTrash != true) DropArea.Show(null);
        if (drop.TintsRow && row is not null) ShowHover(row, animate: true, tools: false, takes: true);
        // A page already in Favorites: its row there, lit as hovered, beside the line.
        else if (lit is not null) ShowHover(lit, animate: true, tools: false);
        else HideHover(animate: true);
    }

    private void DropCarried()
    {
        if (_drag is not { } drag || _model is null) return;
        var toTrash = drag.OverTrash;
        EndCarrying(drag);
        if (toTrash)
        {
            _model.SetCarrying(false);
            // Asked once the button has come up, as from the menu.
            Dispatcher.BeginInvoke(() => { if (Trash(drag.Pages) && _model is { IsSelecting: true } model) model.EndSelecting(); }, DispatcherPriority.Input);
            return;
        }
        try { _model.ApplyDrop(drag.Drop, drag.Pages); }
        catch (InvalidOperationException error) { ShowError(error); }
        finally { _model.SetCarrying(false); Refresh(); }
    }

    /// <summary>Escape (or lost capture) while carrying: nothing moves.</summary>
    private void CancelDrag()
    {
        if (_drag is not { } drag) return;
        EndCarrying(drag);
        _model?.SetCarrying(false);
    }

    private void EndCarrying(Carrying drag)
    {
        ShowOverTrash(drag, false);
        _drag = null;
        drag.Unfold?.Stop(); drag.Scroll?.Dispose();
        _over?.Children.Remove(drag.Ghost);
        _dropLine?.Hide(); DropArea.Show(null);
        HideHover(animate: false);
        if (List.IsMouseCaptured) List.ReleaseMouseCapture();
    }
}
