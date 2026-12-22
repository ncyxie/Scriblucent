using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using Scriblucent.Animations;
using Scriblucent.Controls;
using Scriblucent.Library;
using Scriblucent.Services;
using Scriblucent.ViewModels;

namespace Scriblucent.Views.Dashboards;

/// <summary>
/// The dashboard of flashcards, quizzes or mind maps: one page, shown once for each. What differs is
/// its words (<see cref="DashboardWords"/>) and its look (the kind's dictionary in Looks), which the
/// page reads as resources; everything on it is its library's.
/// </summary>
public partial class LibraryDashboardPage : UserControl
{
    protected override System.Windows.Automation.Peers.AutomationPeer OnCreateAutomationPeer() => new GroupAutomationPeer(this, System.Windows.Automation.Peers.AutomationControlType.Pane);

    public static readonly DependencyProperty LibraryProperty = DependencyProperty.Register(nameof(Library), typeof(object), typeof(LibraryDashboardPage));

    private EditorDocumentKind Kind { get; }

    /// <summary>The words and the look are there before the markup is read, which asks for them.</summary>
    public LibraryDashboardPage(EditorDocumentKind kind)
    {
        Kind = kind;
        foreach (var (name, key) in kind.Words().All) Resources["Words." + name] = new PropertyPath($"[{key}]");
        Resources["Look.Icon"] = kind.Icon();
        Resources["Look.Scope"] = kind.Scope();
        Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri($"/Scriblucent;component/Views/Dashboards/Looks/{kind.Dashboard()}.xaml", UriKind.Relative) });
        InitializeComponent();
        DataContextChanged += (_, e) => SetValue(LibraryProperty, (e.NewValue as MainViewModel)?.LibraryOf(Kind));
    }

    internal IDocumentLibrary? Library => GetValue(LibraryProperty) as IDocumentLibrary;
    private MainViewModel? Model => DataContext as MainViewModel;
    private MainWindow? Host => Window.GetWindow(this) as MainWindow;

    // ---- New ones ----------------------------------------------------------------------------------

    private void Create_Click(object sender, RoutedEventArgs e) => Host?.CreateDashboardItem(Kind);
    private void Import_Click(object sender, RoutedEventArgs e) => Host?.ImportDashboardItems(Kind);

    // ---- Sections ----------------------------------------------------------------------------------

    private void ToggleRecent_Click(object sender, RoutedEventArgs e) { if (Model is { } vm) vm.IsRecentSectionExpanded = !vm.IsRecentSectionExpanded; }
    private void ToggleCalendar_Click(object sender, RoutedEventArgs e) { if (Model is { } vm) vm.IsCalendarSectionExpanded = !vm.IsCalendarSectionExpanded; }
    private void ToggleSection_Click(object sender, RoutedEventArgs e) { if (Library is { } library) library.IsSectionExpanded = !library.IsSectionExpanded; }
    private void ToggleGroups_Click(object sender, RoutedEventArgs e) { if (Library is { } library) library.IsGroupsExpanded = !library.IsGroupsExpanded; }
    private void ToggleUngrouped_Click(object sender, RoutedEventArgs e) { if (Library is { } library) library.IsUngroupedExpanded = !library.IsUngroupedExpanded; }
    private void CalendarFirst_Click(object sender, RoutedEventArgs e) => Host?.SwapCalendarAndDashboard(Kind, calendarFirst: true);
    private void CalendarLast_Click(object sender, RoutedEventArgs e) => Host?.SwapCalendarAndDashboard(Kind, calendarFirst: false);
    private void GroupsFirst_Click(object sender, RoutedEventArgs e) => Host?.SwapGroupsAndUngrouped(Kind, groupsFirst: true);
    private void UngroupedFirst_Click(object sender, RoutedEventArgs e) => Host?.SwapGroupsAndUngrouped(Kind, groupsFirst: false);

    // ---- Cards -------------------------------------------------------------------------------------

    private void Recent_Click(object sender, RoutedEventArgs e) => Host?.OpenDashboardItem((sender as FrameworkElement)?.Tag, MainWindow.OpensBehind);
    private void Card_Press(object sender, MouseButtonEventArgs e) => Host?.DashboardListing_PreviewMouseLeftButtonDown(sender, e);
    private void Card_Move(object sender, MouseEventArgs e) => Host?.DashboardListing_PreviewMouseMove(sender, e);
    private void Card_Release(object sender, MouseButtonEventArgs e) => Host?.DashboardListing_MouseLeftButtonUp(sender, e);

    /// <summary>A card's menu is made as it opens: here beside the pointer, below from its ⋯.</summary>
    private void CardMenu_Opening(object sender, ContextMenuEventArgs e)
    {
        if (sender is FrameworkElement { Tag: ILibraryItem item, ContextMenu: { } menu }) Host?.FillItemMenu(menu, item);
    }

    private void CardMenu_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: ILibraryItem item } button || Host is not { } host) return;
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

    private void GroupColors_Opening(object sender, ContextMenuEventArgs e) => GroupActionMenu.FillColors(sender);
    private void GroupColors_Click(object sender, RoutedEventArgs e) => GroupActionMenu.OpenColors(sender);
    private void GroupMenu_Opening(object sender, ContextMenuEventArgs e) => GroupActionMenu.FillActions(sender);
    private void GroupMenu_Click(object sender, RoutedEventArgs e) => GroupActionMenu.OpenActions(sender);

    private void Group_DragOver(object sender, DragEventArgs e) => Host?.DashboardGroupBorder_PreviewDragOver(sender, e);
    private void Group_DragLeave(object sender, DragEventArgs e) => Host?.DashboardGroupBorder_PreviewDragLeave(sender, e);
    private void Group_Drop(object sender, DragEventArgs e) => Host?.DashboardGroupBorder_PreviewDrop(sender, e);
    private void Ungrouped_DragOver(object sender, DragEventArgs e) => Host?.DashboardUngroupedDropZone_DragOver(sender, e);
    private void Ungrouped_DragLeave(object sender, DragEventArgs e) => Host?.DashboardUngroupedDropZone_DragLeave(sender, e);
    private void Ungrouped_Drop(object sender, DragEventArgs e) => Host?.DashboardUngroupedDropZone_Drop(sender, e);
}

// The window's markup names the three.
public sealed class FlashcardsDashboardPage() : LibraryDashboardPage(EditorDocumentKind.Flashcards);
public sealed class QuizzesDashboardPage() : LibraryDashboardPage(EditorDocumentKind.Quiz);
public sealed class MindMapsDashboardPage() : LibraryDashboardPage(EditorDocumentKind.MindMap);
