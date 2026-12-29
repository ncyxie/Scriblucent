using Scriblucent.Animations;
using Scriblucent.Icons;
using Scriblucent.Models;
using Scriblucent.ViewModels;
using Scriblucent.Services;
using Scriblucent.Services.WebEditor;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace Scriblucent;

public partial class EditorWorkspaceWindow : Window
{
    private sealed class EditorTabState
    {
        public required EditorSession Session { get; init; }
        public EditorDocumentKey DocumentId => Session.Key;
        public required TabItem TabItem { get; init; }
        public UIElement HostedContent => Session.Content;
        public required TextBlock TitleTextBlock { get; init; }
        public required Button CloseButton { get; init; }
        public required Action ShowTitle { get; init; }
        public required Action StateHandler { get; init; }
        public required RoutedEventHandler CloseClickHandler { get; init; }
        public required AppIcon TabIcon { get; init; }
    }
    private readonly Dictionary<EditorDocumentKey, EditorTabState> _tabsByDocumentId = new();
    internal IReadOnlyList<EditorSession> Sessions => _tabsByDocumentId.Values.Select(state => state.Session).ToArray();
    private bool _saving;
    private bool _preflighting;
    private EditorSession? _activeSession;
    private readonly HashSet<EditorSession> _configuredPopups = new();
    public bool IsCloseApproved { get; private set; }
    public event Action<EditorDocumentKind>? CreateRequested;
    private bool _isWindowClosing;
    private bool _skipCloseConfirmation;
    private TabItem? _dragTab;
    private bool _isDraggingTab;
    private bool _reorderingTabs;
    private double _grabOffsetInTab;
    private TranslateTransform? _dragTransform;
    private int _dragRestoreZIndex;
    private int _dragFromIndex;
    private int _dragToIndex;
    private double _dragTabWidth;

    public EditorWorkspaceWindow()
    {
        InitializeComponent();
        InitializePages();
        WindowThemeService.Register(this);
        PreviewKeyDown += Workspace_PreviewKeyDown;
        EditorTabs.SelectionChanged += (_, _) => { if (!_isDraggingTab && !_reorderingTabs) ShowSelectedEditor(IsLoaded); };
        Loaded += (_, _) => UiMotion.ConfigurePopupsForWindow(this);
        Closed += (_, _) =>
        {
            _saveTimer.Stop();
            foreach (var state in _tabsByDocumentId.Values.ToArray()) state.Session.Dispose();
            _tabsByDocumentId.Clear();
        };
        Closing += Window_Closing;
        _saveTimer.Tick += (_, _) => SaveWhatIsDue();
        Deactivated += (_, _) => { foreach (var state in _tabsByDocumentId.Values) SaveSoon(state.Session); };
    }

    public bool FocusDocument(EditorDocumentKey key)
    {
        if (!_tabsByDocumentId.TryGetValue(key, out var state)) return false;
        EditorTabs.SelectedItem = state.TabItem;
        ShowHostedContent(state, false);
        return true;
    }

    /// <summary>Opens a note in its tab (or brings its tab forward). <paramref name="background"/>:
    /// a new tab waits behind the one in front, as a browser's Ctrl+click.</summary>
    public void OpenOrFocusNote(NoteCardViewModel note, object? sharedDataContext, bool animateContent = true, bool background = false)
    {
        var key = new EditorDocumentKey(EditorDocumentKind.Note, note.Document.Id);
        if (background ? _tabsByDocumentId.ContainsKey(key) : FocusDocument(key)) return;
        // A long note's file is read while its editor is made, so its first lines do not wait for it.
        var text = ScribDoc.IsLong(note.Document) ? Task.Run(() => note.Document.Content) : null;
        var editor = new NoteEditorWindow { DataContext = sharedDataContext };
        var working = EditorHosting.Clone(note.Document);
        editor.LoadFromDocument(working);
        GC.KeepAlive(text);
        editor.SetCurrentDocument(working);
        editor.VersionsSince = DateTime.UtcNow;
        EditorSession? session = null;
        var content = editor.AttachToWorkspace(this, done => { if (session is not null) StartSave(session, true, done); }, () => CloseDocument(key));
        session = new EditorSession
        {
            Key = key, Editor = editor, Content = content,
            Save = (exact, done) =>
            {
                if (sharedDataContext is not MainViewModel vm) { done(false); return; }
                var snapshot = editor.CaptureWorkspaceDocument(exact);
                var mark = session!.Capture();
                vm.CommitEditorNote(note, snapshot, saved => { if (saved) mark(); done(saved); });
            }
        };
        AddSession(session, animateContent, background);
    }

