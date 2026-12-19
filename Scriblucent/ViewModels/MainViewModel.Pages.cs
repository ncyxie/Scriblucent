using System.Windows;
using Scriblucent.Models;
using Scriblucent.Services;
using Scriblucent.Localization;

namespace Scriblucent.ViewModels;

public partial class MainViewModel
{
    /// <summary>Raised when something the pages tree shows has changed: a page's place, title,
    /// group, pin or icon, the order pages sort in, the groups, or Favorites' order. A note's text
    /// saved alone raises nothing (unless the tree sorts by when pages were changed).</summary>
    public event EventHandler<PageTreeChangedEventArgs>? PageTreeChanged;
    /// <summary>Counts every change the tree is told of, so a reader can tell whether it is current.</summary>
    internal long PageTreeVersion { get; private set; }
    private NoteHierarchy? _pageIndex;
    private bool _pageTreeNeedsRepairSave;
    private bool _parentPathsQueued, _parentPathsAll;
    private readonly HashSet<Guid> _parentPathsChanged = [];
    /// <summary>The tree's signature in two parts: every page's own hash combined by exclusive-or
    /// (so one page saved alone is swapped in place), and the rest (count, sort, groups).</summary>
    private (int Pages, int Others)? _pageTreeSignature;
    private bool _pageTreeCheckHeld;

    /// <summary>What the tree shows of one page.</summary>
    private int PageTreeHash(NoteDocument page)
    {
        var hash = new HashCode();
        hash.Add(page.Id); hash.Add(page.ParentNoteId); hash.Add(page.GroupId); hash.Add(page.Title, StringComparer.Ordinal);
        hash.Add(page.IsPinned); hash.Add(page.Icon, StringComparer.Ordinal);
        switch (_selectedSortOptionKey)
        {
            case SortManual: case SortTitleAsc: case SortTitleDesc: break;
            case SortCreatedAtDesc: case SortCreatedAtAsc: hash.Add(page.CreatedAt); break;
            default: hash.Add(page.LastModified); break;
        }
        return hash.ToHashCode();
    }

    private (int Pages, int Others) PageTreeSignature()
    {
        var pages = 0;
        foreach (var card in Notes) pages ^= PageTreeHash(card.Document);
        var rest = new HashCode();
        rest.Add(Notes.Count); rest.Add(_selectedSortOptionKey); rest.Add(_manualOrderRevision);
        foreach (var group in _groupMetadata.Values) { rest.Add(group.GroupId); rest.Add(group.SortOrder); rest.Add(group.Name); rest.Add(group.BackgroundColor); }
        return (pages, rest.ToHashCode());
    }

    /// <summary>After a save or a dashboard change: tells the tree only if something it shows changed.</summary>
    private void NotifyPageTreeChanged() => CheckPageTree();

    private void CheckPageTree(bool force = false, IReadOnlyCollection<Guid>? pages = null)
    {
        if (_pageTreeCheckHeld && !force) return;
        var signature = PageTreeSignature();
        if (!force && signature == _pageTreeSignature) return;
        _pageTreeSignature = signature;
        RaisePageTreeChanged(pages);
    }

    private void RaisePageTreeChanged(IReadOnlyCollection<Guid>? pages)
    {
        // A page saved from its editor keeps its place (the editor never moves it): the index stands.
        if (pages is null) _pageIndex = null;
        PageTreeVersion++;
        PageTreeChanged?.Invoke(this, new PageTreeChangedEventArgs(PageTreeVersion, pages));
        // Cards show where they sit (their parents' titles): those under a changed page update.
        if (pages is null) _parentPathsAll = true; else _parentPathsChanged.UnionWith(pages);
        if (_parentPathsQueued) return; _parentPathsQueued = true;
        System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(() =>
        {
            _parentPathsQueued = false;
            var all = _parentPathsAll; var only = _parentPathsChanged.ToArray();
            _parentPathsAll = false; _parentPathsChanged.Clear();
            if (all) { foreach (var card in Notes) card.NotifyParentPathChanged(); return; }
            var index = PageHierarchy();
            foreach (var id in only.Where(index.Notes.ContainsKey).SelectMany(index.Branch).Select(n => n.Id).Distinct())
                FindNoteById(id)?.NotifyParentPathChanged();
        }, System.Windows.Threading.DispatcherPriority.Background);
    }

