using Scriblucent.Models;
using Scriblucent.Services;
using static Scriblucent.Library.SortKeys;

namespace Scriblucent.ViewModels;

/// <summary>A group as the pages tree lists it: its pages' section, in the dashboard's order.</summary>
internal sealed record PageTreeGroup(Guid? Id, string Name, string? Color);

internal enum TreeSourceState { Listed, Empty, Loading, Failed }

/// <summary>What the side panel's tree reads and does, for any kind of document, apart from the
/// app (its tests give their own).</summary>
internal interface ITreeSource
{
    event EventHandler<PageTreeChangedEventArgs>? PageTreeChanged;
    long PageTreeVersion { get; }
    /// <summary>Whether its documents can stand under one another (pages do).</summary>
    bool Nests => true;
    TreeSourceState State => TreeSourceState.Listed;
    /// <summary>Whether its documents have cards to review (flashcards do), and how many one has now.</summary>
    bool CountsDue => false;
    int DueOf(ITreeItem item) => 0;
    /// <summary>Every document, indexed by place (trashed ones are not in it).</summary>
    ITreeIndex TreeIndex();
    /// <summary>The order siblings are listed in: the dashboard's.</summary>
    Comparison<ITreeItem> TreeOrder();
    /// <summary>The groups, in order, "Ungrouped" (null) last.</summary>
    IReadOnlyList<PageTreeGroup> PageGroups();
    /// <summary>Favorites, in order.</summary>
    IReadOnlyList<ITreeItem> TreeFavorites();
    HashSet<Guid> ExpandedNotePages { get; }
    /// <summary>The groups folded in the tree (Guid.Empty: Ungrouped), remembered.</summary>
    HashSet<Guid> FoldedPageGroups { get; }
    bool FavoritesFolded { get; set; }
    void SavePagePreferences();
    bool MovePage(Guid id, Guid? parent, Guid? group = null, Guid? anchor = null, bool after = false, IReadOnlySet<Guid>? selection = null);
    bool SetFavorite(Guid id, bool favorite, Guid? anchor = null, bool after = false);
    /// <summary>Several changes undone and redone as one.</summary>
    void AsOneStep(Action change);
}

/// <summary>The pages, whose documents the tree and the Move dialog read as notes.</summary>
internal interface IPageTreeSource : ITreeSource
{
    NoteHierarchy PageHierarchy(bool trash = false);
    Comparison<NoteDocument> PageSiblingOrder();
    IReadOnlyList<NoteDocument> FavoritePages();
    ITreeIndex ITreeSource.TreeIndex() => PageHierarchy();
    Comparison<ITreeItem> ITreeSource.TreeOrder() { var order = PageSiblingOrder(); return (a, b) => order((NoteDocument)a, (NoteDocument)b); }
    IReadOnlyList<ITreeItem> ITreeSource.TreeFavorites() => FavoritePages();
}

public partial class MainViewModel : IPageTreeSource
{
    /// <summary>The dashboard's sort, for siblings: pinned first, then by the chosen order (ties by
    /// id, so the tree never reorders equal pages). The same keys as <see cref="SortNotesBy"/>.</summary>
    internal Comparison<NoteDocument> PageSiblingOrder()
    {
        var key = _selectedSortOptionKey;
        var manual = key == SortManual ? new Dictionary<Guid, int>(_noteManualOrder.Positions) : null;
        var culture = StringComparer.CurrentCultureIgnoreCase;
        return (a, b) =>
        {
            var c = b.IsPinned.CompareTo(a.IsPinned);
            if (c != 0) return c;
            c = key switch
            {
                SortManual => manual!.GetValueOrDefault(a.Id, -1).CompareTo(manual!.GetValueOrDefault(b.Id, -1)),
                SortLastModifiedAsc => Then(a.LastModified.CompareTo(b.LastModified), culture.Compare(a.Title, b.Title)),
                SortCreatedAtDesc => Then(b.CreatedAt.CompareTo(a.CreatedAt), b.LastModified.CompareTo(a.LastModified)),
                SortCreatedAtAsc => Then(a.CreatedAt.CompareTo(b.CreatedAt), b.LastModified.CompareTo(a.LastModified)),
                SortTitleAsc => Then(culture.Compare(a.Title, b.Title), b.LastModified.CompareTo(a.LastModified)),
                SortTitleDesc => Then(culture.Compare(b.Title, a.Title), b.LastModified.CompareTo(a.LastModified)),
                _ => Then(b.LastModified.CompareTo(a.LastModified), b.CreatedAt.CompareTo(a.CreatedAt)),
            };
            return c != 0 ? c : a.Id.CompareTo(b.Id);
        };
        static int Then(int first, int second) => first != 0 ? first : second;
    }

    Comparison<NoteDocument> IPageTreeSource.PageSiblingOrder() => PageSiblingOrder();
    NoteHierarchy IPageTreeSource.PageHierarchy(bool trash) => PageHierarchy(trash);

    internal IReadOnlyList<PageTreeGroup> PageGroups()
    {
        // Every group with pages in it: the dashboard's own list leaves out those its search or
        // filters hide, and their pages would go missing here.
        var used = Notes.Select(n => n.Document.GroupId).OfType<Guid>().ToHashSet();
        return [.. _groupMetadata.Values.Where(g => used.Contains(g.GroupId)).OrderBy(g => g.SortOrder ?? int.MaxValue).Select(g => new PageTreeGroup(g.GroupId, g.Name, g.BackgroundColor)),
            new PageTreeGroup(null, Localization.LocalizationService.GetString("UngroupedItems"), null)];
    }

    /// <summary>A group as its menu acts on it, also when the dashboard's search or filters hide it.</summary>
    internal NoteGroupViewModel? PageGroup(Guid id) => NoteGroups.FirstOrDefault(g => g.GroupId == id)
        ?? (_groupMetadata.TryGetValue(id, out var data) ? new NoteGroupViewModel(id, data.Name, data.BackgroundColor, Notes.Where(n => n.Document.GroupId == id)) : null);

    IReadOnlyList<PageTreeGroup> ITreeSource.PageGroups() => PageGroups();
    IReadOnlyList<NoteDocument> IPageTreeSource.FavoritePages() => FavoritePages();
    HashSet<Guid> ITreeSource.ExpandedNotePages => ExpandedNotePages;
    HashSet<Guid> ITreeSource.FoldedPageGroups => FoldedPageGroups;
    bool ITreeSource.FavoritesFolded { get => FavoritesFolded; set => FavoritesFolded = value; }
    /// <summary>From the tree, folding and unfolding saves once things are quiet: never while a
    /// person is moving through it.</summary>
    void ITreeSource.SavePagePreferences()
    {
        if (_pagePreferencesQueued) return;
        _pagePreferencesQueued = true;
        System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(() => { _pagePreferencesQueued = false; SavePagePreferences(); },
            System.Windows.Threading.DispatcherPriority.ApplicationIdle);
    }
    private bool _pagePreferencesQueued;
    long ITreeSource.PageTreeVersion => PageTreeVersion;
    bool ITreeSource.MovePage(Guid id, Guid? parent, Guid? group, Guid? anchor, bool after, IReadOnlySet<Guid>? selection) => MovePage(id, parent, group, anchor, after, selection);
    bool ITreeSource.SetFavorite(Guid id, bool favorite, Guid? anchor, bool after) => SetFavorite(id, favorite, anchor, after);
    void ITreeSource.AsOneStep(Action change) => AsOnePageStep(change);
}
