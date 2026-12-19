using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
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
        if (_pagesPopup?.IsOpen != true || _pagesSheetRoot is not { ActualWidth: > 0, ActualHeight: > 0 } sheet
            || PresentationSource.FromVisual(sheet) is null || PresentationSource.FromVisual(WorkspaceGrid) is null) return;
        // The card and its shadow; what the sheet spans beside them is only there to catch clicks.
        var size = new Size(Math.Min(sheet.ActualWidth, SheetInset.Left + PagesWidth + 2 + SheetBleed), sheet.ActualHeight);
        var dpi = VisualTreeHelper.GetDpi(sheet);
        var drawing = new DrawingVisual();
        using (var context = drawing.RenderOpen())
            context.DrawRectangle(new VisualBrush(sheet) { ViewboxUnits = BrushMappingMode.Absolute, Viewbox = new Rect(size), Stretch = Stretch.Fill }, null, new Rect(size));
        // Blurred, it needs no more detail than the backdrop has, and is drawn in a fraction of the time.
        var detail = MotionPolicy.BackdropBlur ? .5 : 1;
        var picture = new RenderTargetBitmap((int)Math.Ceiling(size.Width * dpi.DpiScaleX * detail), (int)Math.Ceiling(size.Height * dpi.DpiScaleY * detail),
            dpi.PixelsPerInchX * detail, dpi.PixelsPerInchY * detail, PixelFormats.Pbgra32);
        picture.Render(drawing);
        picture.Freeze();
        var at = WorkspaceGrid.PointFromScreen(sheet.PointToScreen(new Point()));
        _pagesPicture = new Image
        {
            Source = picture, Stretch = Stretch.Fill, Width = size.Width, Height = size.Height, IsHitTestVisible = false,
            HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
            // Its far edges may pass the grid's: never squeezed to fit.
            Margin = new Thickness(at.X, at.Y, -size.Width, -size.Height)
        };
        WorkspaceGrid.Children.Add(_pagesPicture);
    }

    // Covered from inside this window, the card itself would stand sharp above the cover.
    void IFloatsOverWindow.Veil(bool instant)
    {
        if (!_pagesSheet || _pagesSheetRoot is not { } sheet) return;
        if (instant) { UiMotion.Stop(sheet); sheet.Opacity = 0; } else UiMotion.Fade(sheet, 0, 160);
    }

    void IFloatsOverWindow.Uncovered(Action thaw)
    {
        _thaw = thaw;
        if (_pagesSheetRoot is { } sheet) { UiMotion.Stop(sheet); sheet.Opacity = 1; }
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
