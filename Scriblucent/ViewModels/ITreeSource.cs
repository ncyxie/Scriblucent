using Scriblucent.Models;
using Scriblucent.Services;

namespace Scriblucent.ViewModels;

/// <summary>What the pages tree changed, for readers that keep a picture of it.</summary>
public sealed class PageTreeChangedEventArgs(long version, IReadOnlyCollection<Guid>? pages) : EventArgs
{
    /// <summary>Counts every change; a reader that has seen this version is current.</summary>
    public long Version { get; } = version;
    /// <summary>The only pages that changed (a note saved from its editor), or null: anything may have.</summary>
    public IReadOnlyCollection<Guid>? Pages { get; } = pages;
}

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
