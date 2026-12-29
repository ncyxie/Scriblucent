using System.Collections;
using System.ComponentModel;
using System.Reflection;
using System.Text.Json;
using Scriblucent.Library;
using Scriblucent.Models;
using Scriblucent.Services;
using Scriblucent.ViewModels;

namespace Scriblucent.Tests.LibraryRecords;

/// <summary>
/// What a person can do to one of the libraries, by the names the app has for it. The
/// only part of these records that knows them: when the app's names change, the records do not.
/// </summary>
internal sealed class LibraryHand(MainViewModel vm, EditorDocumentKind kind)
{
    private const BindingFlags Any = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    private readonly IDocumentLibrary _library = vm.LibraryOf(kind);

    internal MainViewModel Vm => vm;
    internal EditorDocumentKind Kind => kind;
    internal DashboardMotionScope Scope => _library.Scope;
    internal string FileName => kind switch { EditorDocumentKind.Note => "notes.json", EditorDocumentKind.Flashcards => "flashcard-sets.json", EditorDocumentKind.Quiz => "quizzes.json", _ => "mind-maps.json" };
    internal Type DocumentType => kind switch { EditorDocumentKind.Note => typeof(NoteDocument), EditorDocumentKind.Flashcards => typeof(FlashcardSetDocument), EditorDocumentKind.Quiz => typeof(QuizDocument), _ => typeof(MindMapDocument) };

