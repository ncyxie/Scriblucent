using Scriblucent.Library;
using Scriblucent.Services;

namespace Scriblucent.ViewModels;

public partial class MainViewModel
{
    /// <summary>What the chosen items are, and their library.</summary>
    private EditorDocumentKind _selectionKind;
    private IDocumentLibrary SelectedLibrary => LibraryOf(_selectionKind);

    private DashboardSelectionScope? _dashboardSelectionScope;
    public ICollectionSelectionScope DashboardSelection => _dashboardSelectionScope ??= new DashboardSelectionScope(this);

    internal IReadOnlyList<EditorDocumentKey> SelectedDashboardExportKeys() => _dashboardSelectionScope?.ExportKeys() ?? [];

    private sealed class DashboardSelectionScope(MainViewModel owner) : ICollectionSelectionScope
    {
        private Dictionary<Guid, ILibraryItem>? _items;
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
        private Dictionary<Guid, ILibraryItem> Items => _items ??= owner.ActiveLibrary.Shown.DistinctBy(item => item.Document.Id).ToDictionary(item => item.Document.Id);
        internal IReadOnlyList<EditorDocumentKey> ExportKeys()
        {
            _items = null; // Commands capture the current view even while a visual reaction is queued.
            return Items.Keys.Where(Contains).Select(id => new EditorDocumentKey(owner.ActiveKind, id)).ToArray();
        }
        public bool Contains(Guid id) => owner.SelectedLibrary.IsSelected(id);
        private void Set(ILibraryItem item, bool selected) => owner.LibraryOf(item.Kind).Select(item, selected);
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
                foreach (var item in owner.SelectedLibrary.Selected.ToArray()) if (!Items.ContainsKey(item.Document.Id)) Set(item, false);
                if (_anchor is Guid anchor && !Items.ContainsKey(anchor)) _anchor = null;
                owner.NotifyMassSelectionChanged();
            }
            finally { _refreshing = false; }
        }
    }
}
