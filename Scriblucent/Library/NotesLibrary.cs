using System.IO;
using System.Windows.Threading;
using Scriblucent.Localization;
using Scriblucent.Models;
using Scriblucent.Services;
using Scriblucent.ViewModels;
using static Scriblucent.Library.SortKeys;

namespace Scriblucent.Library;

/// <summary>
/// The notes: a library as the others are, whose documents are pages. Here is only what that adds:
/// they stand under one another (this part), and their texts have files and an index of their own (Texts).
/// </summary>
public sealed partial class NotesLibrary : DocumentLibrary<NoteDocument, NoteCardViewModel>, IPageTreeSource
{
    private readonly NoteKind _notes;

    internal NotesLibrary(ILibraryHost host) : this(host, new NoteKind()) { }
    private NotesLibrary(ILibraryHost host, NoteKind kind) : base(host, kind)
    {
        _notes = kind;
        _items.CollectionChanged += (_, _) => _index = null;
    }

    /// <summary>A note as its open editor shows it now, or as it is saved.</summary>
    internal Func<NoteDocument, NoteDocument> AsOpen { get; set; } = note => note;
    internal void ForgetTemplate() => _notes.ForgetTemplate();

    // ---- Which page is under which ----------------------------------------------------------------------

    private NoteHierarchy? _index;
    internal NoteHierarchy PageHierarchy(bool trash = false) => trash ? new(_items.Concat(_trash).Select(card => card.Document))
        : _index ??= new(_items.Select(card => card.Document));
    NoteHierarchy IPageTreeSource.PageHierarchy(bool trash) => PageHierarchy(trash);

    internal IEnumerable<NoteDocument> OrderedPages() => Sorted(_items).Select(card => card.Document);
    internal string PagePath(Guid id) => string.Join(" / ", PageHierarchy().AncestorTail(id).Select(page => page.Title));
    /// <summary>Every note, those in the trash too.</summary>
    internal IReadOnlyList<NoteDocument> AllDocuments() => [.. _items.Concat(_trash).Select(card => card.Document)];

    /// <summary>A subpage lives inside its page and in the side panel, not beside it; a search or a tag
    /// finds pages at any depth.</summary>
    private protected override bool Shows(NoteCardViewModel item) => Matches(item) && (item.Document.ParentNoteId is null || HasFilters);

    /// <summary>A page in another group is under its page no longer; those under it go along.</summary>
    private protected override void PutInGroup(NoteCardViewModel item, Guid? group)
    {
        if (item.Document.GroupId == group) return;
        var branch = PageHierarchy().Branch(item.Document.Id);
        item.Document.ParentNoteId = null;
        foreach (var page in branch) page.GroupId = group;
        _index = null;
    }

    private protected override IReadOnlyList<NoteCardViewModel> Whole(IReadOnlyCollection<NoteCardViewModel> items, IReadOnlyCollection<NoteCardViewModel> among)
        => With(items, among, new NoteHierarchy(among.Select(card => card.Document)), (index, id) => index.Branch(id));

    /// <summary>With the pages they were under.</summary>
    private protected override IReadOnlyList<NoteCardViewModel> Returning(IReadOnlyCollection<NoteCardViewModel> items)
        => With(items, _trash, PageHierarchy(trash: true), (index, id) => index.Branch(id).Concat(index.Ancestors(id)));

    private static IReadOnlyList<NoteCardViewModel> With(IReadOnlyCollection<NoteCardViewModel> items, IReadOnlyCollection<NoteCardViewModel> among,
        NoteHierarchy index, Func<NoteHierarchy, Guid, IEnumerable<NoteDocument>> along)
    {
        if (items.Count == 0) return [];
        var ids = items.SelectMany(card => along(index, card.Document.Id)).Select(page => page.Id).ToHashSet();
        return [.. among.Where(card => ids.Contains(card.Document.Id))];
    }

    private protected override void TakeFromTrash(IReadOnlyList<NoteCardViewModel> items)
    {
        base.TakeFromTrash(items);
        // The page it is under may have moved to another group meanwhile.
        var index = PageHierarchy();
        foreach (var card in items)
            if (index.Ancestors(card.Document.Id).FirstOrDefault() is { } top) card.Document.GroupId = top.GroupId;
    }

    /// <summary>How many trashed pages go for good with these: themselves and the pages under them.</summary>
    internal int TrashedWith(IReadOnlyCollection<NoteCardViewModel> items) => Whole(items, _trash).Count;

    private protected override string WhatWent(IReadOnlyList<NoteCardViewModel> gone)
    {
        var ids = gone.Select(card => card.Document.Id).ToHashSet();
        var tops = gone.Where(card => card.Document.ParentNoteId is not Guid parent || !ids.Contains(parent)).ToList();
        if (tops.Count != 1) return base.WhatWent(gone);
        var under = gone.Count - 1;
        return under == 0 ? tops[0].Title : tops[0].Title + " · " + (under == 1 ? LocalizationService.GetString("TrashOneSubpage")
            : string.Format(LocalizationService.GetString("TrashSubpagesFormat"), under));
    }

