using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Scriblucent.Controls;
using Scriblucent.Localization;
using Scriblucent.ViewModels;
using Scriblucent.Services;
using Scriblucent.Views;

namespace Scriblucent;

public partial class MainWindow
{
    private void InitializeDashboardSelection(MainViewModel vm)
    {
        DashboardSelectionDock.ScrollTarget = ResolveActiveDashboardScrollViewer();
        vm.DashboardSelection.Changed += SyncSelectionScrollTarget;
        void SyncSelectionScrollTarget() => DashboardSelectionDock.ScrollTarget = ResolveActiveDashboardScrollViewer();
        Closed += (_, _) => vm.DashboardSelection.Changed -= SyncSelectionScrollTarget;
        DashboardSelectionDock.Initialize(vm.DashboardSelection,
            () => DeleteSelectedMassButton_Click(this, new RoutedEventArgs()), BuildDashboardSelectionMenu,
            () => { if (vm.DuplicateSelectedNotesCommand.CanExecute(null)) vm.DuplicateSelectedNotesCommand.Execute(null); });
    }
    private void DashboardSelection_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.K && Keyboard.Modifiers == ModifierKeys.Control && !IsDashboardCovered) { e.Handled = true; GoToDocument(this); return; }
        // The keyboard falls back to the window when its card goes (trashed, or scrolled away).
        if (DataContext is not MainViewModel vm || e.OriginalSource is not DependencyObject source || IsDashboardCovered
            || !ReferenceEquals(source, this) && !ReferenceEquals(CollectionSelectionFrame.GetSelection(source), vm.DashboardSelection)) return;
        if (DashboardSelectionDock.HandleOperationKey(e)) return;
        if (vm.DashboardSelection.IsActive
            && EditorSelectionInput.HandleKey(e, vm.DashboardSelection, () => DeleteSelectedMassButton_Click(this, new RoutedEventArgs()))) return;
        DashboardItemKeyDown(vm, e);
    }
    /// <summary>The menu the side panel's selection has too, with the dashboard's grouping.</summary>
    private ContextMenu BuildDashboardSelectionMenu()
    {
        if (DataContext is not MainViewModel vm) return new ContextMenu();
        return ItemActionMenu.BuildSelection(vm, this, vm.ActiveKind, [.. vm.SelectedDashboardExportKeys().Select(key => key.Id)],
            [Item("MassSelectGroupSelected", vm.GroupSelectedNotesCommand), Item("MassSelectUngroupSelected", vm.RemoveSelectedFromGroupsCommand)]);
        static MenuItem Item(string key, ICommand command) => new() { Header = LocalizationService.GetString(key), Command = command };
    }
}
