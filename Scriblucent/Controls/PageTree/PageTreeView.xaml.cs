using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Scriblucent.Animations;
using Scriblucent.Icons;
using Scriblucent.Services;
using Scriblucent.ViewModels;

namespace Scriblucent.Controls.PageTree;

/// <summary>
/// The pages tree. Rows come from <see cref="PageTreeModel"/>, which works only while the tree is
/// shown; a row is its icon, title and count, and everything a row shows under the pointer, the
/// keyboard's rim and the drop line are shared elements laid over it. Input is the tree's own
/// (pointer capture, not OLE), so a drag is a plain sequence of mouse messages.
/// </summary>
public partial class PageTreeView : UserControl
{
    protected override System.Windows.Automation.Peers.AutomationPeer OnCreateAutomationPeer() => new Scriblucent.Controls.GroupAutomationPeer(this, System.Windows.Automation.Peers.AutomationControlType.Pane);

    /// <summary>Set on the list while several pages are being chosen: rows show their checkboxes.</summary>
    public static readonly DependencyProperty IsChoosingProperty = DependencyProperty.RegisterAttached("IsChoosing", typeof(bool), typeof(PageTreeView), new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.Inherits));
    public static bool GetIsChoosing(DependencyObject target) => (bool)target.GetValue(IsChoosingProperty);
    public static void SetIsChoosing(DependencyObject target, bool value) => target.SetValue(IsChoosingProperty, value);

    private MainViewModel? _vm;
    private PageTreeModel? _model;
    // One per kind shown so far: each keeps its rows, and its place in the list.
    private readonly Dictionary<EditorDocumentKind, PageTreeModel> _models = [];
    private readonly Dictionary<EditorDocumentKind, (PageRow Top, double At)> _places = [];
    private bool _refreshQueued;
    private Guid? _pendingReveal;
    private Canvas? _under, _over;
    private ScrollViewer? _viewer;
    private ItemsPresenter? _items;
    private Border? _keyRim, _dropLine;
    private SidebarSelectionSurface? _glidePlate;

    internal PageTreeModel? Model => _model;
    /// <summary>The kind listed: pages, or one of the flat libraries.</summary>
    internal EditorDocumentKind Kind { get; private set; } = EditorDocumentKind.Note;
    /// <summary>A document was opened from the tree, in front (empty: one just made, not saved yet).</summary>
    internal event Action<Guid>? PageOpened;
    /// <summary>Choosing several pages began, ended or changed.</summary>
    internal event Action? SelectionChanged;

    public PageTreeView()
    {
        InitializeComponent();
        List.ItemTemplate = PageRowFace.Template;
        DataContextChanged += (_, _) => Bind();
        IsVisibleChanged += (_, _) => FollowVisibility();
        List.Loaded += (_, _) => FindParts();
        List.PreviewKeyDown += KeyDownInTree;
        List.PreviewMouseLeftButtonDown += PointerDown;
        List.PreviewMouseMove += PointerMove;
        List.PreviewMouseLeftButtonUp += PointerUp;
        List.PreviewMouseDown += OtherButtonDown;
        List.PreviewMouseUp += OtherButtonUp;
        List.MouseLeave += PointerLeft;
        List.LostMouseCapture += CaptureLost;
        List.SizeChanged += (_, _) => { EndGlide(); PlaceOverlays(); };
    }

    // ---- A title's tooltip ----------------------------------------------------------------------

    /// <summary>A title cut short shows in full, and a page's place along with it; a favorite,
    /// listed flat, shows its place even when its title fits. Flashcards, quizzes and mind maps
    /// say what their dashboard cards do: how much is in them, when edited, the next reminder.
    /// Otherwise there is nothing to add, and no tooltip opens (nor while carrying or renaming).</summary>
    internal void TitleTipOpening(TextBlock title, PageRow row, ToolTipEventArgs e)
    {
        var cut = IsCut(title);
        var path = row.IsPage && row.ParentId is not null && _model is not null ? _model.PathOf(row.Id) : "";
        var details = row.IsPage && _vm?.LibraryOf(Kind)?.Find(row.Id) is { } item ? DetailsOf(item) : [];
        if (_drag is not null || _renaming is not null || (!cut && details.Count == 0 && !(row.Kind == PageRowKind.Favorite && path.Length > 0)))
        {
            e.Handled = true;
            return;
        }
        var tip = new StackPanel { MaxWidth = 360 };
        // Details alone, where the title is in sight just above them.
        if (cut || details.Count == 0) tip.Children.Add(new TextBlock { Text = title.Text, TextWrapping = TextWrapping.Wrap });
        foreach (var said in path.Length > 0 ? [path, .. details] : details)
        {
            var line = new TextBlock { Text = said, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, tip.Children.Count > 0 ? 2 : 0, 0, 0) };
            line.SetResourceReference(TextBlock.ForegroundProperty, "TextColorSecondary");
            tip.Children.Add(line);
        }
        title.ToolTip = tip;
    }

    private static List<string> DetailsOf(object item)
    {
        var (inside, modified, reminders) = item switch
        {
            FlashcardSetViewModel set => (set.DueStatusText is { } due ? $"{set.CardCountText} · {due}" : set.CardCountText, set.Document.LastModified, set.Document.Schedules),
            QuizViewModel quiz => (quiz.QuestionCountText, quiz.Document.LastModified, quiz.Document.Schedules),
            MindMapViewModel map => (map.NodeCountText, map.Document.LastModified, map.Document.Schedules),
            _ => ("", default, null)
        };
        if (inside.Length == 0) return [];
        var now = DateTime.Now;
        // As the dashboard's cards say it; another year's says which.
        string When(DateTime at) => at.ToString(at.Year == now.Year ? "dd MMM, HH:mm" : "dd MMM yyyy", CultureInfo.CurrentCulture);
        string Said(string key, DateTime at) => string.Format(Localization.LocalizationService.GetString(key), When(at));
        List<string> lines = [inside];
        if (modified != default) lines.Add(Said("ItemEditedFormat", modified.Kind == DateTimeKind.Utc ? modified.ToLocalTime() : modified));
        if (reminders?.Where(r => r.ScheduledAt >= now).Select(r => r.ScheduledAt).Order().ToList() is { Count: > 0 } ahead) lines.Add(Said("ItemReminderFormat", ahead[0]));
        return lines;
    }

    /// <summary>Whether a title's text is wider than the room it has (its ellipsis shows).</summary>
    private static bool IsCut(TextBlock title)
    {
        if (title.ActualWidth <= 0 || title.Text.Length == 0) return false;
        var text = new FormattedText(title.Text, CultureInfo.CurrentUICulture, title.FlowDirection,
            new Typeface(title.FontFamily, title.FontStyle, title.FontWeight, title.FontStretch), title.FontSize, Brushes.Black,
            null, TextOptions.GetTextFormattingMode(title), VisualTreeHelper.GetDpi(title).PixelsPerDip);
        return text.WidthIncludingTrailingWhitespace > title.ActualWidth + .5;
    }

    // ---- The library, while shown ------------------------------------------------------------

    private void Bind()
    {
        if (ReferenceEquals(_vm, DataContext)) return;
        foreach (var model in _models.Values)
        { model.Detach(); model.Invalidated -= QueueRefresh; model.SelectionChanged -= ChoosingChanged; }
        _models.Clear(); _places.Clear(); _model = null;
        List.ItemsSource = null;
        _vm = DataContext as MainViewModel;
        if (_vm is null) return;
        _model = ModelOf(_vm, Kind);
        List.ItemsSource = _model.Rows;
        FollowVisibility();
    }

    private PageTreeModel ModelOf(MainViewModel vm, EditorDocumentKind kind)
    {
        if (_models.TryGetValue(kind, out var known)) return known;
        var model = _models[kind] = new PageTreeModel(vm.TreeSource(kind));
        model.Invalidated += QueueRefresh; model.SelectionChanged += ChoosingChanged;
        model.Drawn = DrawnRows;
        foreach (var (id, title) in _liveTitles) model.SetLiveTitle(id, title);
        return model;
    }

    /// <summary>Lists another kind, as it was left: its own folds and its place in the list. The
    /// first time, or when another document is in front than when it was left, that one
    /// (<paramref name="current"/>) is brought into sight.</summary>
    internal void ShowKind(EditorDocumentKind kind, Guid? current)
    {
        if (kind == Kind) return;
        CancelDrag(); EndRename(commit: true); EndChoosing(); HideHover(animate: false); HideKeyRim(); EndGlide();
        _keyRow = null; _plateFor = null; _pendingReveal = null;
        if (_model is { } leaving)
        {
            // Left in the middle of a search, a list comes back whole, from the document in front.
            if (leaving.Query.Length > 0) { leaving.Search(""); _places.Remove(Kind); }
            else if (leaving.IsAttached && TopRow() is { } top) _places[Kind] = top;
            leaving.Detach();
        }
        Kind = kind;
        if (_vm is not { } vm) return;
        var model = _model = ModelOf(vm, kind);
        var another = current != model.CurrentId;
        model.SetCurrent(current);
        List.ItemsSource = model.Rows;
        if (!IsVisible) { _pendingReveal = current; return; }
        FollowVisibility();
        if (!_places.TryGetValue(kind, out var place) || !model.Rows.Contains(place.Top))
        { if (current is Guid id) Reveal(id); else _viewer?.ScrollToTop(); return; }
        // Put back before it is drawn, so its top never flashes by.
        List.ScrollIntoView(place.Top); List.UpdateLayout();
        if (_viewer is not null && Bounds(place.Top) is { } bounds)
        {
            _viewer.ScrollToVerticalOffset(_viewer.VerticalOffset + bounds.Top - place.At);
            List.UpdateLayout();
        }
        if (another && current is Guid shown) Reveal(shown);
    }

    /// <summary>The first row in sight and where it stands. Not how far the list is scrolled: it
    /// only guesses at the height of rows it has not drawn, and guesses anew each time.</summary>
    private (PageRow Top, double At)? TopRow()
    {
        if (Panel() is not { } panel) return null;
        (PageRow, double)? top = null;
        foreach (UIElement child in panel.Children)
            if (child is ListBoxItem { DataContext: PageRow row } && Bounds(row) is { } bounds && bounds.Bottom > 0 && (top is not { } known || bounds.Top < known.Item2)) top = (row, bounds.Top);
        return top;
    }

    /// <summary>Said where the rows would be, when there are none: still loading, nothing made
    /// yet, or not to be read. Pages have never said it here, and do not.</summary>
    private void ShowStatus()
    {
        var key = Kind == EditorDocumentKind.Note ? null : _model?.State switch
        {
            TreeSourceState.Loading => "SidePanelLoading",
            TreeSourceState.Failed => "SidePanelLoadFailed",
            TreeSourceState.Empty => Kind switch { EditorDocumentKind.Flashcards => "SidePanelNoFlashcards", EditorDocumentKind.Quiz => "SidePanelNoQuizzes", _ => "SidePanelNoMindMaps" },
            _ => null
        };
        Status.Text = key is null ? "" : Localization.LocalizationService.GetString(key);
        Status.Visibility = key is null ? Visibility.Collapsed : Visibility.Visible;
    }

    /// <summary>Shown, the tree catches up with the library and listens; hidden, it does nothing.</summary>
    private void FollowVisibility()
    {
        if (_model is null) return;
        if (!IsVisible)
        {
            CancelDrag(); EndRename(commit: true); HideHover(animate: false); HideKeyRim();
            _model.Detach();
            return;
        }
        // A library is read the first time it is asked for.
        _vm?.EnsureEditorStoreLoaded(Kind);
        _model.Attach();
        ShowStatus();
        if (_pendingReveal is Guid id) { _pendingReveal = null; Reveal(id); }
        QueuePlate();
    }

    private void QueueRefresh()
    {
        if (_refreshQueued) return;
        _refreshQueued = true;
        Dispatcher.BeginInvoke(() => { _refreshQueued = false; Refresh(); }, DispatcherPriority.Background);
    }

    /// <summary>The rows as the library now stands (a no-op when nothing changed).</summary>
    private void Refresh()
    {
        if (_model is not { IsAttached: true } model) return;
        // A new quiz (flashcards, a mind map) is listed only once it is first saved: then seen too.
        PageRow? Open() => !model.Nests && model.Query.Length == 0 && model.CurrentId is Guid id ? model.RowOf(PageRowKind.Page, id) : null;
        var listed = Open() is not null;
        var lit = _hover?.Row is { } under ? model.Rows.IndexOf(under) : -1;
        model.Refresh();
        if (!listed && Open() is { } arrived) BringInSight(arrived);
        ShowStatus();
        if (_keyRow is not null && !model.Rows.Contains(_keyRow)) { _keyRow = null; HideKeyRim(); }
        if (_hover?.Row is { } hovered && model.Rows.IndexOf(hovered) != lit) HideHover(animate: false);
        QueuePlate();
    }

    private void ChoosingChanged()
    {
        if (_model is null) return;
        SetIsChoosing(List, _model.IsSelecting);
        if (_hover?.Row is { } row) ShowHover(row, animate: false);
        SelectionChanged?.Invoke();
    }

    private void FindParts()
    {
        if (_under is not null) return;
        List.ApplyTemplate();
        _under = List.Template.FindName("Under", List) as Canvas;
        _over = List.Template.FindName("Over", List) as Canvas;
        _viewer = List.Template.FindName("Viewer", List) as ScrollViewer;
        _items = List.Template.FindName("Items", List) as ItemsPresenter;
        _keyRim = List.Template.FindName("KeyRim", List) as Border;
        _dropLine = List.Template.FindName("DropLine", List) as Border;
        _glidePlate = List.Template.FindName("GlidePlate", List) as SidebarSelectionSurface;
        if (_viewer is not null)
        {
            Behaviors.SmoothScrollBehavior.SetIsEnabled(_viewer, true);
            _viewer.ScrollChanged += Scrolled;
        }
        _slots = [MakeSlot("FaceA"), MakeSlot("FaceB")];
    }

    // ---- What the host asks of it ------------------------------------------------------------

    /// <summary>Filters the tree by title (matches with their ancestors, unfolded).</summary>
    internal void Search(string query)
    {
        // Nothing new to look for (the field emptied as another kind was shown): the list stays put.
        if (_model is null || query.Trim() == _model.Query) return;
        HideHover(animate: false); _keyRow = null; HideKeyRim();
        _model.Search(query);
        // The search given up, the page in front is in sight again.
        if (query.Length == 0 && _model.CurrentId is Guid current && _model.Reveal(current) is { } row) BringInSight(row);
        QueuePlate();
    }

    /// <summary>The page open in front: its row shows it, and is unfolded to and scrolled into view.</summary>
    internal void Reveal(Guid id)
    {
        if (_model is null) return;
        _model.SetCurrent(id);
        if (!_model.IsAttached) { _pendingReveal = id; return; }
        if (_model.Reveal(id) is { } row) BringInSight(row);
        QueuePlate();
    }

    /// <summary>Scrolls a row into sight. One that only just came is not laid out yet, and the list
    /// then does nothing: it is asked again once it is (nothing more when the row is in sight).</summary>
    private void BringInSight(PageRow row)
    {
        List.ScrollIntoView(row);
        Dispatcher.BeginInvoke(() => { if (_model?.Rows.Contains(row) == true) { List.ScrollIntoView(row); QueuePlate(); } }, DispatcherPriority.Loaded);
    }

    /// <summary>No page in front (no document, or one that is not a page): no row shows as open.</summary>
    internal void ClearCurrent()
    {
        _pendingReveal = null;
        if (_model is null || _model.CurrentId is null) return;
        _model.SetCurrent(null);
        QueuePlate();
    }

    /// <summary>Keyboard to the list itself (no rim until keys move it).</summary>
    internal void FocusList() => Dispatcher.BeginInvoke(() => { if (List.IsVisible) Keyboard.Focus(List); }, DispatcherPriority.ApplicationIdle);

    internal void EndChoosing() => _model?.EndSelecting();

    private readonly Dictionary<Guid, string> _liveTitles = [];

    /// <summary>A page's title as its open tab shows it (null once the tab closes).</summary>
    internal void SetLiveTitle(Guid id, string? title)
    {
        if (title is null) _liveTitles.Remove(id); else _liveTitles[id] = title;
        foreach (var model in _models.Values) model.SetLiveTitle(id, title);
    }

    /// <summary>Escape, in its order: a carry is cancelled, then a rename, then choosing ends.
    /// False when the tree had nothing to give up (the panel may then put itself away).</summary>
    internal bool Escape()
    {
        if (_drag is not null) { CancelDrag(); return true; }
        if (_renaming is not null) { EndRename(commit: false); return true; }
        if (_model?.IsSelecting == true) { _model.EndSelecting(); return true; }
        return false;
    }

    // ---- Rows on screen ----------------------------------------------------------------------

    private VirtualizingStackPanel? _panel;
    private VirtualizingStackPanel? Panel()
    {
        if (_panel is not null && _panel.IsLoaded) return _panel;
        if (_items is null || VisualTreeHelper.GetChildrenCount(_items) == 0) return null;
        return _panel = VisualTreeHelper.GetChild(_items, 0) as VirtualizingStackPanel;
    }

    /// <summary>The rows the list has drawn, as (first, end): the model keeps their containers
    /// through a change (a container dropped and another built costs far more than one reused).</summary>
    private (int First, int End) DrawnRows()
    {
        if (Panel() is not { Children.Count: > 0 } panel) return (0, 0);
        int first = int.MaxValue, end = 0;
        foreach (UIElement child in panel.Children)
        {
            var index = List.ItemContainerGenerator.IndexFromContainer(child);
            if (index < 0) continue;
            first = Math.Min(first, index); end = Math.Max(end, index + 1);
        }
        return first == int.MaxValue ? (0, 0) : (first, end);
    }

    private ListBoxItem? Container(PageRow row) => List.ItemContainerGenerator.ContainerFromItem(row) as ListBoxItem;

    /// <summary>The row's own 32-high face (inside its container, below any section line).</summary>
    private static FrameworkElement? Face(ListBoxItem? item)
    {
        if (item?.Template?.FindName("Body", item) is not ContentPresenter body || VisualTreeHelper.GetChildrenCount(body) == 0) return null;
        return VisualTreeHelper.GetChild(body, 0) as FrameworkElement;
    }

    /// <summary>A named part of a row (rows take their template from a selector, so it is
    /// found among the row's own elements).</summary>
    private static T? Part<T>(ListBoxItem? item, string name) where T : class
    {
        if (Face(item) is not { } face) return null;
        var pending = new Stack<DependencyObject>(); pending.Push(face);
        while (pending.Count > 0)
        {
            var node = pending.Pop();
            if (node is FrameworkElement { Name: var found } element && found == name) return element as T;
            for (var i = VisualTreeHelper.GetChildrenCount(node) - 1; i >= 0; i--) pending.Push(VisualTreeHelper.GetChild(node, i));
        }
        return null;
    }

    /// <summary>Where a row's face is, in the list's coordinates (null when not on screen).</summary>
    private Rect? Bounds(PageRow row)
    {
        if (Face(Container(row)) is not { IsVisible: true } face || face.ActualHeight <= 0) return null;
        return new Rect(face.TranslatePoint(new Point(), List), face.RenderSize);
    }

    /// <summary>The row a point is over: within its face (<paramref name="gaps"/>: or the half-gap
    /// around it), with how far down it is (0..1 over the face and its half-gaps).</summary>
    private (PageRow Row, Rect Bounds, double Fraction)? RowAt(Point point, bool gaps)
    {
        if (Panel() is not { } panel) return null;
        foreach (UIElement child in panel.Children)
        {
            if (child is not ListBoxItem { DataContext: PageRow row } item || Face(item) is not { IsVisible: true } face) continue;
            var bounds = new Rect(face.TranslatePoint(new Point(), List), face.RenderSize);
            var top = gaps ? bounds.Top - 5 : bounds.Top; var bottom = gaps ? bounds.Bottom + 5 : bounds.Bottom;
            if (point.Y < top || point.Y >= bottom) continue;
            if (!gaps && (point.X < bounds.Left || point.X > bounds.Right)) return null;
            return (row, bounds, Math.Clamp((point.Y - top) / Math.Max(1, bottom - top), 0, 1));
        }
        return null;
    }

    /// <summary>Lays a shared element over a row (its face's place and width).</summary>
    private bool Lay(FrameworkElement element, PageRow row, Canvas? layer)
    {
        if (layer is null || Bounds(row) is not { } bounds) return false;
        var at = List.TranslatePoint(bounds.TopLeft, layer);
        Canvas.SetLeft(element, at.X); Canvas.SetTop(element, at.Y);
        if (element.Width != bounds.Width) element.Width = bounds.Width;
        return true;
    }

    private void Scrolled(object sender, ScrollChangedEventArgs e)
    {
        if (e.VerticalChange == 0 && e.ViewportHeightChange == 0 && e.ExtentHeightChange == 0) return;
        if (_glidePlate?.Visibility == Visibility.Visible) EndGlide();
        if (_renaming is not null) EndRename(commit: true);
        // Rows move under a still pointer: hover waits for the pointer to move again, as the
        // sidebar's does while it scrolls.
        if (e.VerticalChange != 0 && _drag is null) HideHover(animate: true);
        // So do those under one folded by keyboard: left where it was, the highlight's buttons
        // would stand on another row and still act for its own.
        else if (_hover is { Row: { } row } slot && (Bounds(row) is not { } at || Math.Abs(at.Top - slot.Face.TranslatePoint(new Point(), List).Y) >= 1)) HideHover(animate: false);
        PlaceOverlays();
    }

    private void PlaceOverlays()
    {
        if (_keyRow is not null && _keyRim?.Visibility == Visibility.Visible && !Lay(_keyRim, _keyRow, _over)) _keyRim.Visibility = Visibility.Collapsed;
        if (_drag is not null) Dispatcher.BeginInvoke(() => { if (_drag is not null) DragTo(Mouse.GetPosition(List)); }, DispatcherPriority.Loaded);
    }

    // ---- Opening -----------------------------------------------------------------------------

    private static EditorWorkspaceService? Workspace => (Application.Current?.MainWindow as MainWindow)?.EditorWorkspace;

    /// <summary>A row's own action: a page opens (<paramref name="background"/>: in a new tab
    /// behind), a section folds or unfolds.</summary>
    private void Activate(PageRow row, bool background)
    {
        if (_model is null || _vm is null) return;
        if (row.IsHeader) { Toggle(row); return; }
        if (!row.IsPage || (_vm.LibraryOf(Kind) is { } library ? library.Find(row.Id) : (object?)_vm.FindNoteById(row.Id)) is not { } item || Workspace is not { } workspace) return;
        workspace.OpenItem(item, background);
        if (background) return;
        Reveal(row.Id);
        PageOpened?.Invoke(row.Id);
    }

    /// <summary>Folds or unfolds a row; unfolding, its rows settle in one after another.</summary>
    private void Toggle(PageRow row)
    {
        if (_model is null) return;
        var opening = !row.Expanded;
        HideHoverTools();
        _model.ToggleExpanded(row);
        if (opening && MotionPolicy.Enabled) Dispatcher.BeginInvoke(() => SettleIn(row), DispatcherPriority.Loaded);
        if (_hover?.Row is { } hovered) ShowHover(hovered, animate: false);
    }

    private void SettleIn(PageRow parent)
    {
        if (_model is null) return;
        int start = _model.Rows.IndexOf(parent) + 1, order = 0;
        if (start <= 0) return;
        foreach (var row in _model.Rows.Skip(start).TakeWhile(r => !r.IsHeader && (parent.IsHeader || (r.Depth > parent.Depth && r.Kind != PageRowKind.Favorite))).Take(10))
        {
            if (Container(row) is not { } item) continue;
            var delay = 18 * order++;
            item.BeginAnimation(OpacityProperty, Settle(0, 1, delay));
            if (MotionPolicy.Spatial) { var move = new TranslateTransform(); item.RenderTransform = move; move.BeginAnimation(TranslateTransform.YProperty, Settle(-6, 0, delay)); }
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

    // ---- The open page's plate: at rest it is the row's own (RestPlate), so it scrolls with
    // the row. When the open page changes, one plate behind the rows glides from the old row to
    // the new (as the main sidebar's), then hands over to the new row's own.
    private Guid? _plateFor;
    private FrameworkElement? _heldRest;
    private bool _plateQueued, _ending;

    private void QueuePlate()
    {
        if (_plateQueued) return; _plateQueued = true;
        Dispatcher.BeginInvoke(() => { _plateQueued = false; PlacePlate(); }, DispatcherPriority.Loaded);
    }

    private void PlacePlate()
    {
        if (_model is not { IsAttached: true } model || _glidePlate is null || _under is null || !IsLoaded) return;
        var row = model.CurrentId is Guid current ? model.RowOf(PageRowKind.Page, current) : null;
        var previous = _plateFor; _plateFor = row?.Id;
        if (row is null || previous is not Guid from || from == row.Id || !MotionPolicy.Spatial) { EndGlide(); return; }
        var start = model.RowOf(PageRowKind.Page, from) is { } old ? Bounds(old) : null;
        var end = Bounds(row);
        EndGlide();
        if (start is not { } a || end is not { } b) return;
        var move = UiMotion.EnsureTranslate(_glidePlate);
        _glidePlate.RenderTransformOrigin = new Point(.5, .5);
        _glidePlate.Width = b.Width; _glidePlate.Height = b.Height; _glidePlate.PaintedWidth = b.Width;
        var aAt = List.TranslatePoint(a.TopLeft, _under); var bAt = List.TranslatePoint(b.TopLeft, _under);
        move.X = bAt.X; move.Y = aAt.Y;
        _glidePlate.Visibility = Visibility.Visible;
        // The new row's own plate waits under the gliding one until it lands.
        _heldRest = Part<FrameworkElement>(Container(row), "RestPlate"); if (_heldRest is not null) _heldRest.Opacity = 0;
        SurfaceMotion.AnimateTracks(_glidePlate, MotionChannel.Navigation,
            [new(move, TranslateTransform.YProperty, bAt.Y, true),
             new(UiMotion.EnsureScale(_glidePlate), ScaleTransform.ScaleYProperty, 1, true, 1.025, 1)], 220, UiMotion.InOutCubic, EndGlide);
    }

    /// <summary>The glide is over (landed, or overtaken by a scroll): the row's own plate shows.</summary>
    private void EndGlide()
    {
        if (_ending || _glidePlate is null) return;
        _ending = true;
        try
        {
            SurfaceMotion.Stop(_glidePlate, MotionChannel.Navigation);
            _glidePlate.Visibility = Visibility.Collapsed;
            _heldRest?.ClearValue(OpacityProperty); _heldRest = null;
        }
        finally { _ending = false; }
    }

    // ---- Keyboard ----------------------------------------------------------------------------

    private PageRow? _keyRow;

    private void KeyDownInTree(object sender, KeyEventArgs e)
    {
        if (_model is null || _vm is null || e.OriginalSource is TextBox) return;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var ctrl = Keyboard.Modifiers.HasFlag(ModifierKeys.Control); var shift = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift);
        if (_drag is not null) { if (key == Key.Escape) { CancelDrag(); e.Handled = true; } return; }
        switch (key)
        {
            case Key.Z when ctrl: Undo(redo: shift); break;
            case Key.Y when ctrl: Undo(redo: true); break;
            case Key.A when ctrl: _model.SelectAll(); break;
            case Key.Escape when _model.IsSelecting: _model.EndSelecting(); break;
            case Key.Up: MoveKey(-1); break;
            case Key.Down: MoveKey(1); break;
            case Key.Home: MoveKey(int.MinValue); break;
            case Key.End: MoveKey(int.MaxValue); break;
            case Key.PageUp: MoveKey(-Math.Max(1, (int)((_viewer?.ViewportHeight ?? 420) / 42) - 1)); break;
            case Key.PageDown: MoveKey(Math.Max(1, (int)((_viewer?.ViewportHeight ?? 420) / 42) - 1)); break;
            case Key.Right when KeyRow() is { } row: HideHoverTools(); var right = _model.Right(row); if (!ReferenceEquals(right, row)) SetKeyRow(right); else { ShowKeyRim(row); if (row.Expanded) Dispatcher.BeginInvoke(() => SettleIn(row), DispatcherPriority.Loaded); } break;
            case Key.Left when KeyRow() is { } row: HideHoverTools(); SetKeyRow(_model.Left(row)); break;
            case Key.Enter when KeyRow() is { } row: if (row.Kind != PageRowKind.Empty) Activate(row, background: ctrl); break;
            case Key.F2 when KeyRow() is { IsPage: true } row: BeginRename(row); break;
            // As on a dashboard card: Space starts choosing with the row, or adds it to (takes it from) the choice.
            case Key.Space when KeyRow() is { IsPage: true } row: _model.ToggleSelected(row.Id); break;
            case Key.Delete when _model.IsSelecting: TrashSelection(); break;
            case Key.Delete when KeyRow() is { IsPage: true } row: Trash([row.Id]); break;
            default: return;
        }
        e.Handled = true;
    }

    /// <summary>The row keys act on: the one they last reached (or the open page's, or the first).</summary>
    private PageRow? KeyRow()
    {
        if (_model is null) return null;
        if (_keyRow is not null && _model.Rows.Contains(_keyRow)) return _keyRow;
        return _keyRow = (_model.CurrentId is Guid id ? _model.RowOf(PageRowKind.Page, id) : null) ?? _model.Rows.FirstOrDefault(r => r.Kind != PageRowKind.Empty);
    }

    /// <summary>The keyboard on a page's row (the list focused), as arrows would leave it.</summary>
    internal void FocusRow(Guid id)
    {
        if (_model?.RowOf(PageRowKind.Page, id) is not { } row) return;
        FocusList();
        SetKeyRow(row);
    }

    private void MoveKey(int delta)
    {
        if (_model is null || KeyRow() is not { } current) return;
        var rows = _model.Rows;
        // The first arrow shows where the keyboard is before it moves anything.
        if (_keyRim?.Visibility != Visibility.Visible && delta is 1 or -1) { SetKeyRow(current); return; }
        int to, step;
        if (delta == int.MinValue) { to = 0; step = 1; }
        else if (delta == int.MaxValue) { to = rows.Count - 1; step = -1; }
        else { to = Math.Clamp(rows.IndexOf(current) + delta, 0, rows.Count - 1); step = delta < 0 ? -1 : 1; }
        while (to >= 0 && to < rows.Count && rows[to].Kind == PageRowKind.Empty) to += step;
        if (to >= 0 && to < rows.Count) SetKeyRow(rows[to]);
    }

    private void SetKeyRow(PageRow row)
    {
        _keyRow = row;
        List.ScrollIntoView(row);
        Dispatcher.BeginInvoke(() => { if (ReferenceEquals(_keyRow, row)) ShowKeyRim(row); }, DispatcherPriority.Loaded);
    }

    private void ShowKeyRim(PageRow row)
    {
        if (_keyRim is null || !IsKeyboardFocusWithin) return;
        if (!Lay(_keyRim, row, _over)) { List.ScrollIntoView(row); return; }
        _keyRim.Visibility = Visibility.Visible;
    }

    private void HideKeyRim() { if (_keyRim is not null) _keyRim.Visibility = Visibility.Collapsed; }

    protected override void OnIsKeyboardFocusWithinChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnIsKeyboardFocusWithinChanged(e);
        if (e.NewValue is false) HideKeyRim();
    }

    private void Undo(bool redo)
    {
        if (_vm is null) return;
        try { if (redo ? _vm.RedoStep(Kind) : _vm.UndoStep(Kind)) Refresh(); }
        catch (System.IO.IOException error) { ShowError(error); }
    }

    private void ShowError(Exception error) => ModernDialog.ShowError(Window.GetWindow(this), Localization.LocalizationService.GetString("Error"), error.Message);
}



/// <summary>A page's own icon (an <see cref="AppIconKind"/> name), or the page default.</summary>
public sealed class PageIconConverter : IValueConverter
{
    public object Convert(object value, Type targetType, object parameter, CultureInfo culture)
        => value is string name && Enum.TryParse<AppIconKind>(name, out var kind) ? kind : AppIconKind.Notes;
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}

/// <summary>A group's stored colour as a brush for <see cref="Converters.GroupAccentConverter"/>.</summary>
public sealed class GroupColorConverter : IValueConverter
{
    private static readonly Dictionary<string, Brush> Cache = [];
    public object? Convert(object value, Type targetType, object parameter, CultureInfo culture)
    {
        if (value is not string text || text.Length == 0) return null;
        if (Cache.TryGetValue(text, out var cached)) return cached;
        try { var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(text)); brush.Freeze(); return Cache[text] = brush; }
        catch (FormatException) { return null; }
    }
    public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => Binding.DoNothing;
}
