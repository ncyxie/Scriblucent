using Scriblucent.Services;
using System.ComponentModel;
using System.Globalization;
using Scriblucent.Localization;

namespace Scriblucent.ViewModels;

internal enum CalendarPlannerFeedback { None, Moved, Removed, Restored, Stale, UndoConflict }

/// <summary>A reminder in a list, and when it is as that list tells it: a day's by the hour, the others by the day.</summary>
public sealed record CalendarAgendaRow(CalendarScheduledItemViewModel Item, string When)
{
    public string Details => string.Join(Environment.NewLine, new[] { Item.Title, Item.ScheduleNote.Trim(), Item.ScheduledAt.ToString("dddd, dd MMM yyyy, HH:mm", CultureInfo.CurrentCulture) }.Where(line => line.Length > 0));
}

/// <summary>Session-only planner state. Navigation projects metadata; it never decodes document content.</summary>
public sealed class CalendarPlannerViewModel : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    private DayOfWeek? _firstDayOfWeekOverride;
    public DayOfWeek? FirstDayOfWeekOverride
    {
        get => _firstDayOfWeekOverride;
        set
        {
            var normalized = value is { } day && Enum.IsDefined(day) ? value : null;
            if (_firstDayOfWeekOverride == normalized) return;
            _firstDayOfWeekOverride = normalized;
            Changed(nameof(FirstDayOfWeek));
        }
    }
    public DayOfWeek FirstDayOfWeek => Models.AppSettings.ResolveCalendarFirstDayOfWeek(_firstDayOfWeekOverride);
    private IReadOnlyList<CalendarScheduledItemViewModel> _index = [];
    private Dictionary<DateTime, CalendarScheduledItemViewModel[]> _days = new();
    private CalendarScheduledItemViewModel[] _upcoming = [], _past = [];
    private const int LaterAtFirst = 6, LaterStep = 20;
    private int _laterShown = LaterAtFirst;
    private bool _showsPast, _isMonthOpen;
    private DateTime _indexedToday = DateTime.Today;
    private DateTime _selected = DateTime.Today, _displayed = DateTime.Today;
    private CalendarPlannerFeedback _feedback;
    private DateTime _feedbackDate;
    private int _filter;
    public int IndexRevision { get; private set; }
    public DateTime SelectedDate { get => _selected; set { if (_selected == value.Date) return; _selected = value.Date; Project(); Changed(nameof(SelectedDate)); } }
    public DateTime DisplayedDate { get => _displayed; set { if (_displayed == value.Date) return; _displayed = value.Date; Changed(nameof(DisplayedDate)); } }
    /// <summary>What was planned instead of what is coming.</summary>
    public bool ShowsPast { get => _showsPast; set { if (_showsPast == value) return; _showsPast = value; _laterShown = LaterAtFirst; Project(_indexedToday != DateTime.Today); Changed(nameof(ShowsPast)); } }
    /// <summary>In a narrow window the calendar is one week, or this: the whole month.</summary>
    public bool IsMonthOpen { get => _isMonthOpen; set { if (_isMonthOpen == value) return; _isMonthOpen = value; if (!value) DisplayedDate = SelectedDate; Changed(nameof(IsMonthOpen)); } }
    /// <summary>The only kind shown; null when all are.</summary>
    internal EditorDocumentKind? FilterKind => FilterIndex == 0 ? null : Scriblucent.Library.DocumentKinds.All[FilterIndex - 1];
    public int FilterIndex { get => _filter; set { var normalized = Math.Clamp(value, 0, 4); if (_filter == normalized) return; _filter = normalized; Project(true); Changed(nameof(FilterIndex)); } }
    internal static string[] FilterLabels => [L("CalendarAllTypes"), L("NotesDashboard"), L("FlashcardsDashboard"), L("MindMapsDashboard"), L("QuizzesDashboard")];
    public IReadOnlyList<CalendarAgendaRow> DayRows { get; private set; } = [];
    public IReadOnlyList<CalendarAgendaRow> LaterRows { get; private set; } = [];
    public IReadOnlyList<CalendarScheduledItemViewModel> DayItems { get; private set; } = [];
    public IReadOnlyDictionary<DateTime, int> DateCounts { get; private set; } = new Dictionary<DateTime, int>();
    public bool HasDayRows => DayRows.Count > 0;
    public bool HasLaterRows => LaterRows.Count > 0;
    /// <summary>The week's line has room for the first one.</summary>
    public CalendarAgendaRow? FirstRow => DayRows.FirstOrDefault();
    public string FirstRowRest => DayRows.Count > 1 ? string.Format(L("CalendarMoreThatDay"), DayRows.Count - 1) : string.Empty;
    public string DayHeading => (SelectedDate - DateTime.Today).Days switch
    {
        0 => L("PremiumToday"),
        1 => L("PremiumTomorrow"),
        _ => SelectedDate.ToString(SelectedDate.Year == DateTime.Today.Year ? "dddd, dd MMM" : "dddd, dd MMM yyyy", CultureInfo.CurrentCulture)
    };
    public string LaterHeading => L(ShowsPast ? "CalendarPastReminders" : "CalendarUpcoming");
    public string LaterEmpty => L(ShowsPast ? "CalendarNothingPast" : "CalendarNothingAhead");
    private int _laterHidden;
    public bool HasMoreLater => _laterHidden > 0;
    public string MoreLaterText => string.Format(L("CalendarShowMore"), _laterHidden);
    public void ShowMoreLater() { _laterShown += LaterStep; Project(); }
    /// <summary>Told even when today is chosen already: the month shown may be another.</summary>
    public void GoToToday() { DisplayedDate = DateTime.Today; SelectedDate = DateTime.Today; Changed(nameof(SelectedDate)); }
    public bool HasFeedback => _feedback != CalendarPlannerFeedback.None;
    public bool FeedbackIsError => _feedback is CalendarPlannerFeedback.Stale or CalendarPlannerFeedback.UndoConflict;
    public bool CanUndo { get; private set; }
    public string FeedbackMessage => _feedback switch
    {
        CalendarPlannerFeedback.Moved => string.Format(L("CalendarReminderMoved"), LocalizationService.When(_feedbackDate)),
        CalendarPlannerFeedback.Removed => L("CalendarReminderRemoved"),
        CalendarPlannerFeedback.Restored => L("CalendarChangeUndone"),
        CalendarPlannerFeedback.Stale => L("CalendarStaleReminder"),
        CalendarPlannerFeedback.UndoConflict => L("CalendarUndoConflict"),
        _ => string.Empty
    };
    internal void ReportFeedback(CalendarPlannerFeedback feedback, bool canUndo, DateTime date = default)
    {
        _feedback = feedback; _feedbackDate = date; CanUndo = canUndo;
        Changed(nameof(CanUndo)); Changed(nameof(FeedbackIsError)); Changed(nameof(HasFeedback)); Changed(nameof(FeedbackMessage));
    }
    private static string L(string key) => LocalizationService.GetString(key);
    private void Changed(string name) => PropertyChanged?.Invoke(this, new(name));
    public void RefreshLanguage() { Project(true); Changed(nameof(FeedbackMessage)); Changed(nameof(FirstDayOfWeek)); }
    public void ReplaceIndex(IReadOnlyList<CalendarScheduledItemViewModel> items)
    {
        if (_index.Count == items.Count && _index.Zip(items).All(pair => pair.First.ItemType == pair.Second.ItemType && pair.First.OwnerId == pair.Second.OwnerId
            && ReferenceEquals(pair.First.SourceEntry, pair.Second.SourceEntry) && pair.First.ScheduledAt == pair.Second.ScheduledAt
            && pair.First.Title == pair.Second.Title && pair.First.ScheduleNote == pair.Second.ScheduleNote)) return;
        _index = items.OrderBy(item => item.ScheduledAt).ThenBy(item => item.Title, StringComparer.CurrentCultureIgnoreCase).ToArray();
        IndexRevision++; Project(true);
    }
    public void RefreshToday() { if (_indexedToday != DateTime.Today) Project(true); }
    private void Project(bool rebuild = false)
    {
        if (rebuild)
        {
            _indexedToday = DateTime.Today;
            var filtered = _index.Where(item => FilterKind is null || item.ItemType == FilterKind).ToArray();
            _days = filtered.GroupBy(item => item.ScheduledAt.Date).ToDictionary(group => group.Key, group => group.ToArray());
            DateCounts = _days.ToDictionary(pair => pair.Key, pair => pair.Value.Length);
            _upcoming = filtered.Where(item => item.ScheduledAt.Date >= _indexedToday).ToArray();
            _past = filtered.Where(item => item.ScheduledAt.Date < _indexedToday).Reverse().ToArray();
            Changed(nameof(DateCounts));
        }
        DayItems = _days.GetValueOrDefault(SelectedDate) ?? [];
        DayRows = DayItems.Select(item => new CalendarAgendaRow(item, item.TimeText)).ToArray();
        // The day shown has its own list above.
        var later = (ShowsPast ? _past : _upcoming).Where(item => item.ScheduledAt.Date != SelectedDate).ToArray();
        LaterRows = later.Take(_laterShown).Select(item => new CalendarAgendaRow(item,
            item.ScheduledAt.ToString(item.ScheduledAt.Year == _indexedToday.Year ? "d MMM" : "d MMM yyyy", CultureInfo.CurrentCulture))).ToArray();
        _laterHidden = later.Length - LaterRows.Count;
        foreach (var name in new[] { nameof(DayItems), nameof(DayRows), nameof(LaterRows), nameof(HasDayRows), nameof(HasLaterRows), nameof(FirstRow), nameof(FirstRowRest),
            nameof(DayHeading), nameof(LaterHeading), nameof(LaterEmpty), nameof(HasMoreLater), nameof(MoreLaterText) }) Changed(name);
    }
}
