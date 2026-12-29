using System.Windows;
using Scriblucent.ViewModels;

namespace Scriblucent;

public partial class MainWindow
{
    private void DashboardCombineButton_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel vm) return;
        if (vm.ActiveDashboard == DashboardFlashcards) OpenFlashcardCombineMenuItem_Click(sender, e);
        else if (vm.ActiveDashboard == DashboardQuizzes) OpenQuizLibraryButton_Click(sender, e);
    }
    private void DashboardFiguresButton_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is not MainViewModel vm) return;
        Window window = vm.ActiveDashboard == DashboardFlashcards ? new Views.FlashcardStatisticsWindow(vm) : new Views.QuizAttemptHistoryWindow(vm, EditorWorkspace.OpenQuiz);
        window.Owner = this;
        window.ShowDialog();
    }
}
