using Scriblucent;
using Scriblucent.Animations;
using Scriblucent.Behaviors;
using Scriblucent.ViewModels;
using Scriblucent.Localization;
using Scriblucent.Views;
using Scriblucent.Rendering;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;

namespace Scriblucent.Controls;

public partial class NoteCardControl : UserControl
{
    protected override System.Windows.Automation.Peers.AutomationPeer OnCreateAutomationPeer() => new CardPeer(this);

    /// <summary>
    /// A card reads as one item: its title, with its place, tags and preview as its description,
    /// and only its buttons inside. Each text, picture and shadow layer of its own would be one
    /// more element that WPF builds and announces for every card shown while any UI Automation
    /// client listens (many programs do), which made a card cost four times as much.
    /// </summary>
    private sealed class CardPeer(NoteCardControl owner) : System.Windows.Automation.Peers.FrameworkElementAutomationPeer(owner)
    {
        protected override string GetClassNameCore() => nameof(NoteCardControl);
        protected override System.Windows.Automation.Peers.AutomationControlType GetAutomationControlTypeCore() => System.Windows.Automation.Peers.AutomationControlType.Group;
        protected override string GetNameCore() => (owner.DataContext as NoteCardViewModel)?.Title ?? string.Empty;
        protected override string GetHelpTextCore() => owner.DataContext is not NoteCardViewModel page ? string.Empty
            : string.Join(" · ", new[] { page.ParentPath, page.TagsDisplay, CreatePeerForElement(owner.ContentPreview)?.GetName() }.Where(part => !string.IsNullOrWhiteSpace(part)));
        protected override List<System.Windows.Automation.Peers.AutomationPeer>? GetChildrenCore()
            => [.. new UIElement[] { owner.FavoriteButton, owner.MenuButton, owner.SubpagesButton }.Where(button => button.Visibility != Visibility.Collapsed).Select(CreatePeerForElement).OfType<System.Windows.Automation.Peers.AutomationPeer>()];
    }

    private static WeakReference<NoteCardControl>? _dropGlowOwner;

    /// <summary>Where in the window the button went down on this card; null when it did not (or
    /// when that press became a drag). Only a card's own press opens or drags it.</summary>
    private Point? _pressedInWindow;
    public NoteCardControl()
    {
        InitializeComponent();

        // Use PreviewMouseLeftButtonUp so clicks inside child controls still trigger opening the editor
        PreviewMouseLeftButtonUp += NoteCardControl_PreviewMouseLeftButtonUp;
        // The menu key opens the page menu under ⋯, as its click does.
        ContextMenuOpening += (_, e) =>
        {
            e.Handled = true;
            if (Window.GetWindow(this) is not MainWindow { DataContext: MainViewModel { IsMassSelectMode: true } })
                OpenContextMenu(MenuButton, PlacementMode.Bottom);
        };
        Loaded += OnCardLoaded;
        Unloaded += OnUnloaded;
        Cursor = Cursors.Hand;
    }

    /// <summary>
    /// Clears what a card moving between groups had set on it, before it is used for another item:
    /// a move cut short would otherwise leave it on whatever the card shows next.
    /// </summary>
    internal void PrepareForReuse()
    {
        IsHitTestVisible = true;
        Opacity = 1;
        UiMotion.EndMotionPrep(this);
    }

    private void OnCardLoaded(object sender, RoutedEventArgs e)
    {
        if (ContentPreview is null)
            return;

        DataContextChanged += NoteCardControl_DataContextChanged;
        RebuildContentPreview(DataContext as NoteCardViewModel);
    }

    private void NoteCardControl_DataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
        => RebuildContentPreview(e.NewValue as NoteCardViewModel);

    private NoteCardViewModel? _previewViewModel;
    private string? _previewContent;
    private NoteCardViewModel? _observedNote;

    private void ObservePreview(NoteCardViewModel? viewModel)
    {
        if (!ReferenceEquals(_observedNote, viewModel))
        {
            if (_observedNote is not null) _observedNote.PropertyChanged -= PreviewPropertyChanged;
            _observedNote = viewModel;
            if (_observedNote is not null) _observedNote.PropertyChanged += PreviewPropertyChanged;
        }
    }

    private void RebuildContentPreview(NoteCardViewModel? viewModel)
    {
        ObservePreview(viewModel);
        var content = viewModel?.Content ?? string.Empty;
        if (ReferenceEquals(_previewViewModel, viewModel) && _previewContent == content
            && ReferenceEquals(ContentPreview.Preview, viewModel?.Document.CardPreview)) return;
        _previewViewModel = viewModel;
        _previewContent = content;
        ContentPreview.Preview = viewModel?.Preview;
    }

