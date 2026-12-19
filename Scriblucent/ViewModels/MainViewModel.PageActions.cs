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
/// What can be done to pages, each in one place for the pages tree, its menu and the dashboard
/// alike. Whichever of them it was done in, either can undo it (Ctrl+Z) and redo it
/// (Ctrl+Shift+Z): the last fifty steps, for this session.
/// </summary>
public partial class MainViewModel
{
    private sealed record PageStep(Func<bool> Undo, Func<bool> Redo);
    private const int PageStepLimit = 50;
    private readonly List<PageStep> _pageUndo = [], _pageRedo = [];
    private bool _replayingPageStep;

    internal bool CanUndoPageStep => _pageUndo.Count > 0;
    internal bool CanRedoPageStep => _pageRedo.Count > 0;

    /// <summary>Inside a step being taken as one (<see cref="TakePageStep"/>): what it does is that
    /// step's, recorded with it, not steps of its own.</summary>
    private int _pageStepDepth;

    private void RecordPageStep(Func<bool> undo, Func<bool> redo)
    {
        if (_replayingPageStep || _pageStepDepth > 0) return;
        _pageStepAwaited = null;
        _pageUndo.Add(new PageStep(undo, redo));
        if (_pageUndo.Count > PageStepLimit) _pageUndo.RemoveAt(0);
        _pageRedo.Clear();
    }

    /// <summary>When a page change was asked for that the dashboard makes only once its cards have
    /// moved out of the way. Until it is made, undo waits: it would take back the one before.</summary>
    private long? _pageStepAwaited;
    private void AwaitPageStep(DashboardMotionScope scope)
    { if (scope == DashboardMotionScope.Notes) _pageStepAwaited = Environment.TickCount64; else History(KindOf(scope)).Awaited = Environment.TickCount64; }

    /// <summary>Takes back the last change to pages. False when there is none, or when it can no
    /// longer be taken back (its pages are gone): then it is dropped.</summary>
    internal bool UndoPageStep() => Replay(_pageUndo, _pageRedo, step => step.Undo());
    internal bool RedoPageStep() => Replay(_pageRedo, _pageUndo, step => step.Redo());

    private bool Replay(List<PageStep> from, List<PageStep> to, Func<PageStep, bool> run)
    {
        if (from.Count == 0 || _pageStepAwaited is long since && Environment.TickCount64 - since < 3000) return false;
        var step = from[^1]; from.RemoveAt(from.Count - 1);
        bool done;
        _replayingPageStep = true;
        try { done = run(step); }
        // Not saved (the library left as it was): the step stays, to be tried again.
        catch { from.Add(step); throw; }
        finally { _replayingPageStep = false; }
        if (done) to.Add(step);
        return done;
    }

    // ---- Moving -------------------------------------------------------------------------------

    /// <summary>Moves a page (or the chosen pages it is one of) with their subpages: under
    /// <paramref name="parent"/>, or to a group's top level. With an anchor, beside it: the pages
    /// are then in manual order, the dashboard's too.</summary>
    internal bool MovePage(Guid id, Guid? parent, Guid? group = null, Guid? anchor = null, bool after = false, IReadOnlySet<Guid>? selection = null)
    {
        var index = PageHierarchy();
        var selected = selection is { Count: > 0 } && selection.Contains(id) ? selection : new HashSet<Guid> { id };
        var roots = selected.Where(n => index.Notes.ContainsKey(n) && !index.Ancestors(n).Any(p => selected.Contains(p.Id))).ToHashSet();
        if (roots.Count == 0 || roots.Any(n => !index.CanMove(n, parent))) return false;
        var branch = roots.SelectMany(index.Branch).DistinctBy(n => n.Id).ToList();
        var before = CapturePages();
        if (parent is Guid p) group = index.Notes[p].GroupId;
        foreach (var root in roots) index.Notes[root].ParentNoteId = parent;
        foreach (var page in branch) page.GroupId = group;
        // A group is of two or more, wherever the move was made.
        NormalizeGroups();
        if (anchor is Guid target) { EnsureManualOrder(DashboardMotionScope.Notes); _noteManualOrder.Move(roots, target, after); _selectedSortOptionKey = SortManual; }
        var change = Difference(before, CapturePages());
        if (!TrySaveNotes())
        {
            ApplyPages(change.Before, change.After);
            return false;
        }
        AfterPagePlacesChanged(branch.Select(n => n.Id));
        RecordPageChange(change);
        return true;
    }

