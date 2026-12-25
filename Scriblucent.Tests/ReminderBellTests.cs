using System.Text.Json;
using Scriblucent.Models;
using Scriblucent.Services;
using Scriblucent.ViewModels;

namespace Scriblucent.Tests;

public sealed class ReminderBellTests
{
    private sealed class Day
    {
        public DateTime Now = new(2026, 12, 25, 12, 0, 30);
        public BellState State = new();
        public int Saves;
        public ReminderBell Bell;
        public List<CalendarScheduledItemViewModel> Reminders = [];
        public Day() => Bell = Open();
        public ReminderBell Open() => new(() => State, () => Saves++, () => Now);
        public CalendarScheduledItemViewModel Add(DateTime at, ReminderUrgency urgency = ReminderUrgency.Normal, string words = "Read", NoteDocument? document = null)
        {
            var entry = new NoteScheduleEntry { ScheduledAt = at, Note = words, Urgency = urgency };
            var item = new CalendarScheduledItemViewModel { ItemType = EditorDocumentKind.Note, Note = new(document ?? new() { Title = "Biology" }, _ => { }), Title = "Biology", ScheduledAt = at, ScheduleNote = words, SourceEntry = entry };
            Reminders.Add(item);
            return item;
        }
        /// <summary>The clock goes on, and the bell looks.</summary>
        public void At(DateTime now) { Now = now; Told(); }
        public void Told(bool complete = true) => Bell.Follow([.. Reminders], complete);
        /// <summary>Closed, and opened again at that time.</summary>
        public void Reopen(DateTime now) { Bell.Leave(); State = JsonSerializer.Deserialize<BellState>(JsonSerializer.Serialize(State))!; Now = now; Bell = Open(); Told(); }
    }
    private static DateTime Clock(int hour, int minute = 0, int day = 25) => new(2026, 12, day, hour, minute, 0);

    [Fact]
    public void Each_urgency_does_what_it_says()
    {
        var day = new Day();
        day.Add(Clock(13), ReminderUrgency.Silent, "silent"); day.Add(Clock(14), ReminderUrgency.Normal, "normal"); day.Add(Clock(15), ReminderUrgency.Important, "important");
        day.Told();
        Assert.Equal((0, false), (day.Bell.Count, day.Bell.HasRows));
        day.At(Clock(13, 1)); Assert.Equal(0, day.Bell.Count);
        day.At(Clock(14)); Assert.Equal((1, null), (day.Bell.Count, day.Bell.Asking));
        day.At(Clock(15)); Assert.Equal((2, "important"), (day.Bell.Count, day.Bell.Asking?.Words));
        Assert.Equal(["important", "normal"], day.Bell.New.Select(row => row.Words));
        Assert.DoesNotContain(day.Bell.New, row => row.Arrived.Missed);
    }

    [Fact]
    public void What_came_before_the_bell_or_was_written_for_the_past_never_rings()
    {
        var day = new Day();
        day.Add(Clock(9), ReminderUrgency.Important);
        day.Told();
        Assert.False(day.Bell.HasRows);
        // Hours later, with nothing to wake it in between, one is written for an hour ago.
        day.Now = Clock(16); day.Add(Clock(15)); day.Told();
        Assert.False(day.Bell.HasRows);
        day.Reopen(Clock(17));
        Assert.False(day.Bell.HasRows);
        // One for this very minute does ring.
        day.Now = Clock(17, 5).AddSeconds(20); day.Add(Clock(17, 5)); day.Told();
        Assert.Equal(1, day.Bell.Count);
    }

    [Fact]
    public void Closed_at_the_time_it_is_told_as_missed_at_the_next_start_once()
    {
        var day = new Day();
        day.Add(Clock(13), words: "normal"); day.Add(Clock(14), ReminderUrgency.Important, "important"); day.Add(Clock(15), ReminderUrgency.Silent, "silent");
        day.Told();
        day.Reopen(Clock(9, day: 26));
        Assert.Equal(["important", "normal"], day.Bell.New.Select(row => row.Words));
        Assert.All(day.Bell.New, row => Assert.True(row.Arrived.Missed));
        Assert.Equal("important", day.Bell.Asking?.Words);
        day.Bell.Clear();
        day.Reopen(Clock(10, day: 26));
        Assert.False(day.Bell.HasRows);
    }

    [Fact]
    public void Nothing_comes_until_every_library_is_read()
    {
        var day = new Day { State = new() { CheckedUntil = Clock(8) } };
        day.Told(complete: false);
        day.Add(Clock(9));
        day.Told(complete: false);
        Assert.False(day.Bell.HasRows);
        day.Told();
        Assert.Equal(1, day.Bell.Count);
    }

