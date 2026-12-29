using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using Scriblucent.Animations;
using Scriblucent.Controls;
using Scriblucent.Localization;
using Scriblucent.Models;
using Scriblucent.Services;
using Scriblucent.Services.AI;

namespace Scriblucent.Views;

/// <summary>A quiz being taken, and its results after: fills the quiz's own tab in place of its questions.</summary>
public partial class QuizTaking : UserControl
{
    private const string PlainTextAnswerMarker = "__PLAINTEXT__:";
    private const double WithoutNumbersBelow = 620, ResultsInOneLine = 640;

    private QuizDocument _quiz;
    private readonly int _timeLimitSeconds; // 0: none
    private int _current;
    private readonly Dictionary<int, List<QuizOption>> _answers = [];
    private readonly HashSet<int> _flagged = [];
    private readonly HashSet<int> _hintsShown = [];
    private readonly Dictionary<int, (string Given, Task<AnswerMark> Mark)> _compared = [];
    private readonly Dictionary<int, bool> _personSays = [];
    private readonly HashSet<int> _checked = [];
    private CancellationTokenSource _comparing = new();
    private readonly ObservableCollection<object> _results = [];
    private List<QuizNavItem> _numbers = [];
    private readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private readonly Stopwatch _running = new();
    private TimeSpan _before;
    private TimeSpan _took;
    private bool _onlyMissed, _loading, _celebrated;

    internal bool ShowsResults { get; private set; }
    public QuizAttempt? LastAttempt { get; private set; }

    /// <summary>A score was computed: the last question was handed in, or the time ran out. It comes again, with the
    /// attempt it stands in for, when a typed answer's mark changed since.</summary>
    public event Action<QuizAttempt, QuizAttempt?>? AttemptSubmitted;
    /// <summary>An answer, a flag or the question changed: what <see cref="CaptureProgress"/> returns is new.</summary>
    public event Action? ProgressChanged;
    public event Action? Finished;
    /// <summary>The time to show, and whether little of it is left; null once the results show.</summary>
    public event Action<TimeSpan?, bool>? ClockChanged;

    public QuizTaking(QuizDocument quiz, int timeLimitSeconds = 0, QuizProgressSession? resumeFrom = null)
    {
        ArgumentNullException.ThrowIfNull(quiz);
        InitializeComponent();
        _quiz = quiz;
        _timeLimitSeconds = timeLimitSeconds;
        ResultsQuestionsList.ItemsSource = _results;
        CommandBindings.Add(new(QuizResultItem.CountAsRight, (_, e) => Decide(e.OriginalSource, true)));
        CommandBindings.Add(new(QuizResultItem.CountAsWrong, (_, e) => Decide(e.OriginalSource, false)));
        CommandBindings.Add(new(QuizResultItem.ShowInNote, (_, e) => ShowInNote(e.OriginalSource)));

        // A resumed quiz goes on with the questions as they were asked: shuffling again, or a quiz
        // edited since, would no longer fit the answers given.
        if (resumeFrom is { Questions.Count: > 0 })
        {
            _quiz.Questions = resumeFrom.Questions;
            _current = Math.Clamp(resumeFrom.CurrentQuestionIndex, 0, _quiz.Questions.Count - 1);
            _before = TimeSpan.FromSeconds(resumeFrom.ElapsedSeconds);
            RestoreAnswers(resumeFrom);
        }
        else ShuffleAsAsked(_quiz);

        _tick.Tick += (_, _) => ShowTime();
        // A click beside the answers takes the keyboard from the title.
        MouseDown += (_, _) => FocusAnswer();
        SizeChanged += (_, e) => { if (e.WidthChanged) FitWidth(); };
        ResultsView.SizeChanged += (_, e) => { if (e.WidthChanged) FitWidth(); };
        BuildNumbers();
        LoadQuestion();
    }

    /// <summary>In a narrow place the numbers go, and what to do next stands under the result. While the note
    /// slides in or out they already go by the room there will be, and move along with it.</summary>
    private void FitWidth()
    {
        var width = ActualWidth - (Note?.StillToTake ?? 0);
        var numbers = width >= WithoutNumbersBelow;
        UiMotion.AnimateLayoutReveal(QuestionNavPanel, numbers, axis: Orientation.Horizontal, animate: IsLoaded, soften: true, durationMs: 220);
        // Beside the result only once there is room, not as soon as there will be.
        var room = width - (numbers ? QuestionNavPanel.Width : 0);
        if (ResultsView.IsVisible) room = Math.Min(room, ResultsView.ActualWidth);
        var dock = room < ResultsInOneLine ? Dock.Bottom : Dock.Right;
        if (DockPanel.GetDock(ResultsActions) == dock) return;
        LayoutFlipTransition.Position list = new(ResultsQuestionsList, ResultsQuestionsList.TranslatePoint(new Point(), ResultsView));
        DockPanel.SetDock(ResultsActions, dock);
        ResultsActions.Margin = dock == Dock.Bottom ? new Thickness(-10, 8, 0, 0) : new Thickness(12, 0, 0, 0);
        if (!ResultsView.IsVisible) return;
        LayoutFlipTransition.Play(ResultsView, [list]);
        ResultsActions.Opacity = 0;
        UiMotion.Fade(ResultsActions, 1, 220, UiMotion.InOutSine);
    }