    private static string NameOf(EditorSession session)
        => string.IsNullOrWhiteSpace(session.Editor.WorkspaceTitle) ? Localization.LocalizationService.GetString("Untitled") : session.Editor.WorkspaceTitle;

    /// <summary>The window is called after the document it shows, for the taskbar and Alt+Tab.</summary>
    private void NameWindow() => Title = _activeSession is { } shown ? NameOf(shown) + " - Scriblucent" : "Scriblucent";

    internal void AddSession(EditorSession session, bool animate = true, bool background = false)
    {
        var icon = new AppIcon { Kind = TabIconKind(session), Style = (Style)FindResource("EditorTabIconStyle") };
        var title = new TextBlock { Style = (Style)FindResource("EditorTabTitleStyle") };
        var close = new Button { Style = (Style)FindResource("EditorTabCloseButtonStyle"),
            Content = new AppIcon { Kind = AppIconKind.Close, Width = 10, Height = 10 } };
        var panel = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        panel.Children.Add(icon); panel.Children.Add(title); panel.Children.Add(close);
        var tab = new TabItem { Header = panel };
        tab.PreviewMouseLeftButtonDown += TabItem_PreviewMouseLeftButtonDown;
        tab.PreviewMouseMove += TabItem_PreviewMouseMove;
        tab.PreviewMouseLeftButtonUp += TabItem_PreviewMouseLeftButtonUp;
        tab.LostMouseCapture += TabItem_LostMouseCapture;
        void Update()
        {
            var text = NameOf(session);
            title.Text = (session.SaveFailed ? "•  " : "") + text;
            tab.ToolTip = text;
            // The document's row in the side panel reads as its tab does.
            PagesTree.SetLiveTitle(session.Key.Id, text);
            System.Windows.Automation.AutomationProperties.SetName(tab, text);
            if (ReferenceEquals(_activeSession, session)) NameWindow();
        }
        Action update = () => { Update(); Edited(session); };
        session.Editor.WorkspaceStateChanged += update;
        RoutedEventHandler closeHandler = (_, e) => { e.Handled = true; CloseTab(session.Key); };
        close.Click += closeHandler;
        var state = new EditorTabState { Session = session, TabItem = tab, TitleTextBlock = title, CloseButton = close,
            ShowTitle = Update, StateHandler = update, CloseClickHandler = closeHandler, TabIcon = icon };
        _tabsByDocumentId.Add(session.Key, state);
        Update();
        _reorderingTabs = true;
        var behind = background && _activeSession is not null;
        try { EditorTabs.Items.Add(tab); if (!behind) EditorTabs.SelectedItem = tab; }
        finally { _reorderingTabs = false; }
        if (!behind) ShowHostedContent(state, animate && IsLoaded);
        if (session.IsDraft) Edited(session);
    }

    /// <summary>A tab's icon: its kind of document's, or a page's own icon when it has one.</summary>
    private AppIconKind TabIconKind(EditorSession session)
        => session.Key.Kind == EditorDocumentKind.Note && DataContext is MainViewModel vm && vm.FindNoteById(session.Key.Id)?.Document.Icon is string name
           && Enum.TryParse<AppIconKind>(name, out var own) ? own : session.Icon;

    /// <summary>A page's icon changed (from the tree): its tab follows.</summary>
    internal void PageIconChanged(Guid id)
    {
        if (_tabsByDocumentId.TryGetValue(new EditorDocumentKey(EditorDocumentKind.Note, id), out var state))
            state.TabIcon.Kind = TabIconKind(state.Session);
    }

    private static readonly TimeSpan LongestWaitForSaving = TimeSpan.FromSeconds(10);

    // ---- Saving ------------------------------------------------------------------------------------
    // Every open document saves itself: see SaveClock for when. Nothing here asks the person anything,
    // but for one that could not be saved and is about to close.

    /// <summary>Turned off by what checks something else, and must not have a save come in between.</summary>
    internal static bool SavesByItself { get; set; } = true;
    private readonly System.Windows.Threading.DispatcherTimer _saveTimer = new(System.Windows.Threading.DispatcherPriority.Background);
    private long? _saveTimerAt;
    /// <summary>A tab's arrival is not to be disturbed by the save of the one left.</summary>
    private const int TabChangeRest = 400;
    /// <summary>A write that takes longer than this is told of.</summary>
    private static readonly TimeSpan SlowWrite = TimeSpan.FromSeconds(1);

