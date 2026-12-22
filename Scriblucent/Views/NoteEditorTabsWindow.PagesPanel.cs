using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Scriblucent.Animations;
using Scriblucent.ViewModels;

namespace Scriblucent;

/// <summary>The pages panel's width (a grip on its edge) and its peek (the card floating out
/// while the pointer rests on the toggle or the window's left edge).</summary>
public partial class EditorWorkspaceWindow
{
    // ---- Width -------------------------------------------------------------------------------

    private Border? _pagesGripLine;
    private bool _pagesResizing;

    private void InitializePagesWidth()
    {
        var panel = PagesHost.Child; PagesHost.Child = null;
        // A thin line marks the edge while the grip is under the pointer or held.
        _pagesGripLine = new Border { Width = 2, HorizontalAlignment = HorizontalAlignment.Right, Opacity = 0, IsHitTestVisible = false };
        _pagesGripLine.SetResourceReference(Border.BackgroundProperty, "AccentRimBrush");
        var grip = new Border { Width = 6, HorizontalAlignment = HorizontalAlignment.Right, Background = new SolidColorBrush(Color.FromArgb(1, 0, 0, 0)), Cursor = Cursors.SizeWE };
        var layers = new Grid();
        layers.Children.Add(panel); layers.Children.Add(_pagesGripLine); layers.Children.Add(grip);
        PagesHost.Child = layers;
        double startX = 0, startWidth = 0;
        IWindowMotionParticipant? native = null;
        grip.MouseEnter += (_, _) => ShowGripLine(true);
        grip.MouseLeave += (_, _) => { if (!_pagesResizing) ShowGripLine(false); };
        grip.MouseLeftButtonDown += async (_, e) =>
        {
            if (DataContext is not MainViewModel) return;
            e.Handled = true;
            _pagesResizing = true; startX = grip.PointToScreen(e.GetPosition(grip)).X; startWidth = PagesWidth;
            grip.CaptureMouse();
            // Docked, the note beside it would re-wrap on every step: it stands still as a
            // picture of itself until the edge is let go, as while the panel opens.
            if (!_pagesSheet && (native = FindNativePage(EditorTabs)) is not null) await native.FreezeAsync();
        };
        grip.MouseMove += (_, e) =>
        {
            if (!_pagesResizing || DataContext is not MainViewModel) return;
            var scale = PresentationSource.FromVisual(this)?.CompositionTarget?.TransformToDevice.M11 ?? 1;
            var width = startWidth + (grip.PointToScreen(e.GetPosition(grip)).X - startX) / scale;
            // Docked, it never grows past leaving the note its own minimum width.
            var most = _pagesSheet ? 420 : Math.Min(420, ActualWidth - EditorMinimumWidth);
            ApplyPagesWidth(Math.Clamp(width, 220, Math.Max(220, most)));
        };
        void End()
        {
            if (!_pagesResizing) return;
            _pagesResizing = false;
            if (grip.IsMouseCaptured) grip.ReleaseMouseCapture();
            if (!grip.IsMouseOver) ShowGripLine(false);
            native?.Thaw(); native = null;
            (DataContext as MainViewModel)?.SavePagePreferences();
        }
        grip.MouseLeftButtonUp += (_, e) => { e.Handled = true; End(); };
        grip.LostMouseCapture += (_, _) => End();
    }

    private void ShowGripLine(bool shown)
    {
        if (_pagesGripLine is not { } line) return;
        var from = line.Opacity; double to = shown ? .9 : 0;
        if (!MotionPolicy.Enabled) { line.Opacity = to; return; }
        UiMotion.Run(line, [UiMotion.Track(shown ? 140 : 180, shown ? UiMotion.OutCubic : UiMotion.OutSine, from, to, value => line.Opacity = value)]);
    }

    private void ApplyPagesWidth(double width)
    {
        if (DataContext is not MainViewModel vm) return;
        vm.PagesPanelWidth = width;
        width = vm.PagesPanelWidth;
        PagesHost.Width = width;
        if (_pagesOpen && !_pagesSheet && ReferenceEquals(PagesSide.Child, PagesHost)) PagesSide.Width = width;
        else if (_pagesSheet) PlaceSheet();
    }

