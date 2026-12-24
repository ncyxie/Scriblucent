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
    private const double EditorMinimumWidth = 910;
    private bool _pagesOpen, _pagesSheet, _pagesPeek;
    // The two places the pages can be: the side of the window, moving as they open, or a floating card.
    private PagesDock _pagesDock = null!;
    private PagesCard? _pagesCard;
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
        _pagesDock = new PagesDock(Shell, EditorTabs, PagesSide, PagesHost, () => PagesWidth, settled: HidePagesIfAway,
            arrived: () => { if (!_isWindowClosing) PlacePages(animate: true); });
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
            _pagesCard?.KeepInWindowOrder();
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

    /// <summary>The panel's own dress for where it stands. On the sidebar's fill its search is the
    /// canvas field; on the raised floating card, the inset field (Tokens.xaml field contract).
    /// The header row stays on the tab strip's centre line in both.</summary>
    private void DressPages(bool floating)
    {
        PagesSearchField.SetResourceReference(StyleProperty, floating ? "ChromeInsetFieldBorderStyle" : "ChromeFieldBorderStyle");
        PagesPanel.Margin = floating
            ? new Thickness(8, 22 - PagesCard.Inset.Top - 1, 8, 8)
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

    /// <summary>The floating card gone, the pages are back at the window's side.</summary>
    private void DiscardSheet()
    {
        _pagesCard?.TakeApart(); _pagesCard = null;
        if (PagesSide.Child is null) PagesSide.Child = PagesHost;
        DressPages(floating: false);
        HidePagesIfAway();
    }

    private void PlaceSheet() => _pagesCard?.Place();

    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern IntPtr GetFocus();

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
        _pagesDock.MoveTo(docked ? PagesWidth : 0, animate && MotionPolicy.Spatial && IsLoaded);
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
            // Put away, the card slides back out the way it came; moving to the side, it docks at once.
            if (_pagesCard is { } leaving) leaving.Leave(animate && !_pagesOpen, () => { if (!_pagesSheet) DiscardSheet(); });
            else DiscardSheet();
            return;
        }
        PagesSide.Child = null;
        var card = _pagesCard ??= NewPagesCard();
        DressPages(floating: true);
        card.Open();
        // Over the note, the keyboard belongs to the pages: arrows move through them, Escape puts
        // them away, and nothing typed lands in the note hidden beneath.
        if (animate && takeKeyboard && !_pagesPeek) { TakeKeyboardFromPage(); PagesTree.FocusList(); }
        // Placed again once the window has settled, so it never opens off the window's edge.
        Dispatcher.BeginInvoke(PlaceSheet, System.Windows.Threading.DispatcherPriority.Loaded);
        if (animate && !_pagesInPlace) card.Arrive(); else card.StandStill();
    }

    private PagesCard NewPagesCard()
    {
        var card = new PagesCard(this, WorkspaceGrid, PagesSide, PagesHost, () => PagesWidth, ClickedBeside);
        card.ClosedByItself += () => { if (_pagesSheet && !_pagesDock.IsMoving) ClosePages(remember: false); };
        // A peek takes the keyboard only once the pointer comes onto the card.
        card.Body.MouseMove += (_, _) => { if (PointerMovedSincePeek()) PeekTakesKeyboard(); };
        card.Body.PreviewMouseDown += (_, _) => { PeekTakesKeyboard(); HoldPeek(); };
        card.Body.PreviewTextInput += (_, _) => HoldPeek();
        return card;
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
    /// goes to their search, Ctrl+N makes a page, whichever kind is listed. Ctrl+K finds any document, as on the dashboard. Not over a panel of the
    /// window's own (the trash, a schedule).</summary>
    internal bool PagesShortcut(string name)
    {
        if (PagesTrashPanel.IsVisible || SchedulePanel.IsVisible) return false;
        switch (name)
        {
            case "ctrl+\\": PagesToggle_Click(this, new RoutedEventArgs()); return true;
            case "ctrl+p": FocusPagesSearch(); return true;
            // Not from inside the page's own message: the search waits for an answer.
            case "ctrl+k": Dispatcher.BeginInvoke(() => (Application.Current.MainWindow as MainWindow)?.GoToDocument(this), System.Windows.Threading.DispatcherPriority.Input); return true;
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
}
