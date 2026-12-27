using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Threading;
using Scriblucent.Animations;
using Scriblucent.Controls;
using Scriblucent.Localization;
using Scriblucent.Models;
using Scriblucent.Services;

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
    private readonly List<int> _missed = [];
    private readonly ObservableCollection<object> _results = [];
    private List<QuizNavItem> _numbers = [];
    private readonly DispatcherTimer _tick = new() { Interval = TimeSpan.FromMilliseconds(250) };
    private readonly Stopwatch _running = new();
    private TimeSpan _before;
    private bool _onlyMissed, _loading;

    internal bool ShowsResults { get; private set; }
    public QuizAttempt? LastAttempt { get; private set; }

    /// <summary>A score was computed: the last question was handed in, or the time ran out.</summary>
    public event Action<QuizAttempt>? AttemptSubmitted;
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
        BuildNumbers();
        LoadQuestion();
    }

    /// <summary>In a narrow place the numbers go, and what to do next stands under the result.</summary>
    private void FitWidth()
    {
        var numbers = ActualWidth >= WithoutNumbersBelow;
        QuestionNavPanel.Visibility = Shown(numbers);
        var under = ActualWidth - (numbers ? QuestionNavPanel.Width : 0) < ResultsInOneLine;
        DockPanel.SetDock(ResultsActions, under ? Dock.Bottom : Dock.Right);
        ResultsActions.Margin = under ? new Thickness(-10, 8, 0, 0) : new Thickness(12, 0, 0, 0);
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
        OwnWordsBox.Text = ownWords && _answers.TryGetValue(_current, out var given) ? OwnWords(given) : string.Empty;
        _loading = false;
        ShowOwnWordsCount();
        ShowChosen();

        var hint = question.Hint?.Trim() ?? string.Empty;
        HintTextBlock.Text = hint;
        ShowHintButton.Visibility = Shown(hint.Length > 0 && !_hintsShown.Contains(_current));
        HintBox.Visibility = Shown(hint.Length > 0 && _hintsShown.Contains(_current));

        PreviousButton.Visibility = Shown(_current > 0 && !_quiz.ExamMode);
        NextButton.Content = LocalizationService.GetString(IsLast ? "QuizSubmitDialogConfirm" : "QuizNextButton");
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
        var chosen = _answers.TryGetValue(_current, out var before) ? before : _answers[_current] = [];
        if (!option.IsSquare) { chosen.Clear(); chosen.Add(option.Option); }
        else if (!chosen.Remove(option.Option)) chosen.Add(option.Option);
        ShowChosen();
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
        ShowNumbers();
        ProgressChanged?.Invoke();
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
            item.State = ShowsResults ? _missed.Contains(item.Index) ? QuizNumberState.Wrong : QuizNumberState.Right
                : answered ? QuizNumberState.Answered : QuizNumberState.None;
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
            : string.Format(LocalizationService.GetString("QuizAnsweredCountFormat"), _numbers.Count(item => item.State == QuizNumberState.Answered), _numbers.Count);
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
        if (!IsLast) { GoTo(_current + 1); return; }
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
        var typed = Plain(OwnWords(given), question.PlainTextIgnorePunctuation);
        var expected = Plain(question.PlainTextAnswer, question.PlainTextIgnorePunctuation);
        return typed.Length > 0 && expected.Length > 0
            && string.Equals(typed, expected, question.PlainTextMatchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);
    }

    // As Moodle scores several answers: right ones add, wrong ones take away, never below zero, so that
    // choosing everything cannot beat choosing only the right ones.
    private double Points(QuizQuestion question, List<QuizOption> given)
    {
        if (question.Type == QuizQuestionType.MultipleChoice && _quiz.PartialCreditMultipleChoice && RightOptions(question).Count is > 0 and var right)
            return Math.Clamp((given.Count(option => option.IsCorrect) - given.Count(option => !option.IsCorrect)) / (double)right, 0, 1);
        return IsRight(question, given) ? 1 : 0;
    }

    private static string Plain(string? value, bool ignorePunctuation)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;
        var text = ignorePunctuation ? new string([.. value.Select(ch => char.IsPunctuation(ch) || char.IsSymbol(ch) ? ' ' : ch)]) : value;
        return string.Join(" ", text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }

    // Results

    private void ShowResults()
    {
        if (ShowsResults) return;
        ShowsResults = true;
        _tick.Stop();
        _running.Stop();
        var time = _timeLimitSeconds > 0 && Elapsed.TotalSeconds > _timeLimitSeconds ? TimeSpan.FromSeconds(_timeLimitSeconds) : Elapsed;

        var points = 0.0;
        _missed.Clear();
        for (var i = 0; i < _quiz.Questions.Count; i++)
        {
            var given = _answers.GetValueOrDefault(i) ?? [];
            var right = IsAnswered(i) && IsRight(_quiz.Questions[i], given);
            if (!right) _missed.Add(i);
            if (IsAnswered(i)) points += Points(_quiz.Questions[i], given);
            _quiz.Questions[i].LastAttemptCorrect = right;
        }

        LastAttempt = new QuizAttempt
        {
            Date = DateTime.Now,
            CorrectCount = _quiz.Questions.Count - _missed.Count,
            TotalQuestions = _quiz.Questions.Count,
            EarnedPoints = points,
            TimeTaken = time,
            QuizTitle = _quiz.Title ?? string.Empty,
            PassingScorePercent = Math.Clamp(_quiz.PassingScorePercent, 0, 100),
        };
        AttemptSubmitted?.Invoke(LastAttempt);

        // Partly right answers count in the percentage, so it is the one the history shows too.
        var passed = LastAttempt.Percentage >= LastAttempt.PassingScorePercent;
        void Turn()
        {
            FillResults(LastAttempt, passed);
            ClockChanged?.Invoke(null, false);
            QuestionScroller.Visibility = Visibility.Collapsed;
            ResultsView.Visibility = Visibility.Visible;
            Focus();
        }
        void Celebrate() => Dispatcher.BeginInvoke(DispatcherPriority.Render, () =>
        {
            if (!ShowsResults) return;
            if (passed) StudyCelebration.PlayConfetti(CelebrationOverlay, origin: ResultsEmblem);
            ResultsEmblem.Play();
            StudyCelebration.RevealScore(ResultsTitleText, ResultsScoreText, ResultsDetailText);
        });
        if (UiMotion.IsMotionDisabled) { Turn(); Celebrate(); return; }
        UiMotion.RunComposited(QuestionView,
            [UiMotion.Track(80, UiMotion.InQuad, QuestionView.Opacity, 0, value => QuestionView.Opacity = value)],
            () =>
            {
                Turn();
                ResultsTitleText.Opacity = ResultsScoreText.Opacity = ResultsDetailText.Opacity = 0;
                UiMotion.RunComposited(ResultsView, [UiMotion.Track(100, UiMotion.OutSine, 0, 1, value => ResultsView.Opacity = value)], Celebrate);
            });
    }

    private void FillResults(QuizAttempt attempt, bool passed)
    {
        ResultsEmblem.IsGood = passed;
        ResultsEmblem.Ratio = attempt.Percentage / 100d;
        ResultsTitleText.Text = LocalizationService.GetString(passed ? "QuizPassedResult" : "QuizFailedResult");
        ResultsScoreText.Text = string.Format(LocalizationService.GetString("QuizRightCountFormat"), attempt.CorrectCount, attempt.TotalQuestions);
        ResultsDetailText.Text = string.Format(LocalizationService.GetString("QuizPassingAndTimeFormat"), attempt.PassingScorePercent, TimeText(attempt.TimeTaken));

        // One attempt is one attempt: an exam offers no other.
        RetryAllButton.Visibility = Shown(!_quiz.ExamMode);
        RetryWrongButton.Visibility = Shown(!_quiz.ExamMode && _missed.Count > 0);
        DoneButton.Visibility = Shown(_quiz.ExamMode || _missed.Count == 0);
        RetryWrongLabel.Text = string.Format(LocalizationService.GetString("QuizPracticeMissedCountFormat"), _missed.Count);

        var rows = _quiz.Questions.Select((question, index) => Row(question, index)).ToLookup(row => row.IsCorrect);
        _results.Clear();
        foreach (var right in new[] { false, true })
        {
            if (!rows[right].Any()) continue;
            var section = new QuizResultSection(LocalizationService.GetString(right ? "QuizResultsRight" : "QuizResultsMissed"), CardRow.Join(rows[right]));
            _results.Add(section);
            foreach (var row in section.Rows) _results.Add(row);
        }
        ShowNumbers();
    }

    private QuizResultItem Row(QuizQuestion question, int index)
    {
        var given = _answers.GetValueOrDefault(index) ?? [];
        var ownWords = question.Type == QuizQuestionType.PlainText;
        string Lettered(IEnumerable<QuizOption> options) => string.Join(", ", options.Select(option =>
            question.Options.IndexOf(option) is >= 0 and var at ? QuizOptionMarker.FormatWithLetter(at, option.Text) : option.Text));
        var right = !_missed.Contains(index);
        return new QuizResultItem
        {
            Index = index,
            IsCorrect = right,
            IsFlagged = _flagged.Contains(index),
            HasNote = Note?.HasNote == true,
            HeaderText = $"{index + 1}. {question.Question}",
            UserAnswerText = !IsAnswered(index) ? LocalizationService.GetString("QuizNoAnswer") : ownWords ? OwnWords(given) : Lettered(given),
            CorrectAnswerText = right ? "" : ownWords ? question.PlainTextAnswer ?? "" : Lettered(RightOptions(question)),
            Explanation = right ? "" : question.Explanation?.Trim() ?? ""
        };
    }

    /// <summary>The quiz's note, to be read beside the results; never while questions are asked.</summary>
    internal NotePanel? Note
    {
        get;
        set
        {
            if (field is { } before) { before.Changed -= ShowNoted; before.Left -= FocusResults; }
            field = value;
            if (value is not null) { value.Changed += ShowNoted; value.Left += FocusResults; }
        }
    }

    private void FocusResults() => Focus();

    private void ShowNoted()
    {
        foreach (var row in _results.OfType<QuizResultSection>().SelectMany(section => section.Rows))
            (row.HasNote, row.IsInNote) = (Note?.HasNote == true, _quiz.Questions[row.Index].Id.Equals(Note?.Shows));
    }

    private void ShowInNote_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: QuizResultItem row }) return;
        var question = _quiz.Questions[row.Index];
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
        Restart(OnlyMissed(_quiz, [.. _missed.Select(index => _quiz.Questions[index])]));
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
        _answers.Clear(); _flagged.Clear(); _hintsShown.Clear(); _missed.Clear(); _results.Clear();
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
