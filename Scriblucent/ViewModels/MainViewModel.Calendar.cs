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
    internal bool HasReadEverything => Libraries.All(library => library.IsReady || library.LoadFailed);
    /// <summary>One more was read, or could not be. After the last one the bell can tell what has come, and
    /// the trash whether it is empty.</summary>
    private void NoteRead()
    {
        if (!HasReadEverything) return;
        RefreshCalendarScheduledNotes();
        OnPropertyChanged(nameof(TrashedItems));
    }
    private CalendarReminderActions? _calendarReminderActions;
    internal CalendarReminderActions CalendarReminderActions => _calendarReminderActions ??= new(
        CalendarPlanner, ResolveCalendarOwner, GetCalendarOwnerSchedules, SetCalendarOwnerSchedules, RefreshCalendarPlanner);
    private CalendarScheduledItemViewModel? ResolveCalendarOwner(EditorDocumentKind type, Guid id)
        => LibraryOf(type).Find(id) is { Document.IsDeleted: false } item ? CalendarOwner(item) : null;
    private static CalendarScheduledItemViewModel CalendarOwner(ILibraryItem item) => new() { Item = item, Title = item.Title, ScheduledAt = DateTime.MinValue };
    internal void RefreshCalendarPlanner() => RefreshCalendarScheduledNotes();
    public IReadOnlyList<CalendarScheduledItemViewModel> GetCalendarOwners() =>
        Libraries.SelectMany(library => library.Items).Select(CalendarOwner).OrderBy(owner => owner.Title, StringComparer.CurrentCultureIgnoreCase).ToArray();
    public static IReadOnlyList<Scriblucent.Models.NoteScheduleEntry> GetCalendarOwnerSchedules(CalendarScheduledItemViewModel owner) => owner.Item.Document.Schedules ?? [];
    public void SetCalendarOwnerSchedules(CalendarScheduledItemViewModel owner, IEnumerable<Scriblucent.Models.NoteScheduleEntry> entries)
        => LibraryOf(owner.ItemType).SetSchedules(owner.Item, entries);
}