    private void Edited(EditorSession session)
    {
        if (session.IsDisposed) return;
        session.Status?.Edited();
        session.Clock.Changed(Environment.TickCount64);
        PlanSaving();
    }

    /// <summary>It is being left: what is not saved yet does not wait for a pause.</summary>
    private void SaveSoon(EditorSession session)
    {
        session.Clock.Hurry();
        PlanSaving(TabChangeRest);
    }

    private void PlanSaving(int rest = 1)
    {
        if (IsCloseApproved || !SavesByItself) return;
        long? due = null;
        foreach (var state in _tabsByDocumentId.Values)
            if (state.Session.Clock.Due is { } at && (due is null || at < due)) due = at;
        if (due is null) return;
        var now = Environment.TickCount64;
        due = Math.Max(due.Value, now + rest);
        // Asked at every keystroke: one that comes early finds nothing due, and asks again.
        if (_saveTimer.IsEnabled && _saveTimerAt <= due) return;
        _saveTimerAt = due;
        _saveTimer.Stop();
        _saveTimer.Interval = TimeSpan.FromMilliseconds(due.Value - now);
        _saveTimer.Start();
    }

    /// <summary>One document at a time; another that is due comes next.</summary>
    private void SaveWhatIsDue()
    {
        _saveTimer.Stop();
        var now = Environment.TickCount64;
        if (_tabsByDocumentId.Values.Select(state => state.Session).FirstOrDefault(session => session.Clock.Due <= now) is { } session)
        {
            if (_saving || _preflighting || session.IsSaving || !session.CanSave) session.Clock.Wait(now);
            else if (session.IsDirty) StartSave(session, manual: false, exact: false);
            else { session.Clock.Taken(); session.Status?.Unchanged(); }
        }
        PlanSaving();
    }

    /// <summary>Takes what a tab's editor holds now and has it written; the tab stays in use meanwhile.
    /// It stays unsaved until that is on the disk, and with it anything typed since.</summary>
    /// <param name="manual">The person asked for it: they are told if it fails.</param>
    /// <param name="exact">See <see cref="EditorSession.Save"/>.</param>
    internal void StartSave(EditorSession session, bool manual, Action<bool>? done = null, bool exact = true)
    {
        if (_saving || session.IsDisposed || IsCloseApproved) { done?.Invoke(false); return; }
        _saving = true;
        var wasHitTestVisible = EditorTabs.IsHitTestVisible;
        // Asking the page for its document lets other input in meanwhile; without that the pointer's hover is left alone.
        if (exact) EditorTabs.IsHitTestVisible = false;
        string? failure = null;
        session.Saves++;
        try { session.Editor.CommitWorkspaceEdits(); session.Save(exact, saved => SaveEnded(session, manual, saved, null, done)); }
        catch (Exception ex) { failure = ex.Message; }
        finally { _saving = false; if (exact) EditorTabs.IsHitTestVisible = wasHitTestVisible; }
        if (failure is not null) SaveEnded(session, manual, false, failure, done);
        else TellIfSlow(session);
    }

    private static async void TellIfSlow(EditorSession session)
    {
        await Task.Delay(SlowWrite);
        if (session.IsSaving && !session.IsDisposed) session.Status?.ShowSaving();
    }

    private void SaveEnded(EditorSession session, bool manual, bool saved, string? failure, Action<bool>? done)
    {
        session.Saves--;
        if (session.IsDisposed) { done?.Invoke(saved); return; }
        session.Clock.Ended(saved, Environment.TickCount64);
        session.SaveFailed = !saved;
        if (saved) session.IsDraft = false;
        if (!saved) session.Status?.ShowFailure();
        else if (session.Clock.Due is not null) session.Status?.SavedBefore();
        else session.Status?.ShowSaved(manual);
        if (_tabsByDocumentId.TryGetValue(session.Key, out var state)) state.ShowTitle();
        PlanSaving();
        done?.Invoke(saved);
        if (!saved && manual) ModernDialog.ShowError(this, Localization.LocalizationService.GetString("Error"),
            failure ?? Localization.LocalizationService.GetString("WorkspaceSaveFailed"));
    }

