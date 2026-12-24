using Scriblucent.Services;
using Scriblucent.Models;
using Scriblucent.ViewModels;
namespace Scriblucent.Tests;
[Collection("Layout reveal")]
public sealed class CalendarPlannerTests
{
    [Fact]
    public void Week_start_follows_culture_until_overridden_without_changing_planner_state()
    {
        var previous = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            var vm = new CalendarPlannerViewModel { SelectedDate = new DateTime(2026, 10, 21) };
            var notices = new List<string?>();
            vm.PropertyChanged += (_, e) => notices.Add(e.PropertyName);
            System.Globalization.CultureInfo.CurrentCulture = new("en-US");
            Assert.Equal(DayOfWeek.Sunday, vm.FirstDayOfWeek);
            System.Globalization.CultureInfo.CurrentCulture = new("lt-LT");
            vm.RefreshLanguage();
            Assert.Equal(DayOfWeek.Monday, vm.FirstDayOfWeek);
            Assert.Contains(nameof(vm.FirstDayOfWeek), notices);
            foreach (var day in Enum.GetValues<DayOfWeek>())
            {
                vm.FirstDayOfWeekOverride = day;
                System.Globalization.CultureInfo.CurrentCulture = new("en-US");
                vm.RefreshLanguage();
                Assert.Equal(day, vm.FirstDayOfWeek);
            }
            vm.FirstDayOfWeekOverride = null;
            Assert.Equal(DayOfWeek.Sunday, vm.FirstDayOfWeek);
            vm.FirstDayOfWeekOverride = (DayOfWeek)99;
            Assert.Null(vm.FirstDayOfWeekOverride);
            Assert.Equal(new DateTime(2026, 10, 21), vm.SelectedDate);
            Assert.Equal(0, vm.IndexRevision);
        }
        finally { System.Globalization.CultureInfo.CurrentCulture = previous; }
    }

    [Fact]
    public void Week_start_settings_round_trip_and_old_settings_keep_the_language_default()
    {
        foreach (var day in Enum.GetValues<DayOfWeek>())
        {
            var json = System.Text.Json.JsonSerializer.Serialize(new AppSettings { CalendarFirstDayOfWeek = day });
            Assert.Equal(day, System.Text.Json.JsonSerializer.Deserialize<AppSettings>(json)!.CalendarFirstDayOfWeek);
        }
        Assert.Null(System.Text.Json.JsonSerializer.Deserialize<AppSettings>("{}")!.CalendarFirstDayOfWeek);
        Assert.Equal(System.Globalization.CultureInfo.CurrentCulture.DateTimeFormat.FirstDayOfWeek,
            AppSettings.ResolveCalendarFirstDayOfWeek((DayOfWeek)99));
    }

    private static CalendarScheduledItemViewModel Item(EditorDocumentKind type, DateTime date, string title="A thought", NoteScheduleEntry? entry=null)
        => new() { ItemType=type, ScheduledAt=date, Title=title, SourceEntry=entry ?? new() { ScheduledAt=date } };
    [Fact]
    public void What_is_ahead_leaves_out_the_day_shown_and_follows_the_filter()
    {
        var vm=new CalendarPlannerViewModel();
        vm.ReplaceIndex([Item(EditorDocumentKind.Note,DateTime.Today.AddDays(-1)),Item(EditorDocumentKind.Note,DateTime.Today),Item(EditorDocumentKind.Flashcards,DateTime.Today.AddYears(2))]);
        Assert.Equal(EditorDocumentKind.Note,Assert.Single(vm.DayRows).Item.ItemType);
        Assert.Equal(EditorDocumentKind.Flashcards,Assert.Single(vm.LaterRows).Item.ItemType);
        vm.SelectedDate=DateTime.Today.AddDays(3); Assert.Empty(vm.DayRows); Assert.Equal(2,vm.LaterRows.Count);
        vm.FilterIndex=2; Assert.Single(vm.DateCounts); Assert.Equal(EditorDocumentKind.Flashcards,Assert.Single(vm.LaterRows).Item.ItemType);
    }
    [Fact]
    public void A_long_list_shows_a_few_and_more_when_asked()
    {
        var vm=new CalendarPlannerViewModel(); vm.ReplaceIndex(Enumerable.Range(1,30).Select(i=>Item(EditorDocumentKind.Note,DateTime.Today.AddDays(i))).ToArray());
        Assert.Equal(6,vm.LaterRows.Count); Assert.True(vm.HasMoreLater); Assert.Contains("24",vm.MoreLaterText);
        vm.ShowMoreLater(); Assert.Equal(26,vm.LaterRows.Count); vm.ShowMoreLater(); Assert.Equal(30,vm.LaterRows.Count); Assert.False(vm.HasMoreLater);
        vm.ShowsPast=true; vm.ShowsPast=false; Assert.Equal(6,vm.LaterRows.Count);
    }
    [Fact]
    public void Rapid_navigation_projects_cached_index_without_rebuilding_density()
    {
        var vm=new CalendarPlannerViewModel(); vm.ReplaceIndex(Enumerable.Range(0,10000).Select(i=>Item((EditorDocumentKind)(i%4),DateTime.Today.AddDays(i%90).AddMinutes(i))).ToArray());
        var revision=vm.IndexRevision; var counts=vm.DateCounts;
        for(var i=0;i<100;i++) { vm.SelectedDate=DateTime.Today.AddDays(i%90); vm.ShowsPast=i%3==0; }
        Assert.Equal(revision,vm.IndexRevision); Assert.Same(counts,vm.DateCounts);
        vm.FilterIndex=4; Assert.Equal(revision,vm.IndexRevision); Assert.All(vm.DayItems,item=>Assert.Equal(EditorDocumentKind.Quiz,item.ItemType));
    }
    [Fact]
    public void Replacing_metadata_preserves_duplicate_occurrences_and_current_selection()
    {
        var vm=new CalendarPlannerViewModel { SelectedDate=DateTime.Today.AddDays(5) };
        var entryA=new NoteScheduleEntry { ScheduledAt=vm.SelectedDate }; var entryB=new NoteScheduleEntry { ScheduledAt=vm.SelectedDate };
        var items=new[] { Item(EditorDocumentKind.Note,vm.SelectedDate,entry:entryA),Item(EditorDocumentKind.Note,vm.SelectedDate,entry:entryB) };
        vm.ReplaceIndex(items); var revision=vm.IndexRevision; vm.ReplaceIndex(items);
        Assert.Equal(revision,vm.IndexRevision); Assert.Equal(2,vm.DayItems.Count); Assert.Same(entryB,vm.DayItems[1].SourceEntry);
        vm.ShowsPast=true; vm.ReplaceIndex([items[0]]); Assert.True(vm.ShowsPast); Assert.Equal(DateTime.Today.AddDays(5),vm.SelectedDate);
    }
    [Fact]
    public void Library_chooser_does_not_read_note_content_and_legacy_reminders_are_retained()
    {
        var doc=new NoteDocument { Title="Legacy", ScheduledAt=DateTime.Today.AddHours(11),ScheduleNote="Keep this", Content="not a document" };
        var owner=new CalendarScheduledItemViewModel { ItemType=EditorDocumentKind.Note,Note=new NoteCardViewModel(doc,_=>{}),Title=doc.Title,ScheduledAt=DateTime.Today };
        var schedules=MainViewModel.GetCalendarOwnerSchedules(owner);
        Assert.Single(schedules); Assert.Equal("Keep this",schedules[0].Note); Assert.Equal(doc.Id,owner.OwnerId);
    }
    [Fact]
    public void Shared_library_index_excludes_trash_preserves_every_type_and_ignores_dashboard_filters() => PageActionsTests.Run((vm,_) =>
    {
        var date=DateTime.Today.AddHours(10);
        var active=new NoteCardViewModel(new NoteDocument { Title="A note", ScheduledAt=date, Content="not a rich-text document" },_=>{});
        var trash=new NoteCardViewModel(new NoteDocument { Title="Trash", ScheduledAt=date, IsDeleted=true },_=>{});
        vm.Notes.Add(active); vm.Notes.Add(trash);
        foreach (var library in vm.Libraries) vm.Put(LibraryKit.Item(library.Kind,library.Kind.ToString(),schedules:[new() { ScheduledAt=date }]));
        vm.RefreshCalendarPlanner();
        Assert.Equal(4,vm.CalendarPlanner.DayItems.Count); Assert.All(vm.CalendarPlanner.DayItems,item=>Assert.False(item.IsDeleted));
        Assert.Equal(4,vm.GetCalendarOwners().Count);
        var revision=vm.CalendarPlanner.IndexRevision;
        vm.CalendarPlanner.FilterIndex=4; vm.CalendarPlanner.SelectedDate=DateTime.Today.AddDays(1); vm.RefreshCalendarPlanner();
        Assert.Empty(vm.CalendarPlanner.DayItems); Assert.Equal(revision,vm.CalendarPlanner.IndexRevision);
        vm.CalendarPlanner.SelectedDate=DateTime.Today; Assert.Equal(EditorDocumentKind.Quiz,Assert.Single(vm.CalendarPlanner.DayItems).ItemType);
    });
    [Fact]
    public void The_past_shows_the_newest_first_and_stays_while_days_are_chosen()
    {
        var vm = new CalendarPlannerViewModel();
        vm.ReplaceIndex([Item(EditorDocumentKind.Note,DateTime.Today.AddDays(-3)),
            Item(EditorDocumentKind.Quiz,DateTime.Today.AddDays(-1).AddHours(15)),
            Item(EditorDocumentKind.Note,DateTime.Today.AddDays(-1).AddHours(9)),
            Item(EditorDocumentKind.Note,DateTime.Today),Item(EditorDocumentKind.Flashcards,DateTime.Today.AddDays(1))]);
        vm.ShowsPast = true;
        Assert.Equal(new[] { DateTime.Today.AddDays(-1).AddHours(15),DateTime.Today.AddDays(-1).AddHours(9),DateTime.Today.AddDays(-3) },vm.LaterRows.Select(row=>row.Item.ScheduledAt));
        vm.FilterIndex=1; Assert.Equal(2,vm.LaterRows.Count); Assert.True(vm.ShowsPast);
        vm.SelectedDate=DateTime.Today.AddDays(-3); Assert.True(vm.ShowsPast);
        Assert.Single(vm.DayRows); Assert.Equal(DateTime.Today.AddDays(-1).AddHours(9),Assert.Single(vm.LaterRows).Item.ScheduledAt);
    }
    [Fact]
    public void Midnight_refresh_reprojects_past_and_upcoming_without_changing_mode_or_selection()
    {
        var vm = new CalendarPlannerViewModel { SelectedDate=DateTime.Today.AddDays(-1) };
        vm.ReplaceIndex([Item(EditorDocumentKind.Note,DateTime.Today.AddDays(-1)),Item(EditorDocumentKind.Note,DateTime.Today)]);
        vm.ShowsPast=true;
        typeof(CalendarPlannerViewModel).GetField("_indexedToday",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance)!.SetValue(vm,DateTime.Today.AddDays(-1));
        var revision=vm.IndexRevision; vm.RefreshToday();
        Assert.Equal(revision,vm.IndexRevision); Assert.True(vm.ShowsPast);
        Assert.Empty(vm.LaterRows); Assert.Single(vm.DayRows); Assert.Equal(DateTime.Today.AddDays(-1),vm.SelectedDate);
        vm.ShowsPast=false; Assert.Equal(DateTime.Today,Assert.Single(vm.LaterRows).Item.ScheduledAt);
    }
}
