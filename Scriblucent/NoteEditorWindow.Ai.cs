using System.Windows;
using System.Windows.Controls;
using Scriblucent.Animations;
using Scriblucent.Localization;
using Scriblucent.Services;
using Scriblucent.Services.AI;

namespace Scriblucent;

/// <summary>Convert: a set made from this note by AI. The button tells how far it is, and leads to the set.</summary>
public partial class NoteEditorWindow
{
    private StudyRun? _made;

    private void OnAiSwitched(object? sender, EventArgs e) => Dispatcher.Invoke(ShowConvert);

    private void ShowConvert()
    {
        if (_isDisposed) return;
        ConvertMenuButton.Visibility = AiFeatureGate.IsEnabled ? Visibility.Visible : Visibility.Collapsed;
        var current = StudyRun.Current;
        if (current is { Against: null } && current.Note == _currentDocument?.Id) _made = current;
        // Told of until the person has seen it.
        if (_made is { IsRunning: false } done && (done.IsSeen || done.Count == 0)) _made = null;
        var count = _made is null ? "" : LocalizationService.Count(_made.Kind switch { StudyKind.Cards => "FlashcardCardsCountFormat", StudyKind.Quiz => "QuizQuestionCountFormat", _ => "MindMapBranchCountFormat" }, _made.Count);
        ConvertLabel.Text = _made switch
        {
            null => LocalizationService.GetString("Convert"),
            { State: StudyState.Downloading } => $"{_made.Percent} %",
            { IsRunning: true, Count: 0 } => LocalizationService.GetString("AiReadingShort"),
            { IsRunning: true } => string.Format(LocalizationService.GetString("AiSoFarFormat"), count),
            _ => string.Format(LocalizationService.GetString("AiReadyFormat"), count)
        };
        ConvertMenuButton.IsEnabled = _made is not null || current is null;
        ConvertMenuButton.ToolTip = LocalizationService.GetString(_made is not null ? "AiShowSet" : current is null ? "AiConvertTooltip" : "AiBusy");
    }

    private void ConvertMenuButton_Click(object sender, RoutedEventArgs e)
    {
        if (_made is { } made && Workspace is { } workspace) workspace.ShowSet(made);
        else if (ConvertMenuButton.ContextMenu is { } menu) UiMotion.OpenContextMenu(menu, ConvertMenuButton);
    }

    private static EditorWorkspaceService? Workspace => (Application.Current.MainWindow as MainWindow)?.EditorWorkspace;

    private void Convert_Click(object sender, RoutedEventArgs e)
    {
        if (!AiFeatureGate.IsEnabled || StudyRun.Current is not null || _currentDocument is not { } note || Workspace is not { } workspace) return;
        var kind = Enum.Parse<StudyKind>((string)((MenuItem)sender).Tag);
        var text = NoteAsMarkdown();
        if (!StudyRun.HasEnough(text))
        {
            ModernDialog.ShowInfo(GetDialogOwnerWindow(), LocalizationService.GetString("AiTooLittleTitle"), LocalizationService.GetString("AiTooLittle"));
            return;
        }
        if (Views.AiModelDialog.Choose(GetDialogOwnerWindow()) is not { } model) return;
        workspace.MakeSet(kind, model, note.Id, Bar.TitleBox.Text.Trim() is { Length: > 0 } title ? title : LocalizationService.GetString("NewNoteTitle"), Bar.Tags, text);
    }
}
