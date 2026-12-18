using Scriblucent.Models;
using Scriblucent.Services;

namespace Scriblucent.ViewModels;

/// <summary>A group as the pages tree lists it: its pages' section, in the dashboard's order.</summary>
internal sealed record PageTreeGroup(Guid? Id, string Name, string? Color);

/// <summary>What the pages tree reads and does, apart from the app (its tests give their own).</summary>
internal interface IPageTreeSource
{
    event EventHandler<PageTreeChangedEventArgs>? PageTreeChanged;
    long PageTreeVersion { get; }
    /// <summary>Every page, indexed by place (trashed pages are not in it).</summary>
    NoteHierarchy PageHierarchy(bool trash = false);
    /// <summary>The order siblings are listed in: the dashboard's.</summary>
    Comparison<NoteDocument> PageSiblingOrder();
    /// <summary>The groups, in order, "Ungrouped" (null) last.</summary>
    IReadOnlyList<PageTreeGroup> PageGroups();
    /// <summary>Favorites, in order.</summary>
    IReadOnlyList<NoteDocument> FavoritePages();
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
        => [.. NoteGroups.Select(g => new PageTreeGroup(g.GroupId, g.Name, g.BackgroundColor)), new PageTreeGroup(null, Localization.LocalizationService.GetString("UngroupedItems"), null)];

    IReadOnlyList<PageTreeGroup> IPageTreeSource.PageGroups() => PageGroups();
    IReadOnlyList<NoteDocument> IPageTreeSource.FavoritePages() => FavoritePages();
    HashSet<Guid> IPageTreeSource.ExpandedNotePages => ExpandedNotePages;
    HashSet<Guid> IPageTreeSource.FoldedPageGroups => FoldedPageGroups;
    bool IPageTreeSource.FavoritesFolded { get => FavoritesFolded; set => FavoritesFolded = value; }
    /// <summary>From the tree, folding and unfolding saves once things are quiet: never while a
    /// person is moving through it.</summary>
    void IPageTreeSource.SavePagePreferences()
    {
        if (_pagePreferencesQueued) return;
        _pagePreferencesQueued = true;
        System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(() => { _pagePreferencesQueued = false; SavePagePreferences(); },
            System.Windows.Threading.DispatcherPriority.ApplicationIdle);
    }
    private bool _pagePreferencesQueued;
    long IPageTreeSource.PageTreeVersion => PageTreeVersion;
    bool IPageTreeSource.MovePage(Guid id, Guid? parent, Guid? group, Guid? anchor, bool after, IReadOnlySet<Guid>? selection) => MovePage(id, parent, group, anchor, after, selection);
    bool IPageTreeSource.SetFavorite(Guid id, bool favorite, Guid? anchor, bool after) => SetFavorite(id, favorite, anchor, after);
    void IPageTreeSource.AsOneStep(Action change) => AsOnePageStep(change);
}
