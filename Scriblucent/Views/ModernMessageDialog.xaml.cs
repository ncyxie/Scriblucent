using System.Media;
using System.Windows;
using System.Windows.Controls;
using Scriblucent.Controls;

namespace Scriblucent.Views;

/// <summary>A few words and their answers (ModernDialog shows it).</summary>
public partial class ModernMessageDialog : DialogWindow
{
    private readonly ModernDialogTone _tone;
    private readonly Button _first;

    public ModernDialogResult SelectedChoice { get; private set; }

    public ModernMessageDialog(string title, string message, ModernDialogTone tone, string primaryText, string? cancelText = null, string? secondaryText = null)
    {
        _tone = tone;
        InitializeComponent();
        Title = title;
        Card.Note = message;
        Say(PrimaryButton, primaryText); Say(SecondaryButton, secondaryText); Say(CancelButton, cancelText);
        // Red only for what takes something away; then, and after a warning, Enter does not say yes.
        if (tone == ModernDialogTone.Danger) PrimaryButton.SetResourceReference(StyleProperty, "DialogDangerButtonStyle");
        _first = tone is ModernDialogTone.Danger or ModernDialogTone.Warning && cancelText is not null ? CancelButton : PrimaryButton;
        _first.IsDefault = true;
        // Closed without an answer, it was called off; with nothing to call off, it was read.
        SelectedChoice = cancelText is not null ? ModernDialogResult.Cancel : ModernDialogResult.Primary;
    }

    private static void Say(Button button, string? text)
    {
        button.Content = text;
        button.Visibility = string.IsNullOrWhiteSpace(text) ? Visibility.Collapsed : Visibility.Visible;
    }

    protected override void OnOpening() => (_tone switch
    {
        ModernDialogTone.Danger or ModernDialogTone.Error => SystemSounds.Hand,
        ModernDialogTone.Warning => SystemSounds.Exclamation,
        ModernDialogTone.Question => SystemSounds.Question,
        _ => SystemSounds.Asterisk
    }).Play();

    protected override void OnOpened() => GiveKeyboard(_first);

    private void PrimaryButton_Click(object sender, RoutedEventArgs e) => Answer(ModernDialogResult.Primary);
    private void SecondaryButton_Click(object sender, RoutedEventArgs e) => Answer(ModernDialogResult.Secondary);

    private void Answer(ModernDialogResult choice)
    {
        if (IsLeaving) return;
        SelectedChoice = choice;
        Leave(true);
    }
}
