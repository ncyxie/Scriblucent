using System.ComponentModel;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Scriblucent.Animations;
using Scriblucent.Icons;
using Scriblucent.Localization;
using Scriblucent.ViewModels;

namespace Scriblucent.Controls;

public enum CalendarPlannerAction { Add, Open, Edit, Remove, Manage, Move, Undo, DismissRecovery }
public sealed class CalendarPlannerRequestEventArgs(CalendarPlannerAction action, CalendarScheduledItemViewModel? item,
    DateTime date, DateTime? destinationDate = null) : RoutedEventArgs
{
    public CalendarPlannerAction Action { get; } = action;
    public CalendarScheduledItemViewModel? Item { get; } = item;
    public DateTime Date { get; } = date;
    public DateTime? DestinationDate { get; } = destinationDate;
}

/// <summary>How the calendar stands: a column beside the cards, one week above them, or the month there.</summary>
public enum CalendarShape { Side, Week, Month }

public partial class CalendarPlannerView : UserControl
{
    protected override System.Windows.Automation.Peers.AutomationPeer OnCreateAutomationPeer() => new GroupAutomationPeer(this, System.Windows.Automation.Peers.AutomationControlType.Group);

    public static readonly RoutedEvent RequestEvent = EventManager.RegisterRoutedEvent(nameof(Request), RoutingStrategy.Bubble,
        typeof(EventHandler<CalendarPlannerRequestEventArgs>), typeof(CalendarPlannerView));
    public event EventHandler<CalendarPlannerRequestEventArgs> Request { add => AddHandler(RequestEvent, value); remove => RemoveHandler(RequestEvent, value); }
    private CalendarPlannerViewModel? _observed;
    private Window? _window;
    private DispatcherOperation? _focusOperation;
    private CalendarScheduledItemViewModel? _moveItem;
    private Button? _moveLauncher;
    private bool _moveCommitted, _extentQueued;
    private CalendarShape _shape = CalendarShape.Week;
    public Calendar CalendarControl => PlannerCalendar;
    private CalendarPlannerViewModel? Planner => DataContext as CalendarPlannerViewModel;

    public CalendarPlannerView()
    {
        InitializeComponent();
        UiMotion.AttachPopupOpenAnimation(MovePopup);
        MovePopupCard.PreviewKeyDown += (_, e) => { if (e.Key == Key.Escape) { MovePopup.IsOpen = false; e.Handled = true; } };
        Arrange();
        SizeChanged += (_, _) => WeekStrip.FitCard(ActualWidth);
        Loaded += LoadedView; Unloaded += UnloadedView; DataContextChanged += Context;
    }

    public CalendarShape Shape
    {
        get => _shape;
        set
        {
            if (_shape == value) return;
            var slides = _shape != CalendarShape.Side && value != CalendarShape.Side;
            _shape = value;
            // Between week and month the card grows in its place; at the side it is another page altogether.
            if (slides) Extent.ChangeContent(Arrange); else Arrange();
        }
    }
    private void Arrange()
    {
        var side = _shape == CalendarShape.Side;
        WeekPart.Visibility = _shape == CalendarShape.Week ? Visibility.Visible : Visibility.Collapsed;
        MonthPart.Visibility = _shape == CalendarShape.Week ? Visibility.Collapsed : Visibility.Visible;
        ListsLine.Visibility = side ? Visibility.Visible : Visibility.Collapsed;
        ListColumn.Width = side ? new GridLength(0) : new GridLength(1, GridUnitType.Star);
        Grid.SetRow(Lists, side ? 1 : 0);
        Grid.SetColumn(Lists, side ? 0 : 1);
        Lists.Margin = side ? default : new Thickness(34, 8, 0, 0);
    }

