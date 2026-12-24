using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using Scriblucent.Animations;
using Scriblucent.Controls;
using Scriblucent.Localization;
using Scriblucent.Services;
using Scriblucent.ViewModels;
using Scriblucent.Views;

namespace Scriblucent.Behaviors;

public enum ItemReorderKind { None, DashboardItems, DashboardGroups, Flashcards, QuizQuestions, QuizOptions, AiTools }

/// <summary>One bounded drag preview for virtualized grids and editable lists. No data writes on hover.</summary>
public static class ItemReorderBehavior
{
    public static readonly DependencyProperty KindProperty = DependencyProperty.RegisterAttached("Kind", typeof(ItemReorderKind), typeof(ItemReorderBehavior), new PropertyMetadata(ItemReorderKind.None, Changed));
    public static ItemReorderKind GetKind(DependencyObject element) => (ItemReorderKind)element.GetValue(KindProperty);
    public static void SetKind(DependencyObject element, ItemReorderKind value) => element.SetValue(KindProperty, value);
    public static readonly DependencyProperty MenuActionsProperty = DependencyProperty.RegisterAttached("MenuActions", typeof(bool), typeof(ItemReorderBehavior), new PropertyMetadata(false));
    public static bool GetMenuActions(DependencyObject element) => (bool)element.GetValue(MenuActionsProperty);
    public static void SetMenuActions(DependencyObject element, bool value) => element.SetValue(MenuActionsProperty, value);
    public static readonly DependencyProperty IsHandleProperty = DependencyProperty.RegisterAttached("IsHandle", typeof(bool), typeof(ItemReorderBehavior), new PropertyMetadata(false));
    public static bool GetIsHandle(DependencyObject element) => (bool)element.GetValue(IsHandleProperty);
    public static void SetIsHandle(DependencyObject element, bool value) => element.SetValue(IsHandleProperty, value);
    private static readonly DependencyProperty StateProperty = DependencyProperty.RegisterAttached("State", typeof(State), typeof(ItemReorderBehavior));
    private static readonly object MenuTag = new();
    private const string DataFormat = "Scriblucent.ItemReorder";
    private static bool _dragging;
    internal static bool IsDragging => _dragging;
    internal static Window? DragOwner { get; private set; }
    internal static event Action? DragStateChanged;
    private static State? _previewState;
    internal static bool IsInsertionActive => _previewState?.HasDestination == true;
    private static readonly DependencyProperty RoutingProperty = DependencyProperty.RegisterAttached("Routing", typeof(bool), typeof(ItemReorderBehavior));

    private static void RouteWindow(Window? window)
    {
        if (window is null || (bool)window.GetValue(RoutingProperty)) return;
        window.SetValue(RoutingProperty, true);
        window.PreviewDragOver += (_, args) =>
        {
            if (args.Data.GetData(DataFormat) is not Payload) return;
            var list = FindDragList(args.OriginalSource as DependencyObject, (Payload)args.Data.GetData(DataFormat));
            if (list?.GetValue(StateProperty) is State state) state.Over(list, args);
            else { _previewState?.Clear(); }
        };
        window.PreviewDrop += (_, args) =>
        {
            if (args.Data.GetData(DataFormat) is not Payload) return;
            var list = FindDragList(args.OriginalSource as DependencyObject, (Payload)args.Data.GetData(DataFormat));
            if (list?.GetValue(StateProperty) is State state) state.Drop(list, args);
        };
    }

    private static void Changed(DependencyObject target, DependencyPropertyChangedEventArgs args)
    {
        if (target is not ItemsControl list) return;
        (list.GetValue(StateProperty) as State)?.Dispose();
        list.SetValue(StateProperty, GetKind(list) == ItemReorderKind.None ? null : new State(list));
    }
    private sealed record Payload(ItemReorderAdapter Adapter, IReadOnlyList<object> Items)
    {
        public IReadOnlySet<object> ItemSet { get; } = Items.ToHashSet();
    }
    private sealed record Destination(FrameworkElement Container, object Item, bool After, Rect Bounds, bool Vertical, bool Into = false, double GapCentre = 0);

