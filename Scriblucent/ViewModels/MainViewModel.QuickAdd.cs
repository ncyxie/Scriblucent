using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using Scriblucent.Services;

namespace Scriblucent.ViewModels;

public partial class MainViewModel
{
    private ICommand? _quickAddDashboardItemCommand;
    private readonly Dictionary<EditorDocumentKind, HashSet<Guid>> _pendingQuickAdds = new();
    private readonly HashSet<EditorDocumentKind> _queuedQuickAddSaves = new();
    public event EventHandler? QuickAddFailed;
    public bool CanCreateDashboardItem => IsActiveDashboardReady && !IsActiveDashboardLoadFailed;

    public ICommand QuickAddDashboardItemCommand => _quickAddDashboardItemCommand ??= new RelayCommand(
        QuickAddDashboardItem, () => CanCreateDashboardItem);

    private void QuickAddDashboardItem()
    {
        // Guard Execute as well as CanExecute: automation and queued input can outlive a page.
        if (!QuickAddDashboardItemCommand.CanExecute(null)) return;
        if (ActiveLibrary is not { } library)
        {
            CreateNoteForEditor(quickAdd: true); // Existing coalesced, asynchronous notes writer.
            return;
        }
        var kind = library.Kind;
        TrackQuickAdd(kind, library.AddNew().Document.Id);
        // Batch input in the same dispatcher turn; keep the existing atomic store writers.
        if (!_queuedQuickAddSaves.Add(kind)) return;
        var dispatcher = Application.Current?.Dispatcher ?? Dispatcher.CurrentDispatcher;
        dispatcher.BeginInvoke(() =>
        {
            _queuedQuickAddSaves.Remove(kind);
            var ids = PendingQuickAddIds(kind);
            CompleteQuickAddSave(kind, ids, library.TrySave());
        }, DispatcherPriority.Background);
    }

    private void TrackQuickAdd(EditorDocumentKind kind, Guid id)
    {
        if (!_pendingQuickAdds.TryGetValue(kind, out var ids)) _pendingQuickAdds[kind] = ids = new();
        ids.Add(id);
    }

    private Guid[] PendingQuickAddIds(EditorDocumentKind kind)
        => _pendingQuickAdds.TryGetValue(kind, out var ids) ? ids.ToArray() : [];

    private void CompleteQuickAddSave(EditorDocumentKind kind, Guid[] ids, bool saved)
    {
        if (ids.Length == 0) return;
        if (_pendingQuickAdds.TryGetValue(kind, out var pending)) pending.ExceptWith(ids);
        if (saved) return;
        // Roll back only this failed batch. Existing library documents are never removed.
        var failed = ids.ToHashSet();
        if (LibraryOf(kind) is { } library) library.TakeOut(failed);
        else
        {
            foreach (var item in Notes.Where(n => failed.Contains(n.Document.Id)).ToArray()) Notes.Remove(item);
            RefreshAvailableTags(); ApplyFilters(); NotifyNotesChanged(); RefreshRecentNotes();
        }
        QuickAddFailed?.Invoke(this, EventArgs.Empty);
    }
}
