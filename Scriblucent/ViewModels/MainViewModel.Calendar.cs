using Scriblucent.Library;
using Scriblucent.Services;

namespace Scriblucent.ViewModels;
public partial class MainViewModel
{
    private CalendarPlannerViewModel? _calendarPlanner;
    public CalendarPlannerViewModel CalendarPlanner => _calendarPlanner ??= new() { FirstDayOfWeekOverride = _settings?.CalendarFirstDayOfWeek };
    public string SelectedCalendarWeekStart
    {
        get => _settings.CalendarFirstDayOfWeek?.ToString() ?? "Default";
        set
        {
            DayOfWeek? day = Enum.TryParse<DayOfWeek>(value, out var parsed) && Enum.IsDefined(parsed) ? parsed : null;
            if (_settings.CalendarFirstDayOfWeek == day) return;
            _settings.CalendarFirstDayOfWeek = day;
            if (_calendarPlanner is not null) _calendarPlanner.FirstDayOfWeekOverride = day;
            OnPropertyChanged(nameof(SelectedCalendarWeekStart));
            SaveAppSettings();
        }
    }
    private ReminderBell? _bell;
    /// <summary>The reminders whose time has come.</summary>
    public ReminderBell Bell => _bell ??= new(() => AppSettingsService.Load().Bell, () => AppSettingsService.Save(AppSettingsService.Load()));
    /// <summary>Every document has been read, or could not be.</summary>
    private bool HasReadEverything => (_notesLoadComplete || _notesLoadFailed) && Libraries.All(library => library.IsReady || library.LoadFailed);
    private CalendarReminderActions? _calendarReminderActions;
    internal CalendarReminderActions CalendarReminderActions => _calendarReminderActions ??= new(
        CalendarPlanner, ResolveCalendarOwner, GetCalendarOwnerSchedules, SetCalendarOwnerSchedules, RefreshCalendarPlanner);
    private CalendarScheduledItemViewModel? ResolveCalendarOwner(EditorDocumentKind type, Guid id)
        => LibraryOf(type) is { } library ? library.Find(id) is { Document.IsDeleted: false } item ? CalendarOwner(item) : null
            : FindNoteById(id) is { Document.IsDeleted: false } note ? CalendarOwner(note) : null;
    private static CalendarScheduledItemViewModel CalendarOwner(NoteCardViewModel note)
        => new() { ItemType = EditorDocumentKind.Note, Note = note, Title = note.Title, ScheduledAt = DateTime.MinValue };
    private static CalendarScheduledItemViewModel CalendarOwner(ILibraryItem item)
        => new() { ItemType = item.Kind, Item = item, Title = item.Title, ScheduledAt = DateTime.MinValue };
    internal void RefreshCalendarPlanner() => RefreshCalendarScheduledNotes();
    public IReadOnlyList<CalendarScheduledItemViewModel> GetCalendarOwners() =>
        Notes.Where(owner => !owner.Document.IsDeleted).Select(CalendarOwner)
        .Concat(Libraries.SelectMany(library => library.Items).Where(owner => !owner.Document.IsDeleted).Select(CalendarOwner))
        .OrderBy(owner => owner.Title, StringComparer.CurrentCultureIgnoreCase).ToArray();
    public static IReadOnlyList<Scriblucent.Models.NoteScheduleEntry> GetCalendarOwnerSchedules(CalendarScheduledItemViewModel owner)
        => owner.Note is not null ? GetEffectiveSchedules(owner.Note.Document) : owner.Item?.Document.Schedules ?? [];
    public void SetCalendarOwnerSchedules(CalendarScheduledItemViewModel owner, IEnumerable<Scriblucent.Models.NoteScheduleEntry> entries)
    {
        if (owner.Note is not null) SetNoteSchedules(owner.Note, entries);
        else if (owner.Item is { } item) LibraryOf(item.Kind)!.SetSchedules(item, entries);
    }
}
