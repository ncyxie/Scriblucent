using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using Scriblucent.Animations;
using Scriblucent.Controls;
using Scriblucent.Icons;
using Scriblucent.Library;
using Scriblucent.Localization;
using Scriblucent.Services;
using Scriblucent.ViewModels;

namespace Scriblucent.Views.Dashboards;

/// <summary>
/// A dashboard: one page, shown once for each kind of document. What differs is its words
/// (<see cref="DashboardWords"/>), what stands on its cards (the kind's dictionary in Looks) and where
/// its documents come from; the page reads all three as resources.
/// </summary>
public partial class DashboardPage : UserControl
{
    /// <summary>The calendar's column beside the cards, and from how wide a page it stands there.</summary>
    internal const double CalendarColumnWidth = 314;
    private const double SideFrom = 1318, SideUntil = 1278;

    protected override System.Windows.Automation.Peers.AutomationPeer OnCreateAutomationPeer() => new GroupAutomationPeer(this, System.Windows.Automation.Peers.AutomationControlType.Pane);

    /// <summary>What the page shows: a library, or for notes the main view model.</summary>
    public static readonly DependencyProperty SourceProperty = DependencyProperty.Register(nameof(Source), typeof(object), typeof(DashboardPage));
    public object? Source { get => GetValue(SourceProperty); set => SetValue(SourceProperty, value); }

    // Where the page finds each thing: in a library, and what notes call the same.
    private static readonly (string Name, string Library, string Notes)[] Paths =
    [
        ("Recent", "Recent", "RecentNotes"), ("RecentCount", "Recent.Count", "RecentNotes.Count"),
        ("Groups", "Groups", "NoteGroups"), ("HasGroups", "HasGroups", "HasGroups"),
        ("GroupsVisible", "IsGroupsVisible", "IsGroupsSectionVisible"), ("GroupsFirst", "GroupsFirst", "IsGroupsFirst"),
        ("View", "View", "NotesView"), ("HasUngrouped", "HasUngrouped", "HasUngroupedNotes"),
        ("UngroupedVisible", "IsUngroupedVisible", "IsUngroupedSectionVisible"), ("UngroupedExpanded", "IsUngroupedExpanded", "IsUngroupedSectionExpanded"),
        ("ShowsContent", "ShowsContent", "ShouldShowNotesDashboardContent"), ("ShowsEmpty", "ShowsEmpty", "ShowNotesEmptyDashboard"),
        ("EmptyPrompt", "EmptyPrompt", "NotesEmptyPrompt"),
    ];

    private readonly EditorDocumentKind _kind;
    private readonly TextBlock _shapeWord = new() { VerticalAlignment = VerticalAlignment.Center };
    private readonly AppIcon _shapeArrow = new() { Width = 14, Height = 14, Margin = new Thickness(4, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
    private CalendarPlannerViewModel? _planner;

    /// <summary>Everything the markup asks for is there before it is read.</summary>
    protected DashboardPage(EditorDocumentKind kind)
    {
        _kind = kind;
        var notes = kind == EditorDocumentKind.Note;
        foreach (var (name, key) in kind.Words().All) Resources["Words." + name] = new PropertyPath($"[{key}]");
        foreach (var (name, library, note) in Paths) Resources["Data." + name] = new PropertyPath("Source." + (notes ? note : library));
        var items = notes ? nameof(NoteGroupViewModel.Notes) : nameof(LibraryGroupViewModel.Items);
        Resources["Data.GroupItems"] = new PropertyPath(items);
        Resources["Data.GroupCount"] = new PropertyPath(items + ".Count");
        Resources["Look.Icon"] = kind.Icon();
        Resources["Look.Scope"] = kind.Scope();
        Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri($"/Scriblucent;component/Views/Dashboards/Looks/{kind.Dashboard()}.xaml", UriKind.Relative) });
        InitializeComponent();
        Resources["Card"] = Resources[notes ? "NoteCard" : "ItemCard"];
        var shape = new StackPanel { Orientation = Orientation.Horizontal };
        shape.Children.Add(_shapeWord); shape.Children.Add(_shapeArrow);
        CalendarShapeButton.Content = shape;
        ShapeCalendar();
        DataContextChanged += (_, _) => Follow();
        SizeChanged += (_, e) => { if (e.WidthChanged && Host?.IsSidebarSliding != true) PlaceCalendar(); };
    }

    private MainViewModel? Model => DataContext as MainViewModel;
    private IDocumentLibrary? Library => Source as IDocumentLibrary;
    private MainWindow? Host => Window.GetWindow(this) as MainWindow;

    private void Follow()
    {
        Source = _kind == EditorDocumentKind.Note ? Model : Model?.LibraryOf(_kind);
        if (_planner is not null) _planner.PropertyChanged -= PlannerChanged;
        _planner = Model?.CalendarPlanner;
        if (_planner is not null) _planner.PropertyChanged += PlannerChanged;
        ShapeCalendar();
    }

    // ---- New ones ----------------------------------------------------------------------------------

