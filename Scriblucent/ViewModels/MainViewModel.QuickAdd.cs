using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using Scriblucent.Services;

namespace Scriblucent.ViewModels;

public partial class MainViewModel
{
    private ICommand? _quickAddDashboardItemCommand;
    public bool CanCreateDashboardItem => IsActiveDashboardReady && !IsActiveDashboardLoadFailed;

    public ICommand QuickAddDashboardItemCommand => _quickAddDashboardItemCommand ??= new RelayCommand(
        QuickAddDashboardItem, () => CanCreateDashboardItem);

    private void QuickAddDashboardItem()
    {
        // Guard Execute as well as CanExecute: automation and queued input can outlive a page.
        if (!QuickAddDashboardItemCommand.CanExecute(null)) return;
        var library = ActiveLibrary;
        var id = library.AddNew().Document.Id;
        library.Save(saved =>
        {
            if (saved) return;
            // Only what was added goes again: what the library had before never does.
            library.TakeOut([id]);
            TellSaveFailed("QuickAddFailed");
        });
    }
}
