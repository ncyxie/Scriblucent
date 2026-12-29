using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Scriblucent.Controls;
using Scriblucent.Localization;
using Scriblucent.Models;
using Scriblucent.Services;
using Scriblucent.Services.AI;

namespace Scriblucent.Views;

/// <summary>Studying by typing. The card turns at once and what was written stays under it, beside what it is
/// worth; the grade to match is outlined, and the person gives it.</summary>
public partial class FlashcardsPreviewWindow
{
    private CancellationTokenSource? _comparing;
    // What the answer on the turned card is worth, null where nothing was typed.
    private AnswerMark? _typedMark;

    private static bool TypesAnswers => AppSettingsService.Load().FlashcardTypeAnswers;

    private FlashcardReviewGrade? MatchingGrade => _typedMark switch
    {
        AnswerMark.Right => FlashcardReviewGrade.Good,
        AnswerMark.Half => FlashcardReviewGrade.Hard,
        AnswerMark.Wrong => FlashcardReviewGrade.Again,
        _ => null
    };

    private void TypeAnswersButton_Click(object sender, RoutedEventArgs e)
    {
        var settings = AppSettingsService.Load();
        settings.FlashcardTypeAnswers = !settings.FlashcardTypeAnswers;
        AppSettingsService.Save(settings);
        if (StudyModeTurnButton.IsVisible || StudyModeGrades.IsVisible) ShowStudyAnswerRow();
        FocusStudy();
    }

    /// <summary>The keyboard goes to the box while there is one, or else to the card.</summary>
    private void FocusStudy()
    {
        if (StudyTypedField.IsVisible) StudyTypedBox.Focus(); else StudyModeViewBorder.Focus();
    }

    /// <summary>Enter checks what was typed, and then takes the grade outlined.</summary>
    private bool TakeEnter(KeyEventArgs e)
    {
        if (!TypesAnswers || e.OriginalSource != StudyTypedBox && e.OriginalSource != StudyModeViewBorder) return false;
        e.Handled = true;
        if (e.IsRepeat) return true;
        if (StudyModeTurnButton.IsVisible) FlipCurrentStudyCard();
        else if (StudyModeGrades.IsVisible && MatchingGrade is { } grade) GradeCurrentStudyCard(grade);
        return true;
    }

    private void StudyTypedBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (StudyTypedBox.Text.Length == 1 && !_studyAnswersFirst) _ = AnswerMarker.PrepareAsync();
        ShowKeys(turned: false, outlined: false);
    }

    private void ClearTyped()
    {
        StudyTypedBox.Clear();
        ShowTyping(done: false, turned: false);
    }

    private async Task CompareTypedAsync()
    {
        var given = StudyTypedBox.Text.Trim();
        if (!TypesAnswers || given.Length == 0 || StudyModeCard.DataContext is not FlashcardPreviewItem item) return;
        var (asked, saved) = _studyAnswersFirst ? (item.Answer, item.Question) : (item.Question, item.Answer);
        var card = new QuizQuestion { Question = asked, PlainTextAnswer = saved, PlainTextIgnorePunctuation = true };
        if (AnswerMarker.IsSame(card, given)) { ShowMark(AnswerMark.Right, "StudyMarkWords"); return; }
        // With the answers face up a question is typed, which the model was never tried on.
        if (_studyAnswersFirst || !AnswerMarker.CanCompare(card)) { ShowMark(AnswerMark.Unsure, "StudyMarkYours"); return; }
        ShowMark(AnswerMark.Waiting, "QuizResultsWaiting");
        var comparing = _comparing = new CancellationTokenSource();
        try
        {
            var mark = await AnswerMarker.CompareAsync(card, given, comparing.Token);
            if (comparing.IsCancellationRequested) return;
            ShowMark(mark, mark switch
            {
                AnswerMark.Right => "StudyMarkSame",
                AnswerMark.Half => "StudyMarkHalf",
                AnswerMark.Wrong => "StudyMarkOther",
                _ => "StudyMarkUnsure"
            }, byAi: mark != AnswerMark.Unsure);
        }
        catch (OperationCanceledException) { }
    }

    private void ShowMark(AnswerMark mark, string says, bool byAi = false)
    {
        _typedMark = StudyTypedMark.Mark = mark;
        StudyTypedVerdictText.Text = LocalizationService.GetString(says);
        StudyTypedByAi.Visibility = byAi ? Visibility.Visible : Visibility.Collapsed;
        StudyTypedVerdict.ToolTip = byAi ? LocalizationService.GetString("StudyAiMistakes") : null;
        StudyTypedText.Text = StudyTypedBox.Text.Trim();
        StudyTypedText.ToolTip = StudyTypedText.Text;
        if (mark == AnswerMark.Waiting) Breath.Start(StudyTypedMark); else Breath.Stop(StudyTypedMark);
        ShowTyping(done: false, turned: true);
    }

    /// <summary>The box before the card is turned, what was written after; the grade to match, and the keys.</summary>
    private void ShowTyping(bool done, bool turned)
    {
        // The front again, so whatever is still being compared comes too late.
        if (!turned) { _comparing?.Cancel(); _typedMark = null; Breath.Stop(StudyTypedMark); }
        var types = TypesAnswers;
        EditorChromeContext.SetIsActive(TypeAnswersButton, types);
        StudyTypingPanel.Visibility = !types ? Visibility.Collapsed : done ? Visibility.Hidden : Visibility.Visible;
        var hadKeyboard = StudyModeViewBorder.IsKeyboardFocusWithin;
        StudyTypedField.Visibility = turned ? Visibility.Hidden : Visibility.Visible;
        StudyTypedResult.Visibility = turned && _typedMark is not null ? Visibility.Visible : Visibility.Hidden;
        if (hadKeyboard) FocusStudy();

        var match = types && turned ? MatchingGrade : null;
        foreach (var (button, grade) in new[] { (StudyModeAgainButton, FlashcardReviewGrade.Again), (StudyModeHardButton, FlashcardReviewGrade.Hard),
            (StudyModeGoodButton, FlashcardReviewGrade.Good), (StudyModeEasyButton, FlashcardReviewGrade.Easy) })
            EditorChromeContext.SetIsActive(button, grade == match);

        ShowKeys(turned, match is not null);
    }

    private void ShowKeys(bool turned, bool outlined)
    {
        var checks = TypesAnswers && !string.IsNullOrWhiteSpace(StudyTypedBox.Text);
        StudyModeTurnButton.Content = LocalizationService.GetString(checks ? "StudyCheck" : _studyAnswersFirst ? "StudyShowQuestion" : "StudyShowAnswer");
        StudyModeKeyHint.Children.Clear();
        KeyHint Enter() => new(LocalizationService.GetString("KeyEnter"));
        if (!turned)
        {
            KeyHint.Fill(StudyModeKeyHint, TypesAnswers ? Enter() : new KeyHint(LocalizationService.GetString("KeySpace")), checks ? "StudyKeyChecks" : "StudyKeyTurns");
            return;
        }
        if (outlined) KeyHint.Fill(StudyModeKeyHint, Enter(), "StudyKeyTakes");
        var one = new KeyHint("1");
        KeyHint.Fill(StudyModeKeyHint, one, "StudyKeyTo", new KeyHint("4"), outlined ? "StudyKeyOthers" : "StudyKeyGrades");
        if (outlined) one.Margin = new Thickness(16, 0, 0, 0);
    }
}
