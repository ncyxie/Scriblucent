using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Scriblucent.Library;
using Scriblucent.Localization;
using Scriblucent.Services;
using Scriblucent.ViewModels;
using Scriblucent.Views;

namespace Scriblucent.Controls;

/// <summary>A view that shows documents (a dashboard, the side panel) and runs their menu.</summary>
internal interface IItemMenuHost
{
    /// <summary>The window the action's dialogs belong to.</summary>
    Window? DialogOwner { get; }

    bool IsDashboard { get; }

    /// <summary>Runs what this view does its own way; false leaves the action to the shared path.</summary>
    bool RunOwn(PageAction action, ILibraryItem item, FrameworkElement target);

    /// <summary>After a shared action changed the library.</summary>
    void Changed();

    /// <summary>Runs long work (an export), showing its progress where this view can.</summary>
    Task RunOperationAsync(Func<CancellationToken, IProgress<string>, Task> work);
}

/// <summary>
/// A document's menu and the menu for several chosen, built from <see cref="PageActionCatalog"/> for
/// whichever view asked and whichever kind it is, and what all of them do the same way.
/// </summary>
internal static class ItemActionMenu
{
    internal static ContextMenu Build(MainViewModel vm, IItemMenuHost host, ILibraryItem item, FrameworkElement target)
    {
        var menu = new ContextMenu();
        // The dashboard's lists add their reorder steps under the card's own items.
        if (host.IsDashboard) Behaviors.ItemReorderBehavior.SetMenuActions(menu, true);
        var (library, id, favorite) = (vm.LibraryOf(item.Kind), item.Document.Id, item.IsPinned);
        foreach (var group in PageActionCatalog.Menu(item.Kind, PageActionCatalog.CanLeaveGroup(item.Document), host.IsDashboard))
            Add(menu, group.Select(action => Item(PageActionCatalog.HeaderKey(action, favorite), () =>
            {
                // Gone while the menu was open: nothing to do.
                if (library.Find(id) is { } current) Try(host, () => Run(vm, library, host, action, current, target));
            })));
        return menu;
    }

    private static void Run(MainViewModel vm, IDocumentLibrary library, IItemMenuHost host, PageAction action, ILibraryItem item, FrameworkElement target)
    {
        if (host.RunOwn(action, item, target)) return;
        var id = item.Document.Id;
        switch (action)
        {
            case PageAction.Favorite: library.SetFavorites([id], !item.IsPinned); break;
            case PageAction.CopyLink: CopyLink(item, target); return;
            case PageAction.MoveTo: PageSearchDialog.Move(vm, [id], host.DialogOwner, item.Kind); break;
            case PageAction.RemoveFromGroup: library.MoveItems([id], group: null); break;
            case PageAction.Duplicate: library.DuplicateItems([id]); break;
            case PageAction.Export: Export(vm, item, host); return;
            case PageAction.Info: Dashboard()?.ShowItemInfo(item, host.DialogOwner); return;
            case PageAction.Schedule:
                // Over the window it was asked from: the editor always sits above the dashboard
                // that owns it, so the dashboard's own panel would open out of sight.
                if (host.DialogOwner is EditorWorkspaceWindow editor) editor.ShowSchedule(vm, item);
                else if (Dashboard() is { } dashboard) MainWindow.ShowItemSchedule(dashboard.NoteSchedulePanelControl, vm, item);
                return;
        }
        host.Changed();
    }

    // ---- Several chosen --------------------------------------------------------------------------

    /// <summary>The menu for chosen ones, from <see cref="PageActionCatalog.SelectionMenu"/>.
    /// <paramref name="placement"/> are the view's own items, after Move to.</summary>
    internal static ContextMenu BuildSelection(MainViewModel vm, IItemMenuHost host, EditorDocumentKind kind, IReadOnlyList<Guid> ids, IEnumerable<MenuItem>? placement = null)
    {
        var menu = new ContextMenu();
        var library = vm.LibraryOf(kind);
        var pinned = ids.Select(library.Find).OfType<ILibraryItem>().Select(item => item.IsPinned).ToList();
        foreach (var group in PageActionCatalog.SelectionMenu())
        {
            var items = group.Select(action => Item(PageActionCatalog.HeaderKey(action), () => Try(host, () => RunSelection(vm, library, host, action, ids)), action switch
            {
                PageSelectionAction.AddToFavorites => pinned.Contains(false),
                PageSelectionAction.RemoveFromFavorites => pinned.Contains(true),
                _ => pinned.Count > 0,
            }));
            Add(menu, group.Contains(PageSelectionAction.MoveTo) && placement is not null ? items.Concat(placement) : items);
        }
        return menu;
    }

    private static void RunSelection(MainViewModel vm, IDocumentLibrary library, IItemMenuHost host, PageSelectionAction action, IReadOnlyList<Guid> ids)
    {
        switch (action)
        {
            case PageSelectionAction.MoveTo: PageSearchDialog.Move(vm, ids, host.DialogOwner, library.Kind); break;
            case PageSelectionAction.AddToFavorites: library.SetFavorites(ids, true); break;
            case PageSelectionAction.RemoveFromFavorites: library.SetFavorites(ids, false); break;
            case PageSelectionAction.Rename: Rename(library, ids, host.DialogOwner); break;
            case PageSelectionAction.AddTags:
                var dialog = new SimpleInputDialog(LocalizationService.GetString("MassSelectAddTagsTitle"), LocalizationService.GetString("MassSelectAddTagsPrompt"),
                    string.Empty, LocalizationService.GetString("Add"));
                if (host.DialogOwner is { IsVisible: true } owner) dialog.Owner = owner;
                if (dialog.ShowDialog() == true) library.Tag(ids, dialog.InputText);
                break;
            case PageSelectionAction.Export: ExportChosen(library, ids, host); return;
        }
        host.Changed();
    }