    [Fact]
    public void Looking_moves_the_new_to_earlier_only_once_the_list_closes()
    {
        var day = new Day(); day.Add(Clock(13)); day.Told(); day.At(Clock(13));
        day.Bell.IsLooking = true;
        Assert.Equal((0, 1, 0), (day.Bell.Count, day.Bell.New.Count, day.Bell.Earlier.Count));
        day.Add(Clock(13, 1)); day.Now = Clock(13); day.Told(); day.At(Clock(13, 1));
        Assert.Equal((0, 2), (day.Bell.Count, day.Bell.New.Count));
        day.Bell.IsLooking = false;
        Assert.Equal((0, 0, 2), (day.Bell.Count, day.Bell.New.Count, day.Bell.Earlier.Count));
    }

    [Fact]
    public void An_important_one_asks_until_it_is_answered()
    {
        var day = new Day(); var opened = new List<CalendarScheduledItemViewModel>(); day.Bell.Opening += opened.Add;
        day.Add(Clock(13), ReminderUrgency.Important, "first"); day.Add(Clock(13, 1), ReminderUrgency.Important, "second"); day.Told();
        day.At(Clock(13, 2));
        Assert.Equal("first", day.Bell.Asking!.Words);
        // Seen in the list is not answered.
        day.Bell.IsLooking = true; day.Bell.IsLooking = false;
        Assert.Equal("first", day.Bell.Asking!.Words);
        day.Bell.Later(day.Bell.Asking);
        Assert.Equal("second", day.Bell.Asking!.Words);
        day.Bell.Answer(day.Bell.Asking);
        Assert.Null(day.Bell.Asking);
        day.At(Clock(13, 11)); Assert.Null(day.Bell.Asking);
        day.At(Clock(13, 12)); Assert.Equal("first", day.Bell.Asking!.Words);
        day.Bell.Open(day.Bell.Asking);
        Assert.Equal("first", Assert.Single(opened).ScheduleNote);
        day.Reopen(Clock(14));
        Assert.Null(day.Bell.Asking);
        Assert.Equal(2, day.Bell.Earlier.Count);
    }

    [Fact]
    public void Do_not_disturb_shows_nothing_and_loses_nothing()
    {
        var day = new Day(); day.Add(Clock(13), ReminderUrgency.Important); day.Told();
        day.Bell.DoNotDisturb = true;
        day.At(Clock(13));
        Assert.Equal((false, null, 1), (day.Bell.ShowsCount, day.Bell.Asking, day.Bell.New.Count));
        day.Reopen(Clock(14));
        Assert.True(day.Bell.DoNotDisturb);
        day.Bell.DoNotDisturb = false;
        Assert.True(day.Bell.ShowsCount);
        Assert.NotNull(day.Bell.Asking);
    }

    [Fact]
    public void Removed_moved_or_made_silent_in_the_calendar_it_leaves_the_bell()
    {
        var day = new Day(); var item = day.Add(Clock(13), ReminderUrgency.Important); day.Told(); day.At(Clock(13));
        day.Reminders.Clear(); day.Told();
        Assert.Equal((0, null, false), (day.Bell.Count, day.Bell.Asking, day.Bell.HasRows));
        // The change is taken back.
        day.Reminders.Add(item); day.Told();
        Assert.NotNull(day.Bell.Asking);
        item.SourceEntry!.Urgency = ReminderUrgency.Silent; day.Told();
        Assert.False(day.Bell.HasRows);
    }

    [Fact]
    public void The_urgency_is_kept_and_counts_as_a_change()
    {
        var entry = new NoteScheduleEntry { ScheduledAt = Clock(13), Note = " x ", Urgency = ReminderUrgency.Important };
        Assert.Equal(ReminderUrgency.Important, JsonSerializer.Deserialize<NoteScheduleEntry>(JsonSerializer.Serialize(entry))!.Urgency);
        Assert.DoesNotContain("Urgency", JsonSerializer.Serialize(new NoteScheduleEntry()));
        var kept = Assert.Single(ScheduleEntries.Normalize([entry]));
        Assert.Equal(("x", ReminderUrgency.Important), (kept.Note, kept.Urgency));
        var other = kept.Copy(); other.Urgency = ReminderUrgency.Silent;
        Assert.False(ScheduleEntries.Same([kept], [other]));
    }
}