    // ---- What is done to pages ------------------------------------------------------------------------------

    internal NoteCardViewModel CreateSubpage(Guid parent)
    {
        // Gone since it was asked for (trashed from another view): said, not a fault.
        var owner = Find(parent) ?? throw new IOException(LocalizationService.GetString("PageGone"));
        ((ITreeSource)this).ExpandedNotePages.Add(parent);
        return AddPage(parent, owner.Document.GroupId);
    }

    /// <summary>A new page at a group's top level (Ungrouped: null). A group gone meanwhile leaves it ungrouped.</summary>
    internal NoteCardViewModel CreatePageInGroup(Guid? group) => AddPage(null, group is Guid id && _groupData.ContainsKey(id) ? id : null);

    private NoteCardViewModel AddPage(Guid? parent, Guid? group)
    {
        var document = _kind.New();
        (document.ParentNoteId, document.GroupId) = (parent, group);
        return Take(() => AddOrUpdate(document));
    }

    /// <summary>Moves a page (or the chosen pages it is one of) with their subpages: under
    /// <paramref name="parent"/>, or to a group's top level. With an anchor, beside it: the pages
    /// are then in manual order, the dashboard's too.</summary>
    internal bool MovePage(Guid id, Guid? parent, Guid? group = null, Guid? anchor = null, bool after = false, IReadOnlySet<Guid>? selection = null)
    {
        var index = PageHierarchy();
        var selected = selection is { Count: > 0 } && selection.Contains(id) ? selection : new HashSet<Guid> { id };
        var roots = selected.Where(page => index.Notes.ContainsKey(page) && !index.Ancestors(page).Any(above => selected.Contains(above.Id))).ToHashSet();
        if (roots.Count == 0 || roots.Any(root => !index.CanMove(root, parent))) return false;
        if (parent is Guid under) group = index.Notes[under].GroupId;
        Change(() =>
        {
            // Favorites come first whatever the order: beside one, another page has no place to be given.
            var placed = anchor is Guid beside && index.Notes.TryGetValue(beside, out var target) && roots.All(root => index.Notes[root].IsPinned == target.IsPinned)
                && _order.Place([.. OrderedPages().Select(page => new OrderedItem(page.Id, page.ParentNoteId ?? page.GroupId, page.IsPinned))],
                    LiveAndTrashed, roots, beside, after, _sections.Sort == SortManual);
            foreach (var root in roots)
            {
                foreach (var page in index.Branch(root)) page.GroupId = group;
                index.Notes[root].ParentNoteId = parent;
            }
            _index = null;
            if (group is Guid into) EnsureGroup(into);
            DropSmallGroups();
            if (placed) _sections.Sort = SortManual;
        }, show: true);
        return true;
    }

    /// <summary>A page's own icon (an <see cref="Icons.AppIconKind"/> name), or null for the default.</summary>
    internal bool SetPageIcon(Guid id, string? icon) => Find(id) is { } card && Change(() => card.Document.Icon = icon, show: true);

    /// <summary>Pages with their subpages, as their open editors show them; the pages chosen are titled as copies.</summary>
    private protected override IReadOnlyList<(NoteDocument Original, NoteDocument Copy)> Copies(IReadOnlyList<NoteCardViewModel> items)
    {
        var (roots, branch) = Branches([.. items.Select(card => card.Document.Id)]);
        List<NoteDocument> copies;
        try { copies = NoteBranchCopy.Copy([.. branch.Select(AsOpen)]); }
        catch (InvalidDataException error) { throw new IOException(string.Format(LocalizationService.GetString("PageCopyFailed"), error.Message), error); }
        for (var i = 0; i < copies.Count; i++)
            if (roots.Contains(branch[i].Id)) copies[i].Title += LocalizationService.GetString("PageCopySuffix");
        return [.. branch.Zip(copies)];
    }

    /// <summary>The topmost of the pages chosen, and these with all under them, in the dashboard's order.</summary>
    private (HashSet<Guid> Roots, List<NoteDocument> Pages) Branches(HashSet<Guid> chosen)
    {
        var ordered = OrderedPages().ToList();
        var index = new NoteHierarchy(ordered);
        var roots = chosen.Where(id => index.Notes.ContainsKey(id) && !index.Ancestors(id).Any(above => chosen.Contains(above.Id))).ToHashSet();
        return (roots, [.. ordered.Where(page => roots.Contains(page.Id)).SelectMany(page => index.Branch(page.Id))]);
    }