    // ---- What a change to pages changed ---------------------------------------------------------

    /// <summary>Where a page stands, and what a change of place or favourite touches with it.</summary>
    private readonly record struct PagePlace(Guid Id, Guid? Parent, Guid? Group, bool Pinned, DateTime Modified)
    {
        internal static PagePlace Of(NoteDocument page) => new(page.Id, page.ParentNoteId, page.GroupId, page.IsPinned, page.LastModified);
        /// <summary>A date alone is no change: saving a page's text moves it.</summary>
        internal bool Same(PagePlace other) => this with { Modified = other.Modified } == other;
    }

    /// <summary>Every page's place, and the order, sort, groups and favourites around them. The
    /// order and sort are null where a change left them alone.</summary>
    private sealed record PageLayout(IReadOnlyList<PagePlace> Pages, IReadOnlyList<Guid>? Order, string? Sort, IReadOnlyDictionary<Guid, NoteGroupData?> Groups, IReadOnlyList<Guid>? Favorites);
    private sealed record PageChange(PageLayout Before, PageLayout After);

    private PageLayout CapturePages() => new(Notes.Select(n => PagePlace.Of(n.Document)).ToArray(), _noteManualOrder.Ids, _selectedSortOptionKey,
        _groupMetadata.ToDictionary(g => g.Key, g => (NoteGroupData?)g.Value), FavoritePageOrder.ToArray());

    /// <summary>Only what differs, on each side: a group of two that lost a page is gone, its other
    /// page too. Pages no longer in the library (trashed) are kept on the side they were on.</summary>
    private static PageChange Difference(PageLayout before, PageLayout after)
    {
        var now = after.Pages.ToDictionary(p => p.Id);
        var was = before.Pages.Where(p => !now.TryGetValue(p.Id, out var at) || !at.Same(p)).ToArray();
        var became = was.Where(p => now.ContainsKey(p.Id)).Select(p => now[p.Id]).ToArray();
        var order = !before.Order!.SequenceEqual(after.Order!); var sort = before.Sort != after.Sort; var favorites = !before.Favorites!.SequenceEqual(after.Favorites!);
        var groups = before.Groups.Keys.Union(after.Groups.Keys).Where(id => before.Groups.ContainsKey(id) != after.Groups.ContainsKey(id)).ToArray();
        PageLayout Side(PageLayout side, PagePlace[] pages) => new(pages, order ? side.Order : null, sort ? side.Sort : null,
            groups.ToDictionary(id => id, id => side.Groups.GetValueOrDefault(id)), favorites ? side.Favorites : null);
        return new(Side(before, was), Side(after, became));
    }

    /// <summary>A change to pages, as one step that can be undone.</summary>
    private void TakePageStep(Action change)
    {
        if (_replayingPageStep || _pageStepDepth > 0) { change(); return; }
        var before = CapturePages();
        _pageStepDepth++;
        try { change(); }
        finally { _pageStepDepth--; }
        _pageStepAwaited = null;
        RecordPageChange(Difference(before, CapturePages()));
    }

    private void RecordPageChange(PageChange change)
    {
        if (change.Before is { Pages.Count: 0, Order: null, Sort: null, Favorites: null }) return;
        RecordPageStep(() => PutPages(change.Before, change.After), () => PutPages(change.After, change.Before));
    }

    private void ApplyPages(PageLayout to, PageLayout from)
    {
        var index = PageHierarchy(); var left = from.Pages.ToDictionary(p => p.Id, p => p.Modified);
        foreach (var place in to.Pages)
        {
            if (!index.Notes.TryGetValue(place.Id, out var page)) continue;
            page.ParentNoteId = place.Parent; page.GroupId = place.Group; page.IsPinned = place.Pinned;
            // Its date goes back with it, unless the page was edited since.
            if (left.TryGetValue(place.Id, out var modified) && page.LastModified == modified) page.LastModified = place.Modified;
        }
        if (to.Order is not null) _noteManualOrder.Set(to.Order);
        if (to.Sort is not null) _selectedSortOptionKey = to.Sort;
        foreach (var (id, data) in to.Groups) if (data is null) _groupMetadata.Remove(id); else _groupMetadata[id] = data;
        if (to.Favorites is not null) _settings.FavoritePageOrder = to.Favorites.ToList();
    }

