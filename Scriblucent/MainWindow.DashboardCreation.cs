using System.Windows;
using Scriblucent.Localization;
using Scriblucent.Services;
using Scriblucent.ViewModels;
using Scriblucent.Views;

namespace Scriblucent;

public partial class MainWindow
{
    /// <summary>What could not be saved has been put back: said in the window in front.</summary>
    private void LibrarySaveFailed(object? sender, string message)
    {
        CloseNotesDashboardChrome();
        var front = Application.Current.Windows.OfType<Window>().FirstOrDefault(window => window.IsActive) ?? this;
        ModernDialog.ShowError(front, LocalizationService.GetString("Error"), message);
    }
}
