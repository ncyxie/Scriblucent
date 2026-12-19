using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Scriblucent.Animations;
using Scriblucent.Controls;
using Scriblucent.Localization;
using Scriblucent.Services;
using Scriblucent.ViewModels;

namespace Scriblucent.Views;

/// <summary>Moves pages (with their subpages), or other documents to another group: a search over
/// every place they may go.</summary>
public partial class PageMoveDialog : Window
{
    private readonly OverlayDialogAnimator _animator;
    private readonly ITreeSource _source;
    private readonly IReadOnlyList<Guid> _pages;
    private readonly IReadOnlyList<PageMoveDestination> _all;
    // Typing settles before the list is filtered again (a long library's search is not free).
    private readonly DispatcherTimer _searchPause = new() { Interval = TimeSpan.FromMilliseconds(120) };
    private bool _closing;

    private bool _moved;

    /// <summary>Asks where <paramref name="pages"/> go, and moves them there (undoable in the
    /// tree). Whether they moved.</summary>
    internal static bool Show(MainViewModel vm, IReadOnlyCollection<Guid> pages, Window? owner, EditorDocumentKind kind = EditorDocumentKind.Note)
    {
        if (pages.Count == 0) return false;
        var dialog = new PageMoveDialog(vm, pages.ToList(), kind);
        if (owner is { IsVisible: true }) dialog.Owner = owner;
        dialog.ShowDialog();
        return dialog._moved;
    }

    private PageMoveDialog(MainViewModel vm, IReadOnlyList<Guid> pages, EditorDocumentKind kind)
    {
        InitializeComponent();
        _source = vm.TreeSource(kind); _pages = pages;
        var notes = kind == EditorDocumentKind.Note;
        _all = notes ? PageMoveDestinations.For(vm, pages) : PageMoveDestinations.Groups(_source, pages);
        // No group to go to: said, rather than an empty list to search.
        if (!notes && _all.Count == 0) NothingFound.Text = LocalizationService.GetString("MoveNoOtherGroups");
        Title = pages.Count == 1 && _source.TreeIndex().Find(pages[0]) is { } page
            ? string.Format(LocalizationService.GetString("PageMoveTitle"), page.Title)
            : string.Format(LocalizationService.GetString(notes ? "PageMoveTitleMany" : "ItemMoveTitleMany"), pages.Count);
        ShowPlaces(_all);
        _searchPause.Tick += (_, _) => { _searchPause.Stop(); ShowPlaces(PageMoveDestinations.Search(_all, SearchBox.Text)); };
        _animator = ((OverlayDialogShell)Content).BindAnimator(this);
        WindowThemeService.Register(this);
        // The search takes focus once the card has arrived: its focus ring is an adorner, above
        // the card's entrance, and would otherwise glow before the window itself appears.
        Loaded += (_, _) => { OverlayDialogBoundsHelper.Apply(this); UpdateLayout(); UiMotion.ConfigurePopupsForWindow(this); _animator.BeginOpen(() => SearchBox.Focus()); };
        Closed += (_, _) => _searchPause.Stop();
    }

    // Sized to its owner before it is first shown: shown at its own size first, it would flash
    // once, small and unanimated, before its entrance begins.
    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        OverlayDialogBoundsHelper.Apply(this);
    }

    /// <summary>The places listed, the first one reached (Enter takes it).</summary>
    private void ShowPlaces(IReadOnlyList<PageMoveDestination> places)
    {
        Places.ItemsSource = places;
        Places.SelectedIndex = places.Count > 0 ? 0 : -1;
        if (places.Count > 0) Places.ScrollIntoView(places[0]);
        NothingFound.Visibility = places.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        SearchHint.Visibility = SearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        _searchPause.Stop();
        if (SearchBox.Text.Trim().Length == 0) ShowPlaces(_all);
        else _searchPause.Start();
    }

    /// <summary>The arrows move through the places while typing; Enter moves the pages there.</summary>
    private void SearchBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        var count = Places.Items.Count;
        int? to = e.Key switch
        {
            Key.Down => Places.SelectedIndex + 1,
            Key.Up => Places.SelectedIndex - 1,
            Key.PageDown => Places.SelectedIndex + 8,
            Key.PageUp => Places.SelectedIndex - 8,
            _ => null
        };
        if (to is int index)
        {
            e.Handled = true;
            if (count == 0) return;
            Places.SelectedIndex = Math.Clamp(index, 0, count - 1);
            Places.ScrollIntoView(Places.SelectedItem);
            return;
        }
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            // What was typed last is searched now, not after the pause.
            if (_searchPause.IsEnabled) { _searchPause.Stop(); ShowPlaces(PageMoveDestinations.Search(_all, SearchBox.Text)); }
            if (Places.SelectedItem is PageMoveDestination place) MoveTo(place);
        }
    }

    private void Place_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: PageMoveDestination place }) MoveTo(place);
    }

    private void MoveTo(PageMoveDestination place)
    {
        if (_closing) return;
        var selection = _pages.Count > 1 ? _pages.ToHashSet() : null;
        string? failed = null;
        try { if (!_source.MovePage(_pages[0], place.Parent, place.Group, selection: selection)) failed = LocalizationService.GetString(_source.Nests ? "PageMoveFailed" : "ItemMoveFailed"); }
        catch (System.IO.IOException error) { failed = error.Message; }
        if (failed is not null) { ModernDialog.ShowError(this, LocalizationService.GetString("Error"), failed); return; }
        // Moved under a page, they are shown there: that page unfolds in the tree.
        if (place.Parent is Guid parent && _source.ExpandedNotePages.Add(parent)) _source.SavePagePreferences();
        _moved = true;
        Dismiss();
    }

    private void Dismiss()
    {
        if (_closing) return;
        _closing = true;
        _animator.BeginClose(Close);
    }

    private void CloseClick(object sender, RoutedEventArgs e) => Dismiss();

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key == Key.Escape) { e.Handled = true; Dismiss(); }
    }
}
