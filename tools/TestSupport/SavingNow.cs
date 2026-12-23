using Scriblucent.Library;
using Scriblucent.Models;
using Scriblucent.Services;
using Scriblucent.ViewModels;

/// <summary>The app saves on another thread and is told later; a test asks, waits, and has its answer.</summary>
internal static class SavingNow
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(20);

    private static bool Answer(Action<Action<bool>> ask, Func<TimeSpan, bool> finish)
    {
        bool? saved = null;
        ask(result => saved = result);
        finish(Limit);
        return saved == true;
    }

    internal static bool TrySaveNotes(this MainViewModel vm) => Answer(done => vm.SaveNotes(done), vm.FinishSaving);
    internal static bool TrySave(this IDocumentLibrary library) => Answer(library.Save, library.FinishSaving);
    internal static bool CommitFromEditor(this IDocumentLibrary library, ILibraryDocument document) => Answer(done => library.CommitFromEditor(document, done), library.FinishSaving);
    internal static bool CommitEditorNote(this MainViewModel vm, NoteCardViewModel note, NoteDocument snapshot) => Answer(done => vm.CommitEditorNote(note, snapshot, done), vm.FinishSaving);
}
