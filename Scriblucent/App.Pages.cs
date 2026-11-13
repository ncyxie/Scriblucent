using System.Windows;
using System.Windows.Controls;
using Scriblucent.Controls;
using Scriblucent.Models;
using Scriblucent.Services;
using Scriblucent.ViewModels;
namespace Scriblucent;
public partial class App
{
    private void OnNoteCardNewSubpage(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem { DataContext: NoteCardViewModel card } || MainWindow is not MainWindow host || host.DataContext is not MainViewModel vm) return;
        try { host.EditorWorkspace.OpenNote(vm.CreateSubpage(card.Document.Id)); }
        catch (System.IO.IOException error) { ModernDialog.ShowError(host,Localization.LocalizationService.GetString("Error"),error.Message); }
    }
    private void OnNoteCardMovePage(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { DataContext: NoteCardViewModel card } && MainWindow is MainWindow host && host.DataContext is MainViewModel vm)
            NotePagesView.ShowMovePicker(vm,card.Document.Id,host);
    }
    private async void OnNoteCardExportBranch(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem { DataContext: NoteCardViewModel card } || MainWindow is not MainWindow host || host.DataContext is not MainViewModel vm) return;
        var picker = new Microsoft.Win32.SaveFileDialog { Filter = "Scriblucent pages|*.zip",FileName = SelectionExportService.SafeName(card.Title)+".zip" };
        if (picker.ShowDialog(host) != true) return;
        try
        {
            var pages = new NoteHierarchy(vm.OrderedPages()).Branch(card.Document.Id).Select(vm.CapturePageDraft).ToList();
            await NoteBranchArchive.ExportAsync(pages,picker.FileName,MainViewModel.NotesMediaDirectory,CancellationToken.None);
        }
        catch (Exception error) when (error is System.IO.IOException or InvalidOperationException) { ModernDialog.ShowError(host,Localization.LocalizationService.GetString("Error"),error.Message); }
    }
}
