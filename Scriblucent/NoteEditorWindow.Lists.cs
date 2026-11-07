using System.Globalization;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using Scriblucent.Localization;
using Scriblucent.Services;
using Scriblucent.Services.WebEditor;
using Scriblucent.Views;

namespace Scriblucent;

public partial class NoteEditorWindow
{
    private TextMarkerStyle _lastBulletStyle = TextMarkerStyle.Disc;
    private TextMarkerStyle _lastNumberStyle = TextMarkerStyle.Decimal;
    // The formatting toolbar's two rows each stay on one line.
    private ToolbarRowFit? _toolbarFit;

    private void InitializeListToolbar()
    {
        _toolbarFit = new(FormattingGroups, StructureGroups);
        FontPanel.Loaded += (_, _) => { UpdateInsertCaptionAvailability(); UpdateFormattingToolbarState(); };
        NumberedListButton.ContextMenu.Opened += (_, _) => UpdateNumberingMenuState();
    }

    /// <summary>The selection's group shows while any of its tools does; call it once every slot is set.</summary>
    internal void UpdateSelectionToolsGroup()
        => EditorToolbarReveal.SetGroupVisible(SelectionToolsGroup, SelectionToolSlots.Children.OfType<Border>());

    internal static string WebListStyle(TextMarkerStyle style) => style switch
    {
        TextMarkerStyle.Circle => "circle",
        TextMarkerStyle.Square => "square",
        TextMarkerStyle.Decimal => "decimal",
        TextMarkerStyle.LowerLatin => "lowerAlpha",
        TextMarkerStyle.UpperLatin => "upperAlpha",
        TextMarkerStyle.LowerRoman => "lowerRoman",
        TextMarkerStyle.UpperRoman => "upperRoman",
        _ => "disc"
    };

    private void UpdateNumberingMenuState()
    {
        ListRestartMenuItem.IsEnabled = WebStateFlag("canRestart");
        ListContinueMenuItem.IsEnabled = WebStateFlag("canContinue");
        ListStartingValueMenuItem.IsEnabled = WebStateFlag("numbered") && ScribDoc.Integer(_webToolbarState?["currentNumber"]) is not null;
        var style = ScribDoc.Text(_webToolbarState?["listStyle"]);
        ListNumberDecimalMenuItem.IsChecked = style == "decimal";
        ListNumberLowerLatinMenuItem.IsChecked = style == "lowerAlpha";
        ListNumberUpperRomanMenuItem.IsChecked = style == "upperRoman";
    }

    private void BulletStylesButton_Click(object sender, RoutedEventArgs e) => OpenButtonContextMenu(BulletListButton);
    private void NumberStylesButton_Click(object sender, RoutedEventArgs e) => OpenButtonContextMenu(NumberedListButton);
    private void ListIncreaseIndentButton_Click(object sender, RoutedEventArgs e) => SendWebEditorCommand(EditorCommand.ListIndent);
    private void ListDecreaseIndentButton_Click(object sender, RoutedEventArgs e) => SendWebEditorCommand(EditorCommand.ListOutdent);
    private void ListRestartMenuItem_Click(object sender, RoutedEventArgs e) => SendWebEditorCommand(EditorCommand.RestartNumbering);
    private void ListContinueMenuItem_Click(object sender, RoutedEventArgs e) => SendWebEditorCommand(EditorCommand.ContinueNumbering);
    private void ListStartingValueMenuItem_Click(object sender, RoutedEventArgs e) => ShowListStartingValue();
    private void BulletListButton_Click(object sender, RoutedEventArgs e)
        => SendWebEditorCommand(EditorCommand.ToggleList, new JsonObject { ["kind"] = "bullet", ["style"] = WebListStyle(_lastBulletStyle) });
    private void NumberedListButton_Click(object sender, RoutedEventArgs e)
        => SendWebEditorCommand(EditorCommand.ToggleList, new JsonObject { ["kind"] = "number", ["style"] = WebListStyle(_lastNumberStyle) });
    private void ChecklistButton_Click(object sender, RoutedEventArgs e)
        => SendWebEditorCommand(EditorCommand.ToggleList, new JsonObject { ["kind"] = "check" });

    private void ApplyListStyle(TextMarkerStyle style)
    {
        var numbered = style is TextMarkerStyle.Decimal or TextMarkerStyle.LowerLatin or TextMarkerStyle.UpperLatin or TextMarkerStyle.LowerRoman or TextMarkerStyle.UpperRoman;
        if (numbered) _lastNumberStyle = style; else _lastBulletStyle = style;
        SendWebEditorCommand(EditorCommand.SetListStyle, new JsonObject { ["kind"] = numbered ? "number" : "bullet", ["style"] = WebListStyle(style) });
    }

    private void ShowListStartingValue()
    {
        if (ScribDoc.Integer(_webToolbarState?["currentNumber"]) is not { } current) return;
        var dialog = new SimpleInputDialog(LocalizationService.GetString("ListStartingValueTitle"),
            LocalizationService.GetString("ListStartingValueTitle"), current.ToString(CultureInfo.InvariantCulture),
            input => int.TryParse(input.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n > 0,
            LocalizationService.GetString("ListStartingValueInvalid"))
        { Owner = GetDialogOwnerWindow() };
        if (dialog.ShowDialog() == true && int.TryParse(dialog.InputText.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var value) && value > 0)
            SendWebEditorCommand(EditorCommand.SetListStart, new JsonObject { ["value"] = value });
    }
}
