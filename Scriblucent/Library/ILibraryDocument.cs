using Scriblucent.Models;
using Scriblucent.Services;

namespace Scriblucent.Library;

/// <summary>What a note, a flashcard set, a quiz and a mind map have in common: everything about them but
/// their content. A library (<see cref="DocumentLibrary{TDocument,TItem}"/>) works on this alone.</summary>
public interface ILibraryDocument : ITreeItem
{
    new Guid Id { get; set; }
    new string Title { get; set; }
    List<string> Tags { get; set; }
    new Guid? GroupId { get; set; }
    new bool IsPinned { get; set; }
    List<NoteScheduleEntry> Schedules { get; set; }
    DateTime CreatedAt { get; set; }
    DateTime LastModified { get; set; }
    bool IsDeleted { get; set; }
    DateTime? DeletedAt { get; set; }
    bool? IsEditorTagsPanelOpen { get; set; }

    // Only pages stand under one another and have icons of their own.
    new Guid? ParentNoteId { get => null; set { } }
    new string? Icon { get => null; set { } }
    Guid? ITreeItem.ParentNoteId => ParentNoteId;

    // Only what is studied is made from a note, and by AI.
    string AiModelDisplayName { get => string.Empty; set { } }
    bool AiReviewNoticeDismissed { get => false; set { } }
    Guid? SourceNoteId { get => null; set { } }
    NoteSeen? NoteSeen { get => null; set { } }
}

/// <summary>A library's group as its file keeps it (the order of these is the file's).</summary>
public sealed class LibraryGroupData : IDashboardGroupMetadata
{
    public Guid GroupId { get; set; }
    public string Name { get; set; } = string.Empty;
    public int NameVersion { get; set; }
    public string BackgroundColor { get; set; } = "#F8FAFF";
    public int? SortOrder { get; set; }
}
