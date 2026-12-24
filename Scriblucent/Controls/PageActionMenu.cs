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

    /// <summary>Runs long work (an export), showing its progress where this view can.</summary>
    Task RunOperationAsync(Func<CancellationToken, IProgress<string>, Task> work);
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
                    vm.SetFavorite(id, !page.Document.IsPinned);
                    break;
                case PageAction.CopyLink:
                    CopyLink(page, target);
                    return;
                case PageAction.MoveTo:
                    Views.PageSearchDialog.Move(vm, [id], owner);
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
                    // Over the window it was asked from: the editor always sits above the dashboard
                    // that owns it, so the dashboard's own panel would open out of sight.
                    if (owner is EditorWorkspaceWindow editor) editor.ShowSchedule(vm, page);
                    else Dashboard()?.OpenNoteSchedule(page);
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

    // ---- Chosen pages ----------------------------------------------------------------------------

    /// <summary>The menu for chosen pages, from <see cref="PageActionCatalog.SelectionMenu"/>.
    /// <paramref name="placement"/> are the view's own items, after Move to.</summary>
    internal static ContextMenu BuildSelection(MainViewModel vm, IPageActionHost host, IReadOnlyCollection<Guid> chosen, IEnumerable<object>? placement = null)
    {
        var menu = new ContextMenu();
        var ids = chosen.ToList();
        var pages = vm.Notes.Where(n => chosen.Contains(n.Document.Id)).ToList();
        foreach (var group in PageActionCatalog.SelectionMenu())
        {
            if (menu.Items.Count > 0) menu.Items.Add(new Separator());
            foreach (var action in group)
            {
                var item = new MenuItem { Header = LocalizationService.GetString(PageActionCatalog.HeaderKey(action)), IsEnabled = action switch
                {
                    PageSelectionAction.AddToFavorites => pages.Any(p => !p.Document.IsPinned),
                    PageSelectionAction.RemoveFromFavorites => pages.Any(p => p.Document.IsPinned),
                    _ => pages.Count > 0,
                } };
                item.Click += (_, _) => Application.Current.Dispatcher.BeginInvoke(() => RunSelection(vm, host, action, ids), DispatcherPriority.Input);
                menu.Items.Add(item);
            }
            if (group.Contains(PageSelectionAction.MoveTo) && placement is not null)
                foreach (var own in placement) menu.Items.Add(own);
        }
        return menu;
    }

    internal static async void RunSelection(MainViewModel vm, IPageActionHost host, PageSelectionAction action, IReadOnlyList<Guid> ids)
    {
        var owner = host.DialogOwner;
        try
        {
            switch (action)
            {
                case PageSelectionAction.MoveTo: Views.PageSearchDialog.Move(vm, ids, owner); break;
                case PageSelectionAction.AddToFavorites: vm.SetFavorites(ids, true); break;
                case PageSelectionAction.RemoveFromFavorites: vm.SetFavorites(ids, false); break;
                case PageSelectionAction.Rename: RenamePages(vm, ids, owner); break;
                case PageSelectionAction.AddTags:
                    var dialog = new Views.SimpleInputDialog(LocalizationService.GetString("MassSelectAddTagsTitle"), LocalizationService.GetString("MassSelectAddTagsPrompt"),
                        string.Empty, LocalizationService.GetString("Add"));
                    if (owner is { IsVisible: true }) dialog.Owner = owner;
                    if (dialog.ShowDialog() == true) vm.AddTagsToPages(ids, dialog.InputText);
                    break;
                case PageSelectionAction.Export:
                    var picker = new Microsoft.Win32.SaveFileDialog { Title = LocalizationService.GetString("SelectionExportSelected"), Filter = "ZIP (*.zip)|*.zip", DefaultExt = ".zip",
                        FileName = "Scriblucent - " + LocalizationService.GetString("SelectionExportSuffix"), OverwritePrompt = true };
                    if (picker.ShowDialog(owner) != true) return;
                    await host.RunOperationAsync((token, _) => vm.ExportPagesAsync(ids, picker.FileName, token));
                    return;
            }
            host.Changed();
        }
        catch (Exception error) when (error is System.IO.IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            ShowError(owner, error);
        }
    }

    /// <summary>New names for chosen pages, as their open tabs show them now.</summary>
    private static void RenamePages(MainViewModel vm, IReadOnlyList<Guid> ids, Window? owner)
    {
        var workspace = Dashboard()?.EditorWorkspace;
        var targets = vm.OrderedPages().Where(p => ids.Contains(p.Id))
            .Select(p => new Services.RenameTarget(p.Id, workspace?.CurrentTitle(new(Services.EditorDocumentKind.Note, p.Id), p.Title) ?? p.Title)).ToArray();
        if (targets.Length == 0) return;
        var dialog = new Views.BulkRenameDialog(targets);
        if (owner is { IsVisible: true }) dialog.Owner = owner;
        if (dialog.ShowDialog() != true || dialog.Changes.Count == 0) return;
        vm.RenamePages(dialog.Changes.Select(change => (change.Id, change.After)).ToArray());
    }

    private static MainWindow? Dashboard() => Application.Current?.MainWindow as MainWindow;

    /// <summary>The page's link on the clipboard: as text, and as a link titled with its name for
    /// apps that take one. Pasted into a page it becomes that titled link.</summary>
    private static void CopyLink(NoteCardViewModel page, FrameworkElement target)
    {
        var href = PageActionCatalog.PageLink(page.Document.Id);
        var title = Dashboard()?.EditorWorkspace.CurrentTitle(new(Services.EditorDocumentKind.Note, page.Document.Id), page.Title) ?? page.Title;
        var data = new DataObject();
        data.SetText(href, TextDataFormat.UnicodeText);
        data.SetData(DataFormats.Html, Services.WebEditor.ClipboardHtml.Wrap($"<a href=\"{href}\">{System.Net.WebUtility.HtmlEncode(title)}</a>"));
        try { Clipboard.SetDataObject(data, copy: true); }
        catch (System.Runtime.InteropServices.ExternalException error) { Services.CrashLog.Append("CopyPageLink", error); return; }
        PassingNote.Show(target, LocalizationService.GetString("LinkCopied"));
    }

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
