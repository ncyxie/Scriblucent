using System.Windows;
using System.Windows.Controls;
using Scriblucent.Animations;
using Scriblucent.Controls;
using Scriblucent.Localization;
using Scriblucent.Models;

namespace Scriblucent.Views;

/// <summary>Taking the quiz, in its own tab: the questions make room for <see cref="QuizTaking"/> and the
/// bar holds only what taking needs.</summary>
public partial class QuizPreviewWindow
{
    private QuizTaking? _taking;
    private bool _takingKeepsProgress;
    private NotePanel? _note;

    private void StartQuizButton_Click(object sender, RoutedEventArgs e)
    {
        CommitFocusedTextBoxBinding();
        var quiz = ToDocument(_sourceDocument);
        if (quiz.Questions is not { Count: > 0 })
        {
            ModernDialog.ShowInfo(WorkspaceOwner, LocalizationService.GetString("QuizPreviewTitle"), LocalizationService.GetString("QuizNoQuestions"));
            return;
        }

        // An unfinished attempt: ask before going on with it or dropping it. An exam is never gone on
        // with, so one left from before exam mode was switched on is dropped.
        if (_sourceDocument.ExamMode) _sourceDocument.ProgressSession = null;
        if (_sourceDocument.ProgressSession is not null)
        {
            switch (ModernDialog.Show(
                WorkspaceOwner,
                LocalizationService.GetString("QuizResumePromptTitle"),
                LocalizationService.GetString("QuizResumePromptMessage"),
                ModernDialogTone.Question,
                LocalizationService.GetString("QuizResumePromptResume"),
                LocalizationService.GetString("Cancel"),
                LocalizationService.GetString("QuizResumePromptStartOver")))
            {
                case ModernDialogResult.Primary:
                    break;
                case ModernDialogResult.Secondary:
                    _sourceDocument.ProgressSession = null;
                    break;
                default:
                    return;
            }
        }
        Take(quiz, _sourceDocument.ProgressSession, keepsProgress: !_sourceDocument.ExamMode);
    }

    // The unfinished attempt at the whole quiz, if there is one, stays as it was.
    private NotePanel Note => _note ??= new(Bar, ContentRoot, ListEdge, row: 1, rows: 2);

    private void PracticeMissed()
    {
        CommitFocusedTextBoxBinding();
        var quiz = ToDocument(_sourceDocument);
        Take(QuizTaking.OnlyMissed(quiz, [.. quiz.Questions.Where(question => question.LastAttemptCorrect == false)]), null, keepsProgress: false);
    }

    private void Take(QuizDocument quiz, QuizProgressSession? resumeFrom, bool keepsProgress)
    {
        var taking = _taking = new QuizTaking(quiz, quiz.TimeLimitSeconds ?? 0, resumeFrom);
        _takingKeepsProgress = keepsProgress;
        taking.AttemptSubmitted += (attempt, before) => RecordCompletedAttempt(quiz, attempt, before);
        taking.ProgressChanged += () => { if (_takingKeepsProgress) { KeepProgress(); NotifyEdited(); } };
        taking.Finished += LeaveTaking;
        taking.ClockChanged += ShowClock;
        taking.Note = Note;
        TakingHost.Child = taking;
        ShowTaking(true);
        UiMotion.CrossFadePanels(QuestionsHost, TakingHost, 1, UiMotion.SectionMs);
        Dispatcher.BeginInvoke(() => { if (ReferenceEquals(_taking, taking)) taking.Start(); }, System.Windows.Threading.DispatcherPriority.Input);
    }

    private void ShowTaking(bool taking)
    {
        var editing = taking ? Visibility.Collapsed : Visibility.Visible;
        ShuffleQuestionsButton.Visibility = ModeToggleButton.Visibility = EditingToolsDivider.Visibility = AddQuestionButton.Visibility
            = MoreMenuDivider.Visibility = MoreMenuButton.Visibility = StartQuizButton.Visibility = editing;
        FullscreenButton.Visibility = TakingDivider.Visibility = ClockLabel.Visibility = ExitQuizButton.Visibility = taking ? Visibility.Visible : Visibility.Collapsed;
        Bar.ShowOnlyTools(taking);
        UpdateModeChrome();
    }

    private void ShowClock(TimeSpan? time, bool isShort)
    {
        ClockLabel.Visibility = time is null ? Visibility.Collapsed : Visibility.Visible;
        if (time is null) return;
        ClockText.Text = QuizTaking.TimeText(time.Value);
        var colour = isShort ? "AccentWarningSubtleForeground" : "TextColorSecondary";
        ClockText.SetResourceReference(TextBlock.ForegroundProperty, colour);
        ClockIcon.SetResourceReference(Icons.AppIcon.ForegroundProperty, colour);
    }

    private void ExitQuizButton_Click(object sender, RoutedEventArgs e)
    {
        // Leaving an exam gives it up, so it is not left by a slip.
        if (_taking is { ShowsResults: false } && _sourceDocument.ExamMode
            && ModernDialog.Show(
                WorkspaceOwner,
                LocalizationService.GetString("QuizExamExitTitle"),
                LocalizationService.GetString("QuizExamExitMessage"),
                ModernDialogTone.Warning,
                LocalizationService.GetString("QuizExitButton"),
                LocalizationService.GetString("Cancel")) != ModernDialogResult.Primary)
            return;
        LeaveTaking();
    }

    private void LeaveTaking()
    {
        if (_taking is not { } taking) return;
        KeepProgress();
        taking.Stop();
        _taking = null;
        _note?.Close();
        taking.Note = null;
        if (IsFullscreen) ToggleFullscreen();
        ShowTaking(false);
        UpdateStartQuizButtonLabel();
        NotifyEdited();
        _requestImmediateSave?.Invoke();
        UiMotion.CrossFadePanels(TakingHost, QuestionsHost, -1, UiMotion.SectionMs, () => { if (_taking is null) TakingHost.Child = null; });
    }

    private void KeepProgress()
    {
        if (_taking is { ShowsResults: false } taking && _takingKeepsProgress) _sourceDocument.ProgressSession = taking.CaptureProgress();
    }

    // The questions asked are copies of the quiz's own; their Id tells which was right or missed.
    private void RecordCompletedAttempt(QuizDocument attempted, QuizAttempt attempt, QuizAttempt? before)
    {
        var asked = attempted.Questions.ToDictionary(question => question.Id);
        foreach (var question in _sourceDocument.Questions ?? [])
            if (asked.TryGetValue(question.Id, out var answered)) question.LastAttemptCorrect = answered.LastAttemptCorrect;
        if (_takingKeepsProgress) _sourceDocument.ProgressSession = null;
        // A retry from the results asks only some of the questions again, or all of them anew.
        _takingKeepsProgress = false;
        var attempts = _sourceDocument.Attempts ??= [];
        if (before is null) attempts.Add(attempt);
        // Not there any more when the history was cleared meanwhile.
        else if (attempts.IndexOf(before) is >= 0 and var at) attempts[at] = attempt;
        UpdateStartQuizButtonLabel();
        NotifyEdited();
        _requestImmediateSave?.Invoke();
    }
}
