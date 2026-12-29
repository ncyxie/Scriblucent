using System.Windows;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using Scriblucent.Animations;
using Scriblucent.Services;
using Scriblucent.Views;

namespace Scriblucent.Controls;

/// <summary>A dialog: a card (an OverlayDialogShell, its content) over the window it asks for, which it
/// covers and follows. All of them arrive, leave and answer Escape the same way; a dialog adds only
/// what it asks. Its title is the card's heading.</summary>
public class DialogWindow : Window
{
    private OverlayDialogAnimator _animator = null!;
    private Window? _covered;
    private bool _arriving;

    public DialogWindow()
    {
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        // Its size when it has no window to cover.
        (Width, Height) = (680, 680);
        Background = Brushes.Transparent;
        UseLayoutRounding = SnapsToDevicePixels = true;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Ideal);
        TextOptions.SetTextRenderingMode(this, TextRenderingMode.ClearType);
        WindowBlending.SetIsBlended(this, true);
        Loaded += (_, _) =>
        {
            if (IsLeaving) return;
            Cover();
            UpdateLayout();
            UiMotion.ConfigurePopupsForWindow(this);
            // A field's edge stands on a layer over the card: held back, it comes with the card, not before.
            var edges = AdornerLayer.GetAdornerLayer(Shell);
            if (edges is not null) edges.Opacity = 0;
            OnOpening();
            _arriving = true;
            _animator.BeginOpen(() =>
            {
                if (edges is not null) UiMotion.Fade(edges, 1, 160, UiMotion.OutSine);
                OnOpened();
            });
        };
        Closed += (_, _) => Follow(null);
    }

    protected OverlayDialogShell Shell => (OverlayDialogShell)Content;
    /// <summary>It was answered and is going, or gone.</summary>
    protected bool IsLeaving { get; private set; }

    /// <summary>In place and measured, not yet seen: the time to give the keyboard to a field, so that nothing typed at once is lost.</summary>
    protected virtual void OnOpening() { }
    /// <summary>Arrived: the time to give the keyboard to a button, so that no key answers what was not seen yet.</summary>
    protected virtual void OnOpened() { }
    /// <summary>Gives it to one, unless another is being pressed just then: that press would be lost.</summary>
    protected static void GiveKeyboard(UIElement to) { if (Mouse.Captured is null) to.Focus(); }
    /// <summary>Whether it may go; what is unfinished can be asked about here.</summary>
    protected virtual bool MayLeave(bool accepted) => true;

    protected override void OnInitialized(EventArgs e)
    {
        base.OnInitialized(e);
        _animator = Shell.BindAnimator(this);
        WindowThemeService.Register(this);
    }

    // Before it is first shown: shown at a size of its own first, it would flash once, small.
    protected override void OnSourceInitialized(EventArgs e) { base.OnSourceInitialized(e); Cover(); Follow(Owner); }
    private void Cover() => OverlayDialogBoundsHelper.Apply(this);

    private void Follow(Window? covered)
    {
        void Moved(bool hear)
        {
            if (_covered is not { } window) return;
            if (hear) { window.LocationChanged += Covered_Changed; window.SizeChanged += Covered_Changed; window.StateChanged += Covered_Changed; }
            else { window.LocationChanged -= Covered_Changed; window.SizeChanged -= Covered_Changed; window.StateChanged -= Covered_Changed; }
        }
        Moved(false); _covered = covered; Moved(true);
    }

    private void Covered_Changed(object? sender, EventArgs e) => Cover();

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || e.Key != Key.Escape) return;
        e.Handled = true;
        Leave(false);
    }

    protected void Cancel_Click(object sender, RoutedEventArgs e) => Leave(false);

    protected void Leave(bool accepted)
    {
        if (IsLeaving || !MayLeave(accepted)) return;
        IsLeaving = true;
        // Answered before it was seen, it has nothing to animate away.
        if (_arriving) _animator.BeginClose(Go); else Go();
        void Go()
        {
            if (ComponentDispatcher.IsThreadModal) DialogResult = accepted;
            Close();
        }
    }
}