    // ---- Peek --------------------------------------------------------------------------------

    private readonly DispatcherTimer _peekWait = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private readonly DispatcherTimer _peekWatch = new() { Interval = TimeSpan.FromMilliseconds(50) };
    private double _peekAway;
    // A peek clicked or typed into is kept: it goes as a floating card does (a click beside it,
    // Escape, a page chosen), no longer with the pointer.
    private bool _peekHeld;

    private void InitializePeek()
    {
        _peekWait.Tick += (_, _) => { _peekWait.Stop(); if (!_pagesOpen && PointerOver(card: false)) Peek(); };
        // A peek stays while the pointer is on the card, the toggle or the edge (or the card
        // holds it: a menu, a drag); 300 ms after it has left them all, the card goes.
        _peekWatch.Tick += (_, _) =>
        {
            if (!_pagesPeek) { StopPeekWatch(); return; }
            if (_peekHeld || PointerOver(card: true) || Mouse.Captured is not null || System.Windows.Interop.ComponentDispatcher.IsThreadModal) _peekAway = 0;
            else if ((_peekAway += _peekWatch.Interval.TotalMilliseconds) >= 300) ClosePages(remember: false);
        };
        PreviewMouseMove += (_, e) =>
        {
            if (_pagesOpen || !IsLoaded || e.LeftButton == MouseButtonState.Pressed || !Services.AppSettingsService.Load().PagesPeekOnEdge) { _peekWait.Stop(); return; }
            if (InPeekTrigger(e.GetPosition(this), toggle: false)) { if (!_peekWait.IsEnabled) _peekWait.Start(); }
            else _peekWait.Stop();
        };
        MouseLeave += (_, _) => _peekWait.Stop();
    }

    private Button? PagesToggleButton => EditorTabs.Template?.FindName("PagesToggle", EditorTabs) as Button;