    private bool PutPages(PageLayout to, PageLayout from)
    {
        var index = PageHierarchy();
        if (to.Pages.Any(p => !index.Notes.ContainsKey(p.Id))) return false;
        ApplyPages(to, from);
        if (!TrySaveNotes()) { ApplyPages(from, to); return false; }
        if (to.Favorites is not null || to.Pages.Any(p => p.Pinned)) SavePagePreferences();
        var affected = to.Pages.Select(p => p.Id).ToHashSet();
        foreach (var card in Notes.Where(n => affected.Contains(n.Document.Id))) card.NotifyPinChanged();
        AfterPagePlacesChanged(affected);
        RefreshRecentNotes(); NotifyNotesChanged();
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

    /// <summary>Pages and their subpages to the trash: undone, they come back where they were.</summary>
    internal bool TrashPages(IReadOnlyCollection<Guid> pages)
    {
        var index = PageHierarchy();
        var ids = pages.Where(index.Notes.ContainsKey).SelectMany(index.Branch).Select(n => n.Id).ToHashSet();
        if (ids.Count == 0) return false;
        var before = CapturePages();
        if (!TrashPageBranches(ids)) return false;
        RecordPageTrash(before, ids);
        return true;
    }

    /// <summary>These pages went to the trash, and with them perhaps the group of one left behind.</summary>
    private void RecordPageTrash(PageLayout before, IReadOnlySet<Guid> trashed)
    {
        var change = Difference(before, CapturePages());
        // Favorites forget a page while it is in the trash: its place among them comes back too.
        if (before.Pages.Any(p => p.Pinned && trashed.Contains(p.Id))) change = change with { Before = change.Before with { Favorites = before.Favorites } };
        RecordPageStep(() =>
        {
            var cards = TrashedNotes.Where(n => trashed.Contains(n.Document.Id)).ToList();
            var back = cards.Select(n => n.Document.Id).ToHashSet();
            // A page whose parent stayed behind is one of those chosen: all of them, or nothing.
            if (change.Before.Pages.Any(p => trashed.Contains(p.Id) && !back.Contains(p.Id) && (p.Parent is not Guid parent || !trashed.Contains(parent)))) return false;
            // Its group first, or the pages would make a new one without its name and colour.
            foreach (var (id, data) in change.Before.Groups) if (data is not null) _groupMetadata[id] = data;
            if (!RestorePages(cards)) { foreach (var (id, data) in change.Before.Groups) if (data is not null) _groupMetadata.Remove(id); return false; }
            var index = PageHierarchy();
            var places = change.Before with { Pages = change.Before.Pages.Where(p => index.Notes.ContainsKey(p.Id)).ToArray() };
            return (places.Favorites is null || places.Favorites.SequenceEqual(FavoritePageOrder)) && places.Pages.All(p => PagePlace.Of(index.Notes[p.Id]).Same(p)) && places.Groups.All(g => ReferenceEquals(_groupMetadata.GetValueOrDefault(g.Key), g.Value))
                || PutPages(places, change.After);
        }, () => TrashPageBranches(PageHierarchy() is var now ? trashed.Where(now.Notes.ContainsKey).SelectMany(now.Branch).Select(n => n.Id).ToHashSet() : []));
    }

    /// <summary>Pages taken back out of the trash, with their subpages and the pages they were
    /// under. Undone, they go back to it, as long to live there as they had.</summary>
    internal bool RestoreTrashedPages(IReadOnlyCollection<NoteCardViewModel> chosen)
    {
        var deleted = TrashedNotes.ToDictionary(n => n.Document.Id, n => n.Document.DeletedAt);
        if (!RestorePages(chosen)) return false;
        foreach (var still in TrashedNotes) deleted.Remove(still.Document.Id);
        if (deleted.Count == 0) return false;
        RecordPageStep(() =>
        {
            var now = PageHierarchy();
            var back = deleted.Keys.Where(now.Notes.ContainsKey).SelectMany(now.Branch).Select(n => n.Id).ToHashSet();
            if (back.Count == 0 || !TrashPageBranches(back)) return false;
            foreach (var card in TrashedNotes) if (back.Contains(card.Document.Id) && deleted.TryGetValue(card.Document.Id, out var at)) card.Document.DeletedAt = at;
            QueueSaveNotes(); NotifyTrashChanged();
            return true;
        }, () => TrashedNotes.Where(n => deleted.ContainsKey(n.Document.Id)).ToList() is { Count: > 0 } again && RestorePages(again));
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
        var was = card.Document.IsPinned; var previous = FavoritePageOrder.ToList();
        if (card.Document.IsPinned != favorite) TogglePin(card);
        if (favorite)
        {
            var order = FavoritePages().Select(n => n.Id).Where(f => f != id).ToList();
            var at = anchor is Guid a && order.IndexOf(a) is var i and >= 0 ? i + (after ? 1 : 0) : order.Count;
            order.Insert(at, id);
            _settings.FavoritePageOrder = order;
        }
        // Already so (a favourite dropped where it was, or one not in Favorites taken out): no step,
        // or undo would seem to do nothing.
        if (was == favorite && FavoritePageOrder.SequenceEqual(previous)) return true;
        SavePagePreferences();
        CheckPageTree(force: true);
        RecordPageStep(() =>
        {
            if (FindNoteById(id) is not { } now) return false;
            if (now.Document.IsPinned != was) TogglePin(now);
            _settings.FavoritePageOrder = previous; SavePagePreferences(); CheckPageTree(force: true);
            return true;
        }, () => SetFavorite(id, favorite, anchor, after));
        return true;
    }

    /// <summary>A card's star: the page in or out of Favorites.</summary>
    private void ToggleFavorite(NoteCardViewModel card) => SetFavorite(card.Document.Id, !card.Document.IsPinned);

    // ---- Rename and icon ----------------------------------------------------------------------

    /// <summary>A page's new title, saved, on its card and on its open tab. Empty or unchanged
    /// titles are ignored (false).</summary>
    internal bool RenamePage(Guid id, string title) => RenamePages([(id, title)]);

    internal bool RenamePages(IReadOnlyCollection<(Guid Id, string Title)> titles)
    {
        var asked = titles.Select(t => t.Id).ToHashSet();
        var cards = Notes.Where(n => asked.Contains(n.Document.Id)).ToDictionary(n => n.Document.Id);
        var changes = titles.Where(t => cards.ContainsKey(t.Id)).Select(t => new RenameChange(t.Id, cards[t.Id].Document.Title, t.Title.Trim()))
            .Where(c => c.After.Length > 0 && c.After != c.Before).ToArray();
        if (changes.Length == 0) return false;
        foreach (var change in changes) cards[change.Id].Document.Title = change.After;
        if (!TrySaveNotes())
        {
            foreach (var change in changes) cards[change.Id].Document.Title = change.Before;
            throw new IOException(LocalizationService.GetString("PageSaveFailed"));
        }
        foreach (var change in changes) cards[change.Id].NotifyTitleChanged();
        if (Application.Current?.MainWindow is MainWindow host) host.EditorWorkspace.ApplyRenamedTitles(EditorDocumentKind.Note, changes);
        // In order of title, a card goes to its new place.
        if (_selectedSortOptionKey.StartsWith("title", StringComparison.Ordinal)) RefreshManualOrder(DashboardMotionScope.Notes);
        RefreshRecentNotes(); NotifyPageTreeChanged();
        RecordPageRename(changes);
        return true;
    }

    private void RecordPageRename(IReadOnlyCollection<RenameChange> changes)
        => RecordPageStep(() => RenamePages(changes.Select(c => (c.Id, c.Before)).ToArray()), () => RenamePages(changes.Select(c => (c.Id, c.After)).ToArray()));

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
        card.NotifyIconChanged(); PageIconChanged?.Invoke(this, id);
        NotifyPageTreeChanged();
        RecordPageStep(() => SetPageIcon(id, previous), () => SetPageIcon(id, icon));
        return true;
    }