    /// <summary>Lets the time run; it starts once the quiz is on the screen.</summary>
    internal void Start()
    {
        _running.Start();
        _tick.Start();
        ShowTime();
        FocusAnswer();
    }

    internal void Stop()
    {
        _running.Stop();
        _tick.Stop();
        _comparing.Cancel();
        StudyCelebration.Stop(CelebrationOverlay);
    }

    private TimeSpan Elapsed => _before + _running.Elapsed;

    private void ShowTime()
    {
        if (ShowsResults) return;
        if (_timeLimitSeconds == 0) { ClockChanged?.Invoke(Elapsed, false); return; }
        var left = TimeSpan.FromSeconds(Math.Ceiling(Math.Max(0, _timeLimitSeconds - Elapsed.TotalSeconds)));
        ClockChanged?.Invoke(left, left.TotalSeconds <= 30);
        if (left <= TimeSpan.Zero) ShowResults();
    }

    internal static string TimeText(TimeSpan time)
        => time.ToString(time.TotalHours >= 1 ? @"h\:mm\:ss" : @"mm\:ss", CultureInfo.InvariantCulture);

    // Progress

    private void RestoreAnswers(QuizProgressSession from)
    {
        for (var i = 0; i < _quiz.Questions.Count; i++)
        {
            var question = _quiz.Questions[i];
            if (from.FlaggedQuestionIds.Contains(question.Id)) _flagged.Add(i);
            if (question.Type == QuizQuestionType.PlainText)
            {
                if (from.PlainTextAnswersByQuestionId.TryGetValue(question.Id, out var text) && !string.IsNullOrEmpty(text))
                    _answers[i] = [OwnWords(text)];
            }
            else if (from.SelectedOptionIndexesByQuestionId.TryGetValue(question.Id, out var indexes))
            {
                var chosen = indexes.Where(index => index >= 0 && index < question.Options.Count).Select(index => question.Options[index]).ToList();
                if (chosen.Count > 0) _answers[i] = chosen;
            }
            if (from.SaidRightByQuestionId.TryGetValue(question.Id, out var right)) _personSays[i] = right;
            if (from.CheckedQuestionIds.Contains(question.Id) && IsAnswered(i)) _ = CheckAsync(i);
            else if (i != _current) Compare(i);
        }
    }

    /// <summary>The unfinished attempt, to go on with later. None once the results show, and none for the
    /// missed questions alone: they must not stand in for the whole quiz.</summary>
    public QuizProgressSession? CaptureProgress()
    {
        if (ShowsResults || _onlyMissed || _quiz.Questions is not { Count: > 0 })
            return null;

        var session = new QuizProgressSession
        {
            Questions = _quiz.Questions,
            CurrentQuestionIndex = _current,
            TimeLimitSeconds = _timeLimitSeconds,
            ElapsedSeconds = (long)Elapsed.TotalSeconds
        };
        for (var i = 0; i < _quiz.Questions.Count; i++)
        {
            var question = _quiz.Questions[i];
            if (_flagged.Contains(i)) session.FlaggedQuestionIds.Add(question.Id);
            if (!IsAnswered(i)) continue;
            if (_checked.Contains(i)) session.CheckedQuestionIds.Add(question.Id);
            if (_personSays.TryGetValue(i, out var right)) session.SaidRightByQuestionId[question.Id] = right;
            if (question.Type == QuizQuestionType.PlainText) session.PlainTextAnswersByQuestionId[question.Id] = OwnWords(_answers[i]);
            else session.SelectedOptionIndexesByQuestionId[question.Id] = [.. _answers[i].Select(option => question.Options.IndexOf(option)).Where(index => index >= 0)];
        }
        return session;
    }

    private static void ShuffleAsAsked(QuizDocument quiz)
    {
        if (quiz.Questions is not { Count: > 0 }) return;
        if (quiz.ShuffleQuestions) QuizLibraryWindow.Shuffle(quiz.Questions);
        if (!quiz.ShuffleOptions) return;
        foreach (var question in quiz.Questions)
            if (question.Options is { Count: > 0 }) QuizLibraryWindow.Shuffle(question.Options);
    }

    // The question

    private QuizQuestion Question => _quiz.Questions[_current];
    private bool IsLast => _current == _quiz.Questions.Count - 1;