    /// <summary>Saves a tab and waits until it is on the disk: for one about to close.</summary>
    internal bool SaveSession(EditorSession session, bool manual)
    {
        var result = false;
        StartSave(session, manual, saved => result = saved);
        FinishSaving();
        return result;
    }

    private void FinishSaving() => (DataContext as MainViewModel)?.FinishSaving(LongestWaitForSaving);

    /// <summary>Has on the disk what a tab holds at this moment, the last key included.</summary>
    internal bool SaveNow(EditorSession session)
    {
        var wasPreflighting = _preflighting;
        _preflighting = true;
        try
        {
            session.Editor.CommitWorkspaceEdits(exact: true);
            // Still being written: what came of it tells whether there is anything left to save.
            if (session.IsSaving) FinishSaving();
            return !session.IsDirty || SaveSession(session, false);
        }
        finally { _preflighting = wasPreflighting; }
    }

    /// <summary>Saves what a tab holds before it goes. Only one that cannot be saved asks what to do.</summary>
    private bool SaveBeforeClosing(EditorSession session)
    {
        var wasPreflighting = _preflighting;
        _preflighting = true;
        try
        {
            while (!SaveNow(session))
            {
                var result = ModernDialog.Show(this, Localization.LocalizationService.GetString("CloseNotSavedTitle"),
                    string.Format(Localization.LocalizationService.GetString("CloseNotSavedFormat"), session.Editor.WorkspaceTitle),
                    ModernDialogTone.Error, Localization.LocalizationService.GetString("TryAgain"),
                    Localization.LocalizationService.GetString("Cancel"), Localization.LocalizationService.GetString("CloseAnyway"));
                if (result == ModernDialogResult.Secondary) return true;
                if (result != ModernDialogResult.Primary) return false;
            }
            return true;
        }
        finally { _preflighting = wasPreflighting; }
    }

    /// <summary>A document's editor made anew in its tab: it was changed from outside.</summary>
    internal void Replace(EditorDocumentKey key, Action open)
    {
        if (!_tabsByDocumentId.TryGetValue(key, out var state)) return;
        var index = EditorTabs.Items.IndexOf(state.TabItem);
        _reorderingTabs = true;
        try
        {
            RemoveTab(state);
            open();
            _reorderingTabs = true;
            if (!_tabsByDocumentId.TryGetValue(key, out var made) || EditorTabs.Items.IndexOf(made.TabItem) == index) return;
            EditorTabs.Items.Remove(made.TabItem);
            EditorTabs.Items.Insert(index, made.TabItem);
            EditorTabs.SelectedItem = made.TabItem;
        }
        finally { _reorderingTabs = false; }
    }

    public bool PreflightWorkspaceClose()
    {
        if (IsCloseApproved) return true;
        if (_saving || _preflighting) return false;
        return _tabsByDocumentId.Values.ToArray().All(state => SaveBeforeClosing(state.Session));
    }
    public void CloseAfterPreflight() { _skipCloseConfirmation = true; Close(); }

    public bool PrepareDocumentRemoval(IReadOnlyList<EditorDocumentKey> keys)
    {
        if (_saving || _preflighting || IsCloseApproved) return false;
        var affected = keys.Where(_tabsByDocumentId.ContainsKey).Select(key => _tabsByDocumentId[key]).ToArray();
        foreach (var state in affected) if (!SaveBeforeClosing(state.Session)) return false;
        foreach (var state in affected) FinishCloseTab(state);
        return true;
    }
    public void CloseDocument(EditorDocumentKey key) => CloseTab(key);
    private bool CloseTab(EditorDocumentKey key, bool askConfirmation = true)
    {
        if (_saving || _preflighting) return false;
        if (!_tabsByDocumentId.TryGetValue(key, out var state)) return true;
        if (askConfirmation && !SaveBeforeClosing(state.Session)) return false;
        if (ReferenceEquals(_dragTab, state.TabItem)) EndTabDrag();
        if (!_isWindowClosing && _tabsByDocumentId.Count == 1 && !KeepPagesWorkspace)
        {
            _skipCloseConfirmation = true;
            Close();
            return true;
        }
        FinishCloseTab(state);
        return true;
    }