    private void Context(object sender, DependencyPropertyChangedEventArgs e) { if (IsLoaded) Observe(); }
    private void LoadedView(object s, RoutedEventArgs e)
    {
        Planner?.RefreshToday(); Observe();
        _window = Window.GetWindow(this);
        if (_window is not null) _window.Activated += WindowActivated;
    }
    private void WindowActivated(object? sender, EventArgs e) { if (IsVisible) Planner?.RefreshToday(); }
    private void UnloadedView(object s, RoutedEventArgs e)
    {
        if (_window is not null) _window.Activated -= WindowActivated;
        _window = null;
        if (_observed is not null) _observed.PropertyChanged -= Changed;
        _observed = null;
        _focusOperation?.Abort(); _focusOperation = null;
        _moveCommitted = true; MovePopup.IsOpen = false; _moveItem = null; _moveLauncher = null;
        SurfaceMotion.Stop(DayPart); DayPart.Opacity = 1;
        UiMotion.ChannelTranslate(DayPart, MotionChannel.Presence).Y = 0;
        SurfaceMotion.Stop(FeedbackHost);
    }
    private void Observe()
    {
        RefreshCulture();
        if (_observed is not null) _observed.PropertyChanged -= Changed;
        _observed = Planner;
        if (_observed is not null) _observed.PropertyChanged += Changed;
        ShowFeedback(true);
    }
    private void RefreshCulture()
    {
        Language = System.Windows.Markup.XmlLanguage.GetLanguage(System.Globalization.CultureInfo.CurrentCulture.IetfLanguageTag);
        MovePopupCard.Language = Language;
    }
    private void Changed(object? s, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(CalendarPlannerViewModel.FirstDayOfWeek): RefreshCulture(); break;
            case nameof(CalendarPlannerViewModel.HasFeedback): ShowFeedback(false); break;
            case nameof(CalendarPlannerViewModel.FeedbackMessage) when Planner?.HasFeedback == true:
                UIElementAutomationPeer.CreatePeerForElement(FeedbackText)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
                break;
            case nameof(CalendarPlannerViewModel.LaterRows): FollowRows(); break;
            case nameof(CalendarPlannerViewModel.SelectedDate): PlannerCalendar.DisplayMode = CalendarMode.Month; PresentDay(); break;
        }
    }
    /// <summary>The card slides to the height its lists now need.</summary>
    private void FollowRows()
    {
        if (_extentQueued || _shape == CalendarShape.Week || !IsVisible || UiMotion.SuppressChildEntrances) return;
        _extentQueued = true;
        // Once the lists have their new rows, and before they are laid out.
        Dispatcher.BeginInvoke(() => { _extentQueued = false; if (IsLoaded) Extent.ChangeContent(() => { }); }, DispatcherPriority.DataBind);
    }
    private void PresentDay()
    {
        if (UiMotion.SuppressChildEntrances || !IsVisible) return;
        SurfaceMotion.Stop(DayPart, MotionChannel.Presence); DayPart.Opacity = .4;
        var translate = UiMotion.ChannelTranslate(DayPart, MotionChannel.Presence); translate.Y = MotionPolicy.Spatial ? 4 : 0;
        SurfaceMotion.AnimateTracks(DayPart, MotionChannel.Presence,
            [new(DayPart, OpacityProperty, 1), new(translate, TranslateTransform.YProperty, 0, true)], 220, UiMotion.InOutSine);
    }
    private void ShowFeedback(bool instant)
    {
        var visible = Planner?.HasFeedback == true;
        if (visible == (FeedbackHost.Visibility == Visibility.Visible)) return;
        void Place() => FeedbackHost.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
        if (instant) Place(); else Extent.ChangeContent(Place);
        SurfaceMotion.AnimateTracks(FeedbackHost, MotionChannel.Presence, [new(FeedbackHost, OpacityProperty, visible ? 1 : 0)], 140, UiMotion.InOutSine, instant: instant);
    }

    private void PreviousWeek_Click(object s, RoutedEventArgs e) => StepWeek(-7);
    private void NextWeek_Click(object s, RoutedEventArgs e) => StepWeek(7);
    private void StepWeek(int days) { if (Planner is { } planner) planner.DisplayedDate = planner.DisplayedDate.AddDays(days); }
    private void OpenMonth_Click(object s, RoutedEventArgs e) { if (Planner is { } planner) planner.IsMonthOpen = true; }
    private void Upcoming_Click(object s, RoutedEventArgs e) { if (Planner is { } planner) planner.ShowsPast = false; }
    private void ShowMore_Click(object s, RoutedEventArgs e) => Planner?.ShowMoreLater();

    private void Send(CalendarPlannerAction action, CalendarScheduledItemViewModel? item = null, DateTime? destination = null, Button? launcher = null)
    {
        var place = launcher is null ? -1 : MoreButtons().IndexOf(launcher);
        RaiseEvent(new CalendarPlannerRequestEventArgs(action, item, Planner?.SelectedDate ?? DateTime.Today, destination) { RoutedEvent = RequestEvent });
        if (action is CalendarPlannerAction.Move or CalendarPlannerAction.Remove or CalendarPlannerAction.Undo) FocusNear(launcher, place);
    }
    private List<Button> MoreButtons() => [.. Descendants(Card).OfType<Button>().Where(button => button.Name == "ReminderMoreButton" && button.IsVisible)];
    /// <summary>The keyboard stays where it was: on the reminder that took the changed one's place, or on the calendar.</summary>
    private void FocusNear(Button? launcher, int place)
    {
        _focusOperation?.Abort();
        _focusOperation = Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            _focusOperation = null;
            if (!IsLoaded) return;
            if (launcher is { IsLoaded: true, IsVisible: true, IsEnabled: true }) { launcher.Focus(); return; }
            var rows = MoreButtons();
            if (rows.Count > 0) rows[Math.Clamp(place, 0, rows.Count - 1)].Focus();
            else if (_shape == CalendarShape.Week) WeekStrip.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
            else PlannerCalendar.Focus();
        });
    }
    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i); yield return child;
            foreach (var descendant in Descendants(child)) yield return descendant;
        }
    }
    private void Undo_Click(object s, RoutedEventArgs e) => Send(CalendarPlannerAction.Undo, launcher: UndoButton);
    private void Dismiss_Click(object s, RoutedEventArgs e) { Send(CalendarPlannerAction.DismissRecovery); FocusNear(null, 0); }
    private void Open_Click(object s, RoutedEventArgs e) { if (s is FrameworkElement { Tag: CalendarScheduledItemViewModel item }) Send(CalendarPlannerAction.Open, item); }
    private void More_Click(object s, RoutedEventArgs e) { OpenMenu((Button)s); e.Handled = true; }
    private void Row_ContextMenuOpening(object s, ContextMenuEventArgs e)
    {
        e.Handled = true;
        if (Descendants((DependencyObject)s).OfType<Button>().FirstOrDefault() is { } more) OpenMenu(more);
    }
    private void OpenMenu(Button button)
    {
        if (button.Tag is not CalendarScheduledItemViewModel item) return;
        var today = DateTime.Today;
        new MoreMenu()
            .Add(AppIconKind.Edit, "CalendarEditSchedule", () => Send(CalendarPlannerAction.Edit, item))
            .Sub(AppIconKind.Schedule, "CalendarMoveTo", null, menu => menu
                .Add(AppIconKind.Schedule, "PremiumToday", () => Send(CalendarPlannerAction.Move, item, today, button), enabled: item.ScheduledAt.Date != today)
                .Add(AppIconKind.Schedule, "PremiumTomorrow", () => Send(CalendarPlannerAction.Move, item, today.AddDays(1), button), enabled: item.ScheduledAt.Date != today.AddDays(1))
                .Add(AppIconKind.Schedule, "CalendarChooseMoveDate", () => { if (IsLoaded && button.IsLoaded) ShowMoveChooser(item, button); }))
            .Add(AppIconKind.Schedule, "CalendarManageSchedules", () => Send(CalendarPlannerAction.Manage, item))
            .Line()
            .Add(AppIconKind.Delete, "CalendarRemoveSchedule", () => Send(CalendarPlannerAction.Remove, item, launcher: button), danger: true)
            .Open(button);
    }
    private void ShowMoveChooser(CalendarScheduledItemViewModel item, Button launcher)
    {
        _moveItem = item; _moveLauncher = launcher; _moveCommitted = false;
        MovePopup.PlacementTarget = launcher;
        MoveReminderDetails.Text = item.TimeText + " \u00b7 " + item.Title;
        MoveReminderDetails.ToolTip = MoveReminderDetails.Text;
        MoveCalendar.SelectedDate = item.ScheduledAt.Date; MoveCalendar.DisplayDate = item.ScheduledAt.Date;
        MoveCalendar.DisplayMode = CalendarMode.Month; ConfirmMoveButton.IsEnabled = false;
        MovePopup.IsOpen = true;
    }
    private void MovePopup_Opened(object s, EventArgs e)
    {
        MoveCalendar.UpdateLayout();
        var selected = Descendants(MoveCalendar).OfType<System.Windows.Controls.Primitives.CalendarDayButton>().FirstOrDefault(day => day.IsSelected);
        if (selected is not null) selected.Focus(); else MoveCalendar.Focus();
    }
    private void MovePopup_Closed(object s, EventArgs e)
    {
        if (!_moveCommitted && IsLoaded) _moveLauncher?.Focus();
        _moveItem = null; _moveLauncher = null;
    }
    private void MoveDate_Selected(object s, SelectionChangedEventArgs e)
    { if (ConfirmMoveButton is not null) ConfirmMoveButton.IsEnabled = _moveItem is not null && MoveCalendar.SelectedDate.HasValue && MoveCalendar.SelectedDate.Value.Date != _moveItem.ScheduledAt.Date; }
    private void MoveCancel_Click(object s, RoutedEventArgs e) => MovePopup.IsOpen = false;
    private void MoveConfirm_Click(object s, RoutedEventArgs e)
    {
        if (_moveItem is null || MoveCalendar.SelectedDate is not { } date || date.Date == _moveItem.ScheduledAt.Date) return;
        _moveCommitted = true;
        Send(CalendarPlannerAction.Move, _moveItem, date.Date, _moveLauncher);
        MovePopup.IsOpen = false;
    }
}