    /// <summary>A page's icon changed: its tab and breadcrumb show it.</summary>
    internal event EventHandler<Guid>? PageIconChanged;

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
        RecordPagesAdded(copies.Select(n => n.Id));
        return created;
    }

    /// <summary>New pages (made or copied) as one step. Undone, they go to the trash (with any
    /// subpages made under them since), where redo takes them back from; without it, undo would
    /// pass over them and take back the change before.</summary>
    private void RecordPagesAdded(IEnumerable<Guid> added)
    {
        var ids = added.ToHashSet();
        if (ids.Count == 0) return;
        RecordPageStep(
            () => PageHierarchy() is var now && ids.Where(now.Notes.ContainsKey).SelectMany(now.Branch).Select(n => n.Id).ToHashSet() is { Count: > 0 } live && TrashPageBranches(live),
            () => TrashedNotes.Where(n => ids.Contains(n.Document.Id)).ToList() is { Count: > 0 } back && RestorePages(back));
    }

    internal void DuplicatePageBranch(Guid id, Func<NoteDocument, NoteDocument>? capture = null) => DuplicatePages([id], capture);

    /// <summary>A page and its subpages as one archive, as their open editors show them.</summary>
    internal Task ExportPageBranchAsync(Guid id, string path) => ExportPagesAsync([id], path, CancellationToken.None);

    /// <summary>Chosen pages with their subpages, as the dashboard orders them: one archive that
    /// comes back with its pages under the same parents.</summary>
    internal async Task ExportPagesAsync(IReadOnlyCollection<Guid> ids, string path, CancellationToken token)
    {
        var index = new NoteHierarchy(OrderedPages()); var chosen = ids.ToHashSet();
        var pages = OrderedPages().Where(p => chosen.Contains(p.Id) && !index.Ancestors(p.Id).Any(a => chosen.Contains(a.Id)))
            .SelectMany(p => index.Branch(p.Id)).DistinctBy(p => p.Id).Select(CapturePageDraft).ToList();
        if (pages.Count == 0) return;
        await NoteBranchArchive.ExportAsync(pages, path, NotesMediaDirectory, token);
    }

    // ---- Chosen pages ---------------------------------------------------------------------------

    /// <summary>Chosen pages in or out of Favorites, as one step. New favorites go last, in the
    /// dashboard's order.</summary>
    internal bool SetFavorites(IReadOnlyCollection<Guid> ids, bool favorite)
    {
        var chosen = ids.ToHashSet();
        var pages = Notes.Where(n => chosen.Contains(n.Document.Id) && n.Document.IsPinned != favorite).ToList();
        if (pages.Count == 0) return false;
        var order = OrderedPages().Select(p => p.Id).Where(id => pages.Any(n => n.Document.Id == id)).ToList();
        TakePageStep(() =>
        {
            foreach (var page in pages) { page.Document.IsPinned = favorite; page.NotifyPinChanged(); }
            if (favorite) _settings.FavoritePageOrder = FavoritePageOrder.Concat(order).Distinct().ToList();
            ApplyNotePinSort(); SaveNotes(); SavePagePreferences(); CheckPageTree(force: true);
        });
        return true;
    }

    /// <summary>Tags added to chosen pages (comma-separated); how many pages gained one.</summary>
    internal int AddTagsToPages(IReadOnlyCollection<Guid> ids, string input)
    {
        var tags = (input ?? "").Split([',', ';', '|'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var changes = Notes.Where(n => ids.Contains(n.Document.Id))
            .Select(page => (page.Document.Id, Tags: tags.Where(tag => !page.Document.Tags.Any(existing => string.Equals(existing, tag, StringComparison.OrdinalIgnoreCase))).ToArray()))
            .Where(change => change.Tags.Length > 0).ToArray();
        if (!PutPageTags(changes, add: true)) return 0;
        RecordPageStep(() => PutPageTags(changes, add: false), () => PutPageTags(changes, add: true));
        return changes.Length;
    }

    /// <summary>Tags added to pages, or (undone) taken off them again.</summary>
    private bool PutPageTags(IReadOnlyList<(Guid Id, string[] Tags)> changes, bool add)
    {
        var any = false;
        foreach (var (id, tags) in changes)
        {
            if (FindNoteById(id) is not { } page) continue;
            var own = page.Document.Tags;
            if (add) own.AddRange(tags.Where(tag => !own.Any(existing => string.Equals(existing, tag, StringComparison.OrdinalIgnoreCase))));
            else own.RemoveAll(existing => tags.Contains(existing, StringComparer.OrdinalIgnoreCase));
            page.Document.LastModified = DateTime.Now; page.NotifyContentChanged(); any = true;
        }
        if (!any) return false;
        SaveNotes(); RefreshAvailableTags(); ApplyFilters(); NotifyNotesChanged(); NotifyPageTreeChanged();
        return true;
    }

    /// <summary>Several changes to pages, undone and redone together (several pages carried onto
    /// Favorites at once).</summary>
    internal void AsOnePageStep(Action change) => TakePageStep(change);
}
