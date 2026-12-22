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
            => [.. new UIElement[] { owner.MenuButton, owner.SubpagesButton }.Where(button => button.Visibility != Visibility.Collapsed).Select(CreatePeerForElement).OfType<System.Windows.Automation.Peers.AutomationPeer>()];
    }

    private static WeakReference<NoteCardControl>? _dropGlowOwner;

    /// <summary>Where in the window the button went down on this card; null when it did not (or
    /// when that press became a drag). Only a card's own press opens or drags it.</summary>
    private Point? _pressedInWindow;
    private CardTileRequestLease? _tileRequest;
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<System.Windows.Media.Imaging.BitmapSource, System.Windows.Media.Imaging.CroppedBitmap> ScrollFaces = new();
    internal static System.Windows.Media.Imaging.BitmapSource CropScrollTile(System.Windows.Media.Imaging.BitmapSource source)
        => ScrollFaces.GetValue(source, tile =>
        {
            // Tiles include the grid's outer margin; the control already owns that margin.
            // Reuse a frozen view of just the face so cached paint never enlarges/clips the card.
            double scaleX = tile.DpiX / 96, scaleY = tile.DpiY / 96;
            int x = (int)Math.Round(SkiaCardRenderer.CardMarginDip * scaleX);
            int y = (int)Math.Round(SkiaCardRenderer.CardMarginDip * scaleY);
            var face = new System.Windows.Media.Imaging.CroppedBitmap(tile, new Int32Rect(x, y,
                (int)Math.Round(SkiaCardRenderer.CardWidthDip * scaleX), (int)Math.Round(SkiaCardRenderer.MinCardHeightDip * scaleY)));
            face.Freeze();
            return face;
        });
    private void CancelTileRequest() { _tileRequest?.Dispose(); _tileRequest = null; }
    private void TileCacheInvalidated() { if (IsLoaded && IsVisible && IsBitmapMode) ApplyBitmapMode(); }

    /// <summary>
    /// Bitmap mode: the card shows only its cached per-note bitmap (see NoteCardBitmapCache)
    /// instead of the live template. During smooth-scroll sessions every container switches to
    /// bitmap mode, so rebinding a recycled container becomes a single Image source swap instead
    /// of re-rasterizing the live card drawing.
    /// </summary>
    public static readonly DependencyProperty IsBitmapModeProperty = DependencyProperty.Register(
        nameof(IsBitmapMode),
        typeof(bool),
        typeof(NoteCardControl),
        new PropertyMetadata(false, OnIsBitmapModeChanged));

    public bool IsBitmapMode
    {
        get => (bool)GetValue(IsBitmapModeProperty);
        set => SetValue(IsBitmapModeProperty, value);
    }

    private static void OnIsBitmapModeChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var card = (NoteCardControl)d;
        card.ApplyBitmapMode();
        // Returning to live needs the preview built (it was skipped while in bitmap mode).
        if (!card.IsBitmapMode && e.OldValue is true)
            card.RebuildContentPreview(card.DataContext as NoteCardViewModel);
    }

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
        IsVisibleChanged += (_, e) =>
        {
            if (e.NewValue is false) CancelTileRequest();
            else if (IsLoaded && IsBitmapMode) ApplyBitmapMode();
        };
        Cursor = Cursors.Hand;
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        if (IsBitmapMode && BitmapLayer?.Source is System.Windows.Media.Imaging.BitmapSource bitmap)
        {
            var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(this).PixelsPerDip;
            return new Size(bitmap.PixelWidth / dpi, bitmap.PixelHeight / dpi);
        }

        var sw = System.Diagnostics.Stopwatch.StartNew();
        var result = base.MeasureOverride(availableSize);
        if (Scriblucent.Services.ScrollPerfDiag.Enabled && sw.Elapsed.TotalMilliseconds > 3)
        {
            var vm = DataContext as NoteCardViewModel;
            var preview = vm?.Document?.CardPreview?.Text;
            Scriblucent.Services.ScrollPerfDiag.Log(
                $"cardMeasure\t{sw.Elapsed.TotalMilliseconds:F2}\tpreviewLen={preview?.Length ?? 0}\tpreviewHead={(preview is null ? "" : preview.Substring(0, Math.Min(60, preview.Length))).Replace("\t", " ").Replace("\n", " ")}");
        }

        return result;
    }

    private void ApplyBitmapMode()
    {
        CancelTileRequest();
        if (BitmapLayer is null || CardBorder is null || CardShadow is null)
            return;

        var bitmapMode = IsBitmapMode;
        BitmapLayer.Visibility = bitmapMode ? Visibility.Visible : Visibility.Collapsed;
        CardBorder.Visibility = bitmapMode ? Visibility.Collapsed : Visibility.Visible;
        CardShadow.Visibility = bitmapMode ? Visibility.Collapsed : Visibility.Visible;

        if (bitmapMode && IsLoaded && IsVisible && DataContext is NoteCardViewModel vm)
        {
            var lease = _tileRequest = new CardTileRequestLease();
            var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(this).PixelsPerDip;
            var requestedVm = vm;
            BitmapLayer.Source = CropScrollTile(Scriblucent.Rendering.SkiaCardTileCache.GetOrRequest(
                vm, dpi, Scriblucent.Rendering.SkiaTileRenderers.Notes, source =>
            {
                // The render landed on the thread pool and marshaled back; only apply if this
                // container still shows the same note in bitmap mode.
                if (lease.IsDisposed || !IsLoaded || !IsVisible || !IsBitmapMode || !ReferenceEquals(DataContext, requestedVm))
                    return;

                var previousHeight = (BitmapLayer.Source as System.Windows.Media.Imaging.BitmapSource)?.PixelHeight;
                var face = CropScrollTile(source);
                BitmapLayer.Source = face;
                if (previousHeight != face.PixelHeight)
                    InvalidateMeasure();
            }, lease: lease));
        }
        else if (!bitmapMode)
        {
            BitmapLayer.Source = null;
        }
    }

    /// <summary>
    /// Resets transient per-item visual state before this container is recycled for a different
    /// item. DashboardMotionEngine's group-move exit animation (HideCardShadowPlates/BeginMotionPrep)
    /// sets some of this state directly, outside the normal IsBitmapMode/DataContext-driven
    /// ApplyBitmapMode path - if that animation is interrupted before its own completion callback
    /// restores things (e.g. the item never actually leaves the view, or something else stops the
    /// in-flight storyboard), the state would otherwise survive onto whatever note this container
    /// gets rebound to next. Mirrors FlashcardFlipHost.PrepareForReuse for the same reason.
    /// </summary>
    internal void PrepareForReuse()
    {
        IsHitTestVisible = true;
        Opacity = 1;
        UiMotion.EndMotionPrep(this);
        ApplyBitmapMode();
    }

    /// <summary>
    /// Hides the nine-slice shadow layer while a smooth-scroll session is active (see
    /// DashboardScrollRenderGate.SetRealizedCardShadowVisibility) - the shadow is a notable
    /// part of each card's scroll-time draw cost, and flat cards during motion read the same
    /// once the elevation returns at rest.
    /// </summary>
    internal void SetScrollShadowVisible(bool visible)
    {
        if (CardShadow is null || IsBitmapMode)
            return;

        CardShadow.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
    }

    private void OnCardLoaded(object sender, RoutedEventArgs e)
    {
        if (ContentPreview is null)
            return;

        DataContextChanged += NoteCardControl_DataContextChanged;
        SkiaCardTileCache.Invalidated += TileCacheInvalidated;
        ObservePreview(DataContext as NoteCardViewModel);
        ApplyBitmapMode();
        if (!IsBitmapMode) RebuildContentPreview(DataContext as NoteCardViewModel);
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    { base.OnDpiChanged(oldDpi, newDpi); TileCacheInvalidated(); }

    private void NoteCardControl_DataContextChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        ObservePreview(e.NewValue as NoteCardViewModel);
        ApplyBitmapMode();
        // Defer the hidden inline preview while bitmap mode displays the cached tile.
        // Rebuild the preview when the card returns to live rendering.
        if (!IsBitmapMode)
            RebuildContentPreview(e.NewValue as NoteCardViewModel);
    }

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
        if (args.PropertyName is nameof(NoteCardViewModel.ParentPath) or nameof(NoteCardViewModel.PageIcon)) { if (IsBitmapMode) ApplyBitmapMode(); return; }
        if (args.PropertyName != nameof(NoteCardViewModel.Content)) return;
        if (IsBitmapMode) ApplyBitmapMode();
        else RebuildContentPreview(DataContext as NoteCardViewModel);
    }
    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        CancelTileRequest();
        SkiaCardTileCache.Invalidated -= TileCacheInvalidated;
        BitmapLayer.Source = null;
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

        // Don't open the editor when the three-dot menu button was clicked
        if (MenuButton.IsMouseOver || SubpagesButton.IsMouseOver)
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

        if (DataContext is NoteCardViewModel vm)
            vm.IsMenuVisible = true;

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
        if (IsBitmapMode)
            return;

        ClearDragVisualState();
        IndicatorRevealMotionBehavior.SyncContainer(this);
    }

    private void OnMouseEnter(object sender, MouseEventArgs e)
    {
        if (Window.GetWindow(this) is MainWindow { DataContext: MainViewModel { IsMassSelectMode: true } })
            return;

        if (DataContext is NoteCardViewModel vm)
            vm.IsMenuVisible = true;
    }

    private void OnMouseLeave(object sender, MouseEventArgs e)
    {
        if (DataContext is NoteCardViewModel vm)
            vm.IsMenuVisible = false;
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