    /// <summary>A note saved from its editor: the tree hears of it only if what it shows of that one
    /// page changed (its title, or its place when pages sort by change), without looking at every
    /// other page.</summary>
    private void PageSavedFromEditor(NoteDocument before, NoteDocument after)
    {
        var old = PageTreeHash(before); var now = PageTreeHash(after);
        if (old == now) return;
        if (_pageTreeSignature is { } signature) _pageTreeSignature = (signature.Pages ^ old ^ now, signature.Others);
        RaisePageTreeChanged([after.Id]);
    }

    internal HashSet<Guid> ExpandedNotePages => _settings.ExpandedNotePages ??= new();
    internal HashSet<Guid> FoldedPageGroups => _settings.FoldedPageGroups ??= new();
    /// <summary>The pages panel's own preferences, saved apart from the library: what is unfolded,
    /// Favorites' order (only pages still pinned), whether Favorites is folded, the panel's width.</summary>
    internal void SavePagePreferences()
    {
        var pinned = Notes.Where(n => n.Document.IsPinned).Select(n => n.Document.Id).ToHashSet();
        _settings.FavoritePageOrder = FavoritePageOrder.Where(pinned.Contains).Distinct().ToList();
        var settings = AppSettingsService.Load();
        settings.ExpandedNotePages = new(_settings.ExpandedNotePages);
        settings.FavoritePageOrder = new(_settings.FavoritePageOrder);
        settings.FavoritesFolded = _settings.FavoritesFolded;
        settings.FoldedPageGroups = new(FoldedPageGroups);
        settings.PagesPanelWidth = _settings.PagesPanelWidth;
        AppSettingsService.Save(settings);
    }
    internal bool FavoritesFolded { get => _settings.FavoritesFolded; set => _settings.FavoritesFolded = value; }
    /// <summary>The pages panel's width, within what it may be dragged to.</summary>
    internal double PagesPanelWidth { get => Math.Clamp(_settings.PagesPanelWidth is > 0 and var w ? w : 272, 220, 420); set => _settings.PagesPanelWidth = Math.Clamp(value, 220, 420); }
    internal List<Guid> FavoritePageOrder => _settings.FavoritePageOrder ??= new();
    internal NoteHierarchy PageHierarchy(bool trash = false) => trash ? new(Notes.Select(n => n.Document).Concat(TrashedNotes.Select(n => n.Document)))
        : _pageIndex is { } cached && cached.Notes.Count == Notes.Count ? cached : _pageIndex = new(Notes.Select(n => n.Document));
    internal IEnumerable<NoteDocument> OrderedPages() => SortNotes(Notes).Select(n => n.Document);
    internal string PagePath(Guid id) => string.Join(" / ", PageHierarchy().AncestorTail(id).Select(n => n.Title));
    internal NoteCardViewModel CreateSubpage(Guid parent)
    {
        // Gone since it was asked for (trashed from another view): said, not a fault.
        var owner = Notes.FirstOrDefault(n => n.Document.Id == parent) ?? throw new System.IO.IOException(LocalizationService.GetString("PageGone"));
        ExpandedNotePages.Add(parent);
        return AddPage(parent, owner.Document.GroupId);
    }

    /// <summary>A new page at a group's top level (Ungrouped: null), as its header's + makes one.
    /// A group gone meanwhile leaves it ungrouped.</summary>
    internal NoteCardViewModel CreatePageInGroup(Guid? group)
        => AddPage(null, group is Guid id && NoteGroups.Any(g => g.GroupId == id) ? id : null);