    private sealed class State : IDisposable
    {
        private readonly ItemsControl _list;
        private ItemReorderAdapter? _adapter;
        private Point _start;
        private Point _pressedInWindow;
        private FrameworkElement? _source;
        private object? _item;
        private InsertionAdorner? _adorner;
        private AdornerLayer? _layer;
        private Destination? _destination;
        internal bool HasDestination => _destination is not null;
        internal bool Accepts(Payload payload)
        {
            if (_adapter is null) LoadAdapter();
            return _adapter is not null && ReferenceEquals(_adapter.Owner, payload.Adapter.Owner) && _adapter.Kind == payload.Adapter.Kind;
        }
        private ScrollContentPresenter? _flashcardViewport;
        private Guid? _selectionPress;
        private bool _suppressUp;
        public State(ItemsControl list)
        {
            _list = list;
            list.Loaded += Loaded; list.Unloaded += Unloaded;
            list.DataContextChanged += ContextChanged;
            list.PreviewMouseLeftButtonDown += Down;
            list.AddHandler(UIElement.PreviewMouseMoveEvent, new MouseEventHandler(Move), true);
            list.PreviewMouseLeftButtonUp += Up;
            list.PreviewDragOver += Over; list.PreviewDragLeave += Leave; list.PreviewDrop += Drop;
            list.ContextMenuOpening += MenuOpening;
            list.AllowDrop = true;
            if (list.IsLoaded) LoadAdapter();
        }
        private void Loaded(object sender, RoutedEventArgs args) => LoadAdapter();
        private void ContextChanged(object sender, DependencyPropertyChangedEventArgs args) { Clear(); if (_list.IsLoaded) LoadAdapter(); }
        private void LoadAdapter()
        {
            RouteWindow(Window.GetWindow(_list));
            var controller = EditorChromeContext.GetController(_list);
            _adapter = GetKind(_list) switch
            {
                ItemReorderKind.DashboardItems or ItemReorderKind.DashboardGroups when Window.GetWindow(_list)?.DataContext is MainViewModel model
                    => model.CreateDashboardReorderAdapter(GetKind(_list) == ItemReorderKind.DashboardGroups),
                ItemReorderKind.Flashcards when controller is FlashcardsPreviewWindow editor => editor.CreateCardReorderAdapter(),
                ItemReorderKind.QuizQuestions when controller is QuizPreviewWindow editor => editor.CreateQuestionReorderAdapter(),
                ItemReorderKind.QuizOptions when controller is QuizPreviewWindow editor => editor.CreateOptionReorderAdapter(_list.DataContext),
                ItemReorderKind.AiTools when FindSettings(_list) is { } settings => settings.CreateAiToolReorderAdapter(),
                _ => null
            };
        }
        private bool HandlesOnly => GetKind(_list) != ItemReorderKind.DashboardItems;
        private void Down(object sender, MouseButtonEventArgs args)
        {
            _suppressUp = false;
            if (_dragging || !ReferenceEquals(FindList(args.OriginalSource as DependencyObject), _list)) return;
            _source = null; _item = null;
            if (_adapter is null) LoadAdapter();
            if (_adapter?.IsEnabled != true) return;
            var source = args.OriginalSource as DependencyObject;
            if (HandlesOnly ? !HasHandle(source, _list) : IsInteractive(source, _list)) return;
            if (ItemsControl.ContainerFromElement(_list, source) is not FrameworkElement container) return;
            var item = _list.ItemContainerGenerator.ItemFromContainer(container);
            if (item == DependencyProperty.UnsetValue) return;
            // Defer body-selection toggling only for an already selected dashboard item.
            var items = _adapter.DraggedItems(item);
            if (items.Count == 0)
            {
                if (!HandlesOnly && Window.GetWindow(_list)?.DataContext is MainViewModel { IsMassSelectMode: true }) args.Handled = true;
                return;
            }
            _source = container; _item = item; _start = args.GetPosition(container); _pressedInWindow = args.GetPosition(null);
            if (!HandlesOnly && Window.GetWindow(_list)?.DataContext is MainViewModel { IsMassSelectMode: true } model
                && model.DashboardSelection.Contains(MainViewModel.DashboardOrderItem.From(item).Id))
            { _selectionPress = MainViewModel.DashboardOrderItem.From(item).Id; args.Handled = true; }
        }
        private void Up(object sender, MouseButtonEventArgs args)
        {
            if (_dragging || _suppressUp) { _suppressUp = false; args.Handled = true; return; }
            if (_selectionPress is Guid id && _source is not null && Window.GetWindow(_list)?.DataContext is MainViewModel model)
            { model.DashboardSelection.Toggle(id, Keyboard.Modifiers.HasFlag(ModifierKeys.Shift), Keyboard.Modifiers.HasFlag(ModifierKeys.Control)); args.Handled = true; }
            _selectionPress = null; _source = null; _item = null;
        }
        private void Move(object sender, MouseEventArgs args)
        {
            if (_dragging || _source is null || _item is null || args.LeftButton != MouseButtonState.Pressed || _adapter?.IsEnabled != true) return;
            if (!DashboardDragGhost.IsCarried(_pressedInWindow, args)) return;
            var items = _adapter.DraggedItems(_item);
            if (items.Count == 0) { _source = null; _item = null; return; }
            var payload = new Payload(_adapter, items);
            var data = new DataObject(); data.SetData(DataFormat, payload);
            // A group's own frame takes one item. A selected block must never fall through
            // to it and silently move only the card under the pointer.
            if (GetKind(_list) == ItemReorderKind.DashboardItems && items.Count == 1) data.SetData(_item.GetType(), _item);
            var source = _source;
            var preview = items.Count > 1 || GetKind(_list) is ItemReorderKind.QuizQuestions or ItemReorderKind.DashboardGroups
                ? ItemReorderPreview.Create(source, _item, items.Count) : null;
            // Group ghosts capture only the header, never a group's potentially enormous contents.
            if (GetKind(_list) == ItemReorderKind.DashboardGroups)
                source = VisualDescendants(source).OfType<SectionHeading>().FirstOrDefault() ?? source;
            else if (GetKind(_list) == ItemReorderKind.DashboardItems)
                source = _item is NoteCardViewModel
                    ? VisualDescendants(source).OfType<NoteCardControl>().FirstOrDefault() ?? source
                    : VisualDescendants(source).OfType<FrameworkElement>().FirstOrDefault(element => ReferenceEquals(element.Tag, _item)) ?? source;
            else if (GetKind(_list) == ItemReorderKind.Flashcards)
                // Dim the complete item outside its cached paint, including selection chrome.
                // A face-level opacity would be captured into its reusable scroll tile.
                source = VisualDescendants(source).OfType<CollectionSelectionFrame>().FirstOrDefault() ?? source;
            else if (GetKind(_list) == ItemReorderKind.QuizQuestions)
                source = VisualDescendants(source).OfType<Border>().FirstOrDefault(element => element.Name == "QuizQuestionFace") ?? source;
            var grab = _source.TranslatePoint(_start, source);
            _source = null; _item = null; _selectionPress = null;
            var owner = Window.GetWindow(_list); bool cancelled = false;
            void Deactivated(object? sender, EventArgs e) => cancelled = true;
            void Continue(object sender, QueryContinueDragEventArgs e)
            {
                if (cancelled || !_list.IsLoaded) { e.Action = DragAction.Cancel; e.Handled = true; }
            }
            if (owner is not null) owner.Deactivated += Deactivated;
            source.QueryContinueDrag += Continue;
            // A grip is a Button and captures the pointer on press. Hand capture over
            // to OLE explicitly; the native drag must not compete with button capture.
            if (Mouse.Captured is DependencyObject captured && HasHandle(captured, _list)) Mouse.Capture(null);
            _dragging = true;
            DragOwner = owner;
            if (source is NoteCardControl) MainWindow.SetNoteDragInProgress(true);
            ItemDragScroll? scroll = null;
            try
            {
                if (FindScroll(_list) is { } viewer) scroll = new ItemDragScroll(viewer, point => ItemReorderBehavior.RefreshPreview(owner, payload, point));
                DragStateChanged?.Invoke();
                DashboardDragGhost.Execute(source, data, DragDropEffects.Move, grab, preview); args.Handled = true;
            }
            finally
            {
                scroll?.Dispose();
                _dragging = false; _suppressUp = true; _previewState?.Clear(); Clear();
                DragOwner = null;
                if (source is NoteCardControl) MainWindow.SetNoteDragInProgress(false);
                source.QueryContinueDrag -= Continue;
                if (owner is not null) owner.Deactivated -= Deactivated;
                DragStateChanged?.Invoke();
            }
        }
        internal void Over(object sender, DragEventArgs args)
        {
            if (args.Data.GetData(DataFormat) is not Payload payload) return;
            if (_adapter is null) LoadAdapter();
            if (_adapter is null || !ReferenceEquals(_adapter.Owner, payload.Adapter.Owner) || _adapter.Kind != payload.Adapter.Kind) return;
            if (_previewState is not null && !ReferenceEquals(_previewState, this)) _previewState.Clear();
            _previewState = this;
            _destination = Resolve(args.GetPosition(_list), payload);
            if (_destination is null)
            {
                ClearPreview();
                args.Handled = true; args.Effects = DragDropEffects.None;
                return;
            }
            if (Window.GetWindow(_list) is MainWindow main) main.ClearAllDropZoneBorderVisuals();
            ShowPreview();
            args.Effects = DragDropEffects.Move; args.Handled = true;
        }
        private Destination? Resolve(Point point, Payload payload)
        {
            bool flashcards = GetKind(_list) == ItemReorderKind.Flashcards;
            var viewport = flashcards ? FlashcardViewport() : Rect.Empty;
            if (flashcards && !viewport.Contains(point)) return null;
            var places = new List<(FrameworkElement Container, Rect Bounds)>();
            var vertical = GetKind(_list) is ItemReorderKind.DashboardGroups or ItemReorderKind.QuizQuestions or ItemReorderKind.QuizOptions or ItemReorderKind.AiTools
                || _list is DashboardVirtualizedCardGrid { Layout: DashboardCardGridLayout.VerticalList };
            Destination? best = null; double distance = double.MaxValue;
            foreach (var container in Realized(_list))
            {
                var item = _list.ItemContainerGenerator.ItemFromContainer(container);
                var rect = flashcards ? FaceBounds(container)
                    : container.TransformToAncestor(_list).TransformBounds(new Rect(container.RenderSize));
                if (rect.Width <= 0 || rect.Height <= 0) continue;
                places.Add((container, rect));
                if (flashcards)
                {
                    var visible = Rect.Intersect(rect, viewport);
                    if (visible.IsEmpty || visible.Width <= 0 || visible.Height <= 0) continue;
                }
                if (payload.ItemSet.Contains(item)) { if (rect.Contains(point)) return null; continue; }
                // As in the pages tree: the middle third of a page takes what is dropped into it,
                // the thirds beside it place it before or after. Where it cannot go in, nothing.
                if (rect.Contains(point) && _adapter!.CanNest(payload.Items, item) is bool nests)
                {
                    var along = vertical ? (point.Y - rect.Top) / rect.Height : (point.X - rect.Left) / rect.Width;
                    if (along is >= 1 / 3.0 and <= 2 / 3.0) return nests ? new(container, item, false, rect, vertical, Into: true) : null;
                }
                bool after = vertical ? point.Y >= rect.Top + rect.Height / 2 : point.X >= rect.Left + rect.Width / 2;
                var dx = vertical ? Math.Max(rect.Left - point.X, Math.Max(0, point.X - rect.Right)) : Math.Abs(point.X - (after ? rect.Right : rect.Left));
                var dy = vertical ? Math.Abs(point.Y - (after ? rect.Bottom : rect.Top)) : Math.Max(rect.Top - point.Y, Math.Max(0, point.Y - rect.Bottom));
                var score = dx * dx + dy * dy;
                if (score >= distance) continue;
                distance = score; best = new(container, item, after, rect, vertical);
            }
            if (best is null || !_adapter!.CanDrop(payload.Adapter, payload.Items, best.Item)) return null;
            if (best.Into) return best;
            // Only the neighbours in its row or column decide the gap; faces are looked up for those alone.
            var beside = places.Where(place => Overlap(place.Bounds, best.Bounds, vertical) >= .5)
                .Select(place => flashcards ? place.Bounds : FaceBounds(place.Container)).ToList();
            var face = flashcards ? best.Bounds : FaceBounds(best.Container);
            return best with { Bounds = face, GapCentre = GapCentre(face, best.After, vertical, beside) };
        }
        private Rect FlashcardViewport()
        {
            if (_flashcardViewport is null || !_list.IsAncestorOf(_flashcardViewport))
                _flashcardViewport = VisualDescendants(_list).OfType<ScrollContentPresenter>().FirstOrDefault();
            return _flashcardViewport is { } viewport
                ? viewport.TransformToAncestor(_list).TransformBounds(new Rect(viewport.RenderSize))
                : new Rect(_list.RenderSize);
        }
        /// <summary>What is seen of an item: its face without the room around it that its container also holds.</summary>
        private Rect FaceBounds(FrameworkElement container)
        {
            // A group holds cards with frames of their own.
            var frame = GetKind(_list) == ItemReorderKind.DashboardGroups ? null
                : VisualDescendants(container).OfType<CollectionSelectionFrame>().FirstOrDefault();
            if (frame is { ActualWidth: > 0, ActualHeight: > 0 } && VisualTreeHelper.GetParent(frame) is Visual parent)
            {
                // Use the cached face insets and layout origin, excluding the frame's
                // hover lift. Padding and the unused half of a flip never define a slot.
                var offset = VisualTreeHelper.GetOffset(frame); var inset = frame.FaceMargin;
                var face = new Rect(offset.X + inset.Left, offset.Y + inset.Top,
                    Math.Max(0, frame.ActualWidth - inset.Left - inset.Right), Math.Max(0, frame.ActualHeight - inset.Top - inset.Bottom));
                return parent.TransformToAncestor(_list).TransformBounds(face);
            }
            var content = container as ContentPresenter ?? VisualDescendants(container).OfType<ContentPresenter>().FirstOrDefault();
            var root = content is not null && VisualTreeHelper.GetChildrenCount(content) > 0 && VisualTreeHelper.GetChild(content, 0) is FrameworkElement shown ? shown : container;
            return root.TransformToAncestor(_list).TransformBounds(new Rect(root.RenderSize));
        }
        private static double Overlap(Rect a, Rect b, bool vertical)
            => vertical ? (Math.Min(a.Right, b.Right) - Math.Max(a.Left, b.Left)) / Math.Min(a.Width, b.Width)
                : (Math.Min(a.Bottom, b.Bottom) - Math.Max(a.Top, b.Top)) / Math.Min(a.Height, b.Height);
        private static double GapCentre(Rect face, bool after, bool vertical, List<Rect> beside)
        {
            var (start, end) = vertical ? (face.Top, face.Bottom) : (face.Left, face.Right);
            double? before = null, next = null;
            foreach (var other in beside)
            {
                var (otherStart, otherEnd) = vertical ? (other.Top, other.Bottom) : (other.Left, other.Right);
                if (otherEnd <= start + .5) before = Math.Max(before ?? otherEnd, otherEnd);
                if (otherStart >= end - .5) next = Math.Min(next ?? otherStart, otherStart);
            }
            // At an outside edge, mirror the measured spacing; an item alone keeps the
            // 16 DIP the flashcard grid has between its cards.
            double? beforeGap = start - before, afterGap = next - end;
            double gap = after ? afterGap ?? beforeGap ?? 16 : beforeGap ?? afterGap ?? 16;
            return after ? end + gap / 2 : start - gap / 2;
        }
        internal void Drop(object sender, DragEventArgs args)
        {
            if (args.Data.GetData(DataFormat) is not Payload payload || _adapter is null) return;
            if (!ReferenceEquals(_adapter.Owner, payload.Adapter.Owner) || _adapter.Kind != payload.Adapter.Kind) return;
            var destination = Resolve(args.GetPosition(_list), payload);
            Clear();
            args.Handled = true; args.Effects = DragDropEffects.None;
            if (destination is null) return;
            args.Effects = ReorderMotion.Commit(_list, () => destination.Into ? _adapter.Nest(payload.Items, destination.Item) : _adapter.CanDrop(payload.Adapter, payload.Items, destination.Item)
                && _adapter.Move(payload.Items, destination.Item, destination.After), payload.ItemSet) ? DragDropEffects.Move : DragDropEffects.None;
        }
        private void Leave(object sender, DragEventArgs args)
        {
            var point = args.GetPosition(_list);
            if (point.X < 0 || point.Y < 0 || point.X > _list.ActualWidth || point.Y > _list.ActualHeight) Clear();
        }
        private void ShowPreview()
        {
            if (_destination is null) { ClearPreview(); return; }
            if (_destination.Into)
            {
                ClearMarker();
                NoteCardControl.ShowDropGlow(VisualDescendants(_destination.Container).OfType<NoteCardControl>().FirstOrDefault());
                return;
            }
            NoteCardControl.ClearDropGlowOwner();
            _layer ??= AdornerLayer.GetAdornerLayer(_list);
            if (_layer is null) return;
            if (_adorner is null) { _adorner = new InsertionAdorner(_list); _layer.Add(_adorner); }
            // The adorner lives above the ScrollViewer, so its descendants' clipping
            // does not apply automatically. Match the actual content viewport.
            if (GetKind(_list) == ItemReorderKind.Flashcards)
                _adorner.SetViewport(FlashcardViewport());
            var (face, vertical, gap) = (_destination.Bounds, _destination.Vertical, _destination.GapCentre);
            _adorner.Line.Show((_destination.Item, _destination.After), vertical ? new(face.Left + face.Width / 2, gap) : new(gap, face.Top + face.Height / 2),
                Math.Max(0, (vertical ? face.Width : face.Height) - 16), horizontal: vertical);
        }
        internal void RefreshPreview(Point point, Payload payload)
        {
            _destination = Resolve(point, payload);
            ShowPreview();
        }
        private void MenuOpening(object sender, ContextMenuEventArgs args)
        {
            if (_adapter?.IsEnabled != true || !ReferenceEquals(FindList(args.OriginalSource as DependencyObject), _list)) return;
            var source = args.OriginalSource as DependencyObject;
            if (source is null) return;
            ContextMenu? menu = null;
            for (var current = source; current is not null && !ReferenceEquals(current, _list); current = Parent(current))
                if (current is FrameworkElement { ContextMenu: { } found }) { menu = found; break; }
            if (menu is null) return;
            PopulateMenu(menu, source);
        }
        internal void PopulateMenu(ContextMenu menu, DependencyObject source)
        {
            ClearMenuActions(menu);
            if (!GetMenuActions(menu) || _adapter?.IsEnabled != true || ItemsControl.ContainerFromElement(_list, source) is not FrameworkElement container) return;
            var item = _list.ItemContainerGenerator.ItemFromContainer(container);
            var moving = _adapter.DraggedItems(item);
            var selected = moving.ToHashSet();
            var visible = _list.Items.Cast<object>().ToList();
            var indices = visible.Select((value, index) => (value, index)).Where(pair => selected.Contains(pair.value)).Select(pair => pair.index).ToArray();
            if (indices.Length == 0) return;
            // What removes the item stays last, behind the menu's last line.
            int at = menu.Items.Count;
            for (int i = menu.Items.Count - 2; i > 0; i--) if (menu.Items[i] is Separator) { at = i; break; }
            if (menu.Items.Count > 0) menu.Items.Insert(at++, new Separator { Tag = MenuTag });
            foreach (var after in new[] { false, true })
            {
                int index = after ? indices.Max() + 1 : indices.Min() - 1;
                var anchor = index >= 0 && index < visible.Count ? visible[index] : null;
                var action = new MenuItem { Header = LocalizationService.GetString(after ? "ReorderLater" : "ReorderEarlier"), Tag = MenuTag,
                    IsEnabled = anchor is not null && _adapter.CanDrop(_adapter, moving, anchor) };
                action.Click += (_, e) => { if (anchor is not null) ReorderMotion.Commit(_list, () => _adapter.Move(moving, anchor, after)); e.Handled = true; };
                menu.Items.Insert(at++, action);
            }
        }
        internal bool MoveStep(DependencyObject handle, bool after)
        {
            var (moving, anchor) = StepTarget(handle, after);
            return anchor is not null && ReorderMotion.Commit(_list, () => _adapter!.Move(moving, anchor, after));
        }
        internal bool CanStep(DependencyObject handle, bool after) => StepTarget(handle, after).Anchor is not null;
        private (IReadOnlyList<object> Moving, object? Anchor) StepTarget(DependencyObject handle, bool after)
        {
            if (_adapter?.IsEnabled != true || ItemsControl.ContainerFromElement(_list, handle) is not FrameworkElement container) return ([], null);
            var item = _list.ItemContainerGenerator.ItemFromContainer(container);
            var moving = _adapter.DraggedItems(item);
            int first = int.MaxValue, last = -1;
            if (moving.Count == 1) first = last = _list.Items.IndexOf(moving[0]);
            else
            {
                var set = moving.ToHashSet();
                for (int i = 0; i < _list.Items.Count; i++)
                    if (set.Contains(_list.Items[i])) { first = Math.Min(first, i); last = i; }
            }
            if (first < 0 || last < 0) return ([], null);
            int index = after ? last + 1 : first - 1;
            return (moving, index >= 0 && index < _list.Items.Count && _adapter.CanDrop(_adapter, moving, _list.Items[index]) ? _list.Items[index] : null);
        }
        private void ClearPreview() { ClearMarker(); NoteCardControl.ClearDropGlowOwner(); }
        private void ClearMarker()
        {
            if (_adorner is not { } leaving || _layer is not { } layer) return;
            _adorner = null; leaving.Line.Hide(() => layer.Remove(leaving));
        }
        internal void Clear() { ClearPreview(); _destination = null; if (ReferenceEquals(_previewState, this)) _previewState = null; }
        private void Unloaded(object sender, RoutedEventArgs args) { Clear(); _adapter = null; _source = null; _item = null; _flashcardViewport = null; _layer = null; }
        public void Dispose()
        {
            Clear(); _list.Loaded -= Loaded; _list.Unloaded -= Unloaded;
            _list.DataContextChanged -= ContextChanged;
            _list.PreviewMouseLeftButtonDown -= Down; _list.RemoveHandler(UIElement.PreviewMouseMoveEvent, new MouseEventHandler(Move));
            _list.PreviewMouseLeftButtonUp -= Up; _list.PreviewDragOver -= Over; _list.PreviewDragLeave -= Leave; _list.PreviewDrop -= Drop; _list.ContextMenuOpening -= MenuOpening;
        }
    }
    private static void RefreshPreview(Window? owner, Payload payload, Point screenPoint)
    {
        if (!_dragging || owner is not { IsLoaded: true }) return;
        var point = owner.PointFromScreen(screenPoint);
        var hit = owner.InputHitTest(point) as DependencyObject;
        var list = FindDragList(hit, payload);
        var state = list?.GetValue(StateProperty) as State;
        if (!ReferenceEquals(_previewState, state)) _previewState?.Clear();
        if (state is null || list is null) return;
        _previewState = state;
        state.RefreshPreview(owner.TranslatePoint(point, list), payload);
    }
    internal static IEnumerable<FrameworkElement> Realized(ItemsControl list)
    {
        var stack = new Stack<DependencyObject>(); stack.Push(list);
        while (stack.TryPop(out var node))
        {
            if (!ReferenceEquals(node, list) && node is FrameworkElement element && ReferenceEquals(ItemsControl.ItemsControlFromItemContainer(element), list))
            { yield return element; continue; }
            if (node is not Visual) continue;
            for (int i = VisualTreeHelper.GetChildrenCount(node) - 1; i >= 0; i--) stack.Push(VisualTreeHelper.GetChild(node, i));
        }
    }
    private static IEnumerable<DependencyObject> VisualDescendants(DependencyObject element)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(element); i++)
        {
            var child = VisualTreeHelper.GetChild(element, i); yield return child;
            foreach (var nested in VisualDescendants(child)) yield return nested;
        }
    }
    private static DependencyObject? Parent(DependencyObject element) => element is Visual ? VisualTreeHelper.GetParent(element) : LogicalTreeHelper.GetParent(element);
    private static ItemsControl? FindList(DependencyObject? source)
    {
        for (var current = source; current is not null; current = Parent(current))
            if (current is ItemsControl list && GetKind(list) != ItemReorderKind.None) return list;
        return null;
    }
    internal static bool MoveFromHandle(DependencyObject handle, bool after)
        => FindList(handle)?.GetValue(StateProperty) is State state && state.MoveStep(handle, after);
    internal static bool CanMoveFromHandle(DependencyObject handle, bool after)
        => FindList(handle)?.GetValue(StateProperty) is State state && state.CanStep(handle, after);
    internal static ItemsControl? FindReorderList(DependencyObject element) => FindList(element);
    internal static void PrepareContextMenu(ContextMenu menu, DependencyObject placementTarget)
    {
        if (FindList(placementTarget)?.GetValue(StateProperty) is State state) state.PopulateMenu(menu, placementTarget);
        else ClearMenuActions(menu);
    }
    private static void ClearMenuActions(ContextMenu menu)
    {
        // The note menu is shared with Recents; never retain commands captured
        // from a previous dashboard owner or a now-disabled editor mode.
        foreach (var old in menu.Items.OfType<FrameworkElement>().Where(item => ReferenceEquals(item.Tag, MenuTag)).ToArray()) menu.Items.Remove(old);
    }
    private static ItemsControl? FindDragList(DependencyObject? source, Payload payload)
    {
        for (var current = source; current is not null; current = Parent(current))
            if (current is ItemsControl list && list.GetValue(StateProperty) is State state && state.Accepts(payload)) return list;
        return null;
    }
    private static bool HasHandle(DependencyObject? source, DependencyObject stop)
    {
        for (var current = source; current is not null && !ReferenceEquals(current, stop); current = Parent(current)) if (GetIsHandle(current)) return true;
        return false;
    }
    private static bool IsInteractive(DependencyObject? source, DependencyObject stop)
    {
        for (var current = source; current is not null && !ReferenceEquals(current, stop); current = Parent(current))
            if (current is ButtonBase or TextBoxBase or ComboBox or Thumb or CollectionSelectionToggle) return true;
        return false;
    }
    private static ScrollViewer? FindScroll(DependencyObject element)
    {
        var own = DescendantScroll(element); if (own?.ScrollableHeight > 0) return own;
        ScrollViewer? parent = null;
        for (var current = Parent(element); current is not null; current = Parent(current))
            if (current is ScrollViewer scroll) { parent ??= scroll; if (scroll.ScrollableHeight > 0) return scroll; }
        return own ?? parent;
    }
    private static SettingsPanel? FindSettings(DependencyObject element)
    {
        for (var current = Parent(element); current is not null; current = Parent(current))
            if (current is SettingsPanel settings) return settings;
        return null;
    }
    private static ScrollViewer? DescendantScroll(DependencyObject element)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(element); i++)
        {
            var child = VisualTreeHelper.GetChild(element, i);
            if (child is ScrollViewer scroll) return scroll;
            if (child is ItemsPresenter or ItemsControl) continue;
            if (DescendantScroll(child) is { } nested) return nested;
        }
        return null;
    }
    private sealed class InsertionAdorner : Adorner
    {
        // AdornerLayer manages the adorner's own clip during layout, so the viewport's boundary is the stage's.
        private readonly Canvas _stage = new();
        internal DropLine Line { get; } = new();
        internal InsertionAdorner(UIElement owner) : base(owner)
        {
            IsHitTestVisible = false; _stage.Children.Add(Line); AddVisualChild(_stage);
        }
        internal void SetViewport(Rect bounds)
        {
            if (_stage.Clip?.Bounds == bounds) return;
            var clip = new RectangleGeometry(bounds); clip.Freeze(); _stage.Clip = clip;
        }
        protected override int VisualChildrenCount => 1;
        protected override Visual GetVisualChild(int index) => _stage;
        protected override Size ArrangeOverride(Size size) { _stage.Arrange(new Rect(size)); return size; }
    }
}
