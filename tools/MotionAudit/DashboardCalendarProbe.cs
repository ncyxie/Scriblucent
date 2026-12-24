using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Scriblucent.Library;
using Scriblucent.Animations;
using Scriblucent.Behaviors;
using Scriblucent.Controls;
using Scriblucent.Localization;
using Scriblucent.Models;
using Scriblucent.Services;
using Scriblucent.ViewModels;
using Scriblucent.Views;
using Calendar = System.Windows.Controls.Calendar;
internal static partial class Program
{
    public sealed class CalendarDashboardFixture
    {
        public CalendarPlannerViewModel CalendarPlanner { get; } = new();
        private CalendarScheduledItemViewModel[] _owners = [];
        internal CalendarReminderActions Actions { get; }
        public CalendarDashboardFixture() => Actions = new(CalendarPlanner,
            (type,id)=>_owners.FirstOrDefault(owner=>owner.ItemType==type && owner.OwnerId==id),
            MainViewModel.GetCalendarOwnerSchedules, SetSchedules, Refresh);
        private static void SetSchedules(CalendarScheduledItemViewModel owner,IEnumerable<NoteScheduleEntry> entries)
        {
            var next=entries.Select(entry=>new NoteScheduleEntry { ScheduledAt=entry.ScheduledAt,Note=entry.Note })
                .OrderBy(entry=>entry.ScheduledAt).ThenBy(entry=>entry.Note,StringComparer.CurrentCultureIgnoreCase).ToList();
            if(owner.Note is { } note) { note.Document.Schedules=next; note.Document.ScheduledAt=next.FirstOrDefault()?.ScheduledAt; note.Document.ScheduleNote=next.FirstOrDefault()?.Note ?? ""; }
            else owner.Item!.Document.Schedules=next;
        }
        private void Refresh() => CalendarPlanner.ReplaceIndex(_owners.SelectMany(owner=>MainViewModel.GetCalendarOwnerSchedules(owner)
            .Select(entry=>new CalendarScheduledItemViewModel { ItemType=owner.ItemType,Title=owner.Title,ScheduledAt=entry.ScheduledAt,
                ScheduleNote=entry.Note,SourceEntry=entry,Note=owner.Note,Item=owner.Item })).ToArray());
        public void Populate()
        {
            _owners = [
                new() { ItemType=EditorDocumentKind.Note,Note=new(new NoteDocument { Title="Sketch the next chapter" },_=>{}),Title="Sketch the next chapter",ScheduledAt=DateTime.Today },
                new() { ItemType=EditorDocumentKind.Flashcards,Item=new FlashcardSetViewModel(new FlashcardSetDocument { Title="Remember the details" }),Title="Remember the details",ScheduledAt=DateTime.Today },
                new() { ItemType=EditorDocumentKind.MindMap,Item=new MindMapViewModel(new MindMapDocument { Title="Connect an idea" }),Title="Connect an idea",ScheduledAt=DateTime.Today },
                new() { ItemType=EditorDocumentKind.Quiz,Item=new QuizViewModel(new QuizDocument { Title="Check what you know" }),Title="Check what you know",ScheduledAt=DateTime.Today }
            ];
            for(var i=0;i<32;i++)
            {
                var owner=_owners[i%4];
                var date=DateTime.Today.AddDays(i<12 ? 0 : i<24 ? i-11 : -1-(i-24)/4).AddHours(8+i%12);
                var entry=new NoteScheduleEntry { ScheduledAt=date,Note=i%3==0 ? "" : "A useful reminder, with enough detail to recognise the task." };
                SetSchedules(owner,MainViewModel.GetCalendarOwnerSchedules(owner).Append(entry));
            }
            Refresh();
        }
        public void Handle(object? sender, CalendarPlannerRequestEventArgs e)
        {
            switch(e.Action)
            {
                case CalendarPlannerAction.Move when e.Item is not null && e.DestinationDate.HasValue: Actions.Move(e.Item,e.DestinationDate.Value); break;
                case CalendarPlannerAction.Remove when e.Item is not null: Actions.Remove(e.Item); break;
                case CalendarPlannerAction.Undo: Actions.Undo(); break;
                case CalendarPlannerAction.DismissRecovery: Actions.Dismiss(); break;
            }
        }
    }
    /// <summary>The planner in its three shapes: one week in a line, the whole month, and the column at the side.</summary>
    private static void ProbeDashboardCalendar()
    {
        typeof(AppSettingsService).GetField("_cachedSettings", BindingFlags.Static | BindingFlags.NonPublic)!.SetValue(null, new AppSettings());
        var checks = new List<string>(); var quick = Environment.GetCommandLineArgs().Contains("--quick");
        foreach (var theme in new[] { "Light", "Dark" })
        foreach (var language in quick ? new[] { "en" } : new[] { "en", "lt" })
        foreach (var mode in quick ? new[] { MotionPreference.Full } : new[] { MotionPreference.Full, MotionPreference.Reduced, MotionPreference.Off })
        {
            LoadNativeControlResources(theme); LocalizationService.SetCulture(language); MotionPolicy.Configure(mode, false);
            var suffix = $"{theme}-{language}-{mode}";
            var fixture = new CalendarDashboardFixture(); var planner = fixture.CalendarPlanner;
            var view = new CalendarPlannerView { DataContext = planner, Margin = new Thickness(16), VerticalAlignment = VerticalAlignment.Top };
            view.Request += fixture.Handle;
            var viewer = new ScrollViewer { Content = view, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
            var window = new Window { Content = viewer, Width = 1060, Height = 760, ShowActivated = false, ShowInTaskbar = false };
            window.SetResourceReference(Control.BackgroundProperty, "WindowBackground");
            void Shot(string name) => SaveLocalControlCapture(view, $"{name}-{suffix}");
            void Inside(string what)
            {
                window.UpdateLayout();
                foreach (var part in ControlTree(view).OfType<FrameworkElement>().Where(part => part is Button or TextBlock && part.IsVisible && part.ActualWidth > 0))
                {
                    var bounds = part.TransformToAncestor(view).TransformBounds(new Rect(part.RenderSize));
                    Require(bounds.Left >= -1 && bounds.Right <= view.ActualWidth + 1, $"{suffix}/{what}: {part.GetType().Name} '{(part as TextBlock)?.Text}' leaves the card ({bounds.Left:0}..{bounds.Right:0} of {view.ActualWidth:0}).");
                }
            }
            try
            {
                window.Show(); Pump(380); window.UpdateLayout();
                var strip = (CalendarWeekStrip)view.FindName("WeekStrip");
                CalendarWeekDay[] Week() => ControlTree(strip).OfType<CalendarWeekDay>().Where(day => day.IsVisible).ToArray();
                Shot("week-empty"); Inside("week-empty");
                fixture.Populate(); Pump(350); Shot("week"); Inside("week");
                Require(Week().Count(day => day.IsToday) == 1 && Week().Count(day => day.IsSelected) == 1, "The week does not mark today and the chosen day once each.");
                Require(((ContentControl)view.FindName("FirstReminder")).IsVisible, "The chosen day's first reminder does not show beside the week.");
                window.Width = 600; Pump(200); Inside("week-narrow"); Shot("week-narrow"); window.Width = 1060; Pump(200);

                view.Shape = CalendarShape.Month; Pump(450); window.UpdateLayout();
                var calendar = view.CalendarControl; var item = ControlTree(calendar).OfType<CalendarItem>().Single(); var month = (Grid)item.Template.FindName("PART_MonthView", item);
                Require(calendar.FirstDayOfWeek == System.Globalization.CultureInfo.CurrentCulture.DateTimeFormat.FirstDayOfWeek, "Calendar weekday ordering did not follow the selected language.");
                Require(Math.Abs(month.RowDefinitions[0].ActualHeight - 24) < 1 && month.RowDefinitions.Skip(1).All(row => Math.Abs(row.ActualHeight - 36) < 1), "The month's rows clip.");
                Require(ControlTree(month).OfType<TextBlock>().Count(label => !string.IsNullOrWhiteSpace(label.Text)) >= 7, "Weekday headings disappeared.");
                var plate = (FrameworkElement)item.Template.FindName("CalendarSelectionPlate", item);
                Require(plate.IsVisible && plate.ActualWidth == 32 && plate.ActualHeight == 32, "Selected date plate missing.");
                foreach (var day in month.Children.OfType<CalendarDayButton>().Where(day => day.DataContext is DateTime))
                {
                    var label = ControlTree(day).OfType<CalendarDayLabel>().Single(); var marker = (FrameworkElement)day.Template.FindName("DayMarker", day);
                    var a = marker.TranslatePoint(new Point(16, 16), day); var b = label.TranslatePoint(new Point(label.ActualWidth / 2, label.ActualHeight / 2), day);
                    Require((a - b).Length < .01, "Date glyph lost optical alignment.");
                    var count = planner.DateCounts.GetValueOrDefault(((DateTime)day.DataContext).Date);
                    var mark = (FrameworkElement)day.Template.FindName("ScheduleMark", day);
                    Require(mark.IsVisible == (count > 0) && (count == 0 || mark.Width == Math.Min(4, count) * 4), "Schedule density is incorrect.");
                }
                var selectedDay = month.Children.OfType<CalendarDayButton>().Single(day => day.IsSelected);
                Require((plate.TranslatePoint(new Point(16, 16), month) - selectedDay.TranslatePoint(new Point(selectedDay.ActualWidth / 2, selectedDay.ActualHeight / 2), month)).Length < .1, "Selection plate is not centred on its date.");
                Shot("month"); Inside("month");

                var revision = planner.IndexRevision; var shown = planner.LaterRows.Count;
                Require(planner.LaterRows.All(row => row.Item.ScheduledAt.Date > DateTime.Today) && planner.HasMoreLater, "What is coming holds something else, or does not say there is more.");
                planner.ShowMoreLater(); Pump(350); Require(planner.LaterRows.Count > shown, "Show more showed nothing more."); Inside("month-more");
                planner.ShowsPast = true; Pump(350);
                Require(planner.HasLaterRows && planner.LaterRows.All(row => row.Item.ScheduledAt < DateTime.Now) && planner.LaterRows.Select(row => row.Item.ScheduledAt.Date).SequenceEqual(planner.LaterRows.Select(row => row.Item.ScheduledAt.Date).OrderDescending()),
                    "Past reminders are not past, or not newest first.");
                Shot("month-past"); planner.ShowsPast = false;
                planner.FilterIndex = 2; Pump(260);
                Require(planner.DayRows.Concat(planner.LaterRows).All(row => row.Item.ItemType == EditorDocumentKind.Flashcards), "The filter let another kind through.");
                planner.FilterIndex = 0;
                for (var i = 0; i < 15; i++) planner.SelectedDate = DateTime.Today.AddDays(i % 3);
                planner.SelectedDate = DateTime.Today; Pump(300);
                Require(planner.IndexRevision == revision, "Moving between days rebuilt the schedule index.");
                for (var i = 0; i < 12; i++) calendar.DisplayDate = DateTime.Today.AddMonths(i + 1);
                Pump(380); calendar.DisplayMode = CalendarMode.Year; Pump(280);
                Require(((Grid)item.Template.FindName("PART_YearView", item)).IsVisible, "Native year picker broke.");
                calendar.DisplayMode = CalendarMode.Decade; Pump(280); calendar.DisplayMode = CalendarMode.Month;
                planner.GoToToday(); Pump(300);
                Require(calendar.SelectedDate == DateTime.Today && calendar.DisplayDate.Month == DateTime.Today.Month, "Today did not bring the calendar back.");

                CalendarPlannerRequestEventArgs? request = null; view.Request += (_, e) => request = e;
                var open = ControlTree(view).OfType<Button>().First(button => button.Tag is CalendarScheduledItemViewModel && button.Name != "ReminderMoreButton" && button.IsVisible);
                Require(open.InputHitTest(new Point(open.ActualWidth - 3, open.ActualHeight / 2)) is not null, "Reminder has an unclickable blank area.");
                open.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Require(request?.Action == CalendarPlannerAction.Open, "Clicking a reminder does not open its document.");
                ProbeCalendarComfort(view, fixture, window, suffix);

                view.Shape = CalendarShape.Side; view.Width = 290; Pump(400); Inside("side"); Shot("side");
                window.Content = new Grid(); Pump(30); planner.SelectedDate = DateTime.Today.AddDays(1); window.Content = viewer; Pump(300);
                var dayPart = (FrameworkElement)view.FindName("DayPart");
                Require(dayPart.Opacity == 1 && Math.Abs(UiMotion.ChannelTranslate(dayPart, MotionChannel.Presence).Y) < .01, "The day's list stayed in its transition pose after returning.");
                checks.Add("PASS " + suffix + ": week, month and side; marks and optical alignment; day, coming, past, show more; filter; native calendar; open, move, undo; chooser cancel/commit/unload; nothing leaves the card.");
            }
            finally { window.Close(); Pump(80); }
            ProbePlannerSchedule(suffix);
            checks.Add($"PASS schedule-{suffix}: exact duplicate edit; shared date picker; staged clear/Cancel; direct Add/Save; date/search/draft preservation; validation and stale/concurrent protection.");
            Pump(280); Require(!RenderTransitionClock.IsAnyRunning, "Planner left motion after unload.");
            Console.WriteLine($"PASS calendar {suffix}"); File.WriteAllLines(Path.Combine(_output, "calendar-checks.txt"), checks);
        }
        Require(typeof(AppSettingsService).GetField("_pendingJson", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null) is null, "Calendar probe queued preferences.");
    }
    private static void ProbePlannerSchedule(string suffix)
    {
        var date = DateTime.Today.AddDays(5).AddHours(11);
        var first = new NoteScheduleEntry { ScheduledAt = date, Note = "same" }; var second = new NoteScheduleEntry { ScheduledAt = date, Note = "same" };
        var owner = new CalendarScheduledItemViewModel { ItemType=EditorDocumentKind.Note, Note = new NoteCardViewModel(new NoteDocument { Title="A thought for later", Schedules=[first,second] },_=>{}), Title="A thought for later", ScheduledAt=date, SourceEntry=second };
        var panel = new NoteSchedulePanel(); var window = new Window { Content=panel, Width=860, Height=720, ShowInTaskbar=false, ShowActivated=false }; window.Show();
        NoteScheduleEntry[]? saved = null;
        try
        {
            panel.ShowPlanner([], owner, second, date.Date, (_,entries,_)=>saved=entries.ToArray()); Pump(500); window.UpdateLayout();
            Require(panel.Language.IetfLanguageTag==System.Globalization.CultureInfo.CurrentCulture.IetfLanguageTag,"Reminder date bindings use the wrong language.");
            Require(panel.ScheduleItems.Count==2, "Duplicate reminder collapsed on opening.");
            var note=(TextBox)panel.FindName("ScheduleNoteTextBox"); note.Text="Edited exact occurrence"; Pump(80);
            SaveLocalControlCapture((FrameworkElement)panel.FindName("PanelCard"),"schedule-edit-"+suffix);
            var datePicker=(DatePicker)panel.FindName("ScheduleDatePicker"); datePicker.IsDropDownOpen=true; Pump(350);
            var popup=(Popup)datePicker.Template.FindName("PART_Popup",datePicker);
            var popupCalendar=ControlTree(popup.Child).OfType<Calendar>().Single();
            var popupDay=ControlTree(popupCalendar).OfType<CalendarDayButton>().First(day=>day.IsSelected);
            Require(((FrameworkElement)popupDay.Template.FindName("DayMarker",popupDay)).ActualWidth==32,"Date picker lost the shared date contour.");
            datePicker.IsDropDownOpen=false; Pump(80);
            InvokePrivate(panel,"SaveButton_Click"); Require(saved is { Length:2 } && saved.Count(entry=>entry.Note=="Edited exact occurrence")==1 && second.Note=="same", "Exact edit was not staged/preserved duplicates.");
            Pump(300); saved=null;
            panel.ShowPlanner([],owner,second,date.Date,(_,entries,_)=>saved=entries.ToArray()); Pump(350);
            InvokePrivate(panel,"ClearButton_Click"); InvokePrivate(panel,"CloseButton_Click"); Require(saved is null && owner.Note!.Document.Schedules.Count==2,"Cancel committed a draft clear.");
            Pump(300); panel.ShowPlanner([owner],null,null,date.Date,(_,entries,_)=>saved=entries.ToArray()); Pump(350);
            var picker=(ComboBox)panel.FindName("OwnerPicker"); picker.SelectedIndex=0;
            Require(((DatePicker)panel.FindName("ScheduleDatePicker")).SelectedDate==date.Date,"Add lost selected date.");
            note.Text="A new reminder"; InvokePrivate(panel,"SaveButton_Click"); Require(saved is { Length:3 },"Save ignored a first un-staged reminder for an already scheduled item.");
            Pump(300); panel.ShowPlanner([owner],null,null,date.Date,(_,entries,_)=>saved=entries.ToArray()); Pump(350);
            window.Width=550; window.Height=620; Pump(150); window.UpdateLayout();
            SaveLocalControlCapture((FrameworkElement)panel.FindName("PanelCard"),"schedule-picker-narrow-"+suffix);
            saved=null; InvokePrivate(panel,"SaveButton_Click");
            Require(saved is null && ((InlineValidationPresenter)panel.FindName("ReminderValidation")).IsError,"Missing content selection silently saved.");
            picker.SelectedIndex=0; InvokePrivate(panel,"AddScheduleButton_Click");
            var stagedCount=panel.ScheduleItems.Count;
            ((TextBox)panel.FindName("OwnerSearchTextBox")).Text="no matching title";
            Require(ReferenceEquals(picker.SelectedItem,owner) && panel.ScheduleItems.Count==stagedCount,"Searching discarded a selected owner's staged reminders.");
            Require(((DatePicker)panel.FindName("ScheduleDatePicker")).SelectedDate==date.Date,"Staging an add reset the chosen date.");
            InvokePrivate(panel,"CloseButton_Click"); Pump(300);
            saved=null; panel.ShowPlanner([],owner,new NoteScheduleEntry { ScheduledAt=date },date.Date,(_,entries,_)=>saved=entries.ToArray()); Pump(260);
            InvokePrivate(panel,"SaveButton_Click"); Require(saved is null && ((InlineValidationPresenter)panel.FindName("ReminderValidation")).IsError,"A stale occurrence overwrote current reminders.");
            InvokePrivate(panel,"CloseButton_Click"); Pump(260);
            panel.ShowPlanner([],owner,second,date.Date,(_,entries,_)=>saved=entries.ToArray()); Pump(260);
            owner.Note!.Document.Schedules.Add(new NoteScheduleEntry { ScheduledAt=date.AddDays(1) });
            InvokePrivate(panel,"SaveButton_Click"); Require(saved is null && ((InlineValidationPresenter)panel.FindName("ReminderValidation")).IsError,"Concurrent changes were overwritten.");
            InvokePrivate(panel,"CloseButton_Click"); Pump(260);
        }
        finally { window.Close(); Pump(100); }
    }
    private static void InvokePrivate(NoteSchedulePanel panel,string method) => typeof(NoteSchedulePanel).GetMethod(method,BindingFlags.NonPublic|BindingFlags.Instance)!.Invoke(panel,[panel,new RoutedEventArgs()]);
    private static void ProbeCalendarComfort(CalendarPlannerView view, CalendarDashboardFixture fixture, Window window, string suffix)
    {
        var planner = fixture.CalendarPlanner;
        var undo = (Button)view.FindName("UndoButton");
        Button More() => ControlTree(view).OfType<Button>().First(button => button.Name == "ReminderMoreButton" && button.IsVisible);
        ContextMenu Menu(Button button) { button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Pump(240); return button.ContextMenu!; }
        MenuItem Named(ItemsControl menu, string key) => menu.Items.OfType<MenuItem>().Single(entry => entry.Header as string == LocalizationService.GetString(key));
        void Pick(string key)
        {
            var menu = Menu(More()); var move = Named(menu, "CalendarMoveTo"); move.IsSubmenuOpen = true; Pump(120);
            Named(move, key).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)); menu.IsOpen = false; Pump(350);
        }
        var selected = planner.SelectedDate; var displayed = planner.DisplayedDate;
        var original = (CalendarScheduledItemViewModel)More().Tag;
        Pick("PremiumTomorrow");
        Require(planner.SelectedDate == selected && planner.DisplayedDate == displayed, "Quick move unexpectedly changed navigation.");
        Require(planner.CanUndo && undo.IsVisible, "A moved reminder offers no way back.");
        Require(MainViewModel.GetCalendarOwnerSchedules(original).Any(entry => entry.ScheduledAt.Date == DateTime.Today.AddDays(1) && entry.ScheduledAt.TimeOfDay == original.ScheduledAt.TimeOfDay), "Tomorrow did not preserve time.");
        SaveLocalControlCapture(view, "moved-" + suffix);
        undo.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Pump(250); Require(!planner.CanUndo, "Undo did not consume its inverse step.");
        var popup = (Popup)view.FindName("MovePopup"); var calendar = (Calendar)view.FindName("MoveCalendar"); var confirm = (Button)view.FindName("ConfirmMoveButton");
        Pick("CalendarChooseMoveDate"); Require(popup.IsOpen && !confirm.IsEnabled, "Move chooser failed to open or same-date move is enabled.");
        Require(popup.Child.InputHitTest(new Point(1, 1)) is null, "Move popup shadow padding expanded its hit area.");
        var focused = System.Windows.Input.FocusManager.GetFocusedElement(System.Windows.Input.FocusManager.GetFocusScope(calendar));
        Require(focused is CalendarDayButton { IsSelected: true }, "Move chooser did not focus its selected date.");
        var from = calendar.SelectedDate!.Value; calendar.SelectedDate = from.AddDays(4); Pump(280);
        Require(confirm.IsEnabled, "Move chooser ignores date selection.");
        SaveLocalControlCapture((FrameworkElement)view.FindName("MovePopupCard"), "move-chooser-" + suffix);
        popup.IsOpen = false; Pump(250); Require(fixture.Actions.UndoCount == 0, "Cancelling move changed schedules.");
        Pick("CalendarChooseMoveDate"); calendar.SelectedDate = from.AddDays(4);
        confirm.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Pump(300);
        Require(!popup.IsOpen && fixture.Actions.UndoCount == 1, "Confirm move failed or popup remained open.");
        undo.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Pump(220);
        fixture.Actions.Dismiss(); Pump(300);
        Require(!planner.HasFeedback && !undo.IsVisible, "What a change did stayed after it was dismissed.");
        Pick("CalendarChooseMoveDate"); Require(popup.IsOpen, "Chooser did not reopen.");
        var content = window.Content; window.Content = new Grid(); Pump(240);
        Require(!popup.IsOpen, "Unloading left the move popup open.");
        window.Content = content; Pump(300);
    }
}
