using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using Scriblucent.Controls;
using Scriblucent.Icons;
using Scriblucent.Localization;
using Scriblucent.Services.WebEditor;

namespace Scriblucent;

/// <summary>The menus at the end of the note's bar and of its formatting row.</summary>
public partial class NoteEditorWindow
{
    private static readonly double[] LineSpacings = [1, 1.15, 1.5, 2];

    private void MoreMenuButton_Click(object sender, RoutedEventArgs e)
    {
        var editable = !_protectedWebContent && !_webEditorFailed && !_isWebEditorLoading;
        Bar.AddTo(new MoreMenu(), OpenEditHistory)
            .Line()
            .Add(AppIconKind.FolderOpen, "OpenFromFile", OpenFromFile)
            .Sub(AppIconKind.Download, "Export", null, menu => menu
                .Add(AppIconKind.None, "ExportPdf", () => _ = ExportWebPdfAsync())
                .Add(AppIconKind.None, "ExportNotePackage", () => _ = ExportWebPackageAsync())
                .Add(AppIconKind.None, "ExportRtf", () => _ = ExportWebRichTextAsync())
                .Add(AppIconKind.None, "ExportText", ExportPlainText))
            .Add(AppIconKind.Print, "Print", () => _ = PrintWebNoteAsync())
            .Line()
            .Switch(AppIconKind.FullWidth, "NoteFullWidth", _isFullWidth, on => { _isFullWidth = on; PersistCurrentDocumentEditorUiState(); PostWebEditorOptions(); })
            .Zoom(() => _zoomLevel, step => SetZoom(_zoomLevel + step * 0.1), () => SetZoom(1))
            .Line()
            .Add(AppIconKind.Clear, "ClearContent", ClearContent, enabled: editable, danger: true)
            .Open(MoreMenuButton);
    }

    private void SetZoom(double zoom)
    {
        _zoomLevel = Math.Clamp(zoom, 0.5, 3.0);
        PostWebEditorOptions();
    }

    private void MoreFormattingButton_Click(object sender, RoutedEventArgs e)
    {
        var spacing = double.TryParse(_webToolbarState?["lineSpacing"]?.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var shown) ? shown : _lineSpacingMultiplier;
        string Spacing(double value) => value.ToString("0.0#", CultureInfo.CurrentCulture);
        var menu = new MoreMenu()
            .Add(AppIconKind.Strikethrough, "Strikethrough", () => SendWebEditorCommand(EditorCommand.Strike), enabled: !WebStateFlag("formulaOnly"))
            .Add(AppIconKind.Clear, "ClearFormatting", () => SendWebEditorCommand(EditorCommand.ClearFormatting), enabled: WebStateFlag("hasFormatting"))
            .Line()
            .Sub(AppIconKind.None, "LineSpacing", Spacing(spacing), inner =>
            {
                foreach (var value in LineSpacings) inner.Choice(Spacing(value), Math.Abs(value - spacing) < 0.01, () => SetLineSpacing(value));
            })
            .Sub(AppIconKind.None, "IndentSize", FormatIndentSizeLabel(_indentSize, _measurementUnitSystem), inner =>
            {
                foreach (var size in WordIndentSizes) inner.Choice(FormatIndentSizeLabel(size, _measurementUnitSystem), Math.Abs(size - _indentSize) < 0.1, () => SetIndentSize(size));
            });
        if (WebStateFlag("hasList"))
            menu.Line()
                .Add(AppIconKind.IndentIncrease, "ListIncreaseIndent", () => SendWebEditorCommand(EditorCommand.ListIndent), enabled: WebStateFlag("canIndent"))
                .Add(AppIconKind.IndentDecrease, "ListDecreaseIndent", () => SendWebEditorCommand(EditorCommand.ListOutdent))
                .Add(AppIconKind.Close, "ListRemove", () => SendWebEditorCommand(EditorCommand.RemoveList));
        menu.Open(MoreFormattingButton);
    }
}