    private void RemoveTab(EditorTabState state)
    {
        state.Session.Editor.WorkspaceStateChanged -= state.StateHandler;
        PagesTree.SetLiveTitle(state.Session.Key.Id, null);
        state.CloseButton.Click -= state.CloseClickHandler;
        state.TabItem.PreviewMouseLeftButtonDown -= TabItem_PreviewMouseLeftButtonDown;
        state.TabItem.PreviewMouseMove -= TabItem_PreviewMouseMove;
        state.TabItem.PreviewMouseLeftButtonUp -= TabItem_PreviewMouseLeftButtonUp;
        state.TabItem.LostMouseCapture -= TabItem_LostMouseCapture;
        if (ReferenceEquals(_activeSession, state.Session)) { _activeSession = null; NameWindow(); }
        var host = GetEditorHost();
        if (host is not null && ReferenceEquals(host.Content, state.HostedContent)) host.Content = null;
        state.Session.Dispose();
        _configuredPopups.Remove(state.Session);
        _tabsByDocumentId.Remove(state.DocumentId);
        EditorTabs.Items.Remove(state.TabItem);
    }

    private void FinishCloseTab(EditorTabState state)
    {
        RemoveTab(state);
        if (!_isWindowClosing && EditorTabs.Items.Count == 0 && !KeepPagesWorkspace) { _skipCloseConfirmation = true; Close(); return; }
        if (EditorTabs.Items.Count == 0 && KeepPagesWorkspace) { NoPageState.Visibility = Visibility.Visible; PagesTree.ClearCurrent(); }
        ShowSelectedEditor(false);
    }

    internal Task ContentReady => _activeSession?.Editor.WorkspaceReady ?? Task.CompletedTask;

    private void ShowSelectedEditor(bool animate)
    {
        if (EditorTabs.SelectedItem is not TabItem tab) return;
        var state = _tabsByDocumentId.Values.FirstOrDefault(s => ReferenceEquals(s.TabItem, tab));
        if (state is not null) ShowHostedContent(state, animate);
    }
    private void ShowHostedContent(EditorTabState state, bool animate)
    {
        var host = GetEditorHost();
        if (host is null || ReferenceEquals(host.Content, state.HostedContent)) return;
        if (_activeSession is { } previous && Keyboard.FocusedElement is UIElement focused
            && previous.Content.IsAncestorOf(focused)) previous.FocusTarget = focused;
        _activeSession?.Editor.CommitWorkspaceEdits();
        NoteEditorWindow.OpeningStage?.Invoke("previous bindings committed");
        _activeSession?.Editor.SetWorkspaceActive(false);
        NoteEditorWindow.OpeningStage?.Invoke("previous session deactivated");
        if (_activeSession is { } left && _tabsByDocumentId.ContainsKey(left.Key)) SaveSoon(left);
        // A rapid tab change can interrupt the arrival: settled before unmounting, it never returns half-visible.
        if (_activeSession is { } leaving) HostedEditorMotion.Settle(leaving.Content);
        var firstEntrance = !state.Session.HasEntered;
        if (animate) HostedEditorMotion.Prepare(state.Session.Content, firstEntrance);
        host.Content = state.HostedContent;
        NoteEditorWindow.OpeningStage?.Invoke("hosted content attached");
        _activeSession = state.Session;
        NameWindow();
        NoPageState.Visibility=Visibility.Collapsed;
        if (_pagesOpen) RevealCurrent();
        state.Session.Editor.SetWorkspaceActive(true);
        NoteEditorWindow.OpeningStage?.Invoke("session activated");
        if (_configuredPopups.Add(state.Session))
            Dispatcher.BeginInvoke(() => { if (!state.Session.IsDisposed) UiMotion.ConfigurePopupsForWindow(this); },
                System.Windows.Threading.DispatcherPriority.Loaded);
        if (state.Session.FocusTarget is UIElement focusTarget)
            Dispatcher.BeginInvoke(() =>
            {
                if (!ReferenceEquals(_activeSession, state.Session) || !focusTarget.IsVisible || !focusTarget.IsEnabled) return;
                RequestBringIntoViewEventHandler preserveViewport = (_, e) => e.Handled = true;
                state.Session.Content.AddHandler(FrameworkElement.RequestBringIntoViewEvent, preserveViewport, true);
                try { Keyboard.Focus(focusTarget); }
                finally { state.Session.Content.RemoveHandler(FrameworkElement.RequestBringIntoViewEvent, preserveViewport); }
            }, System.Windows.Threading.DispatcherPriority.Input);
        state.Session.HasEntered = true;
        if (animate)
            Dispatcher.BeginInvoke(() =>
            {
                if (ReferenceEquals(_activeSession, state.Session) && !state.Session.IsDisposed)
                    HostedEditorMotion.Enter(state.Session.Content, firstEntrance);
            }, System.Windows.Threading.DispatcherPriority.Loaded);
    }