    private void LoadQuestion()
    {
        var question = Question;
        var ownWords = question.Type == QuizQuestionType.PlainText;
        var several = question.Type == QuizQuestionType.MultipleChoice;
        ProgressText.Text = string.Format(LocalizationService.GetString("QuizQuestionProgressFormat"), _current + 1, _quiz.Questions.Count);
        QuestionTextBlock.Text = question.Question ?? string.Empty;
        SeveralAnswersText.Visibility = Shown(several);
        OptionsList.Visibility = Shown(!ownWords);
        OwnWordsPanel.Visibility = Shown(ownWords);
        OptionsList.ItemsSource = ownWords ? null : (question.Options ?? []).Where(option => !string.IsNullOrWhiteSpace(option?.Text))
            .Select((option, index) => new QuizTakingOption(option, index, several)).ToList();
        _loading = true;
        OwnWordsBox.MaxLength = Math.Max(0, question.PlainTextCharLimit);
        // Other words than the saved ones count only where AI can compare them.
        OwnWordsBox.SetBinding(FieldHint.TextProperty, new Binding(AnswerMarker.CanCompare(question) ? "[QuizOwnWordsHint]" : "[QuizPlainTextPracticePlaceholder]") { Source = LocalizationProvider.Instance });
        OwnWordsBox.Text = ownWords && _answers.TryGetValue(_current, out var given) ? OwnWords(given) : string.Empty;
        _loading = false;
        ShowOwnWordsCount();
        ShowChosen();

        var hint = question.Hint?.Trim() ?? string.Empty;
        HintTextBlock.Text = hint;
        ShowHintButton.Visibility = Shown(hint.Length > 0 && !_hintsShown.Contains(_current) && !_checked.Contains(_current));
        HintBox.Visibility = Shown(hint.Length > 0 && _hintsShown.Contains(_current));

        PreviousButton.Visibility = Shown(_current > 0 && !_quiz.ExamMode);
        ShowVerdict();
        ShowFlag();
        ShowNumbers();
        QuestionScroller.ScrollToTop();
    }

    private static Visibility Shown(bool shown) => shown ? Visibility.Visible : Visibility.Collapsed;

    private void FocusAnswer()
    {
        if (OwnWordsPanel.Visibility != Visibility.Visible || ShowsResults) { Focus(); return; }
        OwnWordsBox.Focus();
        OwnWordsBox.CaretIndex = OwnWordsBox.Text.Length;
    }

    private void GoTo(int index)
    {
        if (index < 0 || index >= _quiz.Questions.Count || index == _current) return;
        var direction = index > _current ? 1 : -1;
        Compare(_current);
        // The note would answer the next question.
        Note?.Close();
        _current = index;
        ProgressChanged?.Invoke();
        if (UiMotion.IsMotionDisabled) { LoadQuestion(); FocusAnswer(); return; }

        var translate = UiMotion.EnsureTranslate(QuestionView);
        var away = -direction * UiMotion.NavShiftX;
        UiMotion.RunComposited(QuestionView,
            [UiMotion.Track(70, UiMotion.InQuad, QuestionView.Opacity, 0, value => QuestionView.Opacity = value),
             UiMotion.Track(70, UiMotion.InQuad, 0, away, value => translate.X = value)],
            () =>
            {
                if (ShowsResults) return;
                LoadQuestion();
                FocusAnswer();
                UiMotion.RunComposited(QuestionView,
                    [UiMotion.Track(160, UiMotion.OutSine, 0, 1, value => QuestionView.Opacity = value),
                     UiMotion.Track(160, UiMotion.InOutSine, -away, 0, value => translate.X = value)]);
            });
    }