    /// <summary>Chosen pages with their subpages, as their open editors show them: one archive that
    /// comes back with its pages under the same parents.</summary>
    internal async Task ExportPagesAsync(IReadOnlyCollection<Guid> ids, string path, CancellationToken token)
    {
        List<NoteDocument> pages = [.. Branches([.. ids]).Pages.Select(AsOpen)];
        if (pages.Count > 0) await NoteBranchArchive.ExportAsync(pages, path, MediaPath, token);
    }

    /// <summary>What a note's editor holds, saved; or, when it cannot be, the note as it was.</summary>
    public override void CommitFromEditor(NoteDocument snapshot, Action<bool> done, DateTime? openedAt = null)
    {
        // One in the trash since takes what its editor still held too.
        if (LoadFailed || (Find(snapshot.Id) ?? _trash.FirstOrDefault(item => item.Document.Id == snapshot.Id)) is not { } card) { done(false); return; }
        var note = card.Document;
        var before = EditorHosting.Clone(note);
        Put(snapshot);
        Save(saved =>
        {
            if (!saved) Put(before);
            card.NotifyTextChanged();
            if (!note.Tags.SequenceEqual(before.Tags)) RefreshTags();
            ShowEdited(card);
            _host.RefreshCalendarScheduledNotes();
            done(saved);
        });
        // Only this page changed: the panel looks at it alone.
        void Put(NoteDocument document)
        {
            KeepPlace(note, document);
            _kind.Put(note, document);
            Check(force: false, only: [note.Id]);
        }
    }

    /// <summary>The editor owns a note's content; where it stands, its icon and its schedule are the
    /// dashboard's, and stay as they are there.</summary>
    private static void KeepPlace(NoteDocument live, NoteDocument copy)
    {
        (copy.GroupId, copy.ParentNoteId, copy.IsPinned, copy.Icon) = (live.GroupId, live.ParentNoteId, live.IsPinned, live.Icon);
        (copy.Schedules, copy.ScheduledAt, copy.ScheduleNote, copy.ImportOrigin) = (live.Schedules, live.ScheduledAt, live.ScheduleNote, live.ImportOrigin);
    }

    // ---- As the side panel lists them ---------------------------------------------------------------------------

    bool ITreeSource.Nests => true;
    ITreeIndex ITreeSource.TreeIndex() => PageHierarchy();
    internal Comparison<NoteDocument> PageSiblingOrder() => ((ITreeSource)this).TreeOrder();
    Comparison<NoteDocument> IPageTreeSource.PageSiblingOrder() => PageSiblingOrder();
    internal IReadOnlyList<NoteDocument> FavoritePages() => Favorites();
    IReadOnlyList<NoteDocument> IPageTreeSource.FavoritePages() => Favorites();
    bool ITreeSource.MovePage(Guid id, Guid? parent, Guid? group, Guid? anchor, bool after, IReadOnlySet<Guid>? selection) => MovePage(id, parent, group, anchor, after, selection);

    /// <summary>Kept in the settings since before the other libraries had a list there.</summary>
    private protected override PagesPanelList List => field ??= new()
    {
        FoldedGroups = _host.Settings.FoldedPageGroups ??= [], FavoriteOrder = _host.Settings.FavoritePageOrder ??= [], FavoritesFolded = _host.Settings.FavoritesFolded
    };
    private HashSet<Guid> Expanded => _host.Settings.ExpandedNotePages ??= [];
    HashSet<Guid> ITreeSource.ExpandedNotePages => Expanded;

    private protected override void KeepPreferences(AppSettings settings)
    {
        settings.ExpandedNotePages = new(Expanded);
        settings.FoldedPageGroups = new(List.FoldedGroups);
        settings.FavoritePageOrder = new(List.FavoriteOrder);
        settings.FavoritesFolded = List.FavoritesFolded;
    }

    /// <summary>Always: its cards tell where they stand.</summary>
    private protected override bool IsFollowed => true;

    private bool _placesQueued, _allPlaces;
    private readonly HashSet<Guid> _changedPlaces = [];

    private protected override void TellTree(IReadOnlyCollection<Guid>? only)
    {
        // A page saved from its editor stays where it is: the index stands.
        if (only is null) _index = null;
        base.TellTree(only);
        // Cards show where they sit (their parents' titles): those under a changed page update.
        if (only is null) _allPlaces = true; else _changedPlaces.UnionWith(only);
        if (_placesQueued) return;
        _placesQueued = true;
        Dispatcher.CurrentDispatcher.BeginInvoke(() =>
        {
            _placesQueued = false;
            var index = PageHierarchy();
            var changed = _allPlaces ? null : _changedPlaces.SelectMany(index.Branch).Select(page => page.Id).ToHashSet();
            _allPlaces = false;
            _changedPlaces.Clear();
            foreach (var card in _items)
                if (changed is null || changed.Contains(card.Document.Id)) card.ShowPlace(PagePath(card.Document.Id), index.Children(card.Document.Id).Count);
        }, DispatcherPriority.Background);
    }
}