    public void ApplyMeasurementUnitSystemPreference(string units) { foreach (var editor in NotesEditors()) editor.ApplyMeasurementUnitSystemPreference(units); }
    public void ApplySpellCheckPreference(bool enabled) { foreach (var editor in NotesEditors()) editor.ApplySpellCheckPreference(enabled); }
    public void RefreshSpellCheckLanguages() { foreach (var editor in NotesEditors()) editor.RefreshSpellCheckLanguages(); }
    private IEnumerable<NoteEditorWindow> NotesEditors() => _tabsByDocumentId.Values.Select(s => s.Session.Editor).OfType<NoteEditorWindow>();

    /// <summary>Workspace keys pressed inside a note's web editor page, which WPF does not see
    /// as key events: the same actions as <see cref="Workspace_PreviewKeyDown"/>.</summary>
    internal bool HandleEditorShortcut(string name)
    {
        if (_saving) return true;
        switch (name)
        {
            case "ctrl+s" when _activeSession is not null:
                StartSave(_activeSession, true);
                return true;
            case "ctrl+w" when _activeSession is not null:
                CloseTab(_activeSession.Key);
                return true;
            case "ctrl+tab" or "ctrl+shift+tab" when EditorTabs.Items.Count > 0:
                var delta = name == "ctrl+shift+tab" ? -1 : 1;
                EditorTabs.SelectedIndex = (EditorTabs.SelectedIndex + delta + EditorTabs.Items.Count) % EditorTabs.Items.Count;
                return true;
            case "ctrl+\\" or "ctrl+p" or "ctrl+k" or "ctrl+n":
                return PagesShortcut(name);
            default:
                return false;
        }
    }

