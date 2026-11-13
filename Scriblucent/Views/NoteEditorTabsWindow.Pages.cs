using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using Scriblucent.Animations;
using Scriblucent.Controls;
using Scriblucent.Localization;
using Scriblucent.Services;
using Scriblucent.ViewModels;

namespace Scriblucent;

/// <summary>
/// The pages beside the documents, as the main window's sidebar beside its dashboards. It opens
/// with the sidebar's motion and pushes the workspace aside; a window too narrow for both shows
/// it as a sheet over the workspace from its left edge instead, closed once a page is chosen.
/// Whether it is open is remembered for the next window.
/// </summary>
public partial class EditorWorkspaceWindow
{
    private const double PagesWidth = 272;
    private const double EditorMinimumWidth = 910;
    private const double SheetBleed = 32;
    private const double WindowCornerRadius = 8;
    private bool _pagesOpen, _pagesSheet, _pagesMoving;
    private Grid? _pagesSheetCard, _pagesSheetRoot;
    private Popup? _pagesPopup;
    private Border? _pagesSheetFace;
    private IInputElement? _pagesReturnFocus;
    private bool KeepPagesWorkspace => _pagesOpen;

    /// <summary>Whether a window this wide shows the pages beside the workspace (else as a sheet).</summary>
    internal static bool CanPinPages(double availableWidth) => availableWidth >= EditorMinimumWidth + PagesWidth;

