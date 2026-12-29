using System.Windows;
using System.Windows.Input;
using Scriblucent.Animations;
using Scriblucent.Controls;
using Scriblucent.Services;
using Scriblucent.Services.WebEditor;

namespace Scriblucent.Views;

public partial class NotePdfOptionsDialog : DialogWindow
{
    internal string Paper => PaperBox.SelectedIndex == 1 ? "Letter" : "A4";
    internal bool Landscape => OrientationBox.SelectedIndex == 1;
    internal NotePdfOptionsDialog(string? paper, bool landscape)
    {
        InitializeComponent();
        PaperBox.SelectedIndex = (paper is "A4" or "Letter" ? paper : NotePage.RegionalPaper()) == "Letter" ? 1 : 0;
        OrientationBox.SelectedIndex = landscape ? 1 : 0;
    }
    protected override void OnOpened() => GiveKeyboard(PaperBox);
    private void ExportClick(object sender, RoutedEventArgs e) => Leave(true);
}
