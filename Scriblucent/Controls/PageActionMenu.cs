using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;
using Scriblucent.Animations;
using Scriblucent.Localization;
using Scriblucent.ViewModels;

namespace Scriblucent.Controls;

/// <summary>A view that shows pages (the dashboard, the pages tree) and runs their menu.</summary>
internal interface IPageActionHost
{
    /// <summary>The window the action's dialogs belong to.</summary>
    Window? DialogOwner { get; }

    bool IsDashboard { get; }

    /// <summary>Runs what this view does its own way; false leaves the action to the shared path.</summary>
    bool RunOwn(PageAction action, NoteCardViewModel page, FrameworkElement target);

    /// <summary>After a shared action changed the library.</summary>
    void Changed();
}

/// <summary>
/// A page's menu, built from <see cref="PageActionCatalog"/> for whichever view asked, and the
/// actions both views do the same way.
/// </summary>
internal static class PageActionMenu
{
    internal static void Open(MainViewModel vm, IPageActionHost host, NoteCardViewModel page, FrameworkElement target, PlacementMode placement)
        => UiMotion.OpenContextMenu(Build(vm, host, page, target), target, placement);

    internal static ContextMenu Build(MainViewModel vm, IPageActionHost host, NoteCardViewModel page, FrameworkElement target)
    {
        var menu = new ContextMenu();
        // The dashboard's lists add their reorder steps under the page's own items.
        if (host.IsDashboard) Behaviors.ItemReorderBehavior.SetMenuActions(menu, true);
        var id = page.Document.Id;
        var favorite = page.Document.IsPinned;
        foreach (var group in PageActionCatalog.Menu(PageActionCatalog.IsGroupedPage(page.Document), host.IsDashboard))
        {
            if (menu.Items.Count > 0) menu.Items.Add(new Separator());
            foreach (var action in group)
            {
                var item = new MenuItem { Header = LocalizationService.GetString(PageActionCatalog.HeaderKey(action, favorite)) };
                // After the menu has closed and given the keyboard back.
                item.Click += (_, _) => target.Dispatcher.BeginInvoke(() => Run(vm, host, action, id, target), DispatcherPriority.Input);
                menu.Items.Add(item);
            }
        }
        return menu;
    }

    internal static void Run(MainViewModel vm, IPageActionHost host, PageAction action, Guid id, FrameworkElement target)
    {
        if (vm.FindNoteById(id) is not { } page) return;
        var owner = host.DialogOwner;
        try
        {
            if (host.RunOwn(action, page, target)) return;
            switch (action)
            {
                case PageAction.Favorite:
                    vm.TreeSetFavorite(id, !page.Document.IsPinned);
                    break;
                case PageAction.MoveTo:
                    Views.PageMoveDialog.Show(vm, [id], owner);
                    break;
                case PageAction.RemoveFromGroup:
                    page.RemoveFromGroupCommand.Execute(null);
                    break;
                case PageAction.Duplicate:
                    vm.DuplicatePages([id]);
                    break;
                case PageAction.Export:
                    Export(vm, page, owner);
                    return;
                case PageAction.Info:
                    Dashboard()?.ShowNoteInfo(page, owner);
                    return;
                case PageAction.Schedule:
                    // The schedule panel is the dashboard's: it comes forward with it open.
                    if (Dashboard() is { } dashboard)
                    {
                        if (dashboard.WindowState == WindowState.Minimized) dashboard.WindowState = WindowState.Normal;
                        dashboard.Activate();
                        dashboard.OpenNoteSchedule(page);
                    }
                    return;
                default:
                    return;
            }
            host.Changed();
        }
        catch (Exception error) when (error is System.IO.IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            ShowError(owner, error);
        }
    }

    private static MainWindow? Dashboard() => Application.Current?.MainWindow as MainWindow;

    internal static void ShowError(Window? owner, Exception error)
        => ModernDialog.ShowError(owner ?? Dashboard(), LocalizationService.GetString("Error"), error.Message);

    private static async void Export(MainViewModel vm, NoteCardViewModel page, Window? owner)
    {
        var picker = new Microsoft.Win32.SaveFileDialog { Filter = "Scriblucent pages|*.zip", FileName = Services.SelectionExportService.SafeName(page.Title) + ".zip" };
        if (picker.ShowDialog(owner) != true) return;
        try { await vm.ExportPageBranchAsync(page.Document.Id, picker.FileName); }
        catch (Exception error) when (error is System.IO.IOException or InvalidOperationException or UnauthorizedAccessException) { ShowError(owner, error); }
    }
}