    private void InitializePages()
    {
        PagesTree.PageOpened += _ => { if (_pagesSheet) ClosePages(remember: false); };
        PagesTree.SelectionChanged += UpdatePagesSelection;
        PagesHost.PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape && _pagesSheet) { ClosePages(remember: false); e.Handled = true; } };
        // Pages left beside the documents come back beside them, but only where there is room
        // for that: a new window never opens with a sheet over its document.
        Loaded += (_, _) =>
        {
            if (AppSettingsService.Load().NoteNavigatorPinned && CanPinPages(ActualWidth) && Application.Current.MainWindow is MainWindow main)
                main.EditorWorkspace.ShowPageNavigator();
        };
        SizeChanged += (_, _) => { if (_pagesOpen) PlacePages(animate: false); PlaceSheet(); };
        LocationChanged += (_, _) => PlaceSheet();
        StateChanged += (_, _) => Dispatcher.BeginInvoke(PlaceSheet, System.Windows.Threading.DispatcherPriority.Loaded);
        // Keys go to whichever native window holds focus; after a click into the note that is the
        // page's own. A press anywhere on the pages takes it back to this window, from which WPF
        // hands keys to the pages' fields and list.
        PagesHost.PreviewMouseDown += (_, _) => TakeKeyboardFromPage();
        // The sheet keeps its place in the window's order (WPF makes popups float above every
        // window); it is put away the moment the window starts to close, before any question.
        Activated += (_, _) => KeepSheetInWindowOrder();
        Closing += (_, _) => PutSheetAway();
        Closed += (_, _) => PutSheetAway();
    }

    /// <summary>The stage's gaps to the window (Workspace.FrameInset), kept by the floating card.</summary>
    private static readonly Thickness SheetInset = new(10, 6, 10, 10);

    /// <summary>The panel's own dress for where it stands. On the sidebar's fill its search is the
    /// canvas field; on the raised floating card, the inset field (Tokens.xaml field contract).
    /// The header row stays on the tab strip's centre line in both.</summary>
    private void DressPages(bool floating)
    {
        PagesSearchField.SetResourceReference(StyleProperty, floating ? "ChromeInsetFieldBorderStyle" : "ChromeFieldBorderStyle");
        PagesPanel.Margin = floating
            ? new Thickness(8, 22 - SheetInset.Top - 1, 8, 8)
            : new Thickness(8, 22, 8, 14);
    }

    private void PutSheetAway()
    {
        if (_pagesSheet) ClosePages(remember: false);
        DiscardSheet();
    }

    /// <summary>The floating card is taken apart when it goes and built afresh when it comes back.
    /// WPF places a reopened popup from what it kept of its last showing, not from where it is
    /// told: reopened, the card stood 21.6 above its place. Built new, every showing is placed
    /// as the first one is.</summary>
    private void DiscardSheet()
    {
        if (_pagesSheetCard is not null) UiMotion.Stop(_pagesSheetCard);
        if (_pagesPopup is not null)
        {
            _pagesPopup.Closed -= PagesSheetClosed;
            _pagesPopup.IsOpen = false;
            _pagesPopup.Child = null;
            WorkspaceGrid.Children.Remove(_pagesPopup);
        }
        if (_pagesSheetFace is not null) _pagesSheetFace.Child = null;
        _pagesPopup = null; _pagesSheetRoot = null; _pagesSheetCard = null; _pagesSheetFace = null;
        if (PagesSide.Child is null) PagesSide.Child = PagesHost;
        DressPages(floating: false);
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern IntPtr GetFocus();
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);

    /// <summary>Takes keyboard focus back from the native note page, so typing reaches the pages.
    /// Focusing this window as an element brings native focus to it for good (a bare SetFocus is
    /// handed straight back to the page); from here WPF delivers keys to the pages' fields and
    /// list, in the sheet too, while the window stays the active one.</summary>
    private void TakeKeyboardFromPage()
    {
        if (System.Windows.Interop.HwndSource.FromHwnd(GetFocus()) is not null) return;
        Keyboard.Focus(this);
    }

    /// <summary>The sheet is ordered as this window's own: above it, below its dialogs and below
    /// other apps, not always on top as a popup would be.</summary>
    private void KeepSheetInWindowOrder()
    {
        if (_pagesPopup?.IsOpen != true || _pagesSheetRoot is null) return;
        if (PresentationSource.FromVisual(_pagesSheetRoot) is System.Windows.Interop.HwndSource { Handle: var sheet } && sheet != IntPtr.Zero)
            SetWindowPos(sheet, new IntPtr(-2) /* not topmost */, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010 /* no size, move, activate */);
    }

    /// <summary>Keeps the sheet on the window's edge as the window moves, resizes or maximizes
    /// (a popup is its own window and keeps its place unless told), over the whole window beside
    /// it, and inside the window's rounded corners.</summary>
    private void PlaceSheet()
    {
        if (_pagesPopup?.IsOpen != true || _pagesSheetRoot is null || _pagesSheetFace is null) return;
        FitSheet();
        _pagesSheetRoot.UpdateLayout();
        ClipSheet();
        _pagesPopup.HorizontalOffset += .01; _pagesPopup.HorizontalOffset -= .01;
        KeepSheetInWindowOrder();
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct ScreenRect { public int Left, Top, Right, Bottom; }
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct MonitorInfo { public int Size; public ScreenRect Monitor, Work; public uint Flags; }
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern IntPtr MonitorFromWindow(IntPtr window, uint flags);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);

    /// <summary>Fits the sheet's popup to what of the window is on the screen. WPF moves a popup
    /// that would cross the screen's usable area (a window reaching under the taskbar or past an
    /// edge), which set the card above or beside its place; fitted, it is never moved. The card
    /// keeps the stage's gaps to the window, or to the usable area where the window runs past it,
    /// and its shadow rises into the title bar only as far as the screen allows.</summary>
    private void FitSheet()
    {
        if (_pagesSheetRoot is null || _pagesSheetFace is null || _pagesSheetCard is null || _pagesPopup is null || PagesSide.ActualHeight <= 0) return;
        if (PresentationSource.FromVisual(this) is not System.Windows.Interop.HwndSource { CompositionTarget: { } target } source) return;
        var info = new MonitorInfo { Size = System.Runtime.InteropServices.Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(MonitorFromWindow(source.Handle, 2 /* nearest */), ref info)) return;
        var toDip = target.TransformFromDevice;
        var workTop = toDip.Transform(new Point(info.Work.Left, info.Work.Top));
        var workEnd = toDip.Transform(new Point(info.Work.Right, info.Work.Bottom));
        var side = toDip.Transform(PagesSide.PointToScreen(new Point()));
        var windowRight = side.X + (Content is FrameworkElement content ? content.ActualWidth - PagesSide.TranslatePoint(new Point(), content).X : ActualWidth);
        var rise = Math.Clamp(side.Y - workTop.Y, 0, SheetBleed);
        var shift = Math.Max(0, workTop.X - side.X);
        var bottom = Math.Min(side.Y + PagesSide.ActualHeight, workEnd.Y);
        var right = Math.Min(windowRight, workEnd.X);
        _pagesPopup.VerticalOffset = -rise;
        _pagesPopup.HorizontalOffset = shift;
        _pagesSheetCard.Margin = new Thickness(SheetInset.Left, rise + SheetInset.Top, SheetBleed, 0);
        _pagesSheetFace.Height = Math.Max(120, bottom - SheetInset.Bottom - (side.Y + SheetInset.Top) - 2);
        _pagesSheetRoot.Height = Math.Max(0, bottom - (side.Y - rise));
        _pagesSheetRoot.Width = Math.Max(SheetInset.Left + PagesWidth + 2 + SheetBleed, right - (side.X + shift));
    }

    /// <summary>Windows 11 rounds a window's lower corners (not while maximized); the sheet, a
    /// window of its own, is rounded with them so it never pokes a square corner past them.</summary>
    private void ClipSheet()
    {
        if (_pagesSheetRoot is not { ActualWidth: > 0, ActualHeight: > 0 } root) return;
        double w = root.ActualWidth, h = root.ActualHeight;
        var r = WindowState == WindowState.Maximized || Environment.OSVersion.Version.Build < 22000 ? 0 : WindowCornerRadius;
        var shape = new StreamGeometry();
        using (var path = shape.Open())
        {
            path.BeginFigure(new Point(0, 0), true, true);
            path.LineTo(new Point(w, 0), false, false);
            path.LineTo(new Point(w, h - r), false, false);
            if (r > 0) path.ArcTo(new Point(w - r, h), new Size(r, r), 0, false, SweepDirection.Clockwise, false, false);
            path.LineTo(new Point(r, h), false, false);
            if (r > 0) path.ArcTo(new Point(0, h - r), new Size(r, r), 0, false, SweepDirection.Clockwise, false, false);
        }
        shape.Freeze();
        root.Clip = shape;
    }

    public void ShowPageNavigator(Guid? revealNoteId = null)
    {
        if (DataContext is not MainViewModel vm) return;
        if (!ReferenceEquals(PagesTree.DataContext, vm)) PagesTree.DataContext = vm;
        var current = revealNoteId ?? (_activeSession?.Key.Kind == EditorDocumentKind.Note ? _activeSession.Key.Id : null);
        if (current is Guid id) PagesTree.Reveal(id);
        NoPageState.Visibility = EditorTabs.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_pagesOpen) return;
        _pagesReturnFocus = Keyboard.FocusedElement;
        _pagesOpen = true;
        // Only pages kept beside the documents are remembered; a sheet is passing.
        if (CanPinPages(ActualWidth)) Remember(true);
        UpdatePagesToggle();
        PlacePages(animate: true);
    }

    private void PagesToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_pagesOpen) ClosePages(remember: true);
        else if (Application.Current.MainWindow is MainWindow main) main.EditorWorkspace.ShowPageNavigator();
    }

    private void PagesHide_Click(object sender, RoutedEventArgs e) => ClosePages(remember: true);

    private void PagesNew_Click(object sender, RoutedEventArgs e)
    {
        if (Application.Current.MainWindow is not MainWindow main) return;
        if (_pagesSheet) ClosePages(remember: false);
        main.EditorWorkspace.Create(EditorDocumentKind.Note);
    }

    /// <summary>The tab strip's toggle shows what it will do: open the pages, or put them away.</summary>
    private void UpdatePagesToggle()
    {
        if (EditorTabs.Template?.FindName("PagesToggle", EditorTabs) is not Button toggle) return;
        if (toggle.Content is Scriblucent.Icons.AppIcon icon) icon.Kind = _pagesOpen ? Scriblucent.Icons.AppIconKind.PanelLeftClose : Scriblucent.Icons.AppIconKind.PanelLeft;
        var label = LocalizationService.GetString(_pagesOpen ? "HidePages" : "ShowPages");
        toggle.ToolTip = label; System.Windows.Automation.AutomationProperties.SetName(toggle, label);
    }

    private void PagesSearch_TextChanged(object sender, TextChangedEventArgs e)
    {
        PagesSearchHint.Visibility = PagesSearch.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        PagesTree.Search(PagesSearch.Text);
    }

    private static void Remember(bool open)
    {
        var settings = AppSettingsService.Load();
        if (settings.NoteNavigatorPinned == open) return;
        settings.NoteNavigatorPinned = open;
        AppSettingsService.Save(settings);
    }

    private void ClosePages(bool remember)
    {
        if (!_pagesOpen) return;
        _pagesOpen = false;
        if (remember) Remember(false);
        UpdatePagesToggle();
        PlacePages(animate: true);
        if (_pagesReturnFocus is UIElement { IsVisible: true, IsEnabled: true } focus) Keyboard.Focus(focus);
    }

    /// <summary>Puts the pages where the window has room for them: beside the workspace, as a
    /// sheet over it, or away.</summary>
    private async void PlacePages(bool animate)
    {
        if (_pagesMoving) return;
        var docked = _pagesOpen && CanPinPages(ActualWidth);
        var sheet = _pagesOpen && !docked;
        if (sheet != _pagesSheet) ShowAsSheet(sheet, animate);
        var target = docked ? PagesWidth : 0;
        if (Math.Abs(PagesSide.Width - target) < .5) return;
        if (!animate || !MotionPolicy.Spatial || !IsLoaded)
        {
            PagesSide.Width = target;
            RestPagesContent();
            return;
        }
        // The page beside the panel is a native view that would re-wrap on every frame: it stands
        // as a picture of itself, at its own size, while the panel opens or closes.
        _pagesMoving = true;
        var native = FindNativePage(EditorTabs);
        if (native is not null) { await native.FreezeAsync(); (native as WebEditorSurface)?.AnchorStill(); }
        var from = PagesSide.Width;
        // The panel's contents come in with its edge, as the main sidebar's labels do: they fade
        // up and drift into place while the edge opens, and leave the same way.
        var beside = ReferenceEquals(PagesSide.Child, PagesHost);
        var drift = PagesHost.RenderTransform as TranslateTransform ?? new TranslateTransform();
        if (beside) PagesHost.RenderTransform = drift;
        UiMotion.Run(PagesSide,
            [UiMotion.Track(UiMotion.SidebarResizeMs, UiMotion.InOutSine, from, target, width =>
            {
                PagesSide.Width = width;
                if (!beside) return;
                var shown = Math.Clamp(width / PagesWidth, 0, 1);
                PagesHost.Opacity = Math.Clamp(shown * 1.5 - .35, 0, 1);
                drift.X = -(1 - shown) * 18;
            })],
            () =>
            {
                PagesSide.Width = target;
                RestPagesContent();
                native?.Thaw();
                _pagesMoving = false;
                // The window may have changed size, or the panel been toggled, while it moved.
                var wanted = _pagesOpen && CanPinPages(ActualWidth) ? PagesWidth : 0;
                if (Math.Abs(PagesSide.Width - wanted) > .5 || _pagesSheet != (_pagesOpen && wanted == 0)) PlacePages(animate: false);
            });
    }

    private void RestPagesContent()
    {
        PagesHost.Opacity = 1;
        if (PagesHost.RenderTransform is TranslateTransform drift) drift.X = 0;
    }

    /// <summary>The same panel, moved between the window's side and a sheet over the workspace.
    /// The sheet is a popup, the one surface WPF draws above the native page.</summary>
    private void ShowAsSheet(bool sheet, bool animate)
    {
        _pagesSheet = sheet;
        if (!sheet)
        {
            if (_pagesPopup is not null) _pagesPopup.Closed -= PagesSheetClosed;
            void Dock() => DiscardSheet();
            // Put away, the sheet slides back out the way it came; moving to the side, it docks at once.
            if (animate && !_pagesOpen && MotionPolicy.Enabled && _pagesPopup is { IsOpen: true } && _pagesSheetCard is { } leaving)
            {
                var back = leaving.RenderTransform as TranslateTransform ?? new TranslateTransform();
                leaving.RenderTransform = back;
                UiMotion.Run(leaving,
                [
                    UiMotion.Track(140, UiMotion.InSine, leaving.Opacity, 0, value => leaving.Opacity = value),
                    UiMotion.Track(160, UiMotion.InCubic, back.X, MotionPolicy.Spatial ? -24 : 0, value => back.X = value)
                ], () => { if (!_pagesSheet) Dock(); });
                return;
            }
            Dock();
            return;
        }
        PagesSide.Child = null;
        if (_pagesPopup is null)
        {
            // The same face as the docked panel (the sidebar's surface, square, full height): over
            // the note it differs only by its shadow.
            // Floating, the pages are the app's floating card, as its menus and drop-down panels
            // (App.xaml ContextMenu): the PopupCard shadow, a raised CardBackground surface with
            // the PopupBorder edge, Radius.Card corners clipping what is inside. It stands inset
            // from the window's edges by the stage's own gaps (Workspace.FrameInset).
            _pagesSheetFace = new Border { CornerRadius = new CornerRadius(14) };
            Behaviors.RoundedClipBehavior.SetIsEnabled(_pagesSheetFace, true);
            var surface = new SurfaceMaterialBorder { BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(14), Child = _pagesSheetFace, SnapsToDevicePixels = true };
            SurfaceMaterial.SetKind(surface, SurfaceMaterialKind.Raised);
            surface.SetResourceReference(Border.BackgroundProperty, "CardBackground");
            surface.SetResourceReference(Border.BorderBrushProperty, "PopupBorder");
            // Room around it for the shadow's whole falloff (it may rise into the title bar).
            _pagesSheetCard = new Grid
            {
                Margin = new Thickness(SheetInset.Left, SheetBleed + SheetInset.Top, SheetBleed, 0),
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, UseLayoutRounding = true
            };
            _pagesSheetCard.Children.Add(new BakedElevationLayer { Kind = BakedElevationLayer.ElevationKind.PopupCard, IsHitTestVisible = false });
            _pagesSheetCard.Children.Add(surface);
            // Beside the sheet, over the rest of the window: a click there puts the sheet away.
            // The page beside it is native and tells the app nothing of its clicks, so the
            // sheet catches them itself, invisibly (it is the one surface above that page).
            var away = new Border { Margin = new Thickness(0, SheetBleed, 0, 0), Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)) };
            away.MouseDown += (_, e) => { e.Handled = true; ClosePages(remember: false); };
            _pagesSheetRoot = new Grid { ClipToBounds = true, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
            _pagesSheetRoot.Children.Add(away);
            _pagesSheetRoot.Children.Add(_pagesSheetCard);
            _pagesSheetRoot.SizeChanged += (_, _) => ClipSheet();
            _pagesPopup = new Popup
            {
                // It stays while the app works with it (dialogs, menus); this window decides
                // when it goes: a click beside it, Escape, a page chosen, another app in front.
                AllowsTransparency = true, StaysOpen = true, Placement = PlacementMode.Relative, PlacementTarget = PagesSide,
                VerticalOffset = -SheetBleed, Child = _pagesSheetRoot, PopupAnimation = PopupAnimation.None
            };
            // WPF raises a popup above every window as it shows it; once shown, it is put back in
            // this window's own order.
            _pagesPopup.Opened += (_, _) => Dispatcher.BeginInvoke(KeepSheetInWindowOrder, System.Windows.Threading.DispatcherPriority.ApplicationIdle);
            // A logical child of this window, so its dialogs (rename, move, delete) are owned
            // by the window, centred on it and kept above it.
            WorkspaceGrid.Children.Add(_pagesPopup);
        }
        _pagesSheetFace!.Child = PagesHost;
        DressPages(floating: true);
        // Sized and placed before it shows, so nothing about it changes while it arrives.
        FitSheet();
        _pagesPopup.Closed -= PagesSheetClosed;
        _pagesPopup.IsOpen = true;
        _pagesPopup.Closed += PagesSheetClosed;
        KeepSheetInWindowOrder();
        PlaceSheet();
        // Over the note, the keyboard belongs to the pages: arrows move through them, Escape puts
        // them away, and nothing typed lands in the note hidden beneath.
        if (animate) { TakeKeyboardFromPage(); PagesTree.FocusList(); }
        // Placed again once the window has settled, so it never opens off the window's edge.
        Dispatcher.BeginInvoke(PlaceSheet, System.Windows.Threading.DispatcherPriority.Loaded);
        if (!animate && _pagesSheetCard is { } still)
        {
            // Reopened without motion (a resize): whatever was leaving stands fully in place.
            UiMotion.Stop(still); still.Opacity = 1;
            if (still.RenderTransform is TranslateTransform rest) rest.X = 0;
        }
        else if (animate && _pagesSheetCard is { } face)
        {
            // It arrives from the window's edge, as the side panel would.
            var slide = face.RenderTransform as TranslateTransform ?? new TranslateTransform();
            face.RenderTransform = slide;
            face.Opacity = MotionPolicy.Enabled ? 0 : 1;
            UiMotion.Run(face,
            [
                UiMotion.Track(120, UiMotion.OutSine, 0, 1, value => face.Opacity = value),
                UiMotion.Track(UiMotion.OpenMs, UiMotion.OutCubic, MotionPolicy.Spatial ? -24 : 0, 0, value => slide.X = value)
            ]);
        }
    }

    private void PagesSheetClosed(object? sender, EventArgs e)
    {
        if (_pagesSheet && !_pagesMoving) ClosePages(remember: false);
    }

    private void UpdatePagesSelection()
    {
        var selection = PagesTree.Navigator;
        var active = selection?.IsActive == true;
        PagesSelectionBar.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        PagesSelectionCount.Text = active ? string.Format(LocalizationService.GetString("MassSelectSelectedCount"), selection!.Count) : string.Empty;
    }

    private List<Scriblucent.Models.NoteDocument> SelectedBranches(MainViewModel vm)
    {
        var index = vm.PageHierarchy();
        return PagesTree.Navigator?.Selected.SelectMany(index.Branch).DistinctBy(n => n.Id).ToList() ?? [];
    }

    private void PagesDuplicateSelected_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel vm) return;
        vm.AddNavigatorCopies(SelectedBranches(vm));
        PagesTree.Navigator?.End();
    }

    private void PagesTrashSelected_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel vm) return;
        var pages = SelectedBranches(vm);
        if (pages.Count == 0) return;
        if (ModernDialog.ConfirmDanger(this, LocalizationService.GetString("Delete"),
                string.Format(LocalizationService.GetString("PageTrashConfirm"), pages.Count), LocalizationService.GetString("Delete")))
            vm.TrashPageBranches(pages.Select(n => n.Id).ToHashSet());
        PagesTree.Navigator?.End();
    }

    private static IWindowMotionParticipant? FindNativePage(DependencyObject root)
    {
        if (root is IWindowMotionParticipant participant) return participant;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            if (FindNativePage(VisualTreeHelper.GetChild(root, i)) is { } found) return found;
        return null;
    }
}
