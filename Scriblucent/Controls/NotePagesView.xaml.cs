using Row = Scriblucent.ViewModels.PageNavigatorModel.Row;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Scriblucent.Animations;
using Scriblucent.Models;
using Scriblucent.Services;
using Scriblucent.ViewModels;
using Scriblucent.Localization;

namespace Scriblucent.Controls;

public partial class NotePagesView : UserControl
{
    private MainViewModel? _vm;
    private MainViewModel? _boundLibrary;
    private bool _queued;
    private Point _start;
    private Guid? _drag;
    private string _pickerQuery = "";
    private Scriblucent.Behaviors.ItemDragScroll? _dragScroll;
    private Border? _dropSurface;
    private readonly bool _picker;
    private HashSet<Guid> _excluded = [];
    internal Action<Guid?>? Pick;
    private PageNavigatorModel? _model;
    private Guid? _revealId;
    internal event Action<Guid>? PageOpened;
    internal event Action? SelectionChanged;
    internal PageNavigatorModel? Navigator => _model;
    /// <summary>Keyboard focus to the list itself (not a row: no focus rim until keys move it).</summary>
    internal void FocusList() => Dispatcher.BeginInvoke(() => { if (Rows.IsVisible) Keyboard.Focus(Rows); }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
    internal void Search(string query) { _pickerQuery=query; if(_model is not null) { _model.Query=query; Refresh(); } }
    internal void Reveal(Guid id) { _revealId=id; if(_model is not null) { _model.Reveal(id); if(TreeRow(id) is { } row) Rows.ScrollIntoView(row); } }
    /// <summary>A page's row in the tree (a favourite is listed twice; its place is the tree's).</summary>
    private Row? TreeRow(Guid id) => _model?.Rows.FirstOrDefault(r => r.Page.Id == id && !r.IsFavorite && !r.IsGroup) ?? _model?.Rows.FirstOrDefault(r => r.Page.Id == id && !r.IsGroup);
    public NotePagesView() : this(false) { }
    internal NotePagesView(bool picker)
    {
        _picker = picker; InitializeComponent();
        Loaded += (_, _) => Attach(); Unloaded += (_, _) => Detach(); DataContextChanged += (_, _) => { if (IsLoaded) Attach(); };
        Rows.ContextMenu = new ContextMenu();
    }
    private void Attach()
    {
        Detach(); _vm = DataContext as MainViewModel; if (_vm is null) return;
        if(!ReferenceEquals(_boundLibrary,_vm)) { _boundLibrary=_vm;_model = new PageNavigatorModel(_vm) { Excluded=_excluded, Query=_pickerQuery, ShowsFavorites=!_picker };_model.Changed += () => { SelectionChanged?.Invoke(); QueuePlate(); }; } Rows.ItemsSource=_model!.Rows;
        CollectionSelectionFrame.SetSelection(Rows,_picker ? null : _model);
        _vm.PageTreeChanged += Changed; _vm.PropertyChanged += PropertyChanged; Refresh(); if(_revealId is Guid id) _model.Reveal(id);
        if (FindScroll(Rows) is { } viewer)
        {
            Scriblucent.Behaviors.SmoothScrollBehavior.SetIsEnabled(viewer,true);
            viewer.ScrollChanged -= RowsScrolled; viewer.ScrollChanged += RowsScrolled;
        }
        Rows.SizeChanged -= RowsResized; Rows.SizeChanged += RowsResized;
        QueuePlate();
    }
    private void RowsResized(object sender, SizeChangedEventArgs e) => EndGlide();
    private void Detach() { _dragScroll?.Dispose(); _dragScroll = null; if (_vm is not null) { _vm.PageTreeChanged -= Changed; _vm.PropertyChanged -= PropertyChanged; } _vm = null; }
    private void PropertyChanged(object? sender, PropertyChangedEventArgs e)
    { if (e.PropertyName is "NotesView") Changed(sender, EventArgs.Empty); }
    private void Changed(object? sender, EventArgs e)
    {
        if (_queued) return; _queued = true;
        Dispatcher.BeginInvoke(() => { _queued = false; if (_vm is not null) Refresh(); }, System.Windows.Threading.DispatcherPriority.Background);
    }
    private void Refresh()
    {
        if (_model is null) return;
        _model.Refresh();
    }

    private Row? At(DependencyObject? element)
    {
        while (element is not null && element is not ListBoxItem) element = element is System.Windows.Media.Visual || element is System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(element) : element is ContentElement content ? ContentOperations.GetParent(content) : null;
        return (element as ListBoxItem)?.DataContext as Row;
    }
    private void ExpandRow(object sender, RoutedEventArgs e)
    {
        if (_vm is null || (sender as FrameworkElement)?.DataContext is not Row row) return;
        var opening=!row.Expanded;
        _model?.ToggleExpansion(row);
        if(opening && Scriblucent.Animations.MotionPolicy.Enabled) Dispatcher.BeginInvoke(()=>RevealChildren(row),System.Windows.Threading.DispatcherPriority.Loaded); e.Handled = true;
    }
    private void RevealChildren(Row parent)
    {
        if(_model is null)return;
        // Subpages unfold out of their parent: each settles down into place a beat after the one above.
        int start=_model.Rows.IndexOf(parent)+1, order=0;
        foreach(var row in _model.Rows.Skip(start).TakeWhile(r=>!r.IsGroup && (parent.IsGroup || r.Depth>parent.Depth)).Take(10))
        {
            if(Rows.ItemContainerGenerator.ContainerFromItem(row) is not ListBoxItem item)continue;
            var delay=18*order++;
            item.BeginAnimation(OpacityProperty,Settle(0,1,delay));
            if(MotionPolicy.Spatial) { var move=new TranslateTransform();item.RenderTransform=move; move.BeginAnimation(TranslateTransform.YProperty,Settle(-6,0,delay)); }
        }
    }
    /// <summary>Holds <paramref name="from"/> through the delay, then eases to <paramref name="to"/>.</summary>
    private static System.Windows.Media.Animation.DoubleAnimationUsingKeyFrames Settle(double from, double to, int delayMs)
    {
        var settle = new System.Windows.Media.Animation.DoubleAnimationUsingKeyFrames { FillBehavior = System.Windows.Media.Animation.FillBehavior.Stop };
        settle.KeyFrames.Add(new System.Windows.Media.Animation.DiscreteDoubleKeyFrame(from, System.Windows.Media.Animation.KeyTime.FromTimeSpan(TimeSpan.Zero)));
        settle.KeyFrames.Add(new System.Windows.Media.Animation.DiscreteDoubleKeyFrame(from, System.Windows.Media.Animation.KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(delayMs))));
        settle.KeyFrames.Add(new System.Windows.Media.Animation.EasingDoubleKeyFrame(to, System.Windows.Media.Animation.KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(delayMs + 200)), UiMotion.OutCubic));
        return settle;
    }
    private void Open(Row row)
    {
        if(row.IsGroup) { _model?.ToggleExpansion(row); return; }
        if (_picker) { Pick?.Invoke(row.Page.Id); return; }
        if (Application.Current.MainWindow is MainWindow host && _vm is not null) { host.OpenNoteById(_vm,row.Page.Id); _model?.Reveal(row.Page.Id); PageOpened?.Invoke(row.Page.Id); }
    }
    private void PointerDown(object sender, MouseButtonEventArgs e)
    {
        _start = e.GetPosition(this);
        var row = At(e.OriginalSource as DependencyObject);
        _drag = row is { IsGroup:false } page ? page.Page.Id : null;
        _dragFromFavorites = row?.IsFavorite == true;
    }
    private void PointerMove(object sender, MouseEventArgs e)
    {
        if (_picker || _drag is not Guid id || e.LeftButton != MouseButtonState.Pressed || (e.GetPosition(this)-_start).Length < 6) return;
        _drag = null;
        var viewer = FindScroll(Rows);
        using var scroll = viewer is null ? null : new Scriblucent.Behaviors.ItemDragScroll(viewer,_ => { });
        _dragScroll = scroll;
        var data = new DataObject(PageFormat, id);
        if (_dragFromFavorites) data.SetData(FromFavoritesFormat, true);
        // While a page is carried, Favorites shows itself (empty if need be) to take it.
        if (!_dragFromFavorites && _model is { ShowsFavorites: true } model) { model.ShowsFavoritesDropZone = true; model.Refresh(); }
        try { DragDrop.DoDragDrop(Rows, data, DragDropEffects.Move); }
        finally
        {
            _dragScroll = null; ClearDrop();
            if (_model is { ShowsFavoritesDropZone: true } shown) { shown.ShowsFavoritesDropZone = false; shown.Refresh(); }
        }
    }
    private void PointerUp(object sender, MouseButtonEventArgs e) => _drag = null;

    /// <summary>A row was clicked: a page opens, a group folds. Choosing several pages is the
    /// selection frame's (Ctrl or Shift, or while choosing), which takes the press first.</summary>
    private void RowClick(object sender, RoutedEventArgs e)
    {
        _drag = null;
        if (_vm is null || (sender as FrameworkElement)?.DataContext is not Row row) return;
        // Chosen, not focused: the focus rim belongs to keyboard travel, as on the app's buttons.
        Rows.SelectedItem = row;
        // While choosing several pages a click anywhere on a page toggles it; Ctrl or Shift
        // starts choosing (or extends it) instead of opening the page.
        var shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift); var ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control);
        if (!row.IsGroup && !_picker && _model is { } model && (model.IsActive || shift || ctrl))
        {
            if (!model.IsActive) model.Begin();
            model.Toggle(row.Page.Id, shift, ctrl);
            return;
        }
        Open(row);
    }

    private void RowHover(object sender, MouseEventArgs e) { if (sender is Button row) ShowRowDetails(row, row.IsMouseOver, animate: true); }
    // A recycled row takes on another page: its details follow the pointer as they stand.
    private void RowRecycled(object sender, DependencyPropertyChangedEventArgs e) { if (sender is Button row) ShowRowDetails(row, row.IsMouseOver, animate: false); }

    /// <summary>Under the pointer a page's icon gives way to its fold chevron (when it has
    /// subpages) and its folded count to its actions; a group shows its chevron.</summary>
    private void ShowRowDetails(Button button, bool hovered, bool animate)
    {
        if (button.DataContext is not Row row || button.Content is not FrameworkElement content) return;
        var icon = content.FindName("IconSlot") as FrameworkElement;
        var chevron = content.FindName("Chevron") as FrameworkElement;
        var count = content.FindName("Count") as FrameworkElement;
        var actions = content.FindName("Actions") as FrameworkElement;
        // While several pages are being chosen, a hover reveals nothing: the checkbox is the row's control.
        var choosing = _model?.IsActive == true && !row.IsGroup;
        var acting = hovered && !_picker && !row.IsGroup && !choosing;
        var folding = row.IsGroup ? hovered || !row.Expanded : hovered && row.Children > 0 && !choosing;
        var tracks = new List<(FrameworkElement Element, double To)>();
        if (icon is not null) tracks.Add((icon, folding ? 0 : 1));
        if (chevron is not null) tracks.Add((chevron, folding ? 1 : 0));
        if (count is not null && !row.IsGroup) tracks.Add((count, acting ? 0 : 1));
        if (actions is not null) { if (acting) actions.Visibility = Visibility.Visible; tracks.Add((actions, acting ? 1 : 0)); }
        void Settle() { if (actions is not null && !acting) actions.Visibility = Visibility.Collapsed; }
        if (!animate || !MotionPolicy.Enabled)
        {
            UiMotion.Stop(content);
            foreach (var (element, to) in tracks) element.Opacity = to;
            Settle();
            return;
        }
        UiMotion.Run(content,
            tracks.Select(t => { var from = t.Element.Opacity; return UiMotion.Track(hovered ? 140 : 180, hovered ? UiMotion.OutCubic : UiMotion.OutSine, from, t.To, value => t.Element.Opacity = value); }).ToList(),
            Settle);
    }

    private void RowMore(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (_vm is null || sender is not Button button || button.DataContext is not Row row || row.IsGroup) return;
        Rows.SelectedItem = row;
        var menu = new ContextMenu();
        FillMenu(menu, row);
        UiMotion.OpenContextMenu(menu, button);
    }

    private void RowAddSubpage(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (_vm is null || (sender as FrameworkElement)?.DataContext is not Row row || row.IsGroup) return;
        try
        {
            var page = _vm.CreateSubpage(row.Page.Id);
            _vm.ExpandedNotePages.Add(row.Page.Id); _vm.SavePagePreferences();
            if (Application.Current.MainWindow is MainWindow host) host.EditorWorkspace.OpenNote(page);
            PageOpened?.Invoke(page.Document.Id);
        }
        catch (System.IO.IOException error) { ShowError(error); }
    }

    // ---- The open page's plate. At rest it is the row's own (RestPlate in the row template), so
    // it travels with its row on every frame of a scroll. When the open page changes, one surface
    // behind the rows glides from the old row to the new, as the main sidebar's plate glides
    // between its destinations (SidebarNavMotionBehavior), then hands over to the new row's own.
    private FrameworkElement? _plate;
    private Guid? _plateFor;
    private FrameworkElement? _heldRest;
    private bool _plateQueued, _ending;

    private void QueuePlate()
    {
        if (_plateQueued) return; _plateQueued = true;
        Dispatcher.BeginInvoke(() => { _plateQueued = false; PlacePlate(); }, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    private void PlacePlate()
    {
        if (_picker || _model is null || !IsLoaded) return;
        _plate ??= Rows.Template?.FindName("CurrentPlate", Rows) as FrameworkElement;
        if (_plate is null || VisualTreeHelper.GetParent(_plate) is not FrameworkElement layer) return;
        var row = _model.Rows.FirstOrDefault(r => r.IsCurrent && !r.IsFavorite) ?? _model.Rows.FirstOrDefault(r => r.IsCurrent);
        var previous = _plateFor; _plateFor = row?.Page.Id;
        if (row is null || previous is not Guid from || from == row.Page.Id || !MotionPolicy.Spatial) { EndGlide(); return; }
        var start = TreeRow(from) is { } old ? RowFace(old) : null;
        var end = RowFace(row);
        EndGlide();
        if (start is not { IsVisible: true } || end is not { IsVisible: true } || end.ActualHeight <= 0) return;
        var a = start.TranslatePoint(new Point(), layer); var b = end.TranslatePoint(new Point(), layer);
        var move = UiMotion.EnsureTranslate(_plate);
        _plate.RenderTransformOrigin = new Point(.5, .5);
        _plate.Width = end.ActualWidth; _plate.Height = end.ActualHeight;
        ((SidebarSelectionSurface)_plate).PaintedWidth = end.ActualWidth;
        move.X = b.X; move.Y = a.Y;
        _plate.Visibility = Visibility.Visible;
        // The new row's own plate waits under the gliding one until it lands.
        _heldRest = RestPlate(end); if (_heldRest is not null) _heldRest.Opacity = 0;
        SurfaceMotion.AnimateTracks(_plate, MotionChannel.Navigation,
            [new(move, TranslateTransform.YProperty, b.Y, true),
             new(UiMotion.EnsureScale(_plate), ScaleTransform.ScaleYProperty, 1, true, 1.025, 1)], 220, UiMotion.InOutCubic, EndGlide);
    }

    /// <summary>The glide is over (landed, or overtaken by a scroll): the row's own plate shows.</summary>
    private void EndGlide()
    {
        if (_ending || _plate is null) return;
        _ending = true;
        try
        {
            SurfaceMotion.Stop(_plate, MotionChannel.Navigation);
            _plate.Visibility = Visibility.Collapsed;
            _heldRest?.ClearValue(OpacityProperty); _heldRest = null;
        }
        finally { _ending = false; }
    }

    /// <summary>The row's own surface, the plate's size and place.</summary>
    private FrameworkElement? RowFace(Row row)
    {
        if (Rows.ItemContainerGenerator.ContainerFromItem(row) is not ListBoxItem item) return null;
        return CollectionSelectionFrame.Descendants(item).OfType<Button>().FirstOrDefault(b => b.Name == "RowButton");
    }

    private static FrameworkElement? RestPlate(FrameworkElement face)
        => (VisualTreeHelper.GetParent(face) as Panel)?.Children.OfType<SidebarSelectionSurface>().FirstOrDefault();

    // The glide is measured in the list's still frame; rows that move under it end it.
    private void RowsScrolled(object sender, ScrollChangedEventArgs e) { if (_plate?.Visibility == Visibility.Visible) EndGlide(); }
    private void NavigateKey(object sender, KeyEventArgs e)
    {
        if (_vm is null || Rows.SelectedItem is not Row row) return;
        if (e.Key == Key.F2 && !_picker && !row.IsGroup) { Rename(row.Page); e.Handled = true; return; }
        if (e.Key == Key.Escape) { _model!.End(); e.Handled = true; return; }
        if (e.Key == Key.A && Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) { _model!.Begin(); _model!.SelectAll(); e.Handled = true; return; }
        if(row.IsGroup) { if(e.Key is Key.Enter or Key.Left or Key.Right) { _model?.ToggleExpansion(row);e.Handled=true; } return; }
        if (e.Key == Key.Enter) Open(row);
        else if (e.Key is Key.Right or Key.Left)
        {
            Guid? focus = null;
            if (e.Key == Key.Right)
            { if (row.Expanded) focus = _vm.PageHierarchy().Children(row.Page.Id).FirstOrDefault()?.Id; else _vm.ExpandedNotePages.Add(row.Page.Id); }
            else
            { if (row.Expanded) _vm.ExpandedNotePages.Remove(row.Page.Id); else focus = row.Page.ParentNoteId; }
            _vm.SavePagePreferences(); Refresh();
            if (focus is Guid id) { Rows.SelectedItem = TreeRow(id); Rows.ScrollIntoView(Rows.SelectedItem); }
        }
        else if (!_picker && e.Key == Key.Delete) { if (_model?.IsActive == true) TrashSelection(); else Trash(row.Page.Id); }
        else return;
        e.Handled = true;
    }
    private static ScrollViewer? FindScroll(DependencyObject element)
    {
        if (element is ScrollViewer viewer) return viewer;
        for (var i=0;i<VisualTreeHelper.GetChildrenCount(element);i++) if (FindScroll(VisualTreeHelper.GetChild(element,i)) is { } found) return found;
        return null;
    }
    private Border? _dropLine;
    private void ClearDrop()
    {
        if (_dropLine is not null) { _dropLine.Visibility = Visibility.Collapsed; _dropLine = null; }
        if (_dropSurface is not null) { _dropSurface.ClearValue(Border.BorderBrushProperty); _dropSurface.ClearValue(Border.BorderThicknessProperty); _dropSurface = null; }
    }
    private const string PageFormat = "Scriblucent.Page", FromFavoritesFormat = "Scriblucent.PageFromFavorites";
    private bool _dragFromFavorites;
    private enum DropKind { None, Favorite, Unfavorite, Nest, Before, After, GroupTop, Top }
    private readonly record struct DropPlan(DropKind Kind, Thickness Rim, Guid? Anchor = null, bool After = false);

    /// <summary>What a carried page does where it would land. Favorites holds shortcuts, as in
    /// Notion's sidebar: a page dropped into it becomes a favourite and a favourite carried out of
    /// it stops being one; either way the page itself stays where it is. Elsewhere the page moves:
    /// into a page, beside it (its upper or lower edge), or to a group's top level.</summary>
    private DropPlan DropFor(Guid id, bool fromFavorites, Row? row, double y, double height)
    {
        if (_vm is null) return new(DropKind.None, default);
        // Favorites is a list: the page goes in at a line, above or below the favourite under the
        // pointer (first, under the header), and a favourite carried within it moves to that line.
        if (row is { IsFavoritesHeader: true }) return new(DropKind.Favorite, new Thickness(0, 0, 0, 2), FirstFavorite(), false);
        if (row is { IsFavorite: true })
        {
            if (row.Page.Id == id) return new(DropKind.None, default);
            var below = y >= height / 2;
            return new(DropKind.Favorite, below ? new Thickness(0, 0, 0, 2) : new Thickness(0, 2, 0, 0), row.Page.Id, below);
        }
        if (fromFavorites) return new(DropKind.Unfavorite, default);
        var edge = row is not null && (y < 11 || y > height - 11);
        Guid? parent = row is null || row.IsGroup ? null : edge ? row.Page.ParentNoteId : row.Page.Id;
        if (row?.Page.Id == id || !_vm.PageHierarchy().CanMove(id, parent)) return new(DropKind.None, default);
        var kind = row is null ? DropKind.Top : row.IsGroup ? DropKind.GroupTop : !edge ? DropKind.Nest : y < 11 ? DropKind.Before : DropKind.After;
        return new(kind, edge ? new Thickness(0, y < 11 ? 2 : 0, 0, y < 11 ? 0 : 2) : new Thickness(2));
    }
    private Guid? FirstFavorite() => _model?.Rows.FirstOrDefault(r => r.IsFavorite)?.Page.Id;
    private List<Guid> ShownFavorites() => _model?.Rows.Where(r => r.IsFavorite).Select(r => r.Page.Id).ToList() ?? [];

    private void ApplyDrop(Guid id, bool fromFavorites, Row? row, double y, double height)
    {
        if (_vm is null) return;
        var selected = _model?.Selected.ToHashSet() ?? [];
        var drop = DropFor(id, fromFavorites, row, y, height); var kind = drop.Kind;
        switch (kind)
        {
            case DropKind.Favorite:
                var shown = ShownFavorites();
                SetFavorite(id, true);
                _vm.PlaceFavorite(id, shown, drop.Anchor, drop.After); break;
            case DropKind.Unfavorite: SetFavorite(id, false); break;
            case DropKind.GroupTop: _vm.MovePage(id, null, row!.Page.GroupId, selection: selected); break;
            case DropKind.Top: _vm.MovePage(id, null, selection: selected); break;
            case DropKind.Nest: _vm.MovePage(id, row!.Page.Id, row.Page.GroupId, null, false, selected); _vm.ExpandedNotePages.Add(row.Page.Id); break;
            case DropKind.Before or DropKind.After:
                _vm.MovePage(id, row!.Page.ParentNoteId, row.Page.GroupId, row.Page.Id, kind == DropKind.After, selected); break;
            default: return;
        }
        Refresh();
    }

    private void DragOverRow(object sender, DragEventArgs e)
    {
        e.Effects = DragDropEffects.None;
        if (_vm is null || !e.Data.GetDataPresent(PageFormat)) return;
        var id = (Guid)e.Data.GetData(PageFormat); var row = At(e.OriginalSource as DependencyObject);
        ClearDrop();
        var container = row is null ? null : Rows.ItemContainerGenerator.ContainerFromItem(row) as ListBoxItem;
        var y = container is null ? 20 : e.GetPosition(container).Y;
        var (kind, rim, _, _) = DropFor(id, e.Data.GetDataPresent(FromFavoritesFormat), row, y, container?.ActualHeight ?? 40);
        if (kind != DropKind.None)
        {
            e.Effects = DragDropEffects.Move;
            // Between rows (a line above or below): a straight line centred in the gap. Into a row: its frame.
            var line = rim.Left == 0 && rim.Right == 0 && (rim.Top > 0) != (rim.Bottom > 0);
            if (line && container?.Template.FindName("DropLine",container) is Border dropLine)
            {
                _dropLine = dropLine;
                dropLine.VerticalAlignment = rim.Top > 0 ? VerticalAlignment.Top : VerticalAlignment.Bottom;
                dropLine.Margin = rim.Top > 0 ? new Thickness(10, -6, 10, 0) : new Thickness(10, 0, 10, -6);
                dropLine.Visibility = Visibility.Visible;
            }
            else if (rim != default && container?.Template.FindName("Surface",container) is Border surface)
            { _dropSurface = surface; surface.SetResourceReference(Border.BorderBrushProperty,"AccentRimBrush"); surface.BorderThickness = rim; }
        }
        e.Handled = true;
    }
    private void DropRow(object sender, DragEventArgs e)
    {
        if (_vm is null || !e.Data.GetDataPresent(PageFormat)) return;
        var id = (Guid)e.Data.GetData(PageFormat); var row = At(e.OriginalSource as DependencyObject);
        var container = row is null ? null : Rows.ItemContainerGenerator.ContainerFromItem(row) as FrameworkElement;
        ApplyDrop(id, e.Data.GetDataPresent(FromFavoritesFormat), row, container is null ? 20 : e.GetPosition(container).Y, container?.ActualHeight ?? 40);
        e.Handled = true;
    }
    private void Rename(NoteDocument page)
    {
        if (_vm is null) return;
        var rename = LocalizationService.GetString("RenameApply");
        var dialog = new Scriblucent.Views.SimpleInputDialog(rename, rename, page.Title) { Owner = Window.GetWindow(this) };
        if (dialog.ShowDialog() != true) return;
        var title = dialog.InputText.Trim();
        if (title.Length == 0 || title == page.Title) return;
        var previous = page.Title; page.Title = title;
        if (!_vm.TrySaveNotes()) { page.Title = previous; return; }
        _vm.Notes.First(n => n.Document.Id == page.Id).NotifyTitleChanged();
        if (Application.Current.MainWindow is MainWindow host) host.EditorWorkspace.ApplyRenamedTitles(EditorDocumentKind.Note,[new RenameChange(page.Id,previous,title)]);
        Refresh();
    }
    private void Trash(Guid id)
    {
        if (_vm is null) return;
        var count = _vm.PageHierarchy().Branch(id).Count;
        if (ModernDialog.ConfirmDanger(Window.GetWindow(this), LocalizationService.GetString("Delete"),
                string.Format(LocalizationService.GetString("PageTrashConfirm"), count), LocalizationService.GetString("Delete")))
            _vm.TrashPageBranch(id);
    }
    /// <summary>The chosen pages (with their subpages) to the trash, once confirmed. Choosing
    /// ends only when they go; cancelled, the choice stays as it was.</summary>
    internal void TrashSelection()
    {
        if (_vm is null || _model is not { IsActive: true } model) return;
        var index = _vm.PageHierarchy();
        var pages = model.Selected.SelectMany(index.Branch).DistinctBy(n => n.Id).ToList();
        if (pages.Count == 0) return;
        if (!ModernDialog.ConfirmDanger(Window.GetWindow(this), LocalizationService.GetString("Delete"),
                string.Format(LocalizationService.GetString("PageTrashConfirm"), pages.Count), LocalizationService.GetString("Delete"))) return;
        _vm.TrashPageBranches(pages.Select(n => n.Id).ToHashSet());
        model.End();
    }
    /// <summary>Favourites are the pinned pages (the dashboard keeps them first too).</summary>
    private void SetFavorite(Guid id, bool favorite)
    {
        if (_vm?.Notes.FirstOrDefault(n => n.Document.Id == id) is { } card && card.Document.IsPinned != favorite)
            card.TogglePinCommand.Execute(null);
    }
    private void ShowError(Exception error) => ModernDialog.ShowError(Window.GetWindow(this), LocalizationService.GetString("Error"), error.Message);
    private void OpenMenu(object sender, ContextMenuEventArgs e)
    {
        if (_picker || _vm is null || Rows.SelectedItem is not Row row || row.IsGroup) { e.Handled = true; return; }
        FillMenu(Rows.ContextMenu, row);
    }
    private void FillMenu(ContextMenu menu, Row row)
    {
        if (_vm is null) return;
        menu.Items.Clear();
        void Add(string key, Action action) { var item = new MenuItem { Header = LocalizationService.GetString(key) }; item.Click += (_,_) => { try { action(); } catch (Exception error) when (error is System.IO.IOException or InvalidOperationException) { ShowError(error); } }; menu.Items.Add(item); }
        Add("NewSubpage",() => { var page = _vm.CreateSubpage(row.Page.Id); if (Application.Current.MainWindow is MainWindow host) host.EditorWorkspace.OpenNote(page); });
        var favorite = row.Page.IsPinned;
        Add(favorite ? "RemoveFromFavorites" : "AddToFavorites", () => SetFavorite(row.Page.Id, !favorite));
        Add("SelectMultiple",() => _model!.Begin(row.Page.Id));
        Add("RenameApply",() => Rename(row.Page));
        Add("MoveTo",() => ShowMovePicker(_vm,row.Page.Id,Window.GetWindow(this)));
        Add("Duplicate",() => _vm.DuplicatePageBranch(row.Page.Id,n => Capture(n)));
        Add("ExportWithSubpages",async () => {
            var picker = new Microsoft.Win32.SaveFileDialog { Filter = "Scriblucent pages|*.zip", FileName = SelectionExportService.SafeName(row.Title)+".zip" };
            if (picker.ShowDialog(Window.GetWindow(this)) != true) return;
            try { var pages = new NoteHierarchy(_vm.OrderedPages()).Branch(row.Page.Id).Select(Capture).ToList(); await NoteBranchArchive.ExportAsync(pages,picker.FileName,MainViewModel.NotesMediaDirectory,CancellationToken.None); }
            catch (Exception error) when (error is System.IO.IOException or InvalidOperationException or UnauthorizedAccessException) { ShowError(error); }
        });
        Add("Delete",() => Trash(row.Page.Id));
    }
    private NoteDocument Capture(NoteDocument note) => _vm?.CapturePageDraft(note) ?? note;
    /// <summary>Moves a page (and its subpages) under another page, or to a group's top level.</summary>
    internal static void ShowMovePicker(MainViewModel vm, Guid id, Window owner)
    {
        var window = new Scriblucent.Views.NotePagePickerDialog(LocalizationService.GetString("MoveTo")) { Owner = owner };
        var destinations = new[] { new GroupChoice(LocalizationService.GetString("UngroupedItems"), null) }
            .Concat(vm.NoteGroups.Select(g => new GroupChoice(g.Name, g.GroupId))).ToList();
        window.Groups.ItemsSource = destinations;
        var page = vm.PageHierarchy().Notes.GetValueOrDefault(id);
        window.Groups.SelectedIndex = Math.Max(0, destinations.FindIndex(d => d.Id == page?.GroupId));
        window.OfferTopLevel(() => { if (window.Groups.SelectedItem is GroupChoice group && vm.MovePage(id, null, group.Id)) window.Dismiss(); });
        var tree = new NotePagesView(true) { DataContext = vm, _excluded = vm.PageHierarchy().Branch(id).Select(n => n.Id).ToHashSet() };
        tree.Pick = parent => { if (vm.MovePage(id, parent)) window.Dismiss(); };
        window.Tree = tree;
        window.ShowDialog();
    }

    private sealed record GroupChoice(string Name, Guid? Id);
}

/// <summary>Group headers and pages each with their own row.</summary>
public sealed class PageRowTemplateSelector : DataTemplateSelector
{
    public DataTemplate? Page { get; set; }
    public DataTemplate? Group { get; set; }
    public override DataTemplate? SelectTemplate(object item, DependencyObject container) => item is Row { IsGroup: true } ? Group : Page;
}
