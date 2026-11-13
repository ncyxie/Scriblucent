using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Scriblucent.Animations;
using Scriblucent.Controls;
using Scriblucent.Services;

namespace Scriblucent.Views;

/// <summary>Where a page goes: a group and a page to sit under, or the group's top level.</summary>
public partial class NotePagePickerDialog : Window
{
    private readonly OverlayDialogAnimator _animator;
    private bool _closing;

    internal NotePagePickerDialog(string title)
    {
        InitializeComponent();
        Title = title;
        _animator = ((OverlayDialogShell)Content).BindAnimator(this);
        WindowThemeService.Register(this);
        // The search takes focus once the card has arrived: its focus ring is an adorner, above
        // the card's entrance, and would otherwise glow before the window itself appears.
        Loaded += (_, _) => { OverlayDialogBoundsHelper.Apply(this); UpdateLayout(); UiMotion.ConfigurePopupsForWindow(this); _animator.BeginOpen(() => SearchBox.Focus()); };
    }

    // Sized to its owner before it is first shown (as SimpleInputDialog): shown at its own size
    // first, it would flash once, small and unanimated, before its entrance begins.
    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        OverlayDialogBoundsHelper.Apply(this);
    }

    /// <summary>The pages to choose from (a picking <see cref="NotePagesView"/>).</summary>
    internal NotePagesView? Tree
    {
        get => TreeHost.Content as NotePagesView;
        set => TreeHost.Content = value;
    }

    internal ComboBox Groups => GroupChoice;

    /// <summary>Offers "Move to top level", which runs <paramref name="moveToTop"/>.</summary>
    internal void OfferTopLevel(Action moveToTop)
    {
        TopLevelButton.Visibility = Visibility.Visible;
        TopLevelButton.Click += (_, _) => moveToTop();
    }

    internal void Dismiss(Action? after = null)
    {
        if (_closing) return;
        _closing = true;
        _animator.BeginClose(() => { Close(); after?.Invoke(); });
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        SearchHint.Visibility = SearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        Tree?.Search(SearchBox.Text);
    }

    private void CloseClick(object sender, RoutedEventArgs e) => Dismiss();

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key == Key.Escape) { e.Handled = true; Dismiss(); }
    }
}
