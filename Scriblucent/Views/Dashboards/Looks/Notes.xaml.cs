using System.Windows;
using Scriblucent.ViewModels;

namespace Scriblucent.Views.Dashboards.Looks;

/// <summary>What only a note's card shows.</summary>
public partial class NotesLook : ResourceDictionary
{
    /// <summary>The page opens, with its subpages shown in the pages panel.</summary>
    private void Subpages_Click(object sender, RoutedEventArgs e)
    {
        var chip = (FrameworkElement)sender;
        if (chip.DataContext is NoteCardViewModel note && Window.GetWindow(chip) is MainWindow host)
        {
            host.EditorWorkspace.OpenNote(note);
            host.EditorWorkspace.ShowPageNavigator(note.Document.Id);
        }
        e.Handled = true;
    }
}