    private void OptionButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: QuizTakingOption option }) Choose(option);
    }

    private void Choose(QuizTakingOption option)
    {
        if (_checked.Contains(_current)) return;
        var chosen = _answers.TryGetValue(_current, out var before) ? before : _answers[_current] = [];
        if (!option.IsSquare) { chosen.Clear(); chosen.Add(option.Option); }
        else if (!chosen.Remove(option.Option)) chosen.Add(option.Option);
        ShowChosen();
        ShowNext();
        ShowNumbers();
        ProgressChanged?.Invoke();
    }

    private void ShowChosen()
    {
        _answers.TryGetValue(_current, out var chosen);
        foreach (var option in OptionsList.Items.OfType<QuizTakingOption>()) option.IsSelected = chosen?.Contains(option.Option) == true;
    }

    private void OwnWordsBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_loading) return;
        _answers[_current] = [OwnWords(OwnWordsBox.Text)];
        ShowOwnWordsCount();
        ShowNext();
        ShowNumbers();
        ProgressChanged?.Invoke();
    }

    // Each answer checked before the next question

    /// <summary>What the button does now: an answer is checked first, a question left open is passed by.</summary>
    private bool Checks => _quiz.ShowAnswers && IsAnswered(_current) && !_checked.Contains(_current);

    private void ShowNext()
        => NextButton.Content = LocalizationService.GetString(Checks ? "StudyCheck" : IsLast ? "QuizSubmitDialogConfirm" : "QuizNextButton");

    private void CheckCurrent()
    {
        _ = CheckAsync(_current);
        ShowHintButton.Visibility = Visibility.Collapsed;
        ShowVerdict();
        ShowNumbers();
        VerdictBox.Opacity = 0;
        UiMotion.Fade(VerdictBox, 1, UiMotion.OpenMs, UiMotion.OutQuad);
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () => VerdictBox.BringIntoView());
        ProgressChanged?.Invoke();
    }

    /// <summary>The answer stays as it is now; a typed one may need the model for its mark.</summary>
    private async Task CheckAsync(int index)
    {
        _checked.Add(index);
        Compare(index);
        if (!_compared.TryGetValue(index, out var compared) || compared.Mark.IsCompleted) return;
        var comparing = _comparing;
        await Task.WhenAny(compared.Mark);
        if (comparing.IsCancellationRequested || ShowsResults) return;
        ShowNumbers();
        if (index == _current) ShowVerdict();
    }

    private void ShowVerdict()
    {
        var isChecked = _checked.Contains(_current);
        foreach (var option in OptionsList.Items.OfType<QuizTakingOption>()) option.IsChecked = isChecked;
        OptionsList.IsHitTestVisible = !isChecked;
        OwnWordsBox.IsReadOnly = isChecked;
        VerdictBox.Visibility = Shown(isChecked);
        Breath.Stop(VerdictMark);
        ShowNext();
        if (!isChecked) return;

        var answer = Answer(Question, _current);
        VerdictMark.Mark = answer.Mark;
        if (answer.Mark == AnswerMark.Waiting) Breath.Start(VerdictMark);
        VerdictText.Text = LocalizationService.GetString(answer.Mark switch
        {
            AnswerMark.Right => "QuizCorrect",
            AnswerMark.Half => "QuizPartlyCorrect",
            AnswerMark.Wrong => "QuizIncorrect",
            AnswerMark.Waiting => "QuizResultsWaiting",
            _ => "StudyMarkUnsure"
        });
        VerdictByAi.Visibility = Shown(answer.IsByAi);
        VerdictRight.Visibility = Shown(answer.IsOwnWords);
        VerdictRightAnswer.Text = Question.PlainTextAnswer;
        VerdictExplanation.Text = Question.Explanation?.Trim();
        VerdictExplanation.Visibility = Shown(!string.IsNullOrEmpty(VerdictExplanation.Text));
        VerdictCountAsRight.Visibility = Shown(answer.IsOwnWords && answer.Mark is not (AnswerMark.Right or AnswerMark.Waiting));
        VerdictCountAsWrong.Visibility = Shown(answer.IsOwnWords && answer.Mark is AnswerMark.Right or AnswerMark.Unsure);
        ShowNoted();
    }

    private void VerdictCountAsRight_Click(object sender, RoutedEventArgs e) => DecideNow(true);
    private void VerdictCountAsWrong_Click(object sender, RoutedEventArgs e) => DecideNow(false);

    private void DecideNow(bool right)
    {
        _personSays[_current] = right;
        ShowVerdict();
        ShowNumbers();
        FocusAnswer();
        ProgressChanged?.Invoke();
    }

    private void VerdictShowInNote_Click(object sender, RoutedEventArgs e)
    {
        ShowInNote(_current);
        // Enter goes on from here.
        FocusAnswer();
    }

    // The count matters only when the limit comes near.
    private void ShowOwnWordsCount()
    {
        var limit = OwnWordsBox.MaxLength;
        OwnWordsCount.Text = string.Format(LocalizationService.GetString("QuizCharactersWithLimitFormat"), OwnWordsBox.Text.Length, limit);
        OwnWordsCount.Visibility = Shown(limit > 0 && OwnWordsBox.Text.Length >= limit * .8);
    }

    private void ShowHintButton_Click(object sender, RoutedEventArgs e)
    {
        _hintsShown.Add(_current);
        ShowHintButton.Visibility = Visibility.Collapsed;
        HintBox.Visibility = Visibility.Visible;
        HintBox.Opacity = 0;
        UiMotion.Fade(HintBox, 1, UiMotion.OpenMs, UiMotion.OutQuad);
    }

    private void FlagQuestionButton_Click(object sender, RoutedEventArgs e)
    {
        if (!_flagged.Add(_current)) _flagged.Remove(_current);
        ShowFlag();
        ShowNumbers();
        ProgressChanged?.Invoke();
    }

    private void ShowFlag()
    {
        var flagged = _flagged.Contains(_current);
        FlagQuestionLabel.Text = LocalizationService.GetString(flagged ? "QuizFlaggedForReview" : "QuizFlagQuestion");
        FlagQuestionButton.SetResourceReference(ForegroundProperty, flagged ? "AccentWarningSubtleForeground" : "TextColorSecondary");
        FlagQuestionButton.ToolTip = LocalizationService.GetString(flagged ? "QuizUnflagQuestion" : "QuizFlagQuestionTooltip");
        AutomationProperties.SetName(FlagQuestionButton, LocalizationService.GetString(flagged ? "QuizUnflagQuestion" : "QuizFlagQuestion"));
    }

    // The numbers at the side

    private void BuildNumbers()
    {
        _numbers = [.. Enumerable.Range(0, _quiz.Questions.Count).Select(index => new QuizNavItem(index))];
        QuestionNavItemsControl.ItemsSource = _numbers;
    }

    private void ShowNumbers()
    {
        foreach (var item in _numbers)
        {
            var answered = IsAnswered(item.Index);
            item.IsFlagged = _flagged.Contains(item.Index);
            item.IsCurrent = !ShowsResults && item.Index == _current;
            item.CanJump = ShowsResults || !_quiz.ExamMode;
            item.State = !ShowsResults && !_checked.Contains(item.Index) ? answered ? QuizNumberState.Answered : QuizNumberState.None : MarkOf(item.Index) switch
            {
                AnswerMark.Right => QuizNumberState.Right,
                AnswerMark.Half => QuizNumberState.Partly,
                AnswerMark.Wrong => QuizNumberState.Wrong,
                _ => QuizNumberState.Answered
            };
            var format = (answered, item.IsFlagged) switch
            {
                (true, true) => "QuizAnsweredFlaggedNavTooltipFormat",
                (false, true) => "QuizFlaggedNavTooltipFormat",
                (true, false) => "QuizAnsweredNavTooltipFormat",
                _ => "QuizQuestionNumberFormat"
            };
            var text = string.Format(LocalizationService.GetString(format), item.Index + 1);
            item.NavToolTip = item.IsCurrent ? text + " · " + LocalizationService.GetString("QuizCurrentQuestion") : text;
        }
        NavStatusText.Text = ShowsResults ? LocalizationService.GetString("QuizNavResultsHint")
            : _quiz.ExamMode ? LocalizationService.GetString("QuizNavExamHint")
            : string.Format(LocalizationService.GetString("QuizAnsweredCountFormat"), _numbers.Count(item => IsAnswered(item.Index)), _numbers.Count);
        if (!ShowsResults && _numbers.Count > 0) (QuestionNavItemsControl.ItemContainerGenerator.ContainerFromIndex(_current) as FrameworkElement)?.BringIntoView();
    }

    private void QuestionNavButton_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: QuizNavItem number }) return;
        if (ShowsResults) ShowResult(number.Index);
        else if (!_quiz.ExamMode) GoTo(number.Index);
    }

    private void PreviousButton_Click(object sender, RoutedEventArgs e) => GoTo(_current - 1);

    private void NextButton_Click(object sender, RoutedEventArgs e)
    {
        if (Checks) { CheckCurrent(); return; }
        if (!IsLast) { GoTo(_current + 1); return; }
        // Every answer has been seen: nothing is left to think over.
        if (_checked.Count == _quiz.Questions.Count) { ShowResults(); return; }
        Compare(_current); // while the question is on the screen
        if (ModernDialog.Show(
                Window.GetWindow(this),
                LocalizationService.GetString("QuizSubmitDialogTitle"),
                LocalizationService.GetString("QuizSubmitDialogMessage"),
                ModernDialogTone.Question,
                LocalizationService.GetString("QuizSubmitDialogConfirm"),
                LocalizationService.GetString("QuizSubmitDialogCancel")) == ModernDialogResult.Primary && !ShowsResults)
            ShowResults();
    }

    /// <summary>1-9 choose an answer, Enter goes on (also from the text field).</summary>
    internal void HandleKey(KeyEventArgs e)
    {
        if (e.OriginalSource is ButtonBase && e.Key is (Key.Space or Key.Enter) || e.OriginalSource is TextBoxBase typing && typing != OwnWordsBox) return;
        if (e.Key == Key.Enter)
        {
            if (!ShowsResults) NextButton_Click(this, new RoutedEventArgs());
            else if (DoneButton.IsVisible) Finished?.Invoke();
            else return;
            e.Handled = true;
        }
        else if (!ShowsResults && e.OriginalSource is not TextBoxBase
            && (e.Key is >= Key.D1 and <= Key.D9 ? e.Key - Key.D1 : e.Key is >= Key.NumPad1 and <= Key.NumPad9 ? e.Key - Key.NumPad1 : -1) is >= 0 and var index
            && index < OptionsList.Items.Count)
        {
            Choose((QuizTakingOption)OptionsList.Items[index]);
            e.Handled = true;
        }
    }

    // Scoring

    private bool IsAnswered(int index) => _answers.TryGetValue(index, out var given) && given.Count > 0
        && (_quiz.Questions[index].Type != QuizQuestionType.PlainText || !string.IsNullOrWhiteSpace(OwnWords(given)));

    private static QuizOption OwnWords(string text) => new() { Text = PlainTextAnswerMarker + text };
    private static string OwnWords(List<QuizOption> given)
        => given.Count > 0 && given[0].Text is { } text && text.StartsWith(PlainTextAnswerMarker, StringComparison.Ordinal) ? text[PlainTextAnswerMarker.Length..] : string.Empty;

    private static List<QuizOption> RightOptions(QuizQuestion question) => question.Options?.Where(option => option.IsCorrect).ToList() ?? [];

    private static bool IsRight(QuizQuestion question, List<QuizOption> given)
    {
        if (question.Type != QuizQuestionType.PlainText)
        {
            var right = RightOptions(question);
            return given.Count == right.Count && given.All(right.Contains);
        }
        return AnswerMarker.IsSame(question, OwnWords(given));
    }

    /// <summary>Has a typed answer compared by its meaning, while the person goes on.</summary>
    private void Compare(int index)
    {
        var question = _quiz.Questions[index];
        if (question.Type != QuizQuestionType.PlainText || !IsAnswered(index) || IsRight(question, _answers[index]) || !AnswerMarker.CanCompare(question)) return;
        var given = OwnWords(_answers[index]);
        if (_compared.TryGetValue(index, out var before) && before.Given == given) return;
        _compared[index] = (given, AnswerMarker.CompareAsync(question, given, _comparing.Token));
    }

    private bool IsOwnWords(int index) => IsAnswered(index) && _quiz.Questions[index] is { Type: QuizQuestionType.PlainText } question && !IsRight(question, _answers[index]);

    private AnswerMark MarkOf(int index)
    {
        if (!IsAnswered(index)) return AnswerMark.Wrong;
        if (!IsOwnWords(index)) return IsRight(_quiz.Questions[index], _answers[index]) ? AnswerMark.Right : AnswerMark.Wrong;
        if (_personSays.TryGetValue(index, out var right)) return right ? AnswerMark.Right : AnswerMark.Wrong;
        if (!_compared.TryGetValue(index, out var compared) || compared.Given != OwnWords(_answers[index])) return AnswerMark.Wrong;
        return compared.Mark.IsCompletedSuccessfully ? compared.Mark.Result : AnswerMark.Waiting;
    }

    // As Moodle scores several answers: right ones add, wrong ones take away, never below zero, so that
    // choosing everything cannot beat choosing only the right ones.
    private double Points(int index)
    {
        if (!IsAnswered(index)) return 0;
        var (question, given) = (_quiz.Questions[index], _answers[index]);
        if (question.Type == QuizQuestionType.MultipleChoice && _quiz.PartialCreditMultipleChoice && RightOptions(question).Count is > 0 and var right)
            return Math.Clamp((given.Count(option => option.IsCorrect) - given.Count(option => !option.IsCorrect)) / (double)right, 0, 1);
        return MarkOf(index) switch { AnswerMark.Right => 1, AnswerMark.Half => .5, _ => 0 };
    }

    // Results

    private void ShowResults()
    {
        if (ShowsResults) return;
        ShowsResults = true;
        _tick.Stop();
        _running.Stop();
        _took = _timeLimitSeconds > 0 && Elapsed.TotalSeconds > _timeLimitSeconds ? TimeSpan.FromSeconds(_timeLimitSeconds) : Elapsed;
        for (var i = 0; i < _quiz.Questions.Count; i++) Compare(i);
        Score();
        _ = FollowAsync();

        void Turn()
        {
            FillResults();
            ClockChanged?.Invoke(null, false);
            QuestionScroller.Visibility = Visibility.Collapsed;
            ResultsView.Visibility = Visibility.Visible;
            Focus();
        }
        void Reveal() => Dispatcher.BeginInvoke(DispatcherPriority.Render, () =>
        {
            if (!ShowsResults) return;
            if (IsWaiting) Breath.Start(ResultsEmblem);
            else { Celebrate(); ResultsEmblem.Play(); }
            StudyCelebration.RevealScore(ResultsTitleText, ResultsScoreText, ResultsDetailText);
        });
        if (UiMotion.IsMotionDisabled) { Turn(); Reveal(); return; }
        UiMotion.RunComposited(QuestionView,
            [UiMotion.Track(80, UiMotion.InQuad, QuestionView.Opacity, 0, value => QuestionView.Opacity = value)],
            () =>
            {
                Turn();
                ResultsTitleText.Opacity = ResultsScoreText.Opacity = ResultsDetailText.Opacity = 0;
                UiMotion.RunComposited(ResultsView, [UiMotion.Track(100, UiMotion.OutSine, 0, 1, value => ResultsView.Opacity = value)], Reveal);
            });
    }

    private bool IsWaiting => Enumerable.Range(0, _quiz.Questions.Count).Any(index => MarkOf(index) == AnswerMark.Waiting);
    private bool HasPassed => LastAttempt?.Passed == true;

    private void Score()
    {
        var answers = _quiz.Questions.Select(Answer).ToList();
        for (var i = 0; i < answers.Count; i++)
            _quiz.Questions[i].LastAttemptCorrect = answers[i].IsUngraded ? null : answers[i].Mark == AnswerMark.Right;
        var before = LastAttempt;
        LastAttempt = new QuizAttempt
        {
            Date = before?.Date ?? DateTime.Now,
            CorrectCount = answers.Count(answer => answer.Mark == AnswerMark.Right),
            TotalQuestions = answers.Count,
            EarnedPoints = Enumerable.Range(0, answers.Count).Sum(Points),
            TimeTaken = _took,
            QuizTitle = _quiz.Title ?? string.Empty,
            PassingScorePercent = Math.Clamp(_quiz.PassingScorePercent, 0, 100),
        };
        LastAttempt.Keep(answers);
        AttemptSubmitted?.Invoke(LastAttempt, before);
    }

    /// <summary>The answers still being compared, one after another as they come.</summary>
    private async Task FollowAsync()
    {
        var comparing = _comparing;
        foreach (var (_, mark) in _compared.Values.ToList())
        {
            if (mark.IsCompleted) continue;
            await Task.WhenAny(mark);
            if (comparing.IsCancellationRequested) return;
            ScoreAgain();
            // Before the results are on the screen, their own arrival shows it.
            if (IsWaiting || ResultsView.Visibility != Visibility.Visible) continue;
            Breath.Stop(ResultsEmblem);
            ResultsEmblem.Play();
            Celebrate();
        }
    }

    private void ScoreAgain()
    {
        Score();
        FillResults();
    }

    private void Celebrate()
    {
        if (_celebrated || !HasPassed) return;
        _celebrated = true;
        StudyCelebration.PlayConfetti(CelebrationOverlay, origin: ResultsEmblem);
    }

    private void FillResults()
    {
        if (LastAttempt is not { } attempt) return;
        var rows = _quiz.Questions.Select(Answer).Select((answer, index) => new QuizResultItem(answer, index) { IsFlagged = _flagged.Contains(index), HasNote = Note?.HasNote == true }).ToLookup(row => row.Mark);
        int half = rows[AnswerMark.Half].Count(), unsure = rows[AnswerMark.Unsure].Count(), missed = rows[AnswerMark.Wrong].Count() + half;
        var waits = rows[AnswerMark.Waiting].Any();
        ResultsEmblem.IsGood = HasPassed;
        ResultsEmblem.Ratio = attempt.Points / attempt.TotalQuestions;
        ResultsTitleText.Text = LocalizationService.GetString(waits ? "QuizResultsWaiting" : attempt.Passed switch { true => "QuizPassedResult", false => "QuizFailedResult", _ => "QuizResultsUnsure" });
        var right = attempt.CorrectCount + half / 2;
        ResultsScoreText.Text = string.Format(LocalizationService.GetString("QuizRightCountFormat"), half % 2 == 0 ? $"{right}" : right == 0 ? "½" : $"{right}½", attempt.TotalQuestions)
            + (unsure > 0 ? ", " + string.Format(LocalizationService.GetString("QuizToCheckFormat"), unsure) : "");
        ResultsDetailText.Text = string.Format(LocalizationService.GetString("QuizPassingAndTimeFormat"), attempt.PassingScorePercent, TimeText(attempt.TimeTaken))
            + (rows.SelectMany(row => row).Count(row => row.IsByAi) is > 0 and var byAi ? "\n" + string.Format(LocalizationService.GetString("QuizMarkedByAiFormat"), byAi) : "");

        // One attempt is one attempt: an exam offers no other.
        RetryAllButton.Visibility = Shown(!_quiz.ExamMode);
        RetryWrongButton.Visibility = Shown(!_quiz.ExamMode && missed > 0);
        DoneButton.Visibility = Shown(_quiz.ExamMode || missed == 0);
        RetryWrongLabel.Text = string.Format(LocalizationService.GetString("QuizPracticeMissedCountFormat"), missed);

        ShowRows(rows);
        ShowNoted();
        ShowNumbers();
    }

    /// <summary>Only what changed is put in or taken out, so the list stays where it is.</summary>
    private void ShowRows(ILookup<AnswerMark, QuizResultItem> rows)
    {
        var shown = new List<object>();
        foreach (var mark in Enum.GetValues<AnswerMark>().Where(rows.Contains))
        {
            var section = _results.OfType<QuizResultSection>().FirstOrDefault(section => section.Mark == mark) ?? new(mark, LocalizationService.GetString("QuizResults" + mark));
            var before = section.Rows.ToDictionary(row => row.Index);
            section.Rows = [.. CardRow.Join(rows[mark]).Select(row => before.TryGetValue(row.Index, out var same) && same.Part == row.Part ? same : row)];
            shown.Add(section);
            if (section.IsOpen) shown.AddRange(section.Rows);
        }
        static object Key(object item) => item is QuizResultItem row ? row.Id : item;
        var stays = shown.Select(Key).ToHashSet();
        for (var i = _results.Count - 1; i >= 0; i--)
            if (!stays.Contains(Key(_results[i]))) _results.RemoveAt(i);
        for (var i = 0; i < shown.Count; i++)
            if (i >= _results.Count || !Key(_results[i]).Equals(Key(shown[i]))) _results.Insert(i, shown[i]);
            else if (!ReferenceEquals(_results[i], shown[i])) _results[i] = shown[i];
    }

    private void Decide(object source, bool right)
    {
        if (source is not FrameworkElement { DataContext: QuizResultItem row }) return;
        _personSays[row.Index] = right;
        ScoreAgain();
        // Its row went to where it belongs now.
        Focus();
        if (!IsWaiting) Celebrate();
    }

    private AttemptAnswer Answer(QuizQuestion question, int index)
    {
        var given = _answers.GetValueOrDefault(index) ?? [];
        var typed = question.Type == QuizQuestionType.PlainText;
        string Lettered(IEnumerable<QuizOption> options) => string.Join(", ", options.Select(option =>
            question.Options.IndexOf(option) is >= 0 and var at ? QuizOptionMarker.FormatWithLetter(at, option.Text) : option.Text));
        var (mark, ownWords) = (MarkOf(index), IsOwnWords(index));
        var isPlain = mark == AnswerMark.Right && !ownWords;
        return new()
        {
            QuestionId = question.Id,
            Question = question.Question,
            Given = !IsAnswered(index) ? null : typed ? OwnWords(given) : Lettered(given),
            Right = isPlain ? null : typed ? question.PlainTextAnswer : Lettered(RightOptions(question)),
            Explanation = isPlain || string.IsNullOrWhiteSpace(question.Explanation) ? null : question.Explanation.Trim(),
            IsOwnWords = ownWords,
            Mark = mark,
            IsByAi = ownWords && _compared.ContainsKey(index) && !_personSays.ContainsKey(index) && mark is (AnswerMark.Right or AnswerMark.Half or AnswerMark.Wrong)
        };
    }

    /// <summary>The quiz's note, to be read beside the results or a checked answer; never while a question is asked.</summary>
    internal NotePanel? Note
    {
        get;
        set
        {
            if (field is { } before) { before.Changed -= ShowNoted; before.Left -= FocusResults; before.Moving -= FitWidth; }
            field = value;
            if (value is not null) { value.Changed += ShowNoted; value.Left += FocusResults; value.Moving += FitWidth; }
            ShowNoted();
        }
    }

    private void FocusResults() => Focus();

    private void ShowNoted()
    {
        foreach (var row in _results.OfType<QuizResultSection>().SelectMany(section => section.Rows))
            (row.HasNote, row.IsInNote) = (Note?.HasNote == true, _quiz.Questions[row.Index].Id.Equals(Note?.Shows));
        VerdictShowInNote.Visibility = Shown(Note?.HasNote == true);
        EditorChromeContext.SetIsActive(VerdictShowInNote, Question.Id.Equals(Note?.Shows));
    }

    private void ShowInNote(object source)
    {
        if (source is FrameworkElement { DataContext: QuizResultItem row }) ShowInNote(row.Index);
    }

    private void ShowInNote(int index)
    {
        var question = _quiz.Questions[index];
        // "True" stands in no note: what it is said of does.
        var answer = question.Type switch
        {
            QuizQuestionType.PlainText => question.PlainTextAnswer ?? "",
            QuizQuestionType.TrueFalse => "",
            _ => string.Join(" ", RightOptions(question).Select(option => option.Text))
        };
        Note?.Toggle(new(question.Id, places => places.Find(question.Question, answer)));
    }

    private void ResultSection_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: QuizResultSection section }) Open(section, !section.IsOpen);
    }

    private void Open(QuizResultSection section, bool open)
    {
        if (section.IsOpen == open) return;
        section.IsOpen = open;
        var at = _results.IndexOf(section) + 1;
        for (var i = 0; i < section.Rows.Count; i++)
            if (open) _results.Insert(at + i, section.Rows[i]);
            else _results.RemoveAt(at);
    }

    private void ShowResult(int index)
    {
        if (_results.OfType<QuizResultSection>().FirstOrDefault(section => section.Rows.Any(row => row.Index == index)) is not { } section) return;
        Open(section, true);
        var row = section.Rows.First(item => item.Index == index);
        ResultsQuestionsList.UpdateLayout();
        _resultsPanel?.BringIndexIntoViewPublic(_results.IndexOf(row));
    }

    private VirtualizingStackPanel? _resultsPanel;
    private void ResultsPanel_Loaded(object sender, RoutedEventArgs e) => _resultsPanel = (VirtualizingStackPanel)sender;

    private void DoneButton_Click(object sender, RoutedEventArgs e) => Finished?.Invoke();

    private void RetryAllButton_Click(object sender, RoutedEventArgs e) => Restart(_quiz);

    private void RetryWrongButton_Click(object sender, RoutedEventArgs e)
    {
        _onlyMissed = true;
        Restart(OnlyMissed(_quiz, [.. _quiz.Questions.Where((_, index) => MarkOf(index) is AnswerMark.Wrong or AnswerMark.Half)]));
    }

    /// <summary>The same quiz with only the questions that were missed.</summary>
    internal static QuizDocument OnlyMissed(QuizDocument quiz, List<QuizQuestion> missed)
    {
        var only = LocalizationService.GetString("QuizMissedOnlyTitleFormat");
        var tail = string.Format(only, string.Empty);
        return new QuizDocument
        {
            Id = quiz.Id,
            Title = quiz.Title.EndsWith(tail, StringComparison.Ordinal) ? quiz.Title : string.Format(only, quiz.Title),
            Questions = missed,
            Tags = quiz.Tags,
            CreatedAt = quiz.CreatedAt,
            AiModelDisplayName = quiz.AiModelDisplayName,
            SourceNoteId = quiz.SourceNoteId,
            GroupId = quiz.GroupId,
            PassingScorePercent = quiz.PassingScorePercent,
            ShuffleQuestions = quiz.ShuffleQuestions,
            ShuffleOptions = quiz.ShuffleOptions,
            PartialCreditMultipleChoice = quiz.PartialCreditMultipleChoice,
            ShowAnswers = quiz.ShowAnswers,
            ExamMode = quiz.ExamMode
        };
    }

    private void Restart(QuizDocument quiz)
    {
        Stop();
        Note?.Close();
        _quiz = quiz;
        ShuffleAsAsked(_quiz);
        _current = 0;
        _answers.Clear(); _flagged.Clear(); _hintsShown.Clear(); _compared.Clear(); _personSays.Clear(); _checked.Clear(); _results.Clear();
        _comparing = new();
        _celebrated = false;
        Breath.Stop(ResultsEmblem);
        LastAttempt = null;
        ShowsResults = false;
        _before = TimeSpan.Zero;
        _running.Reset();
        ResultsView.Visibility = Visibility.Collapsed;
        QuestionScroller.Visibility = Visibility.Visible;
        BuildNumbers();
        LoadQuestion();
        UiMotion.AnimateContentEnter(QuestionView, durationMs: UiMotion.QuickMs, offsetY: UiMotion.SubtleLiftY);
        Start();
    }
}
