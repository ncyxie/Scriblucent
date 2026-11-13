using System.Windows;
using Scriblucent.ViewModels;
namespace Scriblucent.Controls;
public partial class NoteCardControl
{
    private void SubpagesButton_Click(object sender,RoutedEventArgs e)
    {
        if(DataContext is NoteCardViewModel note && Application.Current.MainWindow is MainWindow host)
        { host.EditorWorkspace.OpenNote(note);host.EditorWorkspace.ShowPageNavigator(note.Document.Id); }
        e.Handled=true;
    }
}
