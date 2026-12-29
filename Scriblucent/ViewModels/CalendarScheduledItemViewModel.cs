using Scriblucent.Icons;
using Scriblucent.Library;
using Scriblucent.Localization;
using Scriblucent.Services;

namespace Scriblucent.ViewModels;

public sealed class CalendarScheduledItemViewModel
{
    /// <summary>Whose reminder it is.</summary>
    public required ILibraryItem Item { get; init; }
    public EditorDocumentKind ItemType => Item.Kind;
    public required DateTime ScheduledAt { get; init; }
    public string ScheduleNote { get; init; } = string.Empty;
    public required string Title { get; init; }
    public Scriblucent.Models.ReminderUrgency Urgency => SourceEntry?.Urgency ?? default;

    public Scriblucent.Models.NoteScheduleEntry? SourceEntry { get; init; }
    public bool IsDeleted => Item.Document.IsDeleted;
    public Guid OwnerId => Item.Document.Id;
    public string TypeText => Scriblucent.Localization.LocalizationService.GetString(ItemType.NameKey());
    public string OwnerDescription => TypeText + " \u00b7 " + LocalizationService.When(Item.Document.LastModified);
    public bool HasDescription => !string.IsNullOrWhiteSpace(ScheduleNote);
    public string TimeText => ScheduledAt.ToString("HH:mm");

    public AppIconKind TypeIconKind => ItemType.Icon();
}