    /// <summary>New names for one or several, as their open tabs show them now.</summary>
    internal static void Rename(IDocumentLibrary library, IReadOnlyCollection<Guid> ids, Window? owner)
    {
        var workspace = Dashboard()?.EditorWorkspace;
        var targets = library.InOrder.Where(item => ids.Contains(item.Document.Id))
            .Select(item => new RenameTarget(item.Document.Id, workspace?.CurrentTitle(new(library.Kind, item.Document.Id), item.Title) ?? item.Title)).ToArray();
        if (targets.Length == 0) return;
        var dialog = new BulkRenameDialog(targets);
        if (owner is { IsVisible: true }) dialog.Owner = owner;
        if (dialog.ShowDialog() != true || dialog.Changes.Count == 0 || library.Rename(dialog.Changes)) return;
        ModernDialog.ShowError(owner ?? Dashboard(), LocalizationService.GetString("Error"), LocalizationService.GetString("RenameSaveFailed"));
    }

    private static async void ExportChosen(IDocumentLibrary library, IReadOnlyList<Guid> ids, IItemMenuHost host)
    {
        var picker = new Microsoft.Win32.SaveFileDialog { Title = LocalizationService.GetString("SelectionExportSelected"), Filter = "ZIP (*.zip)|*.zip", DefaultExt = ".zip",
            FileName = "Scriblucent - " + LocalizationService.GetString("SelectionExportSuffix"), OverwritePrompt = true };
        if (picker.ShowDialog(host.DialogOwner) != true || Dashboard() is not { } dashboard) return;
        try
        {
            await host.RunOperationAsync(async (token, progress) =>
            {
                // Pages go with those under them, and come back under the same parents.
                if (library is NotesLibrary notes) { await notes.ExportPagesAsync(ids, picker.FileName, token); return; }
                var snapshots = await dashboard.EditorWorkspace.CaptureExportSnapshotsAsync([.. ids.Select(id => new EditorDocumentKey(library.Kind, id))], token);
                var warnings = await SelectionExportService.ExportArchiveAsync(snapshots, picker.FileName, token, progress);
                if (warnings.Count > 0) ModernDialog.ShowInfo(host.DialogOwner, LocalizationService.GetString("SelectionExportComplete"), string.Join("\n\n", warnings));
            });
        }
        catch (Exception error) when (Known(error)) { ShowError(host.DialogOwner, error); }
    }

    // ---- What only pages have --------------------------------------------------------------------

    /// <summary>The page's link on the clipboard: as text, and as a link titled with its name for
    /// apps that take one. Pasted into a page it becomes that titled link.</summary>
    private static void CopyLink(ILibraryItem page, FrameworkElement target)
    {
        var href = PageActionCatalog.PageLink(page.Document.Id);
        var title = Dashboard()?.EditorWorkspace.CurrentTitle(new(EditorDocumentKind.Note, page.Document.Id), page.Title) ?? page.Title;
        var data = new DataObject();
        data.SetText(href, TextDataFormat.UnicodeText);
        data.SetData(DataFormats.Html, Services.WebEditor.ClipboardHtml.Wrap($"<a href=\"{href}\">{System.Net.WebUtility.HtmlEncode(title)}</a>"));
        try { Clipboard.SetDataObject(data, copy: true); }
        catch (System.Runtime.InteropServices.ExternalException error) { CrashLog.Append("CopyPageLink", error); return; }
        PassingNote.Show(target, LocalizationService.GetString("LinkCopied"));
    }

    private static async void Export(MainViewModel vm, ILibraryItem page, IItemMenuHost host)
    {
        var picker = new Microsoft.Win32.SaveFileDialog { Filter = "Scriblucent pages|*.zip", FileName = SelectionExportService.SafeName(page.Title) + ".zip" };
        if (picker.ShowDialog(host.DialogOwner) != true) return;
        try { await vm.Notes.ExportPagesAsync([page.Document.Id], picker.FileName, CancellationToken.None); }
        catch (Exception error) when (Known(error)) { ShowError(host.DialogOwner, error); }
    }

    // ---- Shared ----------------------------------------------------------------------------------

    private static void Add(ContextMenu menu, IEnumerable<MenuItem> group)
    {
        if (menu.Items.Count > 0) menu.Items.Add(new Separator());
        foreach (var item in group) menu.Items.Add(item);
    }

    private static MenuItem Item(string key, Action run, bool enabled = true)
    {
        var item = new MenuItem { Header = LocalizationService.GetString(key), IsEnabled = enabled };
        // After the menu has closed and given the keyboard back.
        item.Click += (_, _) => item.Dispatcher.BeginInvoke(run, DispatcherPriority.Input);
        return item;
    }

    private static void Try(IItemMenuHost host, Action run)
    {
        try { run(); }
        catch (Exception error) when (Known(error)) { ShowError(host.DialogOwner, error); }
    }

    private static bool Known(Exception error) => error is IOException or InvalidOperationException or UnauthorizedAccessException;
    private static void ShowError(Window? owner, Exception error) => ModernDialog.ShowError(owner ?? Dashboard(), LocalizationService.GetString("Error"), error.Message);
    private static MainWindow? Dashboard() => Application.Current?.MainWindow as MainWindow;
}
