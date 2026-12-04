using System.IO;
using System.Windows;
using Scriblucent.Localization;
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

/// <summary>
/// The pages tree's actions, each in one place for the tree, its menu and the dashboard alike.
/// Those taken in the tree (<c>Tree…</c>) can be undone there (Ctrl+Z) and redone (Ctrl+Shift+Z),
/// as in Notion: the last fifty, for this session.
/// </summary>
public partial class MainViewModel
{
    private sealed record PageStep(Func<bool> Undo, Func<bool> Redo);
    private const int PageStepLimit = 50;
    private readonly List<PageStep> _pageUndo = [], _pageRedo = [];
    private bool _replayingPageStep;

    internal bool CanUndoPageStep => _pageUndo.Count > 0;
    internal bool CanRedoPageStep => _pageRedo.Count > 0;

    private void RecordPageStep(Func<bool> undo, Func<bool> redo)
    {
        if (_replayingPageStep) return;
        _pageUndo.Add(new PageStep(undo, redo));
        if (_pageUndo.Count > PageStepLimit) _pageUndo.RemoveAt(0);
        _pageRedo.Clear();
    }

    /// <summary>Takes back the last action taken in the tree. False when there is none, or when it
    /// can no longer be taken back (its pages are gone): then it is dropped.</summary>
    internal bool UndoPageStep() => Replay(_pageUndo, _pageRedo, step => step.Undo());
    internal bool RedoPageStep() => Replay(_pageRedo, _pageUndo, step => step.Redo());

    private bool Replay(List<PageStep> from, List<PageStep> to, Func<PageStep, bool> run)
    {
        if (from.Count == 0) return false;
        var step = from[^1]; from.RemoveAt(from.Count - 1);
        bool done;
        _replayingPageStep = true;
        try { done = run(step); }
        finally { _replayingPageStep = false; }
        if (done) to.Add(step);
        return done;
    }

    // ---- Moving -------------------------------------------------------------------------------

    /// <summary>Moves a page (or the chosen pages it is one of) with their subpages: under
    /// <paramref name="parent"/>, or to a group's top level. With an anchor, beside it: the pages
    /// are then in manual order, the dashboard's too.</summary>
    internal bool MovePage(Guid id, Guid? parent, Guid? group = null, Guid? anchor = null, bool after = false, IReadOnlySet<Guid>? selection = null)
        => MovePageCore(id, parent, group, anchor, after, selection) is not null;

    /// <summary>The same, taken in the tree: it can be undone there.</summary>
    internal bool TreeMove(Guid id, Guid? parent, Guid? group = null, Guid? anchor = null, bool after = false, IReadOnlySet<Guid>? selection = null)
    {
        var chosen = selection?.ToHashSet();
        if (MovePageCore(id, parent, group, anchor, after, chosen) is not { } before) return false;
        RecordPageStep(() => RestorePagePlaces(before), () => MovePageCore(id, parent, group, anchor, after, chosen) is not null);
        return true;
    }

    /// <summary>Where moved pages stood, and the order and sort they were in.</summary>
    private sealed record PagePlaces(IReadOnlyList<(Guid Id, Guid? Parent, Guid? Group)> Pages, Guid[] Order, string Sort);

    private PagePlaces? MovePageCore(Guid id, Guid? parent, Guid? group, Guid? anchor, bool after, IReadOnlySet<Guid>? selection)
    {
        var index = PageHierarchy();
        var selected = selection is { Count: > 0 } && selection.Contains(id) ? selection : new HashSet<Guid> { id };
        var roots = selected.Where(n => index.Notes.ContainsKey(n) && !index.Ancestors(n).Any(p => selected.Contains(p.Id))).ToHashSet();
        if (roots.Count == 0 || roots.Any(n => !index.CanMove(n, parent))) return null;
        var branch = roots.SelectMany(index.Branch).DistinctBy(n => n.Id).ToList();
        var before = new PagePlaces(branch.Select(n => (n.Id, n.ParentNoteId, n.GroupId)).ToList(), _noteManualOrder.Ids.ToArray(), _selectedSortOptionKey);
        if (parent is Guid p) group = index.Notes[p].GroupId;
        foreach (var root in roots) index.Notes[root].ParentNoteId = parent;
        foreach (var page in branch) page.GroupId = group;
        if (anchor is Guid target) { EnsureManualOrder(DashboardMotionScope.Notes); _noteManualOrder.Move(roots, target, after); _selectedSortOptionKey = SortManual; }
        if (!TrySaveNotes())
        {
            PutPagePlaces(before);
            return null;
        }
        AfterPagePlacesChanged(branch.Select(n => n.Id));
        return before;
    }

    private void PutPagePlaces(PagePlaces places)
    {
        var index = PageHierarchy();
        foreach (var (id, parent, group) in places.Pages)
            if (index.Notes.TryGetValue(id, out var page)) { page.ParentNoteId = parent; page.GroupId = group; }
        _noteManualOrder.Set(places.Order); _selectedSortOptionKey = places.Sort;
    }