    private void Create_Click(object sender, RoutedEventArgs e) => Host?.CreateDashboardItem(_kind);
    private void Import_Click(object sender, RoutedEventArgs e) => Host?.ImportDashboardItems(_kind);

    // ---- Recent ------------------------------------------------------------------------------------

    private void RecentNewer_Click(object sender, RoutedEventArgs e) => RecentRow.In(RecentStrip)?.Turn(-1);
    private void RecentOlder_Click(object sender, RoutedEventArgs e) => RecentRow.In(RecentStrip)?.Turn(1);

    /// <summary>The arrows are there when more cards are than fit, each while there is something its way.</summary>
    private void RecentStrip_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        RecentNewer.Visibility = RecentOlder.Visibility = RecentStrip.ScrollableWidth > 1 ? Visibility.Visible : Visibility.Collapsed;
        RecentNewer.IsEnabled = RecentStrip.HorizontalOffset > 1;
        RecentOlder.IsEnabled = RecentStrip.HorizontalOffset < RecentStrip.ScrollableWidth - 1;
    }

    // ---- The calendar ------------------------------------------------------------------------------

    /// <summary>Whether the calendar stands in its column beside the cards.</summary>
    internal bool CalendarAtSide { get; private set; }

    /// <summary>Whether a page this wide has the calendar at its side. It leaves a little later than it
    /// comes, so a window held near the edge does not make it jump.</summary>
    internal static bool StandsAtSide(double width, bool now) => width >= (now ? SideUntil : SideFrom);

    /// <summary>Puts the calendar where the page's width has room for it.</summary>
    internal void PlaceCalendar()
    {
        if (ActualWidth <= 0 || StandsAtSide(ActualWidth, CalendarAtSide) == CalendarAtSide) return;
        CalendarAtSide = !CalendarAtSide;
        if (CalendarAtSide)
        {
            Sections.Children.Remove(CalendarSectionContainer);
            CalendarSide.Content = CalendarSectionContainer;
            CalendarSide.SetBinding(VisibilityProperty, new Binding(nameof(MainViewModel.IsCalendarSectionVisible)) { Converter = (IValueConverter)FindResource("BoolToVis") });
            CalendarSectionContainer.Width = CalendarColumnWidth;
            CalendarSectionContainer.Margin = new Thickness(0, 0, 0, 112);
            CalendarHeading.Margin = new Thickness(8, 0, 12, 0);
            CalendarSectionBodySurface.Margin = new Thickness(12, 4, 12, 14);
        }
        else
        {
            CalendarSide.Content = null;
            CalendarSide.Visibility = Visibility.Collapsed;
            CalendarSectionContainer.ClearValue(WidthProperty);
            CalendarSectionContainer.ClearValue(MarginProperty);
            CalendarHeading.ClearValue(MarginProperty);
            CalendarSectionBodySurface.Margin = new Thickness(8, 4, 8, 14);
            Sections.Children.Insert(0, CalendarSectionContainer);
        }
        ShapeCalendar();
    }

    private void PlannerChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(CalendarPlannerViewModel.IsMonthOpen)) ShapeCalendar();
    }

    private void ShapeCalendar()
    {
        var month = _planner?.IsMonthOpen == true;
        CalendarSectionBodySurface.Shape = CalendarAtSide ? CalendarShape.Side : month ? CalendarShape.Month : CalendarShape.Week;
        CalendarShapeButton.Visibility = CalendarAtSide ? Visibility.Collapsed : Visibility.Visible;
        _shapeWord.SetBinding(TextBlock.TextProperty, new Binding(month ? "[CalendarOneWeek]" : "[CalendarWholeMonth]") { Source = LocalizationProvider.Instance });
        _shapeArrow.Kind = month ? AppIconKind.ChevronUp : AppIconKind.ChevronDown;
    }

    private void CalendarShape_Click(object sender, RoutedEventArgs e) { if (_planner is { } planner) planner.IsMonthOpen = !planner.IsMonthOpen; }

    private void CalendarAdd_Click(object sender, RoutedEventArgs e)
        => RaiseEvent(new CalendarPlannerRequestEventArgs(CalendarPlannerAction.Add, null, _planner?.SelectedDate ?? DateTime.Today) { RoutedEvent = CalendarPlannerView.RequestEvent });

    // ---- The headings' menus -----------------------------------------------------------------------

    private void RecentMenu_Click(object sender, RoutedEventArgs e)
        => Open(new MoreMenu().Add(AppIconKind.EyeOff, "HideSection", () => { if (Model is { } vm) vm.IsRecentSectionVisible = false; }), sender);

    private void CalendarMenu_Click(object sender, RoutedEventArgs e)
    {
        if (Model is not { } vm || _planner is not { } planner) return;
        var labels = CalendarPlannerViewModel.FilterLabels;
        var menu = new MoreMenu()
            .Add(AppIconKind.Schedule, "CalendarGoToToday", planner.GoToToday)
            .Line()
            .Sub(AppIconKind.Filter, "CalendarShow", labels[planner.FilterIndex], choices =>
            {
                for (var i = 0; i < labels.Length; i++) { var index = i; choices.Choice(labels[i], i == planner.FilterIndex, () => planner.FilterIndex = index); }
            })
            .Switch(AppIconKind.History, "CalendarPastReminders", planner.ShowsPast, on =>
            {
                planner.ShowsPast = on;
                // The week has no list to show them in.
                if (on) planner.IsMonthOpen = true;
            })
            .Line();
        if (!CalendarAtSide) AddMoves(menu, vm.IsCalendarFirst, first => Host?.SwapCalendarAndDashboard(_kind, first));
        Open(menu.Add(AppIconKind.EyeOff, "HideSection", () => vm.IsCalendarSectionVisible = false), sender);
    }

    private void UngroupedMenu_Click(object sender, RoutedEventArgs e)
    {
        if (Model is not { } vm) return;
        var menu = new MoreMenu();
        if (GroupsSectionContainer.Visibility == Visibility.Visible)
            AddMoves(menu, !(Library?.GroupsFirst ?? vm.IsGroupsFirst), first => Host?.SwapGroupsAndUngrouped(_kind, groupsFirst: !first));
        Open(menu.Add(AppIconKind.EyeOff, "HideSection", () => { if (Library is { } library) library.IsUngroupedVisible = false; else vm.IsUngroupedSectionVisible = false; }), sender);
    }

    /// <summary>A section stands before its neighbour or after it: the two ways are both there, the one it has greyed.</summary>
    private static void AddMoves(MoreMenu menu, bool first, Action<bool> place) => menu
        .Add(AppIconKind.ArrowUp, "MoveUp", () => place(true), enabled: !first)
        .Add(AppIconKind.ArrowDown, "MoveDown", () => place(false), enabled: first)
        .Line();

    private static void Open(MoreMenu menu, object button) => menu.Open((Button)button);

    // ---- Cards -------------------------------------------------------------------------------------

    private void Recent_Click(object sender, RoutedEventArgs e) => Host?.OpenDashboardItem((sender as FrameworkElement)?.Tag, MainWindow.OpensBehind);
    private void Card_Press(object sender, MouseButtonEventArgs e) => Host?.DashboardListing_PreviewMouseLeftButtonDown(sender, e);
    private void Card_Move(object sender, MouseEventArgs e) => Host?.DashboardListing_PreviewMouseMove(sender, e);
    private void Card_Release(object sender, MouseButtonEventArgs e) => Host?.DashboardListing_MouseLeftButtonUp(sender, e);
    private void Cards_PreviewMouseWheel(object sender, MouseWheelEventArgs e) => Host?.DashboardScrollViewer_PreviewMouseWheel(sender, e);

    private void Favorite_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is ILibraryItem item) Library?.TogglePin(item);
        e.Handled = true;
    }

    /// <summary>A card's menu is made as it opens: here beside the pointer, below from its "...".</summary>
    private void CardMenu_Opening(object sender, ContextMenuEventArgs e)
    {
        if (sender is FrameworkElement { Tag: ILibraryItem item, ContextMenu: { } menu }) Host?.FillItemMenu(menu, item);
    }

    private void CardMenu_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: ILibraryItem item } button || Host is not { } host) return;
        for (var card = button.Parent as FrameworkElement; card is not null; card = card.Parent as FrameworkElement)
            if (card.ContextMenu is { } menu)
            {
                host.FillItemMenu(menu, item);
                UiMotion.OpenContextMenu(menu, button, PlacementMode.Bottom);
                break;
            }
        e.Handled = true;
    }

    // ---- Groups ------------------------------------------------------------------------------------

    private void GroupMenu_Click(object sender, RoutedEventArgs e) => GroupActionMenu.Open((Button)sender);
    private void GroupNew_Click(object sender, RoutedEventArgs e) => Host?.CreateDashboardItem(_kind, (sender as FrameworkElement)?.DataContext);

    private void Group_DragOver(object sender, DragEventArgs e) => Host?.DashboardGroupBorder_PreviewDragOver(sender, e);
    private void Group_DragLeave(object sender, DragEventArgs e) => Host?.DashboardGroupBorder_PreviewDragLeave(sender, e);
    private void Group_Drop(object sender, DragEventArgs e) => Host?.DashboardGroupBorder_PreviewDrop(sender, e);
    private void Ungrouped_DragOver(object sender, DragEventArgs e) => Host?.DashboardUngroupedDropZone_DragOver(sender, e);
    private void Ungrouped_DragLeave(object sender, DragEventArgs e) => Host?.DashboardUngroupedDropZone_DragLeave(sender, e);
    private void Ungrouped_Drop(object sender, DragEventArgs e) => Host?.DashboardUngroupedDropZone_Drop(sender, e);
}

// The window's markup names the four.
public sealed class NotesDashboardPage() : DashboardPage(EditorDocumentKind.Note);
public sealed class FlashcardsDashboardPage() : DashboardPage(EditorDocumentKind.Flashcards);
public sealed class QuizzesDashboardPage() : DashboardPage(EditorDocumentKind.Quiz);
public sealed class MindMapsDashboardPage() : DashboardPage(EditorDocumentKind.MindMap);
