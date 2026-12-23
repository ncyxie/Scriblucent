using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Scriblucent.Animations;
using Scriblucent.Controls;

namespace Scriblucent;

/// <summary>
/// The docked pages' edge on its way open or shut, pushing the documents aside with the main sidebar's
/// motion. The document beside it is held as it is and moved; it is laid out once for its new room.
/// </summary>
/// <param name="stage">What is held while the edge moves (<see cref="ResizeHold"/>).</param>
/// <param name="side">The panel's place at the window's side, as wide as it is open.</param>
/// <param name="width">The panel's full width.</param>
/// <param name="settled">The panel stands at its width.</param>
/// <param name="arrived">The document is live again after a move.</param>
internal sealed class PagesDock(FrameworkElement stage, TabControl tabs, Border side, FrameworkElement pages,
    Func<double> width, Action settled, Action arrived)
{
    // A very long note can take longer to break its lines: the panel does not wait for it.
    private const int PageWrapLimitMs = 160;

    private double _target;
    private ResizeHold? _hold;
    private IWindowMotionParticipant? _page;
    private UIElement? _document;
    private Task<BitmapSource?>? _wrapped;

    internal bool IsMoving { get; private set; }

    /// <summary>Brings the edge to <paramref name="target"/>. On its way already, it turns around there.</summary>
    internal void MoveTo(double target, bool animate)
    {
        if (IsMoving)
        {
            if (_target != target) { _target = target; if (_hold is not null) { WrapPage(); MoveEdge(); } }
            return;
        }
        if (Math.Abs(side.Width - target) < .5) { Settle(); return; }
        if (!animate)
        {
            side.Width = target;
            Settle();
            return;
        }
        IsMoving = true;
        _target = target;
        // The page beside the panel is a native view that would break its lines anew on every frame,
        // late: it stands as a picture of itself, its lines broken once, for the narrower room.
        _page = FindNativePage(tabs);
        WhenDone(_page?.FreezeAsync() ?? Task.CompletedTask, () =>
        {
            (_page as WebEditorSurface)?.AnchorStill();
            HoldStage();
            WrapPage();
            // A frame to draw the held parts in, before the first one that moves.
            WhenDone(Task.CompletedTask, MoveEdge);
        });
    }

    /// <summary>Has the page break its lines for the room it will have while the edge is on its way.
    /// Fewer fit in a narrower room, so they come as soon as they are ready, in the edge's first, slowest
    /// pixels; a wider room's come with its last.</summary>
    private async void WrapPage()
    {
        _wrapped = null;
        if (_page is not WebEditorSurface page) return;
        var narrower = _target > side.Width;
        var wrapped = _wrapped = page.WrappedPictureAsync(page.ActualWidth + side.Width - _target);
        if (await wrapped is { } lines && narrower && _hold is not null && ReferenceEquals(_wrapped, wrapped)) page.ReplaceStill(lines);
    }

    private void HoldStage()
    {
        var from = side.Width;
        var target = _target;
        _hold = ResizeHold.Begin(stage, atEnd => { side.Width = atEnd ? target : from; side.UpdateLayout(); });
        // Moving past a still pointer, cards would lift under it one after another.
        _document = tabs.Template?.FindName("EditorHost", tabs) as UIElement;
        if (_document is not null) _document.IsHitTestVisible = false;
    }

    /// <summary>Moves the panel's edge from where it is; the documents are laid out beside it on every
    /// frame, as the dashboard is beside the main window's sidebar.</summary>
    private void MoveEdge()
    {
        // The panel's contents come in with its edge, as the main sidebar's labels do: they fade
        // up and drift into place while the edge opens, and leave the same way.
        var beside = ReferenceEquals(side.Child, pages);
        var drift = pages.RenderTransform as TranslateTransform ?? new TranslateTransform();
        if (beside) pages.RenderTransform = drift;
        var scale = VisualTreeHelper.GetDpi(side).DpiScaleX;
        UiMotion.Run(side,
            [UiMotion.Track(UiMotion.SidebarResizeMs, UiMotion.InOutSine, side.Width, _target, edge =>
            {
                side.Width = Math.Round(edge * scale) / scale;
                if (!beside) return;
                var shown = Math.Clamp(edge / width(), 0, 1);
                pages.Opacity = Math.Clamp(shown * 1.5 - .35, 0, 1);
                drift.X = -(1 - shown) * 18;
            })],
            RestEdge);
    }

    private void RestEdge()
    {
        side.Width = _target;
        _hold?.Release(); _hold = null;
        _document?.ClearValue(UIElement.IsHitTestVisibleProperty); _document = null;
        Settle();
        if (_wrapped is { IsCompleted: false } wrapped) WhenDone(wrapped, ShowPage); else ShowPage();
    }

    private void ShowPage()
    {
        var page = _page as WebEditorSurface;
        if (_wrapped is { IsCompletedSuccessfully: true, Result: { } lines }) page?.ReplaceStill(lines);
        _wrapped = null;
        WhenDone(page?.WrapAsync() ?? Task.CompletedTask, () =>
        {
            _page?.Thaw(); _page = null;
            IsMoving = false;
            arrived();
        });
    }

    private void Settle()
    {
        pages.Opacity = 1;
        if (pages.RenderTransform is TranslateTransform drift) drift.X = 0;
        settled();
    }

    private static void WhenDone(Task page, Action next)
    {
        var waited = Stopwatch.StartNew();
        WhenFrame(() => page.IsCompleted || waited.ElapsedMilliseconds > PageWrapLimitMs, next);
    }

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

    /// <summary>The native page in front, if the document has one.</summary>
    internal static IWindowMotionParticipant? FindNativePage(DependencyObject root)
    {
        if (root is IWindowMotionParticipant participant) return participant;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            if (FindNativePage(VisualTreeHelper.GetChild(root, i)) is { } found) return found;
        return null;
    }
}
