using System.Collections.ObjectModel;
using System.ComponentModel;
using Scriblucent.Models;
using Scriblucent.Services;
using Scriblucent.ViewModels;

namespace Scriblucent.Library;

/// <summary>A library by what is the same for all four: what menus, the side panel, the selection
/// and the windows work with, without knowing whether it holds notes, flashcards, quizzes or mind maps.</summary>
internal interface IDocumentLibrary : INotifyPropertyChanged, ITreeSource
{
    EditorDocumentKind Kind { get; }
    DashboardMotionScope Scope { get; }

    // ---- What is in it --------------------------------------------------------------------------------

    IReadOnlyList<ILibraryItem> Items { get; }
    IReadOnlyList<ILibraryItem> Trash { get; }
    /// <summary>Every item in the order its dashboard is in, whatever the search and filters hide.</summary>
    IReadOnlyList<ILibraryItem> InOrder { get; }
    /// <summary>The items its dashboard shows, in order: in their groups and beside them.</summary>
    IEnumerable<ILibraryItem> Shown { get; }
    ILibraryItem? Find(Guid id);
    /// <summary>Those whose content (cards, questions, nodes, a text) holds each of the words.</summary>
    Task<IEnumerable<Guid>> Holding(string[] words);
    bool HasItems { get; }
    bool HasGroups { get; }
    bool HasUngrouped { get; }
    bool ShowsEmpty { get; }
    bool ShowsContent { get; }

    // ---- Loading and saving -----------------------------------------------------------------------------

    bool IsReady { get; }
    bool LoadFailed { get; }
    /// <summary>Failed, and not being tried again.</summary>
    bool ShowsLoadFailure { get; }
    void Load();
    void RetryLoad();
    void StopLoading();
    void Save(Action<bool>? done = null);
    bool IsSaving { get; }
    bool FinishSaving(TimeSpan limit);
    void ReadSections(AppSettings settings);
    void WriteSections(AppSettings settings);
    /// <summary>The same document from its editor, saved, or put back as it was.</summary>
    void CommitFromEditor(ILibraryDocument snapshot, Action<bool> done, DateTime? openedAt = null);
    /// <summary>What a document was before, the oldest first.</summary>
    IReadOnlyList<DocumentVersion> Versions(Guid id);
    /// <summary>What is in a version, in a line; null when it cannot be read.</summary>
    string? Describe(DocumentVersion version);
    void BringBack(Guid id, DocumentVersion version, Action<bool> done);

    // ---- How it is looked at ------------------------------------------------------------------------------

    string SortKey { get; set; }
    string SortName { get; }
    IReadOnlyCollection<NoteSortOptionItemViewModel> SortOptions { get; }
    IReadOnlyCollection<TagFilterItemViewModel> TagFilters { get; }
    bool HasTagFilters { get; }
    bool HasActiveTagFilters { get; }
    int ActiveTagFilterCount { get; }
    string SearchQuery { get; set; }
    bool GroupsFirst { get; set; }
    bool IsGroupsVisible { get; set; }
    bool IsUngroupedVisible { get; set; }
    bool IsUngroupedExpanded { get; set; }
    void ClearTagFilters();
    void RefreshSortOptions();
    void RefreshRecent();
    /// <summary>Its dashboard came to the front, or left it.</summary>
    void NotifyPresentationChanged();
    void NotifyItemsShownAnew();
    /// <summary>The panel reads it again if what it shows changed (a day passed, and more is due).</summary>
    void Check(bool force = false);

    // ---- What is chosen -------------------------------------------------------------------------------------

    IReadOnlyCollection<ILibraryItem> Selected { get; }
    bool IsSelected(Guid id);
    void Select(ILibraryItem item, bool selected);
    void ClearSelection();
    void CheckSelection();

    // ---- What can be done -------------------------------------------------------------------------------------

    /// <summary>A new, empty one, shown but not saved yet.</summary>
    ILibraryItem AddNew(Guid? group = null);
    /// <summary>Takes out what was added and could not be saved.</summary>
    void TakeOut(IReadOnlyCollection<Guid> ids);
    void RequestDelete(ILibraryItem item);
    void DeleteSelected();
    void DuplicateSelected();
    void GroupSelected();
    void UngroupSelected();
    int Tag(IReadOnlyCollection<Guid> ids, string typed);
    bool Rename(IReadOnlyList<RenameChange> titles);
    void TogglePin(ILibraryItem item);
    void SetSchedules(ILibraryItem item, IEnumerable<NoteScheduleEntry>? schedules);
    void RestoreFromTrash(IReadOnlyCollection<ILibraryItem> items);
    void Purge(IReadOnlyCollection<ILibraryItem> items);
    bool EmptyTrash();
    bool Reorder(IReadOnlyList<ILibraryItem> moving, ILibraryItem target, bool after);

    bool MoveItems(IReadOnlyCollection<Guid> ids, Guid? group, Guid? anchor = null, bool after = false);
    bool SetFavorites(IReadOnlyCollection<Guid> ids, bool favorite);
    bool DuplicateItems(IReadOnlyCollection<Guid> ids);
    bool TrashItems(IReadOnlyCollection<Guid> ids);
    bool RenameItem(Guid id, string title);

    // ---- Groups ------------------------------------------------------------------------------------------------

    ObservableCollection<LibraryGroupViewModel> Groups { get; }
    LibraryGroupViewModel? GroupOf(Guid id);
    string NameOfGroup(Guid id);
    bool RenameGroup(LibraryGroupViewModel group, string name);
    bool ColorGroup(LibraryGroupViewModel group, string color);
    void DisbandGroup(LibraryGroupViewModel group, bool deleteItems);
    /// <summary>Into a group, or out of theirs (null). False when all of them are there already.</summary>
    bool MoveToGroup(IReadOnlyList<ILibraryItem> items, Guid? group);
    bool CanGroupWith(IReadOnlyList<ILibraryItem> moving, ILibraryItem target);
    bool GroupWith(IReadOnlyList<ILibraryItem> moving, ILibraryItem target);
    bool ReorderGroups(LibraryGroupViewModel moving, LibraryGroupViewModel target, bool after);

    // ---- Undo ----------------------------------------------------------------------------------------------------

    bool Undo();
    bool Redo();
}