    private object Get(string name) => _library.GetType().GetProperty(name)!.GetValue(_library)!;
    private object? Call(string name, params object?[] arguments)
    {
        var method = _library.GetType().GetMethods(Any).First(m => m.Name == name && m.GetParameters().Length >= arguments.Length);
        var given = method.GetParameters().Select((p, i) => i < arguments.Length ? arguments[i] : p.DefaultValue).ToArray();
        try { return method.Invoke(_library, given); }
        catch (TargetInvocationException error) when (error.InnerException is not null)
        { System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error.InnerException).Throw(); throw; }
    }

    internal string CopySuffix => Scriblucent.Localization.LocalizationService.GetString("PageCopySuffix");

    // ---- What is there --------------------------------------------------------------------------

    internal IList Items => (IList)_library.Items;
    /// <summary>As they are sorted now: the list itself is in no order anyone sees.</summary>
    internal IReadOnlyList<ILibraryItem> InOrder => _library.InOrder;
    internal IList Trash => (IList)_library.Trash;
    internal IList Recent => (IList)Get("Recent");
    internal IList Groups => _library.Groups;
    internal ICollectionView Ungrouped => (ICollectionView)Get("View");
    internal IEnumerable<TagFilterItemViewModel> Tags => _library.TagFilters;
    internal IEnumerable<NoteSortOptionItemViewModel> Sorts => _library.SortOptions;

    internal static object Document(object item) => item.GetType().GetProperty("Document")!.GetValue(item)!;
    internal static T Of<T>(object item, string name) => (T)item.GetType().GetProperty(name)!.GetValue(item)!;
    internal static string Title(object item) => Of<string>(item, "Title");
    internal static Guid Id(object item) => Of<Guid>(Document(item), "Id");
    internal IEnumerable<object> InGroup(object group) => ((LibraryGroupViewModel)group).Items;
    internal object Item(string title) => Items.Cast<object>().Concat(Trash.Cast<object>()).First(i => Title(i) == title);
    internal object Group(string name) => Groups.Cast<object>().First(g => Of<string>(g, "Name") == name);

    /// <summary>What a screen shows and must be told of when it changes: the owner, and the name there.</summary>
    internal IEnumerable<(string Label, INotifyPropertyChanged Owner, string Name)> Shown()
    {
        foreach (var (label, name) in new[] { ("has items", "HasItems"), ("has groups", "HasGroups"), ("has ungrouped", "HasUngrouped"), ("has recent", "HasRecent"),
            ("count", "Count"), ("count text", "CountText"), ("empty screen", "ShowsEmpty"), ("content", "ShowsContent"), ("loading", "IsLoading"),
            ("has tags", "HasTagFilters"), ("filtered by tags", "HasActiveTagFilters"), ("search", "SearchQuery"), ("sort", "SortKey") })
            yield return (label, _library, name);
        foreach (var (label, name) in Sections) yield return ("setting " + label, _library, name);
        foreach (var name in new[] { "ActiveSearchQuery", "ActiveSortButtonText", "ActiveTagFilterButtonText", "ActiveHasTagFilters", "ActiveHasActiveTagFilters",
            "ActiveMassSelectedCount", "MassSelectSelectionText", "TrashItemCount", "IsActiveDashboardReady" })
            yield return (name, vm, name);
    }

    private static readonly (string Label, string Name)[] Sections =
    [
        ("groups", "IsGroupsVisible"), ("ungrouped", "IsUngroupedVisible"), ("ungrouped open", "IsUngroupedExpanded"), ("groups first", "GroupsFirst")
    ];

    // ---- What can be done -------------------------------------------------------------------------

    internal object Add(object document, bool persist = true) => Call("AddOrUpdate", document, persist)!;
    internal void Import(IEnumerable<object> documents)
    {
        var list = (IList)Activator.CreateInstance(typeof(List<>).MakeGenericType(DocumentType))!;
        foreach (var document in documents) list.Add(document);
        Call("AddImported", list);
    }
    internal bool Commit(object document)
    {
        // A note's editor opens only what is there.
        if (document is NoteDocument note && _library.Find(note.Id) is null) { vm.Notes.AddFromFile(note); return Save(); }
        return _library.CommitFromEditor((ILibraryDocument)document);
    }
    internal bool Save() => _library.TrySave();
    internal void Load() => _library.Load();
    internal void Show() { (kind switch { EditorDocumentKind.Note => vm.ShowNotesCommand, EditorDocumentKind.Flashcards => vm.ShowFlashcardsCommand, EditorDocumentKind.Quiz => vm.ShowQuizzesCommand, _ => vm.ShowMindMapsCommand }).Execute(null); Load(); }

    internal void Pin(object item) => _library.TogglePin((ILibraryItem)item);
    internal void Duplicate(object item) => Call("Duplicate", item);
    internal void Schedule(object item, params NoteScheduleEntry[] entries) => _library.SetSchedules((ILibraryItem)item, entries);
    internal void Delete(object item) => _library.RequestDelete((ILibraryItem)item);
    internal void DeleteAtOnce(object item) => Call("Delete", item);
    internal void Restore(object item) => _library.RestoreFromTrash([(ILibraryItem)item]);
    internal void Purge(object item) => _library.Purge([(ILibraryItem)item]);

    internal bool Move(object item, object group) => _library.MoveToGroup([(ILibraryItem)item], ((LibraryGroupViewModel)group).GroupId);
    internal void Ungroup(object item) => _library.MoveToGroup([(ILibraryItem)item], null);
    internal bool Rename(object group, string name) => _library.RenameGroup((LibraryGroupViewModel)group, name);
    internal bool Color(object group, string color) => _library.ColorGroup((LibraryGroupViewModel)group, color);
    internal void Disband(object group, bool delete) => _library.DisbandGroup((LibraryGroupViewModel)group, delete);

    internal void Sort(string key) => _library.SortKey = key;
    internal void Search(string text) => _library.SearchQuery = text;
    internal void Tag(string tag, bool on) => Call("SelectTag", tag, on);
    internal void Section(string label, bool on) => _library.GetType().GetProperty(Sections.First(s => s.Label == label).Name)!.SetValue(_library, on);

    internal bool Favorite(Guid id, Guid beside) => (bool)Call("SetFavorite", id, true, beside)!;

    // ---- What the side panel does -------------------------------------------------------------------

    internal bool PanelRename(Guid id, string title) => _library.RenameItem(id, title);
    internal bool PanelMove(Guid id, Guid? group, Guid? beside = null) => _library.MoveItems([id], group, beside, after: beside is not null);
    internal bool PanelFavorites(params Guid[] ids) => _library.SetFavorites(ids, true);
    internal bool PanelCopy(params Guid[] ids) => _library.DuplicateItems(ids);
    internal bool PanelDelete(params Guid[] ids) => _library.TrashItems(ids);

    internal void Choose(params object[] items)
    {
        vm.DashboardSelection.Begin(Id(items[0]));
        foreach (var item in items.Skip(1)) vm.DashboardSelection.Toggle(Id(item));
    }
    internal void Run(System.Windows.Input.ICommand command)
    {
        var chosen = vm.DashboardSelection;
        Assert.True(command.CanExecute(null), $"choosing {chosen.IsActive}, ready {chosen.CanSelect}, {chosen.Count} of {chosen.TotalCount} chosen, {Ungrouped.Cast<object>().Count()} outside groups");
        command.Execute(null);
    }
}
