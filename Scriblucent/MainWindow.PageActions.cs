using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Scriblucent.Animations;
using Scriblucent.Controls;
using Scriblucent.Library;
using Scriblucent.Localization;
using Scriblucent.Models;
using Scriblucent.Services;
using Scriblucent.ViewModels;
using Scriblucent.Views;

namespace Scriblucent;

/// <summary>A card's menu: the one its row in the side panel shows too, run the dashboard's way.</summary>
public partial class MainWindow : IItemMenuHost
{
    Window? IItemMenuHost.DialogOwner => this;
    bool IItemMenuHost.IsDashboard => true;
    // The dashboard follows the library on its own.
    void IItemMenuHost.Changed() { }
    // With the selection bar's progress and its cancel.
    Task IItemMenuHost.RunOperationAsync(Func<CancellationToken, IProgress<string>, Task> work) => DashboardSelectionDock.RunOperationAsync(work);

    /// <summary>Not while cards are being chosen: the bar at the bottom has what can be done with them.</summary>
    internal void OpenItemMenu(ILibraryItem item, FrameworkElement at, PlacementMode placement)
    {
        if (DataContext is MainViewModel { IsMassSelectMode: false } vm) UiMotion.OpenContextMenu(ItemActionMenu.Build(vm, this, item, at), at, placement);
    }

    // Where a card moves, fades or turns for it, the library has the dashboard's own way.
    bool IItemMenuHost.RunOwn(PageAction action, ILibraryItem item, FrameworkElement target)
    {
        if (DataContext is not MainViewModel vm) return true;
        var library = vm.LibraryOf(item.Kind); var id = item.Document.Id;
        switch (action)
        {
            case PageAction.Open: OpenDashboardItem(item); return true;
            case PageAction.OpenInNewTab: OpenDashboardItem(item, background: true); return true;
            case PageAction.NewSubpage: EditorWorkspace.OpenNote(vm.Notes.CreateSubpage(id)); return true;
            case PageAction.Icon:
                // Under the card's title, where the tree shows it under the row's icon.
                PageIconCard.Show(Ancestor<LibraryCard>(target) ?? target, 12, 40, kind => vm.Notes.SetPageIcon(id, kind?.ToString()), below: false);
                return true;
            case PageAction.Favorite: library.TogglePin(item); return true;
            case PageAction.Rename: ItemActionMenu.Rename(library, [id], this); return true;
            case PageAction.RemoveFromGroup: library.MoveToGroup([item], null); return true;
            case PageAction.Select: vm.DashboardSelection.Begin(id); return true;
            case PageAction.ReplaceFromFile: ReplaceNoteFromFile((NoteCardViewModel)item); return true;
            // A card fades out as the dashboard deletes; a page with subpages asks first.
            case PageAction.Delete: library.RequestDelete(item); return true;
            default: return false;
        }
    }

    private static T? Ancestor<T>(DependencyObject? element) where T : DependencyObject
    {
        for (; element is not null; element = VisualTreeHelper.GetParent(element))
            if (element is T found) return found;
        return null;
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
            ModernDialog.ShowError(this, LocalizationService.GetString("Error"), message);
        }
    }
}