    private bool RestorePagePlaces(PagePlaces places)
    {
        var index = PageHierarchy();
        if (places.Pages.Any(p => !index.Notes.ContainsKey(p.Id))) return false;
        var now = new PagePlaces(places.Pages.Select(p => (p.Id, index.Notes[p.Id].ParentNoteId, index.Notes[p.Id].GroupId)).ToList(), _noteManualOrder.Ids.ToArray(), _selectedSortOptionKey);
        PutPagePlaces(places);
        if (!TrySaveNotes()) { PutPagePlaces(now); return false; }
        AfterPagePlacesChanged(places.Pages.Select(p => p.Id));
        return true;
    }

    private void AfterPagePlacesChanged(IEnumerable<Guid> pages)
    {
        var affected = pages.ToHashSet();
        foreach (var card in Notes.Where(n => affected.Contains(n.Document.Id))) card.NotifyGroupChanged();
        _manualOrderRevision++; RefreshManualOrder(DashboardMotionScope.Notes); SaveAppSettings(); NotifyPageTreeChanged();
    }

    // ---- Trash --------------------------------------------------------------------------------

    /// <summary>How many pages go to the trash with these (their subpages included).</summary>
    internal int PageBranchCount(IEnumerable<Guid> pages)
    {
        var index = PageHierarchy();
        return pages.Where(index.Notes.ContainsKey).SelectMany(index.Branch).Select(n => n.Id).Distinct().Count();
    }

    /// <summary>Asks before pages go to the trash, in the window they were chosen in.</summary>
    /// <param name="count">Every page that goes, subpages included.</param>
    /// <param name="chosen">The pages chosen (each with its subpages).</param>
    internal static bool ConfirmPageTrash(Window? owner, int count, int chosen = 1)
    {
        if (owner is null) return true;
        var message = (chosen, count) switch
        {
            (<= 1, <= 1) => LocalizationService.GetString("PageTrashConfirmOne"),
            (<= 1, _) => string.Format(LocalizationService.GetString("PageTrashConfirm"), count),
            _ when count <= chosen => string.Format(LocalizationService.GetString("PageTrashConfirmPages"), chosen),
            _ => string.Format(LocalizationService.GetString("PageTrashConfirmPagesWithSubpages"), chosen, count)
        };
        return ModernDialog.ConfirmDanger(owner, LocalizationService.GetString("Delete"), message, LocalizationService.GetString("Delete"));
    }

    private bool ConfirmPageTrash(int count) => ConfirmPageTrash(Application.Current?.MainWindow, count);

    /// <summary>Pages and their subpages to the trash, taken in the tree: undone, they come back.</summary>
    internal bool TreeTrash(IReadOnlyCollection<Guid> pages)
    {
        var index = PageHierarchy();
        var ids = pages.Where(index.Notes.ContainsKey).SelectMany(index.Branch).Select(n => n.Id).ToHashSet();
        if (ids.Count == 0) return false;
        var roots = ids.Where(id => index.Notes[id].ParentNoteId is not Guid parent || !ids.Contains(parent)).ToList();
        if (!TrashPageBranches(ids)) return false;
        RecordPageStep(() => roots.All(id => TrashedNotes.FirstOrDefault(n => n.Document.Id == id) is { } card && RestorePageBranch(card)),
            () => TrashPageBranches(PageHierarchy() is var now ? roots.Where(now.Notes.ContainsKey).SelectMany(now.Branch).Select(n => n.Id).ToHashSet() : []));
        return true;
    }

    // ---- Favorites ----------------------------------------------------------------------------

    /// <summary>Favorites as the tree shows them: the pinned pages, in the order people gave them,
    /// then the rest of the pinned pages in the dashboard's order.</summary>
    internal IReadOnlyList<NoteDocument> FavoritePages()
    {
        var places = new Dictionary<Guid, int>();
        foreach (var id in FavoritePageOrder) places.TryAdd(id, places.Count);
        var pinned = Notes.Select(n => n.Document).Where(n => n.IsPinned).ToList();
        pinned.Sort(PageSiblingOrder());
        return pinned.Select((page, i) => (page, i)).OrderBy(p => places.TryGetValue(p.page.Id, out var at) ? at : int.MaxValue).ThenBy(p => p.i).Select(p => p.page).ToList();
    }

    /// <summary>Adds a page to Favorites (before or after <paramref name="anchor"/>, or last) or
    /// takes it out. Favorites are the pinned pages: the dashboard keeps them first too.</summary>
    internal bool SetFavorite(Guid id, bool favorite, Guid? anchor = null, bool after = false)
    {
        if (FindNoteById(id) is not { } card) return false;
        if (card.Document.IsPinned != favorite) TogglePin(card);
        if (favorite)
        {
            var order = FavoritePages().Select(n => n.Id).Where(f => f != id).ToList();
            var at = anchor is Guid a && order.IndexOf(a) is var i and >= 0 ? i + (after ? 1 : 0) : order.Count;
            order.Insert(at, id);
            _settings.FavoritePageOrder = order;
        }
        SavePagePreferences();
        CheckPageTree(force: true);
        return true;
    }

