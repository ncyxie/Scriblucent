using System.Windows;
using Scriblucent.ViewModels;
namespace Scriblucent;
public partial class MainWindow
{
    private void PageNavigator_Click(object sender, RoutedEventArgs e) { EditorWorkspace.ShowPageNavigator(); }
}
