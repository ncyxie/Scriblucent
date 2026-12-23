using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using Scriblucent.Services;

namespace Scriblucent.ViewModels;

public partial class MainViewModel
{
    private ICommand? _quickAddDashboardItemCommand;
    public bool CanCreateDashboardItem => IsActiveDashboardReady && !IsActiveDashboardLoadFailed;

    public ICommand QuickAddDashboardItemCommand => _quickAddDashboardItemCommand ??= new RelayCommand(
        QuickAddDashboardItem, () => CanCreateDashboardItem);

    private void QuickAddDashboardItem()
    {
        // Guard Execute as well as CanExecute: automation and queued input can outlive a page.
        if (!QuickAddDashboardItemCommand.CanExecute(null)) return;
        if (ActiveLibrary is not { } library)
        {
            SaveQuickAdd(EditorDocumentKind.Note, CreateNoteForEditor().Document.Id);
            return;
        }
        SaveQuickAdd(library.Kind, library.AddNew().Document.Id);
    }

    private void SaveQuickAdd(EditorDocumentKind kind, Guid id)
    {
        Action<bool> done = saved => { if (!saved) TakeBackQuickAdd(kind, id); };
        if (LibraryOf(kind) is { } library) library.Save(done); else SaveNotes(done);
    }

    /// <summary>Only what was added goes again: what the library had before never does.</summary>
    private void TakeBackQuickAdd(EditorDocumentKind kind, Guid id)
    {
        if (LibraryOf(kind) is { } library) library.TakeOut([id]);
        else
        {
            if (Notes.FirstOrDefault(note => note.Document.Id == id) is { } note) Notes.Remove(note);
            RefreshAvailableTags(); ApplyFilters(); NotifyNotesChanged(); RefreshRecentNotes();
        }
        TellSaveFailed("QuickAddFailed");
    }
}
