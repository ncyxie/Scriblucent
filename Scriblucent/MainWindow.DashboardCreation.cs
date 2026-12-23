using System.Windows;
using Scriblucent.Localization;
using Scriblucent.Services;
using Scriblucent.ViewModels;
using Scriblucent.Views;

namespace Scriblucent;

public partial class MainWindow
{
    internal void CreateNoteButton_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel { CanCreateDashboardItem: true }) return;
        CloseNotesDashboardChrome();
        EditorWorkspace.Create(EditorDocumentKind.Note);
    }

    /// <summary>What could not be saved has been put back: said in the window in front.</summary>
    private void LibrarySaveFailed(object? sender, string message)
    {
        CloseNotesDashboardChrome();
        var front = Application.Current.Windows.OfType<Window>().FirstOrDefault(window => window.IsActive) ?? this;
        ModernDialog.ShowError(front, LocalizationService.GetString("Error"), message);
    }
}
