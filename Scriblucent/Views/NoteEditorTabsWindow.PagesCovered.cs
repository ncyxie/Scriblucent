using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Scriblucent.Animations;

namespace Scriblucent;

/// <summary>The floating pages card while a dialog or a panel covers this window. The card is a
/// popup, a window of its own: the blurred backdrop, made of this window's contents, left it out,
/// and it vanished behind every question. While the window is covered a picture of the card stands
/// in its place inside the window, blurred and dimmed with everything else.</summary>
public partial class EditorWorkspaceWindow : IFloatsOverWindow
{
    private Image? _pagesPicture;
    // Brings back the native page, held until the card is drawn: it would cut across the picture.
    private Action? _thaw;
    // The card stepped aside for a panel of this window's own and comes back when it goes.
    private bool _pagesReturn;
    // The card comes back where its picture stands: it does not arrive from the edge again.
    private bool _pagesInPlace;

    void IFloatsOverWindow.Covered()
    {
        // Covered again before the page was back: it stays still, for the new cover to bring back.
        _thaw = null;
        RemovePagesPicture();
        _pagesPicture = _pagesCard?.Picture(WorkspaceGrid);
        if (_pagesPicture is not null) WorkspaceGrid.Children.Add(_pagesPicture);
    }

    // Covered from inside this window, the card itself would stand sharp above the cover.
    void IFloatsOverWindow.Veil(bool instant)
    {
        if (_pagesSheet) _pagesCard?.Veil(instant);
    }

    void IFloatsOverWindow.Uncovered(Action thaw)
    {
        _thaw = thaw;
        _pagesCard?.Unveil();
        // The picture stays until the card is drawn again (or is back, told so next), so nothing blinks.
        if (_pagesPicture is null || !_pagesSheet && !_pagesReturn) RemovePagesPicture();
        else if (_pagesSheet) RemovePagesPictureSoon();
    }

    /// <summary>The panel the card stepped aside for has gone.</summary>
    private void BringPagesBack(Guid? reveal = null)
    {
        _pagesReturn = false;
        _pagesInPlace = _pagesPicture is not null;
        try { if (!_pagesOpen) ShowPageNavigator(reveal); }
        finally { _pagesInPlace = false; }
        RemovePagesPictureSoon();
    }

    private void RemovePagesPictureSoon()
    {
        if (_pagesPicture is not { } picture) return;
        var rest = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(80) };
        rest.Tick += (_, _) => { rest.Stop(); if (ReferenceEquals(picture, _pagesPicture)) RemovePagesPicture(); };
        rest.Start();
    }

    private void RemovePagesPicture()
    {
        var thaw = _thaw; _thaw = null; thaw?.Invoke();
        if (_pagesPicture is null) return;
        WorkspaceGrid.Children.Remove(_pagesPicture);
        _pagesPicture = null;
    }
}
