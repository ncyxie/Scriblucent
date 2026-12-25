using Scriblucent.Icons;
using Scriblucent.Library;
using Scriblucent.Localization;
using Scriblucent.Services;

namespace Scriblucent.ViewModels;

public sealed class CalendarScheduledItemViewModel
{
    public required EditorDocumentKind ItemType { get; init; }
    public required DateTime ScheduledAt { get; init; }
    public string ScheduleNote { get; init; } = string.Empty;
    public required string Title { get; init; }
    public Scriblucent.Models.ReminderUrgency Urgency => SourceEntry?.Urgency ?? default;

    public Scriblucent.Models.NoteScheduleEntry? SourceEntry { get; init; }
    public bool IsDeleted => Note?.Document.IsDeleted ?? Item?.Document.IsDeleted ?? true;
    public Guid OwnerId => Note?.Document.Id ?? Item?.Document.Id ?? Guid.Empty;
    public string TypeText => Scriblucent.Localization.LocalizationService.GetString(ItemType.NameKey());
    public string OwnerDescription => TypeText + " \u00b7 " + LocalizationService.When(Note?.Document.LastModified ?? Item?.Document.LastModified ?? ScheduledAt);
    public bool HasDescription => !string.IsNullOrWhiteSpace(ScheduleNote);
    public string TimeText => ScheduledAt.ToString("HH:mm");

    public AppIconKind TypeIconKind => ItemType.Icon();

    /// <summary>Whose reminder it is: a note's, or that of a document in a library.</summary>
    public NoteCardViewModel? Note { get; init; }
    public ILibraryItem? Item { get; init; }
}