    /// <summary>The window's left edge beside the stage (below the title bar), where resting brings
    /// the pages out; with <paramref name="toggle"/>, the Pages button too, which keeps a peek out
    /// but never starts one: a button is pressed, not rested on.</summary>
    private bool InPeekTrigger(Point point, bool toggle)
    {
        if (toggle && PagesToggleButton is { IsVisible: true } button && new Rect(button.TranslatePoint(new Point(), this), button.RenderSize).Contains(point)) return true;
        var edge = PagesSide.TranslatePoint(new Point(PagesSide.ActualWidth, 0), this);
        return point.X >= edge.X && point.X < edge.X + 10 && point.Y > edge.Y + 40 && point.Y < ActualHeight - 4;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool GetCursorPos(out NativePoint point);
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)] private struct NativePoint { public int X, Y; }

    /// <summary>Where the pointer is, read from the system: over the note (a native view) WPF
    /// hears nothing of it.</summary>
    private bool PointerOver(bool card)
    {
        if (!IsLoaded || !GetCursorPos(out var cursor)) return false;
        var screen = new Point(cursor.X, cursor.Y);
        if (InPeekTrigger(PointFromScreen(screen), toggle: card)) return true;
        if (!card || _pagesSheetCard is not { IsVisible: true } face) return false;
        return new Rect(face.RenderSize).Contains(face.PointFromScreen(screen));
    }

    /// <summary>The card floats out without being asked to stay: nothing remembered, the keyboard
    /// left where it was until the pointer comes onto the card.</summary>
    private void Peek()
    {
        if (DataContext is not MainViewModel vm || _pagesOpen || _isWindowClosing) return;
        HoldTreeLibrary(vm);
        _pagesReturnFocus = Keyboard.FocusedElement; _pagesReturnSession = _activeSession; _pageHadKeyboard = false;
        _pagesPeek = true; _pagesOpen = true; _peekHeld = false; _peekKeyboard = false;
        if (!GetCursorPos(out _peekFrom)) _peekFrom = default;
        PagesHost.Width = PagesWidth;
        PagesHost.Visibility = Visibility.Visible;
        RevealCurrent();
        LookForDue();
        UpdatePagesToggle();
        PlacePages(animate: true);
        _peekAway = 0; _peekWatch.Start();
    }

    /// <summary>A peek made to stay (the toggle clicked): docked where there is room, else the card.</summary>
    private void Pin()
    {
        if (!_pagesPeek) return;
        _pagesPeek = false; StopPeekWatch();
        if (CanPinPages(ActualWidth, PagesWidth)) Remember(true);
        UpdatePagesToggle();
        PlacePages(animate: true);
        if (_pagesSheet) { TakeKeyboardFromPage(); PagesTree.FocusList(); }
    }

    private void StopPeekWatch() { _peekWatch.Stop(); _peekWait.Stop(); _peekHeld = false; }

    // Where the pointer rested when the card peeked out (it may come out under it), and whether
    // the card has taken the keyboard yet.
    private NativePoint _peekFrom;
    private bool _peekKeyboard;

    /// <summary>The card came out under a resting pointer: that is no reach for it. Only a move
    /// onto it (a few pixels) is.</summary>
    private bool PointerMovedSincePeek()
    {
        if (!_pagesPeek || _peekKeyboard || !GetCursorPos(out var now)) return false;
        return Math.Abs(now.X - _peekFrom.X) > 3 || Math.Abs(now.Y - _peekFrom.Y) > 3;
    }

    /// <summary>Reached for, a peek's card takes the keyboard (once).</summary>
    private void PeekTakesKeyboard()
    {
        if (!_pagesPeek || _peekKeyboard) return;
        _peekKeyboard = true;
        TakeKeyboardFromPage();
        PagesTree.FocusList();
    }

    /// <summary>Clicked or typed into, a peek stays.</summary>
    private void HoldPeek() { if (_pagesPeek) _peekHeld = true; }

    // ---- Around the floating card ------------------------------------------------------------

    private void ClickedBeside(Point at, MouseButton button)
    {
        // With no documents the card is all the window holds: a click beside it still
        // reaches what it was meant for (the strip's +), and the card stays for it.
        if (EditorTabs.Items.Count == 0) { PassClickOn(at, button); return; }
        // What takes the click (a tab, a strip button) takes the keyboard with it.
        if (button == MouseButton.Left && ClickTarget(at) is not null) _keyboardGoesWithClick = true;
        ClosePages(remember: false);
        PassClickOn(at, button);
    }

    /// <summary>A click beside the card put it away; what was clicked (a tab, a tab strip
    /// button) still takes it, as if the card had not been there.</summary>
    private void PassClickOn(Point screen, MouseButton button)
    {
        if (button != MouseButton.Left || ClickTarget(screen) is not { } target) return;
        if (target is TabItem tab) { EditorTabs.SelectedItem = tab; return; }
        var pressed = (ButtonBase)target;
        if (UIElementAutomationPeer.CreatePeerForElement(pressed)?.GetPattern(PatternInterface.Invoke) is IInvokeProvider invoke) invoke.Invoke();
        else pressed.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
    }

    /// <summary>The tab or tab strip button at a point on screen, if any (never the Pages toggle:
    /// the click that put the card away has done what it would).</summary>
    private FrameworkElement? ClickTarget(Point screen)
    {
        if (!IsLoaded || _isWindowClosing) return null;
        if (InputHitTest(PointFromScreen(screen)) is not DependencyObject hit) return null;
        for (var node = hit; node is not null; node = node is Visual ? VisualTreeHelper.GetParent(node) : LogicalTreeHelper.GetParent(node))
        {
            if (node is ButtonBase { IsEnabled: true } pressed) return ReferenceEquals(pressed, PagesToggleButton) ? null : pressed;
            if (node is TabItem { IsEnabled: true } tab) return tab;
        }
        return null;
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);

    /// <summary>Whether the window in front is this app's: one of its windows (a dialog of its
    /// own, say), a modal loop of its own (a system file dialog), or any other window of its
    /// process.</summary>
    private static bool ForegroundIsOurs()
    {
        if (Application.Current?.Windows.OfType<Window>().Any(w => w.IsActive) == true) return true;
        if (System.Windows.Interop.ComponentDispatcher.IsThreadModal) return true;
        var front = GetForegroundWindow();
        if (front == IntPtr.Zero) return false;
        GetWindowThreadProcessId(front, out var process);
        return process == (uint)Environment.ProcessId;
    }
}