    private void Workspace_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_saving) { e.Handled = true; return; }
        if (e.Handled) return;
        var modifiers = Keyboard.Modifiers;
        // AltGr reports Ctrl+Alt on many keyboards; keep normal language input intact.
        if ((modifiers & (ModifierKeys.Control | ModifierKeys.Alt | ModifierKeys.Windows)) == ModifierKeys.Control)
        {
            if (e.Key == Key.S && modifiers == ModifierKeys.Control && _activeSession is not null) { StartSave(_activeSession, true); e.Handled = true; return; }
            if (e.Key == Key.W && modifiers == ModifierKeys.Control && _activeSession is not null) { CloseTab(_activeSession.Key); e.Handled = true; return; }
            if (e.Key == Key.Tab && EditorTabs.Items.Count > 0)
            {
                var delta = (Keyboard.Modifiers & ModifierKeys.Shift) != 0 ? -1 : 1;
                EditorTabs.SelectedIndex = (EditorTabs.SelectedIndex + delta + EditorTabs.Items.Count) % EditorTabs.Items.Count;
                e.Handled = true; return;
            }
            // Ctrl+K in a page's text is the page's to answer: over chosen text it makes a link, else it
            // comes back (HandleEditorShortcut) and finds a document. The key is seen here first.
            if (e.Key == Key.K && FindAncestor<Scriblucent.Controls.WebEditorSurface>(e.OriginalSource as Visual) is not null) return;
            if (modifiers == ModifierKeys.Control && e.Key switch { Key.Oem5 => "ctrl+\\", Key.P => "ctrl+p", Key.K => "ctrl+k", Key.N => "ctrl+n", _ => null } is { } pages
                && PagesShortcut(pages)) { e.Handled = true; return; }
        }
        if (!PagesHost.IsKeyboardFocusWithin) _activeSession?.Editor.WorkspaceKeyDown(e);
    }

    private void NewDocument_Click(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu();
        foreach (var kind in Enum.GetValues<EditorDocumentKind>())
        {
            var item = new MenuItem { Header = Localization.LocalizationService.GetString(Library.DocumentKinds.Dashboard(kind)), Icon = new AppIcon { Kind = Library.DocumentKinds.Icon(kind), Width = 16, Height = 16 } };
            item.Click += (_, _) => CreateRequested?.Invoke(kind);
            menu.Items.Add(item);
        }
        UiMotion.OpenContextMenu(menu, (Button)sender);
    }
    private void TabItem_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (sender is not TabItem tab)
            return;
        if (FindAncestor<Button>(e.OriginalSource as DependencyObject) is not null)
            return;

        _dragTab = tab;
        _grabOffsetInTab = e.GetPosition(tab).X;
        _isDraggingTab = false;
    }

    private void TabItem_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (_dragTab is null || e.LeftButton != MouseButtonState.Pressed)
            return;

        var header = GetHeaderPanel();
        if (header is null)
            return;

        var pointer = e.GetPosition(header);
        if (!_isDraggingTab)
        {
            var tabOrigin = _dragTab.TranslatePoint(new Point(0, 0), header);
            var deltaX = pointer.X - (tabOrigin.X + _grabOffsetInTab);
            if (Math.Abs(deltaX) < SystemParameters.MinimumHorizontalDragDistance)
                return;

            BeginTabDrag(_dragTab);
        }

        UpdateTabDrag(pointer.X);
        e.Handled = true;
    }

    private void TabItem_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
        => EndTabDrag();

    private void TabItem_LostMouseCapture(object sender, MouseEventArgs e)
    {
        if (_reorderingTabs)
            return;
        if (_isDraggingTab)
            EndTabDrag();
    }

    private void BeginTabDrag(TabItem tab)
    {
        _isDraggingTab = true;
        _dragTab = tab;
        _dragFromIndex = EditorTabs.Items.IndexOf(tab);
        _dragToIndex = _dragFromIndex;
        _dragTabWidth = Math.Max(tab.ActualWidth, 1);
        _dragRestoreZIndex = Panel.GetZIndex(tab);
        Panel.SetZIndex(tab, 1000);
        Controls.EditorChromeContext.SetIsTabDragging(tab, true);
        SetPlateDragging(true);
        EditorTabs.SelectedItem = tab;
        ShowSelectedEditor(animate: false);

        _dragTransform = new TranslateTransform();
        tab.RenderTransform = _dragTransform;
        tab.CaptureMouse();
        Mouse.OverrideCursor = Cursors.SizeAll;
    }

    private void UpdateTabDrag(double pointerXInHeader)
    {
        if (_dragTab is null || _dragTransform is null)
            return;

        var header = GetHeaderPanel();
        if (header is null)
            return;

        var layoutLeft = _dragTab.TranslatePoint(new Point(0, 0), header).X - _dragTransform.X;
        var x = pointerXInHeader - _grabOffsetInTab - layoutLeft;
        // WPF tells of the mouse again after whatever moves: moved to where it is, a tab held still would never let the window rest.
        if (Math.Abs(x - _dragTransform.X) < .01) return;
        _dragTransform.X = x;
        Behaviors.TabSelectionPlateBehavior.SettleAfterDrag(EditorTabs);

        var target = ComputeDragTargetIndex(pointerXInHeader);
        if (target == _dragToIndex)
            return;

        _dragToIndex = target;
        ApplySiblingGapTransforms();
    }

    private int ComputeDragTargetIndex(double pointerXInHeader)
    {
        var header = GetHeaderPanel();
        if (header is null)
            return _dragFromIndex;

        for (var i = 0; i < EditorTabs.Items.Count; i++)
        {
            if (i == _dragFromIndex)
                continue;
            if (EditorTabs.Items[i] is not TabItem tab)
                continue;

            var mid = GetTabLayoutLeft(tab, header) + tab.ActualWidth * 0.5;
            if (pointerXInHeader < mid)
                return i > _dragFromIndex ? i - 1 : i;
        }

        return EditorTabs.Items.Count - 1;
    }

    private void ApplySiblingGapTransforms()
    {
        if (_dragTab is null)
            return;

        var shift = _dragTabWidth + 8;
        for (var i = 0; i < EditorTabs.Items.Count; i++)
        {
            if (EditorTabs.Items[i] is not TabItem tab || ReferenceEquals(tab, _dragTab))
                continue;

            var transform = tab.RenderTransform as TranslateTransform ?? new TranslateTransform();
            tab.RenderTransform = transform;

            double x = 0;
            if (_dragFromIndex < _dragToIndex && i > _dragFromIndex && i <= _dragToIndex)
                x = -shift;
            else if (_dragFromIndex > _dragToIndex && i >= _dragToIndex && i < _dragFromIndex)
                x = shift;

            transform.X = x;
        }
    }

    private void ClearSiblingGapTransforms()
    {
        foreach (var item in EditorTabs.Items)
        {
            if (item is not TabItem tab || ReferenceEquals(tab, _dragTab))
                continue;
            tab.RenderTransform = Transform.Identity;
        }
    }

    private void EndTabDrag()
    {
        if (_dragTab is null)
        {
            _isDraggingTab = false;
            Mouse.OverrideCursor = null;
            return;
        }

        var tab = _dragTab;
        var toIndex = _dragToIndex;
        var wasDragging = _isDraggingTab;

        if (wasDragging)
            ClearSiblingGapTransforms();

        if (tab.IsMouseCaptured)
        {
            _reorderingTabs = true;
            try { tab.ReleaseMouseCapture(); }
            finally { _reorderingTabs = false; }
        }

        if (wasDragging)
        {
            tab.RenderTransform = Transform.Identity;
            Panel.SetZIndex(tab, _dragRestoreZIndex);
        }

        _dragTab = null;
        _dragTransform = null;
        _isDraggingTab = false;
        Mouse.OverrideCursor = null;

        // Clicks set _dragTab on mouse-down but never BeginTabDrag — do not commit
        // with a stale _dragToIndex (that was sending tabs to the end).
        if (wasDragging)
            CommitTabReorder(tab, toIndex);
        Controls.EditorChromeContext.SetIsTabDragging(tab, false);
        SetPlateDragging(false);
        Behaviors.TabSelectionPlateBehavior.SettleAfterDrag(EditorTabs);
    }

    private void SetPlateDragging(bool dragging)
    {
        if (EditorTabs.Template?.FindName("TabSelectionPlate", EditorTabs) is DependencyObject plate)
            Controls.EditorChromeContext.SetIsTabDragging(plate, dragging);
    }

    private void CommitTabReorder(TabItem tab, int toIndex)
    {
        var fromIndex = EditorTabs.Items.IndexOf(tab);
        if (fromIndex < 0)
            return;

        toIndex = Math.Clamp(toIndex, 0, EditorTabs.Items.Count - 1);
        if (fromIndex == toIndex)
        {
            EditorTabs.SelectedItem = tab;
            ShowSelectedEditor(animate: false);
            return;
        }

        _reorderingTabs = true;
        try
        {
            // Header-only TabItems — Remove/Insert no longer tears down editor visuals.
            EditorTabs.Items.RemoveAt(fromIndex);
            EditorTabs.Items.Insert(toIndex, tab);
            EditorTabs.SelectedItem = tab;
        }
        finally
        {
            _reorderingTabs = false;
        }

        ShowSelectedEditor(animate: false);
    }

    private ContentControl? GetEditorHost()
    {
        EditorTabs.ApplyTemplate();
        return EditorTabs.Template?.FindName("EditorHost", EditorTabs) as ContentControl;
    }

    private Panel? GetHeaderPanel()
    {
        EditorTabs.ApplyTemplate();
        return EditorTabs.Template?.FindName("HeaderPanel", EditorTabs) as Panel;
    }

    private static double GetTabLayoutLeft(TabItem tab, UIElement relativeTo)
    {
        var visualLeft = tab.TranslatePoint(new Point(0, 0), relativeTo).X;
        return tab.RenderTransform is TranslateTransform transform
            ? visualLeft - transform.X
            : visualLeft;
    }

    private static T? FindAncestor<T>(DependencyObject? current) where T : DependencyObject
    {
        while (current is not null)
        {
            if (current is T match)
                return match;
            current = VisualTreeHelper.GetParent(current);
        }

        return null;
    }

    private void Window_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (_saving || _preflighting) { e.Cancel = true; return; }
        EndTabDrag();
        foreach (var state in _skipCloseConfirmation ? [] : _tabsByDocumentId.Values.ToList())
        {
            if (SaveBeforeClosing(state.Session))
                continue;

            e.Cancel = true;
            return;
        }
        IsCloseApproved = _isWindowClosing = true;
        _saveTimer.Stop();
        // The owner comes forward while this window still exists; left to Windows, another app could.
        Owner?.Activate();
        // Windows fades out what the window shows as it goes. Closing takes the note's page out of it first,
        // which would leave its frame to fade empty; WPF does not allow Hide here.
        ShowWindow(new System.Windows.Interop.WindowInteropHelper(this).Handle, 0);
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool ShowWindow(nint hwnd, int command);
}
