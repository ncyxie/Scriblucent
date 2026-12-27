using Scriblucent.Models;
using Scriblucent.Services;

namespace Scriblucent.Library;

/// <summary>What a flashcard set, a quiz and a mind map have in common: everything about them but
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
    string AiModelDisplayName { get; set; }
    bool AiReviewNoticeDismissed { get; set; }
    bool? IsEditorTagsPanelOpen { get; set; }
    Guid? SourceNoteId { get; set; }
    NoteSeen? NoteSeen { get; set; }

    /// <summary>In the side panel: never under a page.</summary>
    Guid? ITreeItem.ParentNoteId => null;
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
