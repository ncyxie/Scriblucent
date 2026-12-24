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

/// <summary>One search over the pages: where pages (with their subpages) or other documents are to
/// go, or which note is meant; or over every document there is, to open one.</summary>
public partial class PageSearchDialog : DialogWindow
{
    private IReadOnlyList<PageMoveDestination> _all;
    private readonly Func<PageSearchDialog, PageMoveDestination, bool> _take;
    // Typing settles before the list is filtered again (a long library's search is not free).
    private readonly DispatcherTimer _searchPause = new() { Interval = TimeSpan.FromMilliseconds(120) };
    private bool _taken;
    // Finds documents by what is in them too, after those found by name.
    private Func<string, Task<HashSet<Guid>>>? _inContents;
    private Task _finding = Task.CompletedTask;

    /// <summary>Asks where <paramref name="pages"/> go, and moves them there (undoable in the
    /// tree). Whether they moved.</summary>
    internal static bool Move(MainViewModel vm, IReadOnlyCollection<Guid> pages, Window? owner, EditorDocumentKind kind = EditorDocumentKind.Note)
    {
        if (pages.Count == 0) return false;
        var source = vm.TreeSource(kind);
        var notes = kind == EditorDocumentKind.Note;
        var title = pages.Count == 1 && source.TreeIndex().Find(pages.First()) is { } page
            ? string.Format(LocalizationService.GetString("PageMoveTitle"), page.Title)
            : string.Format(LocalizationService.GetString(notes ? "PageMoveTitleMany" : "ItemMoveTitleMany"), pages.Count);
        var places = notes ? PageMoveDestinations.For(vm, pages) : PageMoveDestinations.Groups(source, pages);
        return new PageSearchDialog(title, places, MoveThere) { Owner = owner is { IsVisible: true } ? owner : null }
            // No group to go to: said, rather than an empty list to search.
            .Ask(!notes && places.Count == 0 ? "MoveNoOtherGroups" : "PageMoveNoMatches");

        bool MoveThere(PageSearchDialog dialog, PageMoveDestination place)
        {
            if (!source.MovePage(pages.First(), place.Parent, place.Group, selection: pages.Count > 1 ? pages.ToHashSet() : null))
            {
                ModernDialog.ShowError(dialog, LocalizationService.GetString("Error"), LocalizationService.GetString(source.Nests ? "PageMoveFailed" : "ItemMoveFailed"));
                return false;
            }
            // Moved under a page, they are shown there: that page unfolds in the tree.
            if (place.Parent is Guid parent && source.ExpandedNotePages.Add(parent)) source.SavePagePreferences();
            return true;
        }
    }

    /// <summary>Asks for a note, <paramref name="except"/> left out; null when none was chosen.</summary>
    internal static Guid? ChooseNote(MainViewModel vm, Window? owner, Guid? except)
    {
        Guid? chosen = null;
        new PageSearchDialog(LocalizationService.GetString("LinkedNoteChooseTitle"), PageMoveDestinations.Notes(vm, except), (_, place) => { chosen = place.Parent; return true; })
            { Owner = owner is { IsVisible: true } ? owner : null }.Ask("LinkedNoteNoMatches");
        return chosen;
    }

    /// <summary>Asks for any document there is, and whether it is to open behind (Ctrl held); null when
    /// none was chosen.</summary>
    internal static object? ChooseDocument(MainViewModel vm, Window owner, out bool behind)
    {
        object? chosen = null; var ctrl = false;
        var dialog = new PageSearchDialog(LocalizationService.GetString("GoToTitle"), PageMoveDestinations.Documents(vm), (_, place) =>
        {
            ctrl = MainWindow.OpensBehind;
            chosen = place.Parent is not Guid id ? null : vm.LibraryOf(place.Kind) is { } library ? library.Find(id) : vm.FindNoteById(id);
            return chosen is not null;
        }) { Owner = owner, _inContents = vm.FindInContents };
        dialog.SearchHint.Text = LocalizationService.GetString("GoToHint");
        // Asked for right after the start, some may still be being read.
        foreach (var kind in Enum.GetValues<EditorDocumentKind>()) vm.EnsureEditorStoreLoaded(kind);
        void Arrived(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
        {
            if (e.PropertyName != nameof(MainViewModel.IsActiveDashboardReady)) return;
            dialog._all = PageMoveDestinations.Documents(vm);
            dialog._finding = dialog.Find();
        }
        vm.PropertyChanged += Arrived;
        try { dialog.Ask("GoToNoMatches"); }
        finally { vm.PropertyChanged -= Arrived; }
        behind = ctrl;
        return chosen;
    }

    private bool Ask(string nothingFound)
    {
        NothingFound.Text = LocalizationService.GetString(nothingFound);
        ShowDialog();
        return _taken;
    }

    private PageSearchDialog(string title, IReadOnlyList<PageMoveDestination> places, Func<PageSearchDialog, PageMoveDestination, bool> take)
    {
        InitializeComponent();
        (Title, _all, _take) = (title, places, take);
        ShowPlaces(_all);
        _searchPause.Tick += (_, _) => _finding = Find();
        Closed += (_, _) => _searchPause.Stop();
    }

    protected override void OnOpened() => SearchBox.Focus();

    private async Task Find()
    {
        _searchPause.Stop();
        var query = SearchBox.Text;
        var places = query.Trim().Length == 0 ? _all : PageMoveDestinations.Search(_all, query);
        ShowPlaces(places);
        if (_inContents is null || ReferenceEquals(places, _all)) return;
        // Not said before the contents were asked too.
        NothingFound.Visibility = Visibility.Collapsed;
        var holding = await _inContents(query);
        if (query != SearchBox.Text || IsLeaving) return;
        var named = places.ToHashSet();
        var reached = Math.Max(0, Places.SelectedIndex);
        var more = _all.Where(place => holding.Contains(place.Parent!.Value) && !named.Contains(place)).Select(place => place.FoundInside()).ToList();
        if (more.Count == 0 && places.Count > 0) return;
        ShowPlaces([.. places, .. more], reached);
    }

    /// <summary>The places listed, and the one reached (Enter takes it).</summary>
    private void ShowPlaces(IReadOnlyList<PageMoveDestination> places, int reached = 0)
    {
        Places.ItemsSource = places;
        Places.SelectedIndex = places.Count > 0 ? reached : -1;
        if (places.Count > 0) Places.ScrollIntoView(places[reached]);
        NothingFound.Visibility = places.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        SearchHint.Visibility = SearchBox.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        _searchPause.Stop();
        if (SearchBox.Text.Trim().Length == 0) ShowPlaces(_all);
        else _searchPause.Start();
    }

    /// <summary>The arrows move through the places while typing; Enter takes the one reached.</summary>
    private async void SearchBox_PreviewKeyDown(object sender, KeyEventArgs e)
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
            if (_searchPause.IsEnabled) _finding = Find();
            if (Places.SelectedItem is null) await _finding;
            if (Places.SelectedItem is PageMoveDestination place) Take(place);
        }
    }

    private void Place_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: PageMoveDestination place }) Take(place);
    }

    private void Take(PageMoveDestination place)
    {
        if (IsLeaving || !_take(this, place)) return;
        _taken = true;
        Leave(true);
    }
}
