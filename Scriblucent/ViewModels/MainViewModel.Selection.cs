using Scriblucent.Library;
using Scriblucent.Services;

namespace Scriblucent.ViewModels;

public partial class MainViewModel
{
    /// <summary>What the chosen items are, and their library (null for notes).</summary>
    private EditorDocumentKind _selectionKind;
    private IDocumentLibrary? SelectedLibrary => LibraryOf(_selectionKind);

    private DashboardSelectionScope? _dashboardSelectionScope;
    public ICollectionSelectionScope DashboardSelection => _dashboardSelectionScope ??= new DashboardSelectionScope(this);

    internal IReadOnlyList<EditorDocumentKey> SelectedDashboardExportKeys() => _dashboardSelectionScope?.ExportKeys() ?? [];

    internal IReadOnlyList<RenameTarget> SelectedDashboardRenameTargets() => _dashboardSelectionScope?.RenameTargets() ?? [];
    internal bool TryRenameDashboardSelection(IReadOnlyList<RenameChange> changes)
    {
        if (!IsMassSelectMode) return false;
        if (SelectedLibrary is { } library) return changes.All(change => library.IsSelected(change.Id)) && library.Rename(changes);
        if (changes.Any(change => !_massSelectedNoteIds.Contains(change.Id)) || !RenameNotes(changes)) return false;
        RecordPageRename(changes);
        return true;
    }
    /// <summary>One item of the dashboard in front, chosen or not.</summary>
    internal bool TryRenameDashboardItem(object item, RenameChange change)
        => item is ILibraryItem { Kind: var kind } ? LibraryOf(kind)!.Rename([change]) : RenameNotes([change]);

    private bool RenameNotes(IReadOnlyList<RenameChange> changes)
    {
        if (changes.Count == 0 || changes.Any(change => string.IsNullOrWhiteSpace(change.After))) return false;
        var names = changes.ToDictionary(change => change.Id, change => change.After.Trim());
        var notes = Notes.Where(note => names.ContainsKey(note.Document.Id)).Select(note => (Card: note, note.Document.Title, note.Document.LastModified)).ToList();
        if (notes.Count != names.Count) return false;
        var now = DateTime.Now;
        foreach (var (card, _, _) in notes) (card.Document.Title, card.Document.LastModified) = (names[card.Document.Id], now);
        void Show()
        {
            foreach (var (card, _, _) in notes) card.NotifyTitleChanged();
            RefreshAvailableTags(); ApplyFilters(); NotifyNotesChanged();
            RefreshRecentNotes(); RefreshCalendarScheduledNotes();
        }
        SaveNotesOr(() =>
        {
            foreach (var (card, title, modified) in notes)
                if (card.Document.Title == names[card.Document.Id]) (card.Document.Title, card.Document.LastModified) = (title, modified);
            Show();
            ((ILibraryHost)this).TitlesChanged(EditorDocumentKind.Note, [.. notes.Select(note => new RenameChange(note.Card.Document.Id, names[note.Card.Document.Id], note.Card.Document.Title))]);
        });
        Show();
        return true;
    }

