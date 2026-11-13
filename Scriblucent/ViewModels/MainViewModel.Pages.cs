using System.Windows;
using Scriblucent.Models;
using Scriblucent.Services;
using Scriblucent.Localization;

namespace Scriblucent.ViewModels;

public partial class MainViewModel
{
    public event EventHandler? PageTreeChanged;
    private NoteHierarchy? _pageIndex;
    private bool _pageTreeNeedsRepairSave;
    private bool _parentPathsQueued;
    private void NotifyPageTreeChanged()
    {
        _pageIndex = null; PageTreeChanged?.Invoke(this, EventArgs.Empty);
        if (_parentPathsQueued) return; _parentPathsQueued = true;
        System.Windows.Threading.Dispatcher.CurrentDispatcher.BeginInvoke(() =>
        {
            _parentPathsQueued = false;
            foreach (var card in Notes) card.NotifyParentPathChanged();
        }, System.Windows.Threading.DispatcherPriority.Background);
    }
    internal HashSet<Guid> ExpandedNotePages => _settings.ExpandedNotePages ??= new();
    internal void SavePagePreferences()
    {
        var settings = AppSettingsService.Load(); 
        settings.ExpandedNotePages = new(_settings.ExpandedNotePages); AppSettingsService.Save(settings);
    }
    internal NoteHierarchy PageHierarchy(bool trash = false) => trash ? new(Notes.Select(n => n.Document).Concat(TrashedNotes.Select(n => n.Document)))
        : _pageIndex is { } cached && cached.Notes.Count == Notes.Count ? cached : _pageIndex = new(Notes.Select(n => n.Document));
    internal IEnumerable<NoteDocument> OrderedPages() => SortNotes(Notes).Select(n => n.Document);
    internal string PagePath(Guid id) => string.Join(" / ", PageHierarchy().AncestorTail(id).Select(n => n.Title));
    internal NoteCardViewModel CreateSubpage(Guid parent)
    {
        var owner = Notes.First(n => n.Document.Id == parent);
        var template = GetCachedNoteTemplate();
        var document = new NoteDocument { Title = LocalizationService.GetString("NewNoteTitle"), ParentNoteId = parent, GroupId = owner.Document.GroupId,
            FontFamily = template.FontFamily, FontSize = template.FontSize, IndentSize = template.IndentSize, IsWordWrapEnabled = template.WordWrap };
        CommitPageBatch([document]); var page = Notes.First(n => n.Document.Id == document.Id);
        ExpandedNotePages.Add(parent); SaveNotes(); RebuildGroups(); NotifyPageTreeChanged(); return page;
    }
    internal bool MovePage(Guid id, Guid? parent, Guid? group = null, Guid? anchor = null, bool after = false, IReadOnlySet<Guid>? selection = null)
    {
        var index = PageHierarchy();
        var selected = selection is { Count: > 0 } && selection.Contains(id) ? selection : new HashSet<Guid> { id };
        var roots = selected.Where(n => index.Notes.ContainsKey(n) && !index.Ancestors(n).Any(p => selected.Contains(p.Id))).ToHashSet();
        if (roots.Count == 0 || roots.Any(n => !index.CanMove(n,parent))) return false;
        var branch = roots.SelectMany(index.Branch).DistinctBy(n => n.Id).ToList(); var previous = branch.Select(n => (n, n.ParentNoteId, n.GroupId)).ToList();
        var oldOrder = _noteManualOrder.Ids.ToArray(); var oldSort = _selectedSortOptionKey;
        if (parent is Guid p) group = index.Notes[p].GroupId;
        foreach (var root in roots) index.Notes[root].ParentNoteId = parent; foreach (var page in branch) page.GroupId = group;
        if (anchor is Guid target) { EnsureManualOrder(DashboardMotionScope.Notes); _noteManualOrder.Move(roots, target, after); _selectedSortOptionKey = SortManual; }
        if (!TrySaveNotes())
        {
            foreach (var (n, oldParent, oldGroup) in previous) { n.ParentNoteId = oldParent; n.GroupId = oldGroup; }
            _noteManualOrder.Set(oldOrder); _selectedSortOptionKey = oldSort; return false;
        }
        var affected = branch.Select(n => n.Id).ToHashSet();
        foreach (var card in Notes.Where(n => affected.Contains(n.Document.Id))) card.NotifyGroupChanged();
        _manualOrderRevision++; RefreshManualOrder(DashboardMotionScope.Notes); SaveAppSettings(); NotifyPageTreeChanged(); return true;
    }
    internal void DuplicatePageBranch(Guid id, Func<NoteDocument, NoteDocument>? capture = null)
    {
        var branch = new NoteHierarchy(OrderedPages()).Branch(id); if (branch.Count == 0) return;
        var copies = NoteBranchCopy.Copy(branch.Select(n => capture?.Invoke(n) ?? CapturePageDraft(n)).ToList());
        RememberDashboardCopies(DashboardMotionScope.Notes,branch.Select(n => n.Id),copies.Select(n => n.Id));
        copies[0].Title += " (Copy)";
        CommitPageBatch(copies); NotifyPageTreeChanged();
    }
    internal void AddNavigatorCopies(IReadOnlyList<NoteDocument> pages)
    { CommitPageBatch(NoteBranchCopy.Copy(pages.Select(CapturePageDraft).ToList())); }
    internal bool TrashPageBranch(Guid id)
    {
        var ids = PageHierarchy().Branch(id).Select(n => n.Id).ToHashSet();
        return TrashPageBranches(ids);
    }
    private bool RestorePageBranch(NoteCardViewModel card)
    {
        var index = PageHierarchy(true); var restore = index.Branch(card.Document.Id).Concat(index.Ancestors(card.Document.Id)).Select(n => n.Id).ToHashSet();
        var cards = TrashedNotes.Where(n => restore.Contains(n.Document.Id)).ToList();
        var timestamps = cards.ToDictionary(n => n.Document.Id,n => n.Document.DeletedAt);
        var groups = cards.ToDictionary(n => n.Document.Id,n => n.Document.GroupId);
        _notesBatchAddInProgress = true;
        try
        {
            RemoveManyFromObservableCollection(TrashedNotes,cards);
            foreach (var note in cards)
            {
                note.Document.IsDeleted = false; note.Document.DeletedAt = null;
                note.Document.GroupId = index.Ancestors(note.Document.Id).FirstOrDefault() is { } ancestor ? ancestor.GroupId : note.Document.GroupId;
            }
            if (Notes is BulkObservableCollection<NoteCardViewModel> bulk) bulk.AddRange(cards);
            else foreach (var note in cards) Notes.Add(note);
        }
        finally { _notesBatchAddInProgress = false; }
        if (!TrySaveNotes())
        {
            foreach (var note in cards) { Notes.Remove(note); note.Document.IsDeleted = true; note.Document.DeletedAt = timestamps[note.Document.Id]; note.Document.GroupId = groups[note.Document.Id]; TrashedNotes.Add(note); }
            return false;
        }
        ApplyNotesDeleteReaction(); NotifyTrashChanged(); NotifyPageTreeChanged(); return true;
    }
    internal void AddPageArchive(IReadOnlyList<NoteDocument> pages)
    {
        var copies = NoteBranchCopy.Copy(pages, importing: true);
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
                throw new System.IO.IOException("The pages could not be saved. Your library has not been changed.");
            }
        }
        finally { _notesBatchAddInProgress = false; }
        RebuildGroups(); RefreshTagFiltersAfterNoteEdit(); RefreshRecentNotes(); NotifyNotesChanged(); RefreshActivityStats();
    }


    private bool ConfirmPageTrash(int count) => Application.Current?.MainWindow is not Window window ||
        ModernDialog.ConfirmDanger(window,LocalizationService.GetString("Delete"),string.Format(LocalizationService.GetString("PageTrashConfirm"),count),LocalizationService.GetString("Delete"));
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
