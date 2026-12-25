using System.Windows;
using Scriblucent.Controls;
using Scriblucent.ViewModels;
using Scriblucent.Views;
namespace Scriblucent;
public partial class MainWindow
{
    /// <summary>The document a reminder is about.</summary>
    private void OpenOwner(CalendarScheduledItemViewModel reminder)
    {
        if (reminder.Note is not null) OpenNoteEditor(reminder.Note);
        else EditorWorkspace.OpenItem(reminder.Item);
    }

    private void CalendarPlanner_Request(object? sender, CalendarPlannerRequestEventArgs e)
    {
        if (DataContext is not MainViewModel vm) return;
        e.Handled = true; var item = e.Item;
        if (e.Action == CalendarPlannerAction.Open && item is not null)
        { OpenOwner(item); return; }
        if (e.Action == CalendarPlannerAction.Remove && item is not null)
        {
            vm.CalendarReminderActions.Remove(item); return;
        }
        if (e.Action == CalendarPlannerAction.Move && item is not null && e.DestinationDate is { } destination)
        { vm.CalendarReminderActions.Move(item, destination); return; }
        if (e.Action == CalendarPlannerAction.Undo) { vm.CalendarReminderActions.Undo(); return; }
        if (e.Action == CalendarPlannerAction.DismissRecovery) { vm.CalendarReminderActions.Dismiss(); return; }
        if (FindName("NoteSchedulePanelControl") is not NoteSchedulePanel panel) return;
        panel.ShowPlanner(e.Action == CalendarPlannerAction.Add ? vm.GetCalendarOwners() : [], item,
            e.Action == CalendarPlannerAction.Edit ? item?.SourceEntry : null, e.Date,
            (owner, entries, date) =>
            {
                vm.SetCalendarOwnerSchedules(owner, entries);
                if (vm.CalendarPlanner.FilterKind is { } shown && shown != owner.ItemType) vm.CalendarPlanner.FilterIndex = 0;
                vm.CalendarPlanner.SelectedDate = date; vm.CalendarPlanner.DisplayedDate = date;
            });
    }
}
