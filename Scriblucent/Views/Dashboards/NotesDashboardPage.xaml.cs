using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Scriblucent.Controls;

namespace Scriblucent.Views.Dashboards;

public partial class NotesDashboardPage : UserControl
{
    protected override System.Windows.Automation.Peers.AutomationPeer OnCreateAutomationPeer() => new GroupAutomationPeer(this, System.Windows.Automation.Peers.AutomationControlType.Pane);

    public NotesDashboardPage()
    {
        InitializeComponent();
    }

    private MainWindow? Host => Window.GetWindow(this) as MainWindow;

    private void GroupBorder_DragLeave(object sender, DragEventArgs e)
        => Host?.GroupBorder_DragLeave(sender, e);
    private void GroupBorder_DragOver(object sender, DragEventArgs e)
        => Host?.GroupBorder_DragOver(sender, e);
    private void GroupBorder_Drop(object sender, DragEventArgs e)
        => Host?.GroupBorder_Drop(sender, e);
    private void CreateNoteButton_Click(object sender, RoutedEventArgs e)
        => Host?.CreateNoteButton_Click(sender, e);
    private void ImportButton_Click(object sender, RoutedEventArgs e)
        => Host?.ImportButton_Click(sender, e);
    private void MoveCalendarDownButton_Click(object sender, RoutedEventArgs e)
        => Host?.MoveCalendarDownButton_Click(sender, e);
    private void MoveCalendarUpButton_Click(object sender, RoutedEventArgs e)
        => Host?.MoveCalendarUpButton_Click(sender, e);
    private void MoveDashboardContentDownButton_Click(object sender, RoutedEventArgs e)
        => Host?.MoveDashboardContentDownButton_Click(sender, e);
    private void MoveDashboardContentUpButton_Click(object sender, RoutedEventArgs e)
        => Host?.MoveDashboardContentUpButton_Click(sender, e);
    private void MoveGroupsDownButton_Click(object sender, RoutedEventArgs e)
        => Host?.MoveGroupsDownButton_Click(sender, e);
    private void MoveGroupsUpButton_Click(object sender, RoutedEventArgs e)
        => Host?.MoveGroupsUpButton_Click(sender, e);
    private void MoveUngroupedDownButton_Click(object sender, RoutedEventArgs e)
        => Host?.MoveUngroupedDownButton_Click(sender, e);
    private void MoveUngroupedUpButton_Click(object sender, RoutedEventArgs e)
        => Host?.MoveUngroupedUpButton_Click(sender, e);
    private void NotesScrollViewer_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
        => Host?.NotesScrollViewer_PreviewMouseWheel(sender, e);
    private void RecentNoteButton_Click(object sender, RoutedEventArgs e)
        => Host?.RecentNoteButton_Click(sender, e);
    private void ToggleCalendarSectionButton_Click(object sender, RoutedEventArgs e)
        => Host?.ToggleCalendarSectionButton_Click(sender, e);
    private void ToggleGroupsSectionButton_Click(object sender, RoutedEventArgs e)
        => Host?.ToggleGroupsSectionButton_Click(sender, e);
    private void ToggleNotesDashboardSectionButton_Click(object sender, RoutedEventArgs e)
        => Host?.ToggleNotesDashboardSectionButton_Click(sender, e);
    private void ToggleRecentSectionButton_Click(object sender, RoutedEventArgs e)
        => Host?.ToggleRecentSectionButton_Click(sender, e);
    private void ToggleUngroupedSectionButton_Click(object sender, RoutedEventArgs e)
        => Host?.ToggleUngroupedSectionButton_Click(sender, e);
    private void UngroupedDropZone_DragLeave(object sender, DragEventArgs e)
        => Host?.UngroupedDropZone_DragLeave(sender, e);
    private void UngroupedDropZone_DragOver(object sender, DragEventArgs e)
        => Host?.UngroupedDropZone_DragOver(sender, e);
    private void UngroupedDropZone_Drop(object sender, DragEventArgs e)
        => Host?.UngroupedDropZone_Drop(sender, e);

    private void GroupColors_Opening(object sender, ContextMenuEventArgs e) => GroupActionMenu.FillColors(sender);
    private void GroupColors_Click(object sender, RoutedEventArgs e) => GroupActionMenu.OpenColors(sender);
    private void GroupMenu_Opening(object sender, ContextMenuEventArgs e) => GroupActionMenu.FillActions(sender);
    private void GroupMenu_Click(object sender, RoutedEventArgs e) => GroupActionMenu.OpenActions(sender);
}
