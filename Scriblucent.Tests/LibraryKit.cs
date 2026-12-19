using System.Reflection;
using Scriblucent.Library;
using Scriblucent.Models;
using Scriblucent.Services;
using Scriblucent.ViewModels;

/// <summary>What the tests ask of any kind of document without naming it, and the states a library
/// is otherwise in only for a moment.</summary>
internal static class LibraryKit
{
    private const BindingFlags Flags = BindingFlags.Instance | BindingFlags.NonPublic;

    /// <summary>The kind's dashboard in front, without opening it.</summary>
    internal static void Front(this MainViewModel vm, EditorDocumentKind kind) => typeof(MainViewModel).GetField("_activeKind", Flags)!.SetValue(vm, kind);

    internal static void Ready(this MainViewModel vm, EditorDocumentKind kind, bool ready = true) => Put(vm, kind, "IsReady", "_isNotesDashboardReady", ready);
    internal static void LoadFailed(this MainViewModel vm, EditorDocumentKind kind, bool failed) => Put(vm, kind, "LoadFailed", "_notesLoadFailed", failed);
    private static void Put(MainViewModel vm, EditorDocumentKind kind, string property, string field, bool value)
    {
        if (vm.LibraryOf(kind) is { } library) library.GetType().GetProperty(property)!.SetValue(library, value);
        else typeof(MainViewModel).GetField(field, Flags)!.SetValue(vm, value);
    }

    /// <summary>The steps made so far forgotten.</summary>
    internal static void ForgetSteps(UndoHistory history)
    {
        foreach (var name in new[] { "_undo", "_redo" }) ((System.Collections.IList)typeof(UndoHistory).GetField(name, Flags)!.GetValue(history)!).Clear();
    }
    internal static void ForgetSteps(IDocumentLibrary library) => ForgetSteps((UndoHistory)library.GetType().GetField("_history", Flags)!.GetValue(library)!);

    internal static EditorDocumentKind Kind(this DashboardMotionScope scope) => DocumentKinds.OfDashboard(scope.ToString());

    /// <summary>A dashboard's documents, in the order it has them.</summary>
    internal static IEnumerable<object> Cards(this MainViewModel vm, EditorDocumentKind kind, bool trash = false) => vm.LibraryOf(kind) is { } library
        ? trash ? library.Trash : library.Items : trash ? vm.TrashedNotes : vm.Notes;

    internal static ILibraryItem Item(EditorDocumentKind kind, string title = "", Guid? group = null, bool pinned = false, DateTime? modified = null, List<NoteScheduleEntry>? schedules = null)
    {
        ILibraryItem item = kind switch
        {
            EditorDocumentKind.Flashcards => new FlashcardSetViewModel(new FlashcardSetDocument()),
            EditorDocumentKind.MindMap => new MindMapViewModel(new MindMapDocument()),
            _ => new QuizViewModel(new QuizDocument())
        };
        (item.Document.Title, item.Document.GroupId, item.Document.IsPinned) = (title, group, pinned);
        if (modified is { } at) item.Document.LastModified = at;
        if (schedules is not null) item.Document.Schedules = schedules;
        return item;
    }

    /// <summary>In the library as if it had been read from its file.</summary>
    internal static ILibraryItem Put(this MainViewModel vm, ILibraryItem item) { ((System.Collections.IList)vm.LibraryOf(item.Kind)!.Items).Add(item); return item; }
}