    private NoteCardViewModel AddPage(Guid? parent, Guid? group)
    {
        var template = GetCachedNoteTemplate();
        var document = new NoteDocument { Title = LocalizationService.GetString("NewNoteTitle"), ParentNoteId = parent, GroupId = group,
            FontFamily = template.FontFamily, FontSize = template.FontSize, IndentSize = template.IndentSize, IsWordWrapEnabled = template.WordWrap };
        CommitPageBatch([document]); var page = Notes.First(n => n.Document.Id == document.Id);
        SaveNotes(); RebuildGroups(); NotifyPageTreeChanged();
        RecordPagesAdded([document.Id]);
        return page;
    }
    internal void AddNavigatorCopies(IReadOnlyList<NoteDocument> pages) => DuplicatePages(pages.Select(p => p.Id).ToList());
    internal bool TrashPageBranch(Guid id)
    {
        var ids = PageHierarchy().Branch(id).Select(n => n.Id).ToHashSet();
        return TrashPageBranches(ids);
    }
    /// <summary>Back from the trash, each with its subpages and the pages it was under.</summary>
    private bool RestorePages(IReadOnlyCollection<NoteCardViewModel> chosen)
    {
        var index = PageHierarchy(true); var restore = chosen.SelectMany(card => index.Branch(card.Document.Id).Concat(index.Ancestors(card.Document.Id))).Select(n => n.Id).ToHashSet();
        var cards = TrashedNotes.Where(n => restore.Contains(n.Document.Id)).ToList();
        var timestamps = cards.ToDictionary(n => n.Document.Id,n => n.Document.DeletedAt);
        var groups = cards.ToDictionary(n => n.Document.Id,n => n.Document.GroupId);
        _notesBatchAddInProgress = true;
        try
        {
            RemoveManyFromObservableCollection(TrashedNotes,cards);
            foreach (var note in cards)
            {
                note.Document.GroupId = index.Ancestors(note.Document.Id).FirstOrDefault() is { } ancestor ? ancestor.GroupId : note.Document.GroupId;
            }
            AddRestoredNotes(Notes, cards);
        }
        finally { _notesBatchAddInProgress = false; }
        if (!TrySaveNotes())
        {
            foreach (var note in cards) { Notes.Remove(note); note.Document.IsDeleted = true; note.Document.DeletedAt = timestamps[note.Document.Id]; note.Document.GroupId = groups[note.Document.Id]; TrashedNotes.Add(note); }
            return false;
        }
        ApplyNotesDeleteReaction(bulkNoteUpdate: cards.Count >= 128); NotifyTrashChanged(); NotifyPageTreeChanged(); return true;
    }
    internal void AddPageArchive(IReadOnlyList<NoteDocument> pages)
    {
        List<NoteDocument> copies;
        try { copies = NoteBranchCopy.Copy(pages, importing: true); }
        catch (System.IO.InvalidDataException error) { throw new System.IO.IOException(string.Format(LocalizationService.GetString("PageCopyFailed"), error.Message), error); }
        foreach (var page in copies) { EnsureDocumentTypography(page); MaterializeImportedNoteMedia(page); }
        EnsureManualOrder(DashboardMotionScope.Notes); _noteManualOrder.Set(_noteManualOrder.Ids.Concat(copies.Select(n => n.Id)));
        CommitPageBatch(copies); NotifyPageTreeChanged();
    }

    private void CommitPageBatch(IReadOnlyList<NoteDocument> pages)
    {
        var cards = pages.Select(CreateNoteCard).ToList();
        var oldOrder = _noteManualOrder.Ids.ToArray();
        _notesBatchAddInProgress = true;
        try
        {
            if (Notes is BulkObservableCollection<NoteCardViewModel> bulk) bulk.AddRange(cards);
            else foreach (var card in cards) Notes.Add(card);
            if (!TrySaveNotes())
            {
                RemoveManyFromObservableCollection(Notes,cards); _noteManualOrder.Set(oldOrder);
                throw new System.IO.IOException(LocalizationService.GetString("PageSaveFailed"));
            }
        }
        finally { _notesBatchAddInProgress = false; }
        RebuildGroups(); RefreshTagFiltersAfterNoteEdit(); RefreshRecentNotes(); NotifyNotesChanged(); RefreshActivityStats();
    }


    internal NoteDocument CapturePageDraft(NoteDocument note) => Application.Current?.MainWindow is MainWindow host && host.EditorWorkspace.Window?.Sessions.Any(s => s.Key == new EditorDocumentKey(EditorDocumentKind.Note,note.Id)) == true
        ? (NoteDocument)host.EditorWorkspace.CaptureExportSnapshot(new(EditorDocumentKind.Note,note.Id)).Document : note;
    private void AssignPageGroup(NoteDocument note, Guid? group)
    {
        if (note.GroupId == group) return;
        note.ParentNoteId = null;
        foreach (var descendant in PageHierarchy().Branch(note.Id)) descendant.GroupId = group;
        NotifyPageTreeChanged();
    }
    internal bool TrashPageBranches(IReadOnlySet<Guid> ids)
    {
        if (EditorRemovalGuard?.Invoke(ids.Select(id => new EditorDocumentKey(EditorDocumentKind.Note,id)).ToArray()) == false) return false;
        var cards = Notes.Where(n => ids.Contains(n.Document.Id)).ToList();
        CommitRemoveNotesBatch(cards);
        if (!TrySaveNotes())
        {
            foreach (var card in cards) { TrashedNotes.Remove(card); card.Document.IsDeleted = false; card.Document.DeletedAt = null; Notes.Add(card); }
            return false;
        }
        foreach (var card in cards) { _massSelectedNoteIds.Remove(card.Document.Id); _selectedNotes.Remove(card.Document.Id); card.IsSelectedInMassSelect = false; }
        ApplyNotesDeleteReaction(); NotifyTrashChanged(); NotifyPageTreeChanged(); return true;
    }

}
