using System.Windows;
using System.Windows.Input;
using Scriblucent.Animations;
using Scriblucent.Controls;
using Scriblucent.Services;
using Scriblucent.Services.WebEditor;

namespace Scriblucent.Views;

public partial class NotePdfOptionsDialog : Window
{
    private readonly OverlayDialogAnimator _animator;
    private bool _closing;
    internal string Paper => PaperBox.SelectedIndex == 1 ? "Letter" : "A4";
    internal bool Landscape => OrientationBox.SelectedIndex == 1;
    internal NotePdfOptionsDialog(string? paper, bool landscape)
    {
        InitializeComponent(); WindowThemeService.Register(this);
        PaperBox.SelectedIndex = (paper is "A4" or "Letter" ? paper : NotePage.RegionalPaper()) == "Letter" ? 1 : 0;
        OrientationBox.SelectedIndex = landscape ? 1 : 0;
        _animator = ((OverlayDialogShell)Content).BindAnimator(this);
        Loaded += (_, _) => { OverlayDialogBoundsHelper.Apply(this); UiMotion.ConfigurePopupsForWindow(this); _animator.BeginOpen(() => PaperBox.Focus()); };
    }
    private void ExportClick(object sender, RoutedEventArgs e) => Finish(true);
    private void CancelClick(object sender, RoutedEventArgs e) => Finish(false);
    protected override void OnKeyDown(KeyEventArgs e) { base.OnKeyDown(e); if (e.Key == Key.Escape) { e.Handled = true; Finish(false); } }
    private void Finish(bool accept) { if (_closing) return; _closing = true; _animator.BeginClose(() => { DialogResult = accept; Close(); }); }
}