    private void PreviewPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(NoteCardViewModel.Content)) RebuildContentPreview(DataContext as NoteCardViewModel);
    }
    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        DataContextChanged -= NoteCardControl_DataContextChanged;
        ContentPreview.Preview = null;
        if (_observedNote is not null) _observedNote.PropertyChanged -= PreviewPropertyChanged;
        _observedNote = null;
        _previewViewModel = null;
        _previewContent = null;
        CardSurfaceMotionBehavior.Cleanup(this);
    }

    private void NoteCardControl_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        var pressedHere = _pressedInWindow is not null;
        _pressedInWindow = null;
        if (!pressedHere)
            return;

        // Its buttons do their own.
        if (Actions.IsMouseOver || SubpagesButton.IsMouseOver)
            return;

        // Don't open the editor when the mass-select checkbox was clicked
        if (CollectionSelectionToggle.IsSelectionToggle(e.OriginalSource as DependencyObject))
            return;

        // Get the ViewModel from DataContext
        var viewModel = DataContext as NoteCardViewModel;
        var mainWindow = Window.GetWindow(this) as MainWindow;
        var mainVm = mainWindow?.DataContext as MainViewModel;

        if (viewModel != null && mainVm?.IsMassSelectMode == true)
        {
            // The inner shared frame owns selection; do not toggle a second time on mouse-up.
            return;
        }

        // Only proceed if both exist
        if (viewModel != null && mainWindow != null)
            mainWindow.OpenDashboardItem(viewModel, MainWindow.OpensBehind);
    }

    private void OnPreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        _pressedInWindow = e.GetPosition(null);
    }

    private void OnPreviewMouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (Window.GetWindow(this) is MainWindow { DataContext: MainViewModel { IsMassSelectMode: true } })
            return;

        OpenContextMenu(this, PlacementMode.MousePoint);
        e.Handled = true;
    }

    private void OnMouseMove(object sender, MouseEventArgs e)
    {
        // Let go somewhere else, or carried (the list drags it), the press is over.
        if (e.LeftButton != MouseButtonState.Pressed || DashboardDragGhost.IsCarried(_pressedInWindow, e))
            _pressedInWindow = null;
    }

    internal static void ClearDropGlowOwner()
    {
        if (_dropGlowOwner?.TryGetTarget(out var owner) == true)
            owner.ResetDropGlowVisual();

        _dropGlowOwner = null;
    }

    internal void ResetDropGlow()
    {
        ReleaseDropGlowOwnership();
        ResetDropGlowVisual();
    }

    /// <summary>The one card that would take what is dragged, lit; null, none.</summary>
    internal static void ShowDropGlow(NoteCardControl? owner)
    {
        if (owner is null)
        {
            ClearDropGlowOwner();
            return;
        }

        if (_dropGlowOwner?.TryGetTarget(out var previous) == true)
        {
            if (ReferenceEquals(previous, owner))
                return;

            previous.ResetDropGlowVisual();
        }

        _dropGlowOwner = new WeakReference<NoteCardControl>(owner);
        owner.EnsureDropGlow(1, 2.5);
    }

    private void ReleaseDropGlowOwnership()
    {
        if (_dropGlowOwner?.TryGetTarget(out var owner) == true && ReferenceEquals(owner, this))
            _dropGlowOwner = null;
    }

    private void ResetDropGlowVisual()
        => DashboardDropGlowVisual.Reset(DropGlow);

    internal void SetDropGlowSuppressed(bool suppressed)
    {
        if (suppressed)
            ResetDropGlow();

        DropGlow.Visibility = suppressed ? Visibility.Collapsed : Visibility.Visible;
    }

    internal void SetDragDimmed(bool dimmed, double fadedOpacity = 0.22)
    {
        if (dimmed)
        {
            SetDropGlowSuppressed(true);
            Opacity = fadedOpacity;
        }
        else
        {
            SetDropGlowSuppressed(false);
            ClearValue(OpacityProperty);
        }

        IsHitTestVisible = true;
    }

    internal void ClearDragVisualState()
    {
        if (DashboardDragGhost.IsActiveDragSource(this))
            return;

        SetDragDimmed(false);
    }

    internal void PrepareForMoveExit()
    {
        ReleaseDropGlowOwnership();
        ResetDropGlowVisual();
        SetDropGlowSuppressed(true);
        UiMotion.Stop(this);
        SetDragDimmed(false);
    }

    private void EnsureDropGlow(double opacity, double thickness)
        => DashboardDropGlowVisual.Animate(DropGlow, opacity, thickness);

    private void OnDataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        // Reused for another page while pressed, that page was not what was pressed.
        _pressedInWindow = null;
        ClearDragVisualState();
        IndicatorRevealMotionBehavior.SyncContainer(this);
    }

    private void FavoriteButton_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is NoteCardViewModel page && Window.GetWindow(this)?.DataContext is MainViewModel vm) vm.SetFavorite(page.Document.Id, !page.Document.IsPinned);
        e.Handled = true;
    }

    private void OnMenuButtonClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button button)
            OpenContextMenu(button, PlacementMode.Bottom);
    }

    /// <summary>The page menu the pages tree shows too, built as it opens.</summary>
    private void OpenContextMenu(FrameworkElement placementTarget, PlacementMode placement)
    {
        if (DataContext is NoteCardViewModel page && Window.GetWindow(this) is MainWindow host)
            host.OpenPageMenu(page, placementTarget, placement);
    }
}