    /// <summary>The same, taken in the tree: it can be undone there.</summary>
    internal bool TreeSetFavorite(Guid id, bool favorite, Guid? anchor = null, bool after = false)
    {
        if (FindNoteById(id) is not { } card) return false;
        var was = card.Document.IsPinned; var order = FavoritePageOrder.ToList();
        if (!SetFavorite(id, favorite, anchor, after)) return false;
        RecordPageStep(() =>
        {
            if (FindNoteById(id) is not { } now) return false;
            if (now.Document.IsPinned != was) TogglePin(now);
            _settings.FavoritePageOrder = order; SavePagePreferences(); CheckPageTree(force: true);
            return true;
        }, () => SetFavorite(id, favorite, anchor, after));
        return true;
    }

    // ---- Rename and icon ----------------------------------------------------------------------

    /// <summary>A page's new title, saved, on its card and on its open tab. Empty or unchanged
    /// titles are ignored (false).</summary>
    internal bool RenamePage(Guid id, string title)
    {
        title = title.Trim();
        if (FindNoteById(id) is not { } card || title.Length == 0 || title == card.Document.Title) return false;
        var previous = card.Document.Title; card.Document.Title = title;
        if (!TrySaveNotes())
        {
            card.Document.Title = previous;
            throw new IOException(LocalizationService.GetString("PageSaveFailed"));
        }
        card.NotifyTitleChanged();
        if (Application.Current?.MainWindow is MainWindow host)
            host.EditorWorkspace.ApplyRenamedTitles(EditorDocumentKind.Note, [new RenameChange(id, previous, title)]);
        NotifyPageTreeChanged();
        return true;
    }

    internal bool TreeRename(Guid id, string title)
    {
        var previous = FindNoteById(id)?.Document.Title;
        if (previous is null || !RenamePage(id, title)) return false;
        var now = title.Trim();
        RecordPageStep(() => RenamePage(id, previous), () => RenamePage(id, now));
        return true;
    }

    /// <summary>A page's own icon (an <see cref="Icons.AppIconKind"/> name), or null for the default.</summary>
    internal bool SetPageIcon(Guid id, string? icon)
    {
        if (FindNoteById(id) is not { } card || card.Document.Icon == icon) return false;
        var previous = card.Document.Icon; card.Document.Icon = icon;
        if (!TrySaveNotes())
        {
            card.Document.Icon = previous;
            throw new IOException(LocalizationService.GetString("PageSaveFailed"));
        }
        PageIconChanged?.Invoke(this, id);
        NotifyPageTreeChanged();
        return true;
    }

    /// <summary>A page's icon changed: its tab and breadcrumb show it.</summary>
    internal event EventHandler<Guid>? PageIconChanged;

    internal bool TreeSetIcon(Guid id, string? icon)
    {
        if (FindNoteById(id) is not { } card) return false;
        var previous = card.Document.Icon;
        if (!SetPageIcon(id, icon)) return false;
        RecordPageStep(() => SetPageIcon(id, previous), () => SetPageIcon(id, icon));
        return true;
    }

    // ---- Duplicate and export -----------------------------------------------------------------

    /// <summary>Copies pages with their subpages, as their open editors show them; the copies of the
    /// pages chosen are titled as copies. Returns the new pages in their originals' place.</summary>
    internal IReadOnlyList<Guid> DuplicatePages(IReadOnlyCollection<Guid> pages, Func<NoteDocument, NoteDocument>? capture = null)
    {
        var index = new NoteHierarchy(OrderedPages());
        var chosen = pages.Where(index.Notes.ContainsKey).ToHashSet();
        var roots = chosen.Where(id => !index.Ancestors(id).Any(a => chosen.Contains(a.Id))).ToHashSet();
        var branch = OrderedPages().Where(n => roots.Contains(n.Id)).SelectMany(n => index.Branch(n.Id)).DistinctBy(n => n.Id).ToList();
        if (branch.Count == 0) return [];
        List<NoteDocument> copies;
        try { copies = NoteBranchCopy.Copy(branch.Select(n => capture?.Invoke(n) ?? CapturePageDraft(n)).ToList()); }
        catch (InvalidDataException error) { throw new IOException(string.Format(LocalizationService.GetString("PageCopyFailed"), error.Message), error); }
        var created = new List<Guid>();
        for (var i = 0; i < copies.Count; i++)
            if (roots.Contains(branch[i].Id)) { copies[i].Title += LocalizationService.GetString("PageCopySuffix"); created.Add(copies[i].Id); }
        RememberDashboardCopies(DashboardMotionScope.Notes, branch.Select(n => n.Id), copies.Select(n => n.Id));
        CommitPageBatch(copies); NotifyPageTreeChanged();
        return created;
    }

    internal void DuplicatePageBranch(Guid id, Func<NoteDocument, NoteDocument>? capture = null) => DuplicatePages([id], capture);

    /// <summary>A page and its subpages as one archive, as their open editors show them.</summary>
    internal async Task ExportPageBranchAsync(Guid id, string path)
    {
        var pages = new NoteHierarchy(OrderedPages()).Branch(id).Select(CapturePageDraft).ToList();
        await NoteBranchArchive.ExportAsync(pages, path, NotesMediaDirectory, CancellationToken.None);
    }
}