    private sealed class DashboardSelectionScope(MainViewModel owner) : ICollectionSelectionScope
    {
        private Dictionary<Guid, object>? _items;
        private Guid? _anchor;
        private bool _refreshing;
        public bool IsActive => owner.IsMassSelectMode;
        public bool CanSelect => owner.IsActiveDashboardReady && !owner.IsActiveDashboardLoadFailed;
        public int Count => owner.ActiveMassSelectedCount;
        public int TotalCount => IsActive ? Items.Count : 0;
        public string StatusText { get; private set; } = string.Empty;
        internal void ReportReorderStatus()
        {
            StatusText = Scriblucent.Localization.LocalizationService.GetString("ReorderSelectionScope");
            Changed?.Invoke();
        }
        public event Action? Changed;
        private Dictionary<Guid, object> Items => _items ??= BuildItems();
        private Dictionary<Guid, object> BuildItems()
        {
            if (owner.ActiveLibrary is { } library) return library.Shown.DistinctBy(item => item.Document.Id).ToDictionary(item => item.Document.Id, object (item) => item);
            var grouped = owner.NoteGroups.SelectMany(group => group.Notes).Where(owner.ShowsOnDashboard);
            var ungrouped = owner.NotesView.Cast<NoteCardViewModel>();
            return (owner.IsGroupsFirst ? grouped.Concat(ungrouped) : ungrouped.Concat(grouped)).DistinctBy(note => note.Document.Id).ToDictionary(note => note.Document.Id, object (note) => note);
        }
        private static Guid Id(object item) => item is ILibraryItem card ? card.Document.Id : ((NoteCardViewModel)item).Document.Id;
        private static string Title(object item) => item is ILibraryItem card ? card.Document.Title : ((NoteCardViewModel)item).Document.Title;
        internal IReadOnlyList<EditorDocumentKey> ExportKeys()
        {
            _items = null; // Commands capture the current view even while a visual reaction is queued.
            return Items.Keys.Where(Contains).Select(id => new EditorDocumentKey(owner.ActiveKind, id)).ToArray();
        }
        internal IReadOnlyList<RenameTarget> RenameTargets()
        {
            _items = null;
            return Items.Where(pair => Contains(pair.Key)).Select(pair => new RenameTarget(pair.Key, Title(pair.Value))).ToArray();
        }
        public bool Contains(Guid id) => owner.SelectedLibrary?.IsSelected(id) ?? owner._massSelectedNoteIds.Contains(id);
        private void Set(object item, bool selected)
        {
            if (item is ILibraryItem card) owner.LibraryOf(card.Kind)!.Select(card, selected);
            else owner.SetNoteSelectedState((NoteCardViewModel)item, selected, false);
        }
        public bool OpensItems => true;
        public void Anchor(Guid id) { if (!IsActive) _anchor = id; }
        public void Begin(Guid? initial = null)
        {
            if (!CanSelect) return;
            if (!IsActive) { _items = null; _anchor = null; owner._selectionKind = owner.ActiveKind; owner.IsMassSelectMode = true; }
            if (initial.HasValue) _items = null;
            if (initial is Guid id && Items.TryGetValue(id, out var item)) { Set(item, true); _anchor = id; }
            owner.NotifyMassSelectionChanged();
        }
        public void Toggle(Guid id, bool range = false, bool additive = false)
        {
            StatusText = string.Empty;
            if (!CanSelect) return;
            if (!IsActive) { var from = _anchor; Begin(); _anchor = from; }
            if (!Items.TryGetValue(id, out var item))
            { _items = null; if (!Items.TryGetValue(id, out item)) return; }
            if (range && _anchor is Guid anchor && Items.ContainsKey(anchor))
            {
                var order = Items.Keys.ToArray(); int a = Array.IndexOf(order, anchor), b = Array.IndexOf(order, id);
                if (!additive) foreach (var pair in Items) if (Contains(pair.Key)) Set(pair.Value, false);
                for (int i = Math.Min(a, b); i <= Math.Max(a, b); i++) Set(Items[order[i]], true);
            }
            else { Set(item, !Contains(id)); _anchor = id; }
            owner.NotifyMassSelectionChanged();
        }
        public void SelectAll() { if (!CanSelect) return; if (!IsActive) Begin(); _items = null; foreach (var pair in Items) Set(pair.Value, true); owner.NotifyMassSelectionChanged(); }
        public void Clear() { foreach (var pair in Items) if (Contains(pair.Key)) Set(pair.Value, false); _anchor = null; owner.NotifyMassSelectionChanged(); }
        public void End() { _anchor = null; _items = null; owner.ExitMassSelect(); }
        internal void Notify() => Changed?.Invoke();
        internal void RefreshItems()
        {
            StatusText = string.Empty;
            _items = null;
            if (!IsActive || _refreshing) return;
            _refreshing = true;
            try
            {
                IEnumerable<object> selected = owner.SelectedLibrary is { } library ? library.Selected : owner.GetMassSelectedNotes();
                foreach (var item in selected.ToArray()) if (!Items.ContainsKey(Id(item))) Set(item, false);
                if (_anchor is Guid anchor && !Items.ContainsKey(anchor)) _anchor = null;
                owner.NotifyMassSelectionChanged();
            }
            finally { _refreshing = false; }
        }
    }
}
