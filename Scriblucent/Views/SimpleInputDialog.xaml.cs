using System.Windows;
using System.Windows.Automation;

using Scriblucent.Controls;

namespace Scriblucent.Views;

public partial class SimpleInputDialog : DialogWindow
{
    private readonly Func<string, bool>? _inputValidator;
    private readonly string? _validationMessage;

    /// <param name="hint">What to write, shown in the empty field.</param>
    /// <param name="confirm">What the main button says.</param>
    public SimpleInputDialog(string title, string hint, string initialText, string confirm,
        Func<string, bool>? inputValidator = null, string? validationMessage = null)
    {
        InitializeComponent();
        (Title, _inputValidator, _validationMessage) = (title, inputValidator, validationMessage);
        FieldHint.SetText(InputBox, hint);
        AutomationProperties.SetName(InputBox, hint);
        ConfirmButton.Content = confirm;
        InputBox.TextChanged += (_, _) => ValidateInput();
        InputBox.Text = initialText;
        ValidateInput();
    }

    public string InputText => InputBox.Text ?? string.Empty;

    protected override void OnOpening() { InputBox.Focus(); InputBox.SelectAll(); }

    private void Ok_Click(object sender, RoutedEventArgs e)
    {
        if (ValidateInput()) Leave(true);
    }

    private bool ValidateInput()
    {
        bool valid = _inputValidator?.Invoke(InputText) ?? true;
        ConfirmButton.IsEnabled = valid;
        ValidationText.Show(valid ? null : _validationMessage);
        return valid;
    }
}
