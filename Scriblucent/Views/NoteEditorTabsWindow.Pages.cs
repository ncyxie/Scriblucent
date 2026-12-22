using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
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
    private const double EditorMinimumWidth = 910;
    private const double SheetBleed = 32;
    private const double WindowCornerRadius = 8;
    private bool _pagesOpen, _pagesSheet, _pagesMoving, _pagesPeek;
    private Grid? _pagesSheetCard, _pagesSheetRoot;
    private Popup? _pagesPopup;
    private Border? _pagesSheetFace;
    private IInputElement? _pagesReturnFocus;
    // The document in front when the panel took the keyboard: it is given back only to that one.
    private EditorSession? _pagesReturnSession;
    private bool KeepPagesWorkspace => _pagesOpen && !_pagesPeek;

    /// <summary>The panel's width, as people last left it (220 to 420).</summary>
    private double PagesWidth => (DataContext as MainViewModel)?.PagesPanelWidth ?? 272;

    /// <summary>Whether a window this wide shows the pages beside the workspace (else as a sheet).</summary>
    internal static bool CanPinPages(double availableWidth, double panelWidth = 272) => availableWidth >= EditorMinimumWidth + panelWidth;

    private void InitializePages()
    {
        PagesTree.PageOpened += _ => { if (_pagesSheet) ClosePages(remember: false); };
        PagesTree.SelectionChanged += UpdatePagesSelection;
        PagesTree.TrashTarget = PagesTrash;
        InitializePagesTabs();
        PagesTrashPanel.Hidden += (_, _) => TrashHidden();
        PagesTrashPanel.ItemRestored += item => { _restored = item; PagesTrashPanel.HideAnimated(); };
        // Escape gives things up one at a time: a carry, a rename, choosing several pages, the
        // search, and last the floating card itself.
        PagesHost.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != Key.Escape) return;
            if (PagesTree.Escape()) e.Handled = true;
            else if (PagesSearch.Text.Length > 0) { PagesSearch.Clear(); Keyboard.Focus(PagesTree); PagesTree.FocusList(); e.Handled = true; }
            else if (_pagesSheet) { ClosePages(remember: false); e.Handled = true; }
            // From the docked panel's empty search, Esc goes back to the page (as Notion's).
            else if (PagesSearch.IsKeyboardFocused) { ReturnKeyboard(panelHadKeyboard: true); e.Handled = true; }
        };
        InitializePagesWidth();
        // Page icons chosen in the tree show on their tabs.
        DataContextChanged += (_, e) =>
        {
            if (e.OldValue is MainViewModel before) before.PageIconChanged -= IconChanged;
            if (e.NewValue is MainViewModel after) after.PageIconChanged += IconChanged;
        };
        if (DataContext is MainViewModel current) current.PageIconChanged += IconChanged;
        Closed += (_, _) => { if (DataContext is MainViewModel vm) vm.PageIconChanged -= IconChanged; };
        InitializePeek();
        // Another app in front puts the floating card away (a dialog of this app's own does not).
        Deactivated += (_, _) => Dispatcher.BeginInvoke(() =>
        {
            // A window of no documents is there for its pages: they stay until put away.
            if (_pagesSheet && EditorTabs.Items.Count > 0 && !ForegroundIsOurs()) ClosePages(remember: false);
        }, System.Windows.Threading.DispatcherPriority.Background);
        _searchPause.Tick += (_, _) => { _searchPause.Stop(); PagesTree.Search(PagesSearch.Text); };
        // Pages left beside the documents come back beside them, but only where there is room
        // for that: a new window never opens with a sheet over its document.
        Loaded += (_, _) =>
        {
            if (AppSettingsService.Load().NoteNavigatorPinned && CanPinPages(ActualWidth, PagesWidth) && Application.Current.MainWindow is MainWindow main)
                main.EditorWorkspace.ShowPageNavigator();
        };
        SizeChanged += (_, _) =>
        {
            var zoomed = IsZoomed(new System.Windows.Interop.WindowInteropHelper(this).Handle);
            if (_wasZoomed && !zoomed && _pagesOpen && !_pagesSheet && MotionPolicy.Enabled && SystemParameters.MinimizeAnimation) SheetWaitsForWindow();
            _wasZoomed = zoomed;
            if (_pagesOpen) PlacePages(animate: false);
            PlaceSheet();
        };
        LocationChanged += (_, _) => PlaceSheet();
        StateChanged += (_, _) => Dispatcher.BeginInvoke(PlaceSheet, System.Windows.Threading.DispatcherPriority.Loaded);
        // Keys go to whichever native window holds focus; after a click into the note that is the
        // page's own. A press anywhere on the pages takes it back to this window, from which WPF
        // hands keys to the pages' fields and list.
        PagesHost.PreviewMouseDown += (_, _) => TakeKeyboardFromPage();
        // The sheet keeps its place in the window's order (WPF makes popups float above every
        // window); it is put away the moment the window starts to close, before any question.
        Activated += (_, _) =>
        {
            KeepSheetInWindowOrder();
            // A question asked over the floating card leaves the keyboard on the window itself:
            // back to the list, so what was just done can be undone.
            Dispatcher.BeginInvoke(() =>
            {
                if (IsActive && _pagesOpen && _pagesSheet && !_pagesPeek && (Keyboard.FocusedElement is null || ReferenceEquals(Keyboard.FocusedElement, this))) PagesTree.FocusList();
            }, System.Windows.Threading.DispatcherPriority.Input);
        };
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

    private void IconChanged(object? sender, Guid id) => PageIconChanged(id);

    /// <summary>A page just made: once its tab is in front and settled, its title takes the
    /// keyboard, chosen (from the native page too, which would otherwise keep it).</summary>
    internal void FocusPageTitle(Guid id) => Dispatcher.BeginInvoke(() =>
    {
        if (!_tabsByDocumentId.TryGetValue(new EditorDocumentKey(EditorDocumentKind.Note, id), out var state) || !ReferenceEquals(_activeSession, state.Session)
            || state.Session.Editor is not NoteEditorWindow note) return;
        TakeKeyboardFromPage();
        note.FocusTitleForTyping();
    }, System.Windows.Threading.DispatcherPriority.ApplicationIdle);

    private void PutSheetAway()
    {
        // The window is closing already (or closed): asking it to close again would throw.
        if (_pagesSheet) ClosePages(remember: false, keepWindow: true);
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
            // The pages leave the card first, and the pointer is told while they are nowhere: a row's
            // name card (tooltip) still showing lets go. Moved along with them it kept measuring
            // against the card's window, gone by then, which WPF answers with a fault.
            if (_pagesSheetFace is not null) _pagesSheetFace.Child = null;
            Mouse.Synchronize();
            _pagesPopup.IsOpen = false;
            _pagesPopup.Child = null;
            WorkspaceGrid.Children.Remove(_pagesPopup);
        }
        _pagesPopup = null; _pagesSheetRoot = null; _pagesSheetCard = null; _pagesSheetFace = null;
        if (PagesSide.Child is null) PagesSide.Child = PagesHost;
        DressPages(floating: false);
        HidePagesIfAway();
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
        // Nothing of this thread has the keyboard (the window not active): there is no page
        // focus to take back, and none to give back later.
        var focus = GetFocus();
        if (focus != IntPtr.Zero && System.Windows.Interop.HwndSource.FromHwnd(focus) is not null) return;
        _pageHadKeyboard = focus != IntPtr.Zero;
        Keyboard.Focus(this);
    }

    // The keyboard was taken from a note's text (native: WPF holds no element of it to return to).
    private bool _pageHadKeyboard;

    /// <summary>The panel gone, the keyboard goes back where it was: the note's text, or the
    /// element that had it. Never while another app is in front (it would take its focus).</summary>
    private void ReturnKeyboard(bool panelHadKeyboard)
    {
        var toPage = _pageHadKeyboard; _pageHadKeyboard = false;
        var withClick = _keyboardGoesWithClick; _keyboardGoesWithClick = false;
        // A click passed on beside the card (a tab, a strip button) takes the keyboard itself.
        if (!IsActive || withClick) return;
        if (ReferenceEquals(_activeSession, _pagesReturnSession))
        {
            if (toPage && _activeSession?.Editor is NoteEditorWindow page) { page.FocusText(); return; }
            if (_pagesReturnFocus is UIElement { IsVisible: true, IsEnabled: true } focus && !PagesHost.IsAncestorOf(focus)) { Keyboard.Focus(focus); return; }
        }
        // Another document came to the front meanwhile (a page chosen, a tab switched), or the
        // old place is gone: if the keyboard is still with the pages going away, the document
        // in front takes it, as a tab chosen does.
        if (!panelHadKeyboard && !PagesHost.IsKeyboardFocusWithin && !ReferenceEquals(Keyboard.FocusedElement, this)) return;
        if (_activeSession?.Editor is NoteEditorWindow note) note.FocusText();
        else if (_activeSession?.FocusTarget is UIElement { IsVisible: true, IsEnabled: true } target) Keyboard.Focus(target);
        else _activeSession?.Content.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
    }

    // A click beside the floating card is passed on to what it was meant for, which takes the
    // keyboard with it.
    private bool _keyboardGoesWithClick;

    /// <summary>The sheet is ordered as this window's own: above it, below its dialogs and below
    /// other apps, not always on top as a popup would be. Windows keeps it there only while it is
    /// owned: without that, a dialog closing brought this window up over the sheet, hiding it.</summary>
    private void KeepSheetInWindowOrder()
    {
        if (_pagesPopup?.IsOpen != true || _pagesSheetRoot is null || PresentationSource.FromVisual(_pagesSheetRoot) is not System.Windows.Interop.HwndSource { Handle: var sheet } || sheet == IntPtr.Zero) return;
        var mine = new System.Windows.Interop.WindowInteropHelper(this).Handle;
        if (mine != IntPtr.Zero && GetWindow(sheet, 4 /* its owner */) != mine) SetWindowLongPtr(sheet, -8 /* its owner */, mine);
        SetWindowPos(sheet, new IntPtr(-2) /* not topmost */, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010 /* no size, move, activate */);
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr window, uint which);
    [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] private static extern IntPtr SetWindowLongPtr(IntPtr window, int index, IntPtr value);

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
        PagesHost.Width = PagesWidth;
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
        HoldTreeLibrary(vm);
        // A page to be shown in the tree is shown among the pages.
        if (revealNoteId is not null) ShowPagesTab(EditorDocumentKind.Note, animate: false);
        NoPageState.Visibility = EditorTabs.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_pagesPeek) { Pin(); RevealCurrent(revealNoteId); return; }
        if (_pagesOpen) { RevealCurrent(revealNoteId); return; }
        _pagesReturnFocus = Keyboard.FocusedElement; _pagesReturnSession = _activeSession; _pageHadKeyboard = false;
        _pagesOpen = true;
        PagesHost.Width = PagesWidth;
        PagesHost.Visibility = Visibility.Visible;
        RevealCurrent(revealNoteId);
        LookForDue();
        // Only pages kept beside the documents are remembered; a sheet is passing.
        if (CanPinPages(ActualWidth, PagesWidth)) Remember(true);
        UpdatePagesToggle();
        PlacePages(animate: true);
    }

    /// <summary>The tree's library, held as its own: inherited, it would be lost for a moment each
    /// time the panel moves between the side and the floating card, and the tree rebuilt.</summary>
    private void HoldTreeLibrary(MainViewModel vm)
    {
        if (ReferenceEquals(PagesTree.ReadLocalValue(DataContextProperty), vm)) return;
        // Listed from the start: what was when the panel was last used.
        ShowPagesTab(vm.PagesPanelKind, animate: false);
        PagesTree.DataContext = vm;
    }

    /// <summary>The document in front (or the page asked for) shown in the list, when it is of the
    /// kind listed; another kind's document never changes which kind that is.</summary>
    private void RevealCurrent(Guid? id = null)
    {
        var current = id ?? (_activeSession?.Key.Kind == PagesTree.Kind ? _activeSession.Key.Id : null);
        if (current is Guid page) PagesTree.Reveal(page);
        else PagesTree.ClearCurrent();
    }

    private void PagesToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_pagesPeek) { Pin(); return; }
        if (_pagesOpen) ClosePages(remember: true);
        else if (Application.Current.MainWindow is MainWindow main) main.EditorWorkspace.ShowPageNavigator();
    }

    // The panel's own Pages button puts it away, every time: a peek too (one press, as its
    // tooltip says). A peek stays by being used (clicked or typed into).
    private void PagesHide_Click(object sender, RoutedEventArgs e) => ClosePages(remember: true);

    /// <summary>New, of the kind listed.</summary>
    private void PagesNew_Click(object sender, RoutedEventArgs e)
    {
        if (PagesTree.Kind == EditorDocumentKind.Note) { NewPage(); return; }
        (Application.Current.MainWindow as MainWindow)?.EditorWorkspace.Create(PagesTree.Kind);
        if (_pagesSheet && EditorTabs.Items.Count > 0) ClosePages(remember: false);
    }

    private void NewPage()
    {
        if (Application.Current.MainWindow is not MainWindow main) return;
        // The tree is showing, so the library is loaded: the page opens at once, its title ready
        // to type, and only then does a floating card go (a window of no documents would
        // otherwise close under it).
        if (DataContext is MainViewModel { IsNotesDashboardReady: true } vm)
        {
            try
            {
                var page = vm.CreateNoteForEditor();
                main.EditorWorkspace.OpenNote(page);
                if (_pagesSheet) ClosePages(remember: false);
                FocusPageTitle(page.Document.Id);
            }
            catch (System.IO.IOException error) { ModernDialog.ShowError(this, LocalizationService.GetString("Error"), error.Message); }
            return;
        }
        if (_pagesSheet && EditorTabs.Items.Count > 0) ClosePages(remember: false);
        main.EditorWorkspace.Create(EditorDocumentKind.Note);
    }

    /// <summary>The tab strip's toggle shows what it will do: open the pages, or put them away.</summary>
    private void UpdatePagesToggle()
    {
        if (EditorTabs.Template?.FindName("PagesToggle", EditorTabs) is not Button toggle) return;
        // A peek is not yet open: the toggle still offers to open (and so keep) the pages.
        var open = _pagesOpen && !_pagesPeek;
        if (toggle.Content is Scriblucent.Icons.AppIcon icon) icon.Kind = open ? Scriblucent.Icons.AppIconKind.PanelLeftClose : Scriblucent.Icons.AppIconKind.PanelLeft;
        var label = LocalizationService.GetString(open ? "HidePages" : "ShowPages");
        toggle.ToolTip = label; System.Windows.Automation.AutomationProperties.SetName(toggle, label);
    }

    private void PagesSearch_TextChanged(object sender, TextChangedEventArgs e)
    {
        PagesSearchHint.Visibility = PagesSearch.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        ShowSearchClear(PagesSearch.Text.Length > 0);
        // Typing waits for a pause (an emptied field answers at once).
        _searchPause.Stop();
        if (PagesSearch.Text.Length == 0) PagesTree.Search("");
        else _searchPause.Start();
    }

    /// <summary>The field's ×, as the dashboard search's: there while there is something to clear.</summary>
    private void ShowSearchClear(bool show)
    {
        if (PagesSearchClear.IsHitTestVisible == show) return;
        PagesSearchClear.IsHitTestVisible = show;
        PagesSearchClear.Visibility = Visibility.Visible;
        UiMotion.Fade(PagesSearchClear, show ? 1 : 0, 120, onComplete: () => { if (!PagesSearchClear.IsHitTestVisible) PagesSearchClear.Visibility = Visibility.Collapsed; });
    }

    // Cleared, the field waits for the next search.
    private void PagesSearchClear_Click(object sender, RoutedEventArgs e)
    {
        PagesSearch.Clear();
        Keyboard.Focus(PagesSearch);
    }

    private readonly System.Windows.Threading.DispatcherTimer _searchPause = new() { Interval = TimeSpan.FromMilliseconds(120) };

    private static void Remember(bool open)
    {
        var settings = AppSettingsService.Load();
        if (settings.NoteNavigatorPinned == open) return;
        settings.NoteNavigatorPinned = open;
        AppSettingsService.Save(settings);
    }

    /// <param name="keepWindow">Only stepping aside for a panel of the window's own: the window
    /// stays, documents or none.</param>
    private void ClosePages(bool remember, bool keepWindow = false)
    {
        if (!_pagesOpen) return;
        var peeking = _pagesPeek;
        var hadKeyboard = PagesHost.IsKeyboardFocusWithin || ReferenceEquals(Keyboard.FocusedElement, this);
        // Only the docked panel is remembered: putting away a floating card (or a peek) leaves
        // the next wide window's choice as it was.
        if (remember && !_pagesSheet && !_sheetWaits) Remember(false);
        _pagesOpen = false; _pagesPeek = false; StopPeekWatch();
        PagesTree.EndChoosing();
        _searchPause.Stop();
        if (PagesSearch.Text.Length > 0) PagesSearch.Clear();
        UpdatePagesToggle();
        PlacePages(animate: true);
        // A peek that never had the keyboard leaves it be.
        if (!peeking || hadKeyboard) ReturnKeyboard(hadKeyboard); else _pageHadKeyboard = false;
        // A window holding no documents was there for its pages: with them gone, so is it.
        if (!peeking && !keepWindow && !_isWindowClosing && EditorTabs.Items.Count == 0) { _skipCloseConfirmation = true; Close(); }
    }

    // Windows shrinks a restored window from the whole screen to its place in this time (it does not
    // say when it has). The floating card is a window of its own, which does not shrink with it: it
    // would stand at its place at once, over a window still on its way. It comes once that has settled.
    private const int WindowRestoreMs = 240;
    private bool _wasZoomed, _sheetWaits;
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool IsZoomed(IntPtr window);

    private async void SheetWaitsForWindow()
    {
        if (_sheetWaits) return;
        _sheetWaits = true;
        await Task.Delay(WindowRestoreMs);
        _sheetWaits = false;
        // The keyboard stays where it was: nobody asked for the pages just now.
        if (IsLoaded && !_isWindowClosing) PlacePages(animate: true, takeKeyboard: false);
    }

    /// <summary>Puts the pages where the window has room for them: beside the workspace, as a
    /// sheet over it, or away.</summary>
    private void PlacePages(bool animate, bool takeKeyboard = true)
    {
        var docked = _pagesOpen && !_pagesPeek && CanPinPages(ActualWidth, PagesWidth);
        var sheet = _pagesOpen && !docked && !_sheetWaits;
        if (sheet != _pagesSheet) ShowAsSheet(sheet, animate, takeKeyboard);
        var target = docked ? PagesWidth : 0;
        if (_pagesMoving)
        {
            // Turned around, or the window resized, on its way.
            if (_pagesTarget != target) { _pagesTarget = target; if (_pagesHold is not null) { WrapPage(); MovePagesEdge(); } }
            return;
        }
        if (Math.Abs(PagesSide.Width - target) < .5) { RestPagesContent(); return; }
        if (!animate || !MotionPolicy.Spatial || !IsLoaded)
        {
            PagesSide.Width = target;
            RestPagesContent();
            return;
        }
        _pagesMoving = true;
        _pagesTarget = target;
        // The page beside the panel is a native view that would break its lines anew on every frame,
        // late: it stands as a picture of itself, its lines broken once, for the narrower room.
        _pagesPage = FindNativePage(EditorTabs);
        WhenDone(_pagesPage?.FreezeAsync() ?? Task.CompletedTask, () =>
        {
            (_pagesPage as WebEditorSurface)?.AnchorStill();
            HoldStage();
            WrapPage();
            // A frame to draw the held parts in, before the first one that moves.
            WhenDone(Task.CompletedTask, MovePagesEdge);
        });
    }

    /// <summary>Has the page break its lines for the room it will have while the edge is on its way.
    /// Fewer fit in a narrower room, so they come as soon as they are ready, in the edge's first, slowest
    /// pixels; a wider room's come with its last.</summary>
    private async void WrapPage()
    {
        _pagesWrapped = null;
        if (_pagesPage is not WebEditorSurface page) return;
        var narrower = _pagesTarget > PagesSide.Width;
        var wrapped = _pagesWrapped = page.WrappedPictureAsync(page.ActualWidth + PagesSide.Width - _pagesTarget);
        if (await wrapped is { } lines && narrower && _pagesHold is not null && ReferenceEquals(_pagesWrapped, wrapped)) page.ReplaceStill(lines);
    }
    private Task<BitmapSource?>? _pagesWrapped;

    // A very long note can take longer to break its lines: the panel does not wait for it.
    private const int PageWrapLimitMs = 160;
    private static void WhenDone(Task page, Action next)
    {
        var waited = Stopwatch.StartNew();
        WhenFrame(() => page.IsCompleted || waited.ElapsedMilliseconds > PageWrapLimitMs, next);
    }

    private double _pagesTarget;
    private ResizeHold? _pagesHold;
    private IWindowMotionParticipant? _pagesPage;
    private UIElement? _pagesDocument;

    /// <summary>Runs <paramref name="next"/> as the first frame begins for which <paramref name="ready"/> holds.
    /// Awaited, the steps would each queue behind whatever else is waiting.</summary>
    private static void WhenFrame(Func<bool> ready, Action next)
    {
        void Frame(object? sender, EventArgs e)
        {
            if (!ready()) return;
            CompositionTarget.Rendering -= Frame;
            next();
        }
        CompositionTarget.Rendering += Frame;
    }

    private void HoldStage()
    {
        var from = PagesSide.Width;
        var target = _pagesTarget;
        _pagesHold = ResizeHold.Begin(Shell, atEnd => { PagesSide.Width = atEnd ? target : from; UpdateLayout(); });
        // Moving past a still pointer, cards would lift under it one after another.
        _pagesDocument = EditorTabs.Template?.FindName("EditorHost", EditorTabs) as UIElement;
        if (_pagesDocument is not null) _pagesDocument.IsHitTestVisible = false;
    }

    /// <summary>Moves the panel's edge from where it is; the documents are laid out beside it on every
    /// frame, as the dashboard is beside the main window's sidebar.</summary>
    private void MovePagesEdge()
    {
        // The panel's contents come in with its edge, as the main sidebar's labels do: they fade
        // up and drift into place while the edge opens, and leave the same way.
        var beside = ReferenceEquals(PagesSide.Child, PagesHost);
        var drift = PagesHost.RenderTransform as TranslateTransform ?? new TranslateTransform();
        if (beside) PagesHost.RenderTransform = drift;
        var scale = VisualTreeHelper.GetDpi(this).DpiScaleX;
        UiMotion.Run(PagesSide,
            [UiMotion.Track(UiMotion.SidebarResizeMs, UiMotion.InOutSine, PagesSide.Width, _pagesTarget, width =>
            {
                PagesSide.Width = Math.Round(width * scale) / scale;
                if (!beside) return;
                var shown = Math.Clamp(width / PagesWidth, 0, 1);
                PagesHost.Opacity = Math.Clamp(shown * 1.5 - .35, 0, 1);
                drift.X = -(1 - shown) * 18;
            })],
            RestPagesEdge);
    }

    private void RestPagesEdge()
    {
        PagesSide.Width = _pagesTarget;
        _pagesHold?.Release(); _pagesHold = null;
        _pagesDocument?.ClearValue(IsHitTestVisibleProperty); _pagesDocument = null;
        RestPagesContent();
        if (_pagesWrapped is { IsCompleted: false } wrapped) WhenDone(wrapped, ShowPage); else ShowPage();
    }

    private void ShowPage()
    {
        var page = _pagesPage as WebEditorSurface;
        if (_pagesWrapped is { IsCompletedSuccessfully: true, Result: { } lines }) page?.ReplaceStill(lines);
        _pagesWrapped = null;
        WhenDone(page?.WrapAsync() ?? Task.CompletedTask, () =>
        {
            _pagesPage?.Thaw(); _pagesPage = null;
            _pagesMoving = false;
            if (!_isWindowClosing) PlacePages(animate: true);
        });
    }

    private void RestPagesContent()
    {
        PagesHost.Opacity = 1;
        if (PagesHost.RenderTransform is TranslateTransform drift) drift.X = 0;
        HidePagesIfAway();
    }

    /// <summary>Put away, the panel is collapsed: the tree in it stops listening and working.</summary>
    private void HidePagesIfAway()
    {
        if (!_pagesOpen && !_pagesSheet && PagesSide.Width < .5 && ReferenceEquals(PagesSide.Child, PagesHost)) PagesHost.Visibility = Visibility.Collapsed;
    }

    /// <summary>The same panel, moved between the window's side and a sheet over the workspace.
    /// The sheet is a popup, the one surface WPF draws above the native page.</summary>
    private void ShowAsSheet(bool sheet, bool animate, bool takeKeyboard)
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
                UiMotion.RunComposited(leaving,
                [
                    UiMotion.Track(140, UiMotion.InSine, leaving.Opacity, 0, value => leaving.Opacity = value),
                    UiMotion.Track(160, UiMotion.InCubic, back.X, MotionPolicy.Spatial ? -24 : 0, value => back.X = value)
                ], () => { if (!_pagesSheet) Dock(); }, glides: true);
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
            away.MouseDown += (_, e) =>
            {
                e.Handled = true;
                var at = away.PointToScreen(e.GetPosition(away));
                // With no documents the card is all the window holds: a click beside it still
                // reaches what it was meant for (the strip's +), and the card stays for it.
                if (EditorTabs.Items.Count == 0) { PassClickOn(at, e.ChangedButton); return; }
                // What takes the click (a tab, a strip button) takes the keyboard with it.
                if (e.ChangedButton == MouseButton.Left && ClickTarget(at) is not null) _keyboardGoesWithClick = true;
                ClosePages(remember: false);
                PassClickOn(at, e.ChangedButton);
            };
            _pagesSheetRoot = new Grid { ClipToBounds = true, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top };
            _pagesSheetRoot.Children.Add(away);
            _pagesSheetRoot.Children.Add(_pagesSheetCard);
            _pagesSheetRoot.SizeChanged += (_, _) => ClipSheet();
            // A peek takes the keyboard only once the pointer comes onto the card.
            _pagesSheetCard.MouseMove += (_, _) => { if (PointerMovedSincePeek()) PeekTakesKeyboard(); };
            _pagesSheetCard.PreviewMouseDown += (_, _) => { PeekTakesKeyboard(); HoldPeek(); };
            _pagesSheetCard.PreviewTextInput += (_, _) => HoldPeek();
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
        if (animate && takeKeyboard && !_pagesPeek) { TakeKeyboardFromPage(); PagesTree.FocusList(); }
        // Placed again once the window has settled, so it never opens off the window's edge.
        Dispatcher.BeginInvoke(PlaceSheet, System.Windows.Threading.DispatcherPriority.Loaded);
        _pagesPopup.Opened -= SheetArrive;
        if ((!animate || _pagesInPlace) && _pagesSheetCard is { } still)
        {
            // Reopened without motion (a resize, or where its picture stands): whatever was leaving
            // stands fully in place.
            UiMotion.Stop(still); still.Opacity = 1;
            if (still.RenderTransform is TranslateTransform rest) rest.X = 0;
        }
        else if (animate && _pagesSheetCard is { } face)
        {
            face.RenderTransform = face.RenderTransform as TranslateTransform ?? new TranslateTransform();
            face.Opacity = MotionPolicy.Enabled ? 0 : 1;
            // WPF makes a popup's window only after the frame it was asked to open in, and making it
            // takes 15-30 ms: begun before, the motion would spend its first frames where nothing shows.
            if (PresentationSource.FromVisual(face) is null) _pagesPopup.Opened += SheetArrive;
            else SheetArrive(null, EventArgs.Empty);
        }
    }

    /// <summary>The floating card arrives from the window's edge, as the side panel would. It is still
    /// while it moves, so it moves as a picture (as when it leaves): drawn part by part, it came at half
    /// the screen's rate.</summary>
    private void SheetArrive(object? sender, EventArgs e)
    {
        _pagesPopup!.Opened -= SheetArrive;
        if (_pagesSheetCard is not { RenderTransform: TranslateTransform slide } face) return;
        UiMotion.RunComposited(face,
        [
            UiMotion.Track(120, UiMotion.OutSine, 0, 1, value => face.Opacity = value),
            UiMotion.Track(UiMotion.OpenMs, UiMotion.OutCubic, MotionPolicy.Spatial ? -24 : 0, 0, value => slide.X = value)
        ], glides: true);
    }

    private void PagesSheetClosed(object? sender, EventArgs e)
    {
        if (_pagesSheet && !_pagesMoving) ClosePages(remember: false);
    }

    private void UpdatePagesSelection()
    {
        var selection = PagesTree.Model;
        var active = selection?.IsSelecting == true;
        PagesSelectionBar.Visibility = active ? Visibility.Visible : Visibility.Collapsed;
        PagesSelectionCount.Text = active ? string.Format(LocalizationService.GetString("MassSelectSelectedCount"), selection!.Selected.Count) : string.Empty;
    }

    private void PagesDuplicateSelected_Click(object sender, RoutedEventArgs e) => PagesTree.DuplicateSelection();

    private void PagesTrashSelected_Click(object sender, RoutedEventArgs e) => PagesTree.TrashSelection();

    private void PagesTrash_Click(object sender, RoutedEventArgs e) => ShowTrash();

    /// <summary>Notion's keys for the pages: Ctrl+\ shows or hides them (as their button), Ctrl+P
    /// and Ctrl+K go to their search, Ctrl+N makes a page, whichever kind is listed. Not over a panel of the
    /// window's own (the trash, a schedule).</summary>
    internal bool PagesShortcut(string name)
    {
        if (PagesTrashPanel.IsVisible || SchedulePanel.IsVisible) return false;
        switch (name)
        {
            case "ctrl+\\": PagesToggle_Click(this, new RoutedEventArgs()); return true;
            case "ctrl+p" or "ctrl+k": FocusPagesSearch(); return true;
            case "ctrl+n": NewPage(); return true;
            default: return false;
        }
    }

    /// <summary>The pages shown (kept, if only peeking) and their search ready to type into.</summary>
    private void FocusPagesSearch()
    {
        if (!_pagesOpen || _pagesPeek) (Application.Current.MainWindow as MainWindow)?.EditorWorkspace.ShowPageNavigator();
        if (!_pagesOpen) return;
        TakeKeyboardFromPage();
        Dispatcher.BeginInvoke(() => { if (_pagesOpen) { Keyboard.Focus(PagesSearch); PagesSearch.SelectAll(); } }, System.Windows.Threading.DispatcherPriority.Input);
    }

    // The floating pages stepped aside for the trash; a document restored there, opened once it is gone.
    private bool _pagesWaitForTrash;
    private object? _restored;

    private void TrashHidden()
    {
        var (back, restored) = (_pagesWaitForTrash, _restored);
        _pagesWaitForTrash = false; _restored = null;
        if (!IsLoaded || _isWindowClosing) return;
        if (restored is not null || !back) { _pagesReturn = false; RemovePagesPicture(); }
        if (restored is not null && Application.Current.MainWindow is MainWindow main)
        {
            // Opened, it is what is wanted: a floating card does not come back over it.
            main.EditorWorkspace.OpenItem(restored);
            if (_pagesOpen) RevealCurrent();
        }
        else if (back) BringPagesBack();
    }

    /// <summary>The trash, over this window, showing the kind listed. The floating pages step aside for it
    /// and come back when it closes (a peek was only passing: it does not).</summary>
    internal void ShowTrash()
    {
        if (DataContext is not MainViewModel vm) return;
        if (_pagesSheet && _pagesOpen)
        {
            _pagesReturn = _pagesWaitForTrash = !_pagesPeek || EditorTabs.Items.Count == 0;
            ClosePages(remember: false, keepWindow: true);
        }
        PagesTrashPanel.DataContext = vm;
        PagesTrashPanel.ShowAnimated(PagesTree.Kind);
    }

    /// <summary>A document's schedule, over this window, in front. The floating pages (a popup, above
    /// anything inside the window) step aside for it and come back when it closes.</summary>
    internal void ShowSchedule(MainViewModel vm, object item)
    {
        if (_pagesSheet && _pagesOpen)
        {
            _pagesReturn = true;
            ClosePages(remember: false, keepWindow: true);
            void Back(object? sender, EventArgs e)
            {
                SchedulePanel.Hidden -= Back;
                if (IsLoaded) BringPagesBack((item as NoteCardViewModel)?.Document.Id);
            }
            SchedulePanel.Hidden += Back;
        }
        if (item is NoteCardViewModel page) SchedulePanel.ShowAnimated(vm, page); else if (item is Library.ILibraryItem document) MainWindow.ShowItemSchedule(SchedulePanel, vm, document);
    }

    private void PagesSelectionMore_Click(object sender, RoutedEventArgs e) => PagesTree.OpenSelectionMenu((FrameworkElement)sender);

    private static IWindowMotionParticipant? FindNativePage(DependencyObject root)
    {
        if (root is IWindowMotionParticipant participant) return participant;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            if (FindNativePage(VisualTreeHelper.GetChild(root, i)) is { } found) return found;
        return null;
    }
}
