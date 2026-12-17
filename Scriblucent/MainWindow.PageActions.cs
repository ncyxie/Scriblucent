using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Scriblucent.Controls;
using Scriblucent.Localization;
using Scriblucent.Models;
using Scriblucent.Services;
using Scriblucent.ViewModels;
using Scriblucent.Views;

namespace Scriblucent;

/// <summary>A note card's menu: the page menu the pages tree shows too, run the dashboard's way.</summary>
public partial class MainWindow : IPageActionHost
{
    internal void OpenPageMenu(NoteCardViewModel page, FrameworkElement target, PlacementMode placement)
    {
        if (DataContext is MainViewModel vm) PageActionMenu.Open(vm, this, page, target, placement);
    }

    Window? IPageActionHost.DialogOwner => this;
    bool IPageActionHost.IsDashboard => true;
    // The dashboard follows the library on its own.
    void IPageActionHost.Changed() { }

    bool IPageActionHost.RunOwn(PageAction action, NoteCardViewModel page, FrameworkElement target)
    {
        if (DataContext is not MainViewModel vm) return true;
        switch (action)
        {
            case PageAction.Open: OpenNoteEditor(page); return true;
            case PageAction.OpenInNewTab: EditorWorkspace.OpenNoteInBackground(page); return true;
            case PageAction.NewSubpage: EditorWorkspace.OpenNote(vm.CreateSubpage(page.Document.Id)); return true;
            case PageAction.Icon:
                // Under the card's title, where the tree shows it under the row's icon.
                var card = Ancestor<NoteCardControl>(target) ?? target;
                PageIconCard.Show(card, 12, 40, kind =>
                {
                    try { vm.TreeSetIcon(page.Document.Id, kind?.ToString()); }
                    catch (System.IO.IOException error) { PageActionMenu.ShowError(this, error); }
                }, below: false);
                return true;
            case PageAction.Rename: RenamePage(vm, page); return true;
            case PageAction.Select: vm.DashboardSelection.Begin(page.Document.Id); return true;
            case PageAction.ReplaceFromFile: ReplaceNoteFromFile(page); return true;
            // A leaf card fades out as the dashboard deletes; a page with subpages asks first.
            case PageAction.Delete: page.DeleteCommand.Execute(null); return true;
            default: return false;
        }
    }

    private static T? Ancestor<T>(DependencyObject? element) where T : DependencyObject
    {
        for (; element is not null; element = VisualTreeHelper.GetParent(element))
            if (element is T found) return found;
        return null;
    }

    /// <summary>One page's name, in the rename dialog the selection uses.</summary>
    private void RenamePage(MainViewModel vm, NoteCardViewModel page)
    {
        var id = page.Document.Id;
        var dialog = new BulkRenameDialog([new RenameTarget(id, EditorWorkspace.CurrentTitle(new(EditorDocumentKind.Note, id), page.Title))]) { Owner = this };
        if (dialog.ShowDialog() != true || dialog.Changes.FirstOrDefault(change => change.Id == id) is not { } change) return;
        if (!vm.TreeRename(id, change.After))
        {
            ModernDialog.ShowError(this, LocalizationService.GetString("Error"), LocalizationService.GetString("RenameSaveFailed")); return;
        }
        EditorWorkspace.ApplyRenamedTitles(EditorDocumentKind.Note, dialog.Changes);
    }

    /// <summary>A note's content from a file (a note package, RTF or text), then opened.</summary>
    private void ReplaceNoteFromFile(NoteCardViewModel viewModel)
    {
        var dlg = new Microsoft.Win32.OpenFileDialog { Filter = LocalizationService.GetString("OpenFileDialogFilter") };
        if (dlg.ShowDialog(this) != true) return;
        try
        {
            var path = dlg.FileName;
            if (NoteFileService.IsNotePackagePath(path))
            {
                var package = NoteFileService.ReadNotePackage(path);
                NotePackageMedia.Materialize(package, Services.WebEditor.WebEditorHost.MediaDirectory);
                viewModel.Document.Content = package.Content ?? string.Empty;
                viewModel.Document.ContentFormat = package.ContentFormat;
                viewModel.Document.SourceContentHash = package.SourceContentHash;
                viewModel.Document.Images = package.Images ?? new List<NoteImageAttachment>();
                viewModel.Document.Attachments = package.Attachments ?? [];
                if (string.IsNullOrWhiteSpace(viewModel.Document.Title) && !string.IsNullOrWhiteSpace(package.Title))
                    viewModel.Document.Title = package.Title;
            }
            else
            {
                viewModel.Document.Content = NoteFileService.LoadEditorContentFromFile(path);
                viewModel.Document.ContentFormat = null;
                viewModel.Document.SourceContentHash = Services.WebEditor.NoteContentReader.Hash(viewModel.Document.Content);
                viewModel.Document.Images = new();
                viewModel.Document.Attachments = new();
                // RTF keeps the page's name even when it has none; any other file gives its own.
                if (string.IsNullOrWhiteSpace(viewModel.Document.Title) && !string.Equals(System.IO.Path.GetExtension(path), ".rtf", StringComparison.OrdinalIgnoreCase))
                    viewModel.Document.Title = System.IO.Path.GetFileNameWithoutExtension(path);
            }

            OpenNoteEditor(viewModel);
        }
        catch (Exception ex)
        {
            var message = ex is InvalidOperationException && !string.IsNullOrWhiteSpace(ex.Message)
                ? ex.Message
                : LocalizationService.GetString("FailedToOpenFile");
            ModernMessageBox.Show(message, LocalizationService.GetString("Error"), MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }
}
