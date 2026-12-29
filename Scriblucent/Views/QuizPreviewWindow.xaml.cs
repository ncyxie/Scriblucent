using Scriblucent.Animations;
using Scriblucent.Controls;
using Scriblucent.Icons;
using Scriblucent.Localization;
using Scriblucent.Models;
using Scriblucent.Services;
using Scriblucent.Services.AI;
using System.Collections.Specialized;
using Microsoft.Win32;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Documents;
using System.Windows.Markup;
using System.Windows.Xps;
using System.Windows.Xps.Packaging;

namespace Scriblucent.Views;

public partial class QuizPreviewWindow : Window, Scriblucent.Services.IHostedDocumentEditor
{
    private ScrollViewer? QuestionsScrollViewer
    {
        get
        {
            if (QuestionsItemsControl is null)
                return null;

            QuestionsItemsControl.ApplyTemplate();
            return QuestionsItemsControl.Template?.FindName("PART_ScrollViewer", QuestionsItemsControl)
                as ScrollViewer;
        }
    }

    public static readonly DependencyProperty IsEditModeProperty = DependencyProperty.Register(
        nameof(IsEditMode),
        typeof(bool),
        typeof(QuizPreviewWindow),
        new PropertyMetadata(false, OnIsEditModeChanged));

    private static Brush ResolveThemeBrush(string key, Color fallback)
        => Application.Current?.TryFindResource(key) as Brush
           ?? new SolidColorBrush(fallback);

    private static Brush CorrectBrush => ResolveThemeBrush("AccentSuccess", Color.FromRgb(16, 185, 129));
    private static Brush IncorrectBrush => ResolveThemeBrush("AccentDanger", Color.FromRgb(220, 38, 38));
    private static Brush UnansweredBrush => ResolveThemeBrush("TextColorSecondary", Color.FromRgb(107, 114, 128));

    private readonly Scriblucent.ViewModels.BulkObservableCollection<QuizPreviewQuestion> _questions;
    private readonly QuizDocument _sourceDocument;
    private readonly Action? _requestImmediateSave;
    private string _modelDisplayName = string.Empty;
    private bool _isSubmitted;
    private bool _isInitializing = true;
    private bool _aiReviewNoticeDismissed;

    public QuizPreviewWindow(
        QuizDocument document,
        NoteLinks? notes = null,
        string? modelDisplayName = null,
        string? title = null,
        Action? requestImmediateSave = null)
    {
        _sourceDocument = document;
        _requestImmediateSave = requestImmediateSave;
        _questions = new Scriblucent.ViewModels.BulkObservableCollection<QuizPreviewQuestion>(
            (document.Questions ?? [])
            .Select((question, index) => new QuizPreviewQuestion(index + 1, question)));
        // One linked to a note is made by AI, and may still be empty.
        if (_questions.Count == 0 && document.SourceNoteId is null)
            _questions.Add(new QuizPreviewQuestion(1, CreateDefaultQuestion()));

        InitializeComponent();
        Scriblucent.Services.WindowThemeService.Register(this);
        UpdateStartQuizButtonLabel();

        Bar.RegisterNames(this);
        Bar.Link(notes, document.SourceNoteId);
        var displayTitle = string.IsNullOrWhiteSpace(title)
            ? document.Title
            : title;
        Bar.TitleBox.Text = string.IsNullOrWhiteSpace(displayTitle)
            ? LocalizationService.GetString("QuizUntitled")
            : displayTitle.Trim();
        Bar.SetTags(document.Tags);
        Bar.ShowTags(document.IsEditorTagsPanelOpen ?? false, animate: false);
        Bar.Changed += NotifyEdited;
        Bar.Tell(this);
        Bar.LinesChanged += ShowEdge;
        Bar.Ai.Dismissed += AiReviewNoticeDismissed;
        _aiReviewNoticeDismissed = document.AiReviewNoticeDismissed;
        QuestionsItemsControl.Hold(_questions);
        _modelDisplayName = (modelDisplayName ?? document.AiModelDisplayName)?.Trim() ?? string.Empty;
        ShowAiMade();
        AiFeatureGate.Changed += QuizPreviewWindow_AiFeatureGateChanged;
        Closed += (_, _) => AiFeatureGate.Changed -= QuizPreviewWindow_AiFeatureGateChanged;
        UpdateModeChrome();
        UpdateSummary();

        if (_questions.Any())
        {
            SetQuestionFocus(0);
        }

        PreviewKeyDown += QuizPreviewWindow_PreviewKeyDown;
        TrackQuestionChanges();
        _isInitializing = false;
        MarkCurrentStateSaved();
        InitializeBulkSelection();
    }
    public string EditorTitle => Bar.TitleBox.Text.Trim();

    public IReadOnlyList<string> Tags => Bar.Tags;

    public string AiModelDisplayName => _modelDisplayName;

    public bool IsEditMode
    {
        get => (bool)GetValue(IsEditModeProperty);
        set => SetValue(IsEditModeProperty, value);
    }

    private void TrackQuestionChanges()
    {
        _questions.CollectionChanged += Questions_CollectionChanged;
        foreach (var question in _questions)
            AttachQuestionChangeTracking(question);
    }

    private void Questions_CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.OldItems is not null)
        {
            foreach (QuizPreviewQuestion question in e.OldItems)
                DetachQuestionChangeTracking(question);
        }

        if (e.NewItems is not null)
        {
            foreach (QuizPreviewQuestion question in e.NewItems)
                AttachQuestionChangeTracking(question);
        }

        if (e.Action == NotifyCollectionChangedAction.Reset)
        {
            var retained = _questions.ToHashSet();
            foreach (var removed in _trackedQuestions.Where(question => !retained.Contains(question)).ToArray())
                DetachQuestionChangeTracking(removed);
            foreach (var question in _questions)
                AttachQuestionChangeTracking(question);
        }

        if (_bulkQuestionEdit) return;
        BulkSelection.SetItems(_questions.Select(question => question.Id));
        NotifyEdited();
    }

    private void AttachQuestionChangeTracking(QuizPreviewQuestion question)
    {
        if (!_trackedQuestions.Add(question)) return;
        question.PropertyChanged -= QuizQuestion_PropertyChanged;
        question.PropertyChanged += QuizQuestion_PropertyChanged;
        question.Options.CollectionChanged -= QuizOptions_CollectionChanged;
        question.Options.CollectionChanged += QuizOptions_CollectionChanged;

        foreach (var option in question.Options)
        {
            option.PropertyChanged -= QuizOption_PropertyChanged;
            option.PropertyChanged += QuizOption_PropertyChanged;
        }
    }

    private void DetachQuestionChangeTracking(QuizPreviewQuestion question)
    {
        _trackedQuestions.Remove(question);
        question.PropertyChanged -= QuizQuestion_PropertyChanged;
        question.Options.CollectionChanged -= QuizOptions_CollectionChanged;

        foreach (var option in question.Options)
            option.PropertyChanged -= QuizOption_PropertyChanged;
    }

    private void QuizQuestion_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_bulkQuestionEdit) return;
        if (e.PropertyName == nameof(QuizPreviewQuestion.PlainTextUserAnswer)
            || e.PropertyName == nameof(QuizPreviewQuestion.HasSelection))
        {
            UpdateSummary();
        }

        if (IsSavedQuestionProperty(e.PropertyName))
        {
            NotifyEdited();
        }
    }

    private void QuizOptions_CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.OldItems is not null)
        {
            foreach (QuizPreviewOption option in e.OldItems)
                option.PropertyChanged -= QuizOption_PropertyChanged;
        }

        if (e.NewItems is not null)
        {
            foreach (QuizPreviewOption option in e.NewItems)
            {
                option.PropertyChanged -= QuizOption_PropertyChanged;
                option.PropertyChanged += QuizOption_PropertyChanged;
            }
        }

        if (e.Action == NotifyCollectionChangedAction.Reset && sender is ObservableCollection<QuizPreviewOption> options)
        {
            foreach (var option in options)
            {
                option.PropertyChanged -= QuizOption_PropertyChanged;
                option.PropertyChanged += QuizOption_PropertyChanged;
            }
        }

        if (_bulkQuestionEdit) return;
        NotifyEdited();
    }

    private void QuizOption_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_bulkQuestionEdit) return;
        if (IsSavedOptionProperty(e.PropertyName))
        {
            NotifyEdited();
        }
    }

    private static bool IsSavedQuestionProperty(string? propertyName)
    {
        return propertyName is null
            || propertyName == nameof(QuizPreviewQuestion.Number)
            || propertyName == nameof(QuizPreviewQuestion.Type)
            || propertyName == nameof(QuizPreviewQuestion.Question)
            || propertyName == nameof(QuizPreviewQuestion.Explanation)
            || propertyName == nameof(QuizPreviewQuestion.PlainTextAnswer)      
            || propertyName == nameof(QuizPreviewQuestion.PlainTextCharLimit)
            || propertyName == nameof(QuizPreviewQuestion.PlainTextMatchCase)
            || propertyName == nameof(QuizPreviewQuestion.PlainTextIgnorePunctuation);
    }

    private static bool IsSavedOptionProperty(string? propertyName)
    {
        return propertyName is null
            || propertyName == nameof(QuizPreviewOption.Text)
            || propertyName == nameof(QuizPreviewOption.IsCorrect);
    }

    private void MarkCurrentStateSaved() => Saved.Capture()();

    private void NotifyEdited() { if (!(_bulkQuestionEdit || _isInitializing)) WorkspaceStateChanged?.Invoke(); }

    private void SaveNow()
    {
        NotifyEdited();
        _requestImmediateSave?.Invoke();
    }

    private void CommitFocusedTextBoxBinding()
    {
        try
        {
            // Commit all TextBox bindings in the window to ensure all pending edits are saved
            CommitTextBoxBindingsInVisualTree(ContentRoot);
        }
        catch
        {
            // Swallow any exceptions - this is a best-effort commit to avoid losing edits when closing
        }
    }

    private void CommitTextBoxBindingsInVisualTree(DependencyObject obj)
    {
        // Recursively walk the visual tree and update all TextBox bindings
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(obj); i++)
        {
            var child = VisualTreeHelper.GetChild(obj, i);
            if (child is System.Windows.Controls.TextBox tb)
            {
                var be = tb.GetBindingExpression(System.Windows.Controls.TextBox.TextProperty);
                be?.UpdateSource();
            }

            CommitTextBoxBindingsInVisualTree(child);
        }
    }

    public QuizDocument ToDocument(QuizDocument? existingDocument = null)
    {
        return new QuizDocument
        {
            Id = existingDocument?.Id ?? _sourceDocument.Id,
            Title = string.IsNullOrWhiteSpace(EditorTitle)
                ? LocalizationService.GetString("QuizUntitled")
                : EditorTitle,
            Tags = Tags.ToList(),
            IsEditorTagsPanelOpen = Bar.AreTagsOpen,
            Questions = _questions.Select(question => question.ToModel()).ToList(),
            CreatedAt = existingDocument?.CreatedAt ?? _sourceDocument.CreatedAt,
            LastModified = DateTime.Now,
            AiModelDisplayName = string.IsNullOrWhiteSpace(_modelDisplayName)
                ? existingDocument?.AiModelDisplayName ?? _sourceDocument.AiModelDisplayName
                : _modelDisplayName,
            SourceNoteId = Bar.LinkedNote,
            GroupId = existingDocument?.GroupId ?? _sourceDocument.GroupId,
            Schedules = existingDocument?.Schedules?.ToList() ?? _sourceDocument.Schedules?.ToList() ?? new List<NoteScheduleEntry>(),
            IsPinned = existingDocument?.IsPinned ?? _sourceDocument.IsPinned,
            TimeLimitSeconds = existingDocument?.TimeLimitSeconds ?? _sourceDocument.TimeLimitSeconds,
            PassingScorePercent = _sourceDocument.PassingScorePercent,
            ShuffleQuestions = _sourceDocument.ShuffleQuestions,
            ShuffleOptions = _sourceDocument.ShuffleOptions,
            PartialCreditMultipleChoice = _sourceDocument.PartialCreditMultipleChoice,
            ShowAnswers = _sourceDocument.ShowAnswers,
            ExamMode = _sourceDocument.ExamMode,
            Attempts = _sourceDocument.Attempts?.ToList() ?? existingDocument?.Attempts?.ToList() ?? new List<QuizAttempt>(),
            ProgressSession = _sourceDocument.ProgressSession,
            AiReviewNoticeDismissed = _aiReviewNoticeDismissed || existingDocument?.AiReviewNoticeDismissed == true || _sourceDocument.AiReviewNoticeDismissed
        };
    }

    private void OptionButton_Click(object sender, RoutedEventArgs e)
    {
        if (_isSubmitted || IsEditMode || _answersOpen)
            return;

        if ((sender as FrameworkElement)?.DataContext is not QuizPreviewOption option)
            return;

        option.Parent.SelectOption(option);
        UpdateSummary();
    }

    private void CheckAnswersButton_Click(object sender, RoutedEventArgs e)
    {
        if (IsEditMode)
            return;

        CommitFocusedTextBoxBinding();

        void SubmitAnswers()
        {
            _isSubmitted = true;
            foreach (var question in _questions)
                question.Submit();

            UpdateSummary();
            _ = CompareTypedAsync();
        }

        var questionsScrollViewer = QuestionsScrollViewer;
        SubmitAnswers();
        if (UiMotion.IsMotionDisabled || questionsScrollViewer is null)
        {
            return;
        }

        questionsScrollViewer.Opacity = .75;
        UiMotion.Fade(
            questionsScrollViewer,
            1,
            120,
            UiMotion.OutCubic);
    }

    /// <summary>The typed answers that are not word for word right, by their meaning.</summary>
    private async Task CompareTypedAsync()
    {
        while (_questions.FirstOrDefault(question => question.Mark == AnswerMark.Waiting) is { } question)
        {
            await question.CompareAsync();
            UpdateSummary();
        }
    }

    private void ResetAnswersButton_Click(object sender, RoutedEventArgs e)
    {
        void ResetAnswers()
        {
            _isSubmitted = false;
            foreach (var question in _questions)
                question.Reset();

            UpdateSummary();
        }

        // The accepted reset is a model operation, independent of visual completion.
        ResetAnswers();
    }

    // The only place quiz preferences (time limit, passing score, shuffle, partial credit, exam
    // mode) get configured - Start Quiz and Practice Missed both launch straight in with whatever's
    // saved here instead of asking again.
    private void ChooseQuizOptions()
    {
        var quizDocument = ToDocument(_sourceDocument);
        var optionsDialog = new QuizStartOptionsDialog(
            quizDocument.TimeLimitSeconds,
            quizDocument.PassingScorePercent,
            quizDocument.ShuffleQuestions,
            quizDocument.ShuffleOptions,
            quizDocument.PartialCreditMultipleChoice,
            quizDocument.ExamMode,
            quizDocument.ShowAnswers)
        {
            Owner = WorkspaceOwner
        };

        if (optionsDialog.ShowDialog() != true)
            return;

        var timeLimitSeconds = optionsDialog.TimeLimitSeconds;
        _sourceDocument.TimeLimitSeconds = timeLimitSeconds == 0 ? null : timeLimitSeconds;
        _sourceDocument.PassingScorePercent = optionsDialog.PassingScorePercent;
        _sourceDocument.ShuffleQuestions = optionsDialog.ShuffleQuestions;
        _sourceDocument.ShuffleOptions = optionsDialog.ShuffleOptions;
        _sourceDocument.PartialCreditMultipleChoice = optionsDialog.PartialCreditMultipleChoice;
        _sourceDocument.ShowAnswers = optionsDialog.ShowAnswers;
        _sourceDocument.ExamMode = optionsDialog.ExamMode;
        if (optionsDialog.ExamMode && _sourceDocument.ProgressSession is not null)
        {
            _sourceDocument.ProgressSession = null;
            UpdateStartQuizButtonLabel();
        }

        NotifyEdited();
        _requestImmediateSave?.Invoke();
    }

    private int MissedQuestions => _sourceDocument.Questions?.Count(question => question.LastAttemptCorrect == false) ?? 0;

    private void UpdateStartQuizButtonLabel()
        => StartQuizLabel.Text = LocalizationService.GetString(_sourceDocument.ProgressSession is not null ? "QuizResumeButton" : "QuizStartButton");

    public Action? OpenHistory { get; set; }

    private void MoreMenuButton_Click(object sender, RoutedEventArgs e)
    {
        var menu = new MoreMenu();
        menu.Add(AppIconKind.Settings, "QuizOptionsButton", ChooseQuizOptions, enabled: !BulkSelection.IsActive);
        if (MissedQuestions is > 0 and var missed)
            menu.Add(AppIconKind.Repeat, "QuizPracticeMissedButton", PracticeMissed, note: missed.ToString(CultureInfo.CurrentCulture), enabled: !BulkSelection.IsActive);
        menu.Add(AppIconKind.Chart, "QuizHistory", OpenPastAttempts).Line();
        Bar.AddTo(menu, () => OpenHistory?.Invoke())
            .Line()
            .Add(AppIconKind.Import, "QuizImportQuestions", ImportQuestions)
            .Add(AppIconKind.Download, "Export", Export, enabled: _questions.Count > 0)
            .Line()
            .Add(AppIconKind.FullScreen, "FullScreen", ToggleFullscreen, note: "F11")
            .Open(MoreMenuButton);
    }

    private void OpenPastAttempts()
    {
        new QuizAttemptHistoryWindow(_sourceDocument, SaveNow) { Owner = WorkspaceOwner }.ShowDialog();
    }

    internal (QuizDocument Quiz, Action Changed) Taken => (_sourceDocument, SaveNow);

    // GIFT/CSV only - both are just question lists, unlike .scribquiz/.json which carry a whole
    // document's metadata. To bring in a .scribquiz as a whole, use the dashboard's Import button
    // (creates a new quiz) and "Combine quizzes" to fold it into this one afterward.
    private void ImportQuestions()
    {
        var openFileDialog = new OpenFileDialog
        {
            Filter = LocalizationService.GetString("QuizImportQuestionsDialogFilter"),
            Title = LocalizationService.GetString("QuizImportQuestionsDialogTitle")
        };

        if (openFileDialog.ShowDialog(WorkspaceOwner) != true)
            return;

        try
        {
            List<QuizQuestion> imported;
            IReadOnlyList<string> warnings;

            var extension = Path.GetExtension(openFileDialog.FileName).ToLowerInvariant();
            var text = File.ReadAllText(openFileDialog.FileName, Encoding.UTF8);

            switch (extension)
            {
                case ".gift":
                {
                    var result = GiftQuizFormat.Parse(text, GetExportFileName());
                    imported = result.Document.Questions;
                    warnings = result.Warnings;
                    break;
                }
                case ".csv":
                {
                    var result = QuizCsvFormat.ParseWithWarnings(text, GetExportFileName());
                    imported = result.Document.Questions;
                    warnings = result.Warnings;
                    break;
                }
                default:
                    throw new InvalidOperationException(LocalizationService.GetString("QuizImportUnsupportedFormat"));
            }

            if (imported.Count == 0)
            {
                ModernDialog.ShowInfo(WorkspaceOwner, LocalizationService.GetString("QuizImportQuestions"),
                    LocalizationService.GetString("QuizImportNoQuestionsFound"));
                return;
            }

            if (!IsEditMode)
                IsEditMode = true;

            InsertQuestionsAtStart(imported.Select(question => new QuizPreviewQuestion(1, question)));

            RenumberQuestions();
            UpdateSummary();
            NotifyEdited();

            var summary = string.Format(CultureInfo.CurrentCulture, LocalizationService.GetString("QuizImportQuestionsAddedFormat"), imported.Count);
            if (warnings.Count > 0)
                summary += "\n\n" + string.Join("\n", warnings);

            ModernDialog.ShowInfo(WorkspaceOwner, LocalizationService.GetString("QuizImportQuestions"), summary);
        }
        catch (Exception ex)
        {
            ModernDialog.ShowError(WorkspaceOwner, LocalizationService.GetString("ImportError"),
                string.Format(CultureInfo.CurrentCulture, LocalizationService.GetString("QuizImportFailedFormat"), ex.Message));
        }
    }

    private void Export()
    {
        if (_questions.Count == 0)
            return;

        var saveDialog = new SaveFileDialog
        {
            Title = LocalizationService.GetString("QuizExportDialogTitle"),
            Filter = LocalizationService.GetString("QuizExportDialogFilter"),
            FileName = GetExportFileName(),
            OverwritePrompt = true
        };

        if (saveDialog.ShowDialog(WorkspaceOwner) != true)
            return;

        try
        {
            var extension = Path.GetExtension(saveDialog.FileName).ToLowerInvariant();
            IReadOnlyList<string> warnings = Array.Empty<string>();
            switch (extension)
            {
                case ".scribquiz":
                    QuizFileService.SaveScribQuizFile(saveDialog.FileName, ToDocument());
                    break;
                case ".gift":
                    GiftQuizFormat.SaveGiftFile(saveDialog.FileName, ToDocument());
                    break;
                case ".csv":
                    warnings = QuizCsvFormat.SaveCsvFile(saveDialog.FileName, ToDocument());
                    break;
                case ".xps":
                    // No real PDF conversion exists here (.NET has no built-in XPS->PDF writer) -
                    // .xps is the only printable/answer-key export, deliberately not offered as
                    // .pdf (a prior version of this code did, mislabeling XPS content as PDF).
                    ExportPrintableDocument(saveDialog.FileName);
                    break;
                default:
                    throw new InvalidOperationException(LocalizationService.GetString("QuizExportUnsupportedFormat"));
            }

            var message = LocalizationService.GetString("QuizExportComplete");
            if (warnings.Count > 0)
                message += "\n\n" + string.Join("\n", warnings);

            ShowExportDialog(
                LocalizationService.GetString("Success"),
                message);
        }
        catch (Exception ex)
        {
            ModernDialog.ShowError(WorkspaceOwner, LocalizationService.GetString("ExportError"),
                string.Format(CultureInfo.CurrentCulture, LocalizationService.GetString("QuizExportFailedFormat"), ex.Message));
        }
    }

    private void ShowExportDialog(string title, string message)
    {
        ModernDialog.ShowInfo(WorkspaceOwner, title, message);
    }

    private void ModeToggleButton_Click(object sender, RoutedEventArgs e)
    {
        IsEditMode = !IsEditMode;
    }

    private void AddQuestionButton_Click(object sender, RoutedEventArgs e)
    {
        if (!IsEditMode)
            IsEditMode = true;

        _isSubmitted = false;
        var question = new QuizPreviewQuestion(_questions.Count + 1, CreateDefaultQuestion());
        InsertQuestionsAtStart([question]);
        SetQuestionFocus(0);
        VerticalListMotion.AnimateItemEnter(this, QuestionsItemsControl, question, offsetY: UiMotion.ContentLiftY);
        UpdateSummary();
    }

    private void ShuffleQuestionsButton_Click(object sender, RoutedEventArgs e)
    {
        if (_questions.Count < 2) return;

        var rng = new Random();
        var shuffled = _questions.OrderBy(_ => rng.Next()).ToList();

        _questions.Clear();
        foreach (var q in shuffled)
            _questions.Add(q);

        RenumberQuestions();
        NotifyEdited();
    }

    private void AddOptionButton_Click(object sender, RoutedEventArgs e)
    {
        if (!IsEditMode)
            return;

        if ((sender as FrameworkElement)?.DataContext is not QuizPreviewQuestion question)
            return;

        var option = question.AddOption(LocalizationService.GetString("NewQuizWrongAnswer"), isCorrect: false);
        if (option is not null)
            AnimateQuestionOptionEnter(question, option);

        UpdateSummary();
    }

    private void QuizTypeComboBox_Loaded(object sender, RoutedEventArgs e)
    {
        if (sender is not ComboBox comboBox || comboBox.DataContext is not QuizPreviewQuestion question)
            return;

        SelectQuizTypeComboBoxItem(comboBox, question.Type);
    }

    private void QuizTypeComboBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (sender is not ComboBox comboBox
            || comboBox.DataContext is not QuizPreviewQuestion question
            || comboBox.SelectedItem is not ComboBoxItem item
            || item.Tag is null)
            return;

        if (!Enum.TryParse(item.Tag.ToString(), out QuizQuestionType type))
            return;

        // Loaded also selects the existing type; initializing the dropdown is not an edit.
        if (question.Type == type)
            return;
        question.Type = type;

        if (type == QuizQuestionType.PlainText)
        {
            // Clear options for plain text questions
            question.Options.Clear();
            if (string.IsNullOrWhiteSpace(question.PlainTextAnswer))
                question.PlainTextAnswer = string.Empty;
        }
        else if (question.Options.Count == 0)
        {
            // Add default options when switching away from plain text
            question.ResetOptions(CreateDefaultQuestion().Options);
        }

        UpdateSummary();
    }

    private static void SelectQuizTypeComboBoxItem(ComboBox comboBox, QuizQuestionType type)
    {
        var targetTag = type.ToString();
        foreach (var item in comboBox.Items.OfType<ComboBoxItem>())
        {
            if (string.Equals(item.Tag?.ToString(), targetTag, StringComparison.Ordinal))
            {
                comboBox.SelectedItem = item;
                return;
            }
        }

        comboBox.SelectedIndex = 0;
    }

    private void AnimateQuestionOptionEnter(QuizPreviewQuestion question, QuizPreviewOption option)
    {
        if (!TryGetQuestionOptionsList(question, out var optionsList))
            return;

        VerticalListMotion.AnimateItemEnter(this, optionsList, option);
    }

    private bool TryGetQuestionOptionsList(QuizPreviewQuestion question, out ItemsControl optionsList)
    {
        optionsList = null!;
        if (QuestionsItemsControl.ItemContainerGenerator.ContainerFromItem(question) is not FrameworkElement questionContainer)
            return false;

        if (VerticalListMotion.FindNestedItemsControl(questionContainer) is not ItemsControl nestedList)
            return false;

        optionsList = nestedList;
        return true;
    }

    private void RemoveOptionButton_Click(object sender, RoutedEventArgs e)
    {
        if (!IsEditMode)
            return;

        if ((sender as FrameworkElement)?.DataContext is not QuizPreviewOption option)
            return;

        option.Parent.RemoveOption(option);
        UpdateSummary();
        e.Handled = true;
    }

    private void DeleteQuestionMenuItem_Click(object sender, RoutedEventArgs e)
    {
        if (!IsEditMode || QuestionOfMenu(sender) is not { } question)
            return;

        DeleteQuestion(question);
    }

    private bool IsFullscreen => ShellWindowChrome.IsFullscreenSuspended(WorkspaceOwner);

    private void FullscreenButton_Click(object sender, RoutedEventArgs e) => ToggleFullscreen();

    private void ToggleFullscreen()
    {
        if (IsFullscreen)
            ShellWindowChrome.ResumeFromFullscreen(WorkspaceOwner);
        else
            ShellWindowChrome.SuspendForFullscreen(WorkspaceOwner);
        FullscreenButton.ToolTip = LocalizationService.GetString(IsFullscreen ? "StudyModeExitFullscreen" : "StudyModeFullscreenTooltip");
    }

    private void RenumberQuestions()
    {
        for (var i = 0; i < _questions.Count; i++)
            _questions[i].Number = i + 1;
    }

    private static void OnIsEditModeChanged(DependencyObject dependencyObject, DependencyPropertyChangedEventArgs e)
    {
        if (dependencyObject is QuizPreviewWindow window)
            window.HandleEditModeChanged((bool)e.NewValue);
    }

    private void HandleEditModeChanged(bool isEditMode)
    {
        if (!_isInitializing) SyncBulkSelectionChrome();
        if (isEditMode && _isSubmitted)
        {
            _isSubmitted = false;
            foreach (var question in _questions)
                question.Reset();
        }

        var questionsScrollViewer = QuestionsScrollViewer;
        if (_isInitializing || questionsScrollViewer is null || UiMotion.IsMotionDisabled)
        {
            UpdateModeChrome();
            UpdateSummary();
            return;
        }

        UiMotion.Fade(
            questionsScrollViewer,
            0,
            UiMotion.NavFadeOutMs,
            UiMotion.InCubic,
            () =>
            {
                UpdateModeChrome();
                UpdateSummary();
                questionsScrollViewer.Opacity = 0;
                UiMotion.Fade(questionsScrollViewer, 1, UiMotion.QuickMs, UiMotion.OutCubic);
            });
    }

    private void UpdateModeChrome()
    {
        ModeToggleButton.ToolTip = LocalizationService.GetString(IsEditMode ? "ViewQuiz" : "EditQuiz");
        EditorChromeContext.SetIsActive(ModeToggleButton, IsEditMode);
        AnswerLine.Visibility = IsEditMode || _taking is not null || Bar.Ai.IsOpen ? Visibility.Collapsed : Visibility.Visible;
    }

    private string GetExportFileName()
    {
        var baseName = string.IsNullOrWhiteSpace(EditorTitle)
            ? LocalizationService.GetString("QuizUntitled")
            : EditorTitle;

        foreach (var invalid in Path.GetInvalidFileNameChars())
            baseName = baseName.Replace(invalid, '_');

        return baseName;
    }

    private void ExportPrintableDocument(string path)
    {
        var document = BuildPrintableDocument();
        using var xpsDocument = new XpsDocument(path, FileAccess.Write);
        var writer = XpsDocument.CreateXpsDocumentWriter(xpsDocument);
        writer.Write(((IDocumentPaginatorSource)document).DocumentPaginator);
    }

    private FlowDocument BuildPrintableDocument() => QuizPrintableExport.Build(ToDocument(),
        TypeScale.Px(TypeScale.Caption, 12), TypeScale.Px(TypeScale.Display, 24), TypeScale.Px(TypeScale.BlockTitle, 16));

    private static QuizQuestion CreateDefaultQuestion()
    {
        return new QuizQuestion
        {
            Type = QuizQuestionType.SingleChoice,
            Question = LocalizationService.GetString("NewQuizQuestion"),
            Options = new List<QuizOption>
            {
            new() { Text = LocalizationService.GetString("NewQuizCorrectAnswer"), IsCorrect = true },
            new() { Text = LocalizationService.GetString("NewQuizWrongAnswer"), IsCorrect = false },
            new() { Text = LocalizationService.GetString("NewQuizWrongAnswer"), IsCorrect = false }
            },
            PlainTextAnswer = string.Empty,
            PlainTextCharLimit = 500,
            PlainTextMatchCase = false,
            PlainTextIgnorePunctuation = false
        };
    }

    private void QuizPreviewWindow_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (_taking is not null && e.Key is not (Key.Escape or Key.F11)) { _taking.HandleKey(e); return; }
        if (BulkSelectionBar.HandleOperationKey(e)) return;
        if (Scriblucent.Controls.EditorSelectionInput.HandleDuplicateKey(e, Keyboard.Modifiers, () => DuplicateCurrentQuestions(e.OriginalSource as DependencyObject))) return;
        if (Scriblucent.Controls.EditorSelectionInput.HandleKey(e, BulkSelection, ConfirmDeleteSelectedQuestions)) return;
        if (e.Key == Key.Escape)
        {
            if (_note is { IsOpen: true } note)
            {
                note.Close();
                e.Handled = true;
            }
            else if (ShellWindowChrome.IsFullscreenSuspended(WorkspaceOwner))
            {
                ToggleFullscreen();
                e.Handled = true;
            }
        }
        else if (e.Key == Key.F11)
        {
            ToggleFullscreen();
            e.Handled = true;
        }
        else if (IsEditMode || e.OriginalSource is TextBox)
        {
            return;
        }
        else if (e.Key == Key.Enter)
        {
            if (CheckAnswersButton.IsEnabled)
            {
                CheckAnswersButton_Click(this, new RoutedEventArgs());
                e.Handled = true;
            }
            else if (ResetAnswersButton.IsEnabled)
            {
                ResetAnswersButton_Click(this, new RoutedEventArgs());
                e.Handled = true;
            }
        }
        else if (e.Key == Key.Up)
        {
            int current = GetFocusedQuestionIndex();
            if (current > 0)
            {
                SetQuestionFocus(current - 1);
                e.Handled = true;
            }
        }
        else if (e.Key == Key.Down)
        {
            int current = GetFocusedQuestionIndex();
            if (current >= 0 && current < _questions.Count - 1)
            {
                SetQuestionFocus(current + 1);
                e.Handled = true;
            }
        }
        else if (!_answersOpen && ((e.Key >= Key.D1 && e.Key <= Key.D9) || (e.Key >= Key.NumPad1 && e.Key <= Key.NumPad9)))
        {
            int number = e.Key >= Key.NumPad1 ? e.Key - Key.NumPad1 : e.Key - Key.D1;
            int current = GetFocusedQuestionIndex();
            if (current >= 0 && current < _questions.Count)
            {
                var question = _questions[current];
                if (number < question.Options.Count)
                {
                    question.SelectOption(question.Options[number]);
                    UpdateSummary();
                    e.Handled = true;
                }
            }
        }
    }

    private void ShowAiMade() => Bar.ShowAiMade(_modelDisplayName, _aiReviewNoticeDismissed);

    public event EventHandler? AiReviewNoticeDismissedPersistRequested;

    private void AiReviewNoticeDismissed()
    {
        _aiReviewNoticeDismissed = _sourceDocument.AiReviewNoticeDismissed = true;
        ShowAiMade();
        AiReviewNoticeDismissedPersistRequested?.Invoke(this, EventArgs.Empty);
    }

    private void QuizPreviewWindow_AiFeatureGateChanged(object? sender, EventArgs e)
    {
        Dispatcher.Invoke(() => { ShowAiMade(); foreach (var question in _questions) question.AiChanged(); });
    }

    private void UpdateSummary()
    {
        if (_bulkQuestionEdit) return;
        var questionCount = _questions.Count;
        var answeredCount = _questions.Count(question => question.HasSelection);
        CheckAnswersButton.IsEnabled = !_isSubmitted && questionCount > 0;
        ResetAnswersButton.IsEnabled = _isSubmitted || answeredCount > 0;
        ShuffleQuestionsButton.IsEnabled = !BulkSelection.IsActive && questionCount >= 2;

        var correctCount = _questions.Count(question => question.IsCorrect == true);
        AnsweredCountTextBlock.Text = _isSubmitted
            ? string.Format(LocalizationService.GetString("QuizScoreFormat"), correctCount, questionCount, questionCount == 0 ? 0 : (int)Math.Round((double)correctCount / questionCount * 100))
                + (_questions.Count(question => question.IsByAi) is > 0 and var byAi ? "  ·  " + string.Format(LocalizationService.GetString("QuizMarkedByAiFormat"), byAi) : "")
            : string.Format(LocalizationService.GetString("QuizAnsweredCountFormat"), answeredCount, questionCount);
    }

    private void SetQuestionFocus(int index)
    {
        if (index < 0 || index >= _questions.Count) return;

        for (int i = 0; i < _questions.Count; i++)
        {
            _questions[i].IsFocused = (i == index);
        }

        var container = QuestionsItemsControl.ItemContainerGenerator.ContainerFromIndex(index) as FrameworkElement;
        if (ContentRoot.IsLoaded && container is null
            && FindVisualChild<VirtualizingStackPanel>(QuestionsItemsControl) is { } panel)
        {
            panel.BringIndexIntoViewPublic(index);
            QuestionsItemsControl.UpdateLayout();
            container = QuestionsItemsControl.ItemContainerGenerator.ContainerFromIndex(index) as FrameworkElement;
        }

        container?.BringIntoView();
    }

    private static T? FindVisualChild<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match)
                return match;

            if (FindVisualChild<T>(child) is { } descendant)
                return descendant;
        }

        return null;
    }

    private int GetFocusedQuestionIndex()
    {
        for (int i = 0; i < _questions.Count; i++)
        {
            if (_questions[i].IsFocused) return i;
        }
        return -1;
    }

    internal sealed class QuizPreviewQuestion : INotifyPropertyChanged
    {
        public Guid Id => _source.Id;
        private readonly QuizQuestion _source;
        private bool _isSubmitted;
        private bool _isAnswerShown;
        private bool _isFocused;
        private int _number;
        private QuizQuestionType _type;
        private string _question = string.Empty;
        private string _explanation = string.Empty;
        private string _hint = string.Empty;
        private string _plainTextAnswer = string.Empty;
        private string _plainTextUserAnswer = string.Empty;
        private int _plainTextCharLimit = 500;  // Default 500 characters
        private bool _plainTextMatchCase;
        private bool _plainTextIgnorePunctuation;
        public QuizPreviewQuestion(int number, QuizQuestion source)
        {
            _source = source;
            Number = number;
            _type = source.Type;
            Question = source.Question;
            Explanation = source.Explanation;
            Hint = source.Hint;

            _plainTextAnswer = source.PlainTextAnswer ?? string.Empty;
            _plainTextCharLimit = source.PlainTextCharLimit;
            _plainTextMatchCase = source.PlainTextMatchCase;
            _plainTextIgnorePunctuation = source.PlainTextIgnorePunctuation;

            foreach (var option in source.Options)
                Options.Add(new QuizPreviewOption(this, option.Text, option.IsCorrect));
            EnsureValidOptions();
        }

        public string PlainTextAnswer
        {
            get => _plainTextAnswer;
            set
            {
                if (_plainTextAnswer == (value ?? string.Empty))
                    return;

                _plainTextAnswer = value ?? string.Empty;
                OnPropertyChanged();
                OnPropertyChanged(nameof(PlainTextAnswerCharCountText));
                OnPropertyChanged(nameof(TakesOwnWords));
            }
        }

        public string PlainTextUserAnswer
        {
            get => _plainTextUserAnswer;
            set
            {
                if (_isSubmitted)
                    return;

                var nextValue = value ?? string.Empty;
                if (_plainTextUserAnswer == nextValue)
                    return;

                _plainTextUserAnswer = nextValue;
                OnPropertyChanged();
                OnPropertyChanged(nameof(PlainTextPracticeCharCountText));
                OnPropertyChanged(nameof(HasSelection));
            }
        }

        public int PlainTextCharLimit
        {
            get => _plainTextCharLimit;
            set
            {
                if (_plainTextCharLimit == value)
                    return;

                _plainTextCharLimit = value;

                OnPropertyChanged();
                OnPropertyChanged(nameof(PlainTextAnswerCharCountText));
                OnPropertyChanged(nameof(PlainTextPracticeCharCountText));
            }
        }

        public string PlainTextAnswerCharCountText =>
            string.Format(LocalizationService.GetString("QuizCharactersFormat"), PlainTextAnswer?.Length ?? 0);

        public string PlainTextPracticeCharCountText =>
            string.Format(LocalizationService.GetString("QuizCharactersFormat"), PlainTextUserAnswer?.Length ?? 0);

        public bool PlainTextMatchCase
        {
            get => _plainTextMatchCase;
            set
            {
                if (_plainTextMatchCase == value)
                    return;

                _plainTextMatchCase = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(TakesOwnWords));
            }
        }

        public bool PlainTextIgnorePunctuation
        {
            get => _plainTextIgnorePunctuation;
            set
            {
                if (_plainTextIgnorePunctuation == value)
                    return;

                _plainTextIgnorePunctuation = value;
                OnPropertyChanged();
            }
        }
        public bool IsPlainText => Type == QuizQuestionType.PlainText;

        public bool CanAddOption => Type != QuizQuestionType.TrueFalse && Type != QuizQuestionType.PlainText;

        public bool IsFocused
        {
            get => _isFocused;
            set
            {
                if (_isFocused != value)
                {
                    _isFocused = value;
                    OnPropertyChanged();
                }
            }
        }

        public int Number
        {
            get => _number;
            set
            {
                if (_number == value)
                    return;

                _number = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(NumberText));
            }
        }

        public QuizQuestionType Type
        {
            get => _type;
            set
            {
                if (_type == value)
                    return;

                _type = value;
                NormalizeOptionsForType();
                OnPropertyChanged();
                OnPropertyChanged(nameof(TypeText));
                OnPropertyChanged(nameof(CanAddOption));
                OnPropertyChanged(nameof(CanReorderOptions));
                OnPropertyChanged(nameof(IsPlainText));
                foreach (var option in Options)
                    option.RefreshState();
            }
        }

        public string Question
        {
            get => _question;
            set
            {
                if (_question == (value ?? string.Empty))
                    return;

                _question = value ?? string.Empty;
                OnPropertyChanged();
            }
        }

        public string Explanation
        {
            get => _explanation;
            set
            {
                if (_explanation == (value ?? string.Empty))
                    return;

                _explanation = value ?? string.Empty;
                OnPropertyChanged();
                OnPropertyChanged(nameof(HasVisibleExplanation));
                OnPropertyChanged(nameof(ExplanationText));
            }
        }
        public string Hint
        {
            get => _hint;
            set
            {
                if (_hint == (value ?? string.Empty)) return;
                _hint = value ?? string.Empty;
                OnPropertyChanged();
            }
        }

        public ObservableCollection<QuizPreviewOption> Options { get; } = new();

        public bool CanReorderOptions => Type != QuizQuestionType.TrueFalse && Options.Count > 1;

        public bool CanRemoveOption => Type != QuizQuestionType.TrueFalse && Options.Count > 2;

        public bool HasSelection => IsPlainText
            ? !string.IsNullOrWhiteSpace(PlainTextUserAnswer)
            : Options.Any(option => option.IsSelected);

        public bool IsSubmitted => _isSubmitted;

        public bool? IsCorrect { get; private set; }

        /// <summary>What a typed answer is worth, once it was checked.</summary>
        internal AnswerMark Mark { get; private set; } = AnswerMark.Wrong;

        public string NumberText => string.Format(LocalizationService.GetString("QuizQuestionNumberFormat"), Number);
        public string TypeText => LocalizationService.GetString("QuizType" + Type);

        public bool HasResult => _isSubmitted;

        public string ResultText
        {
            get
            {
                if (!_isSubmitted)
                    return string.Empty;

                if (!HasSelection)
                    return LocalizationService.GetString("QuizUnanswered");

                return LocalizationService.GetString(IsCorrect == true ? "QuizCorrect" : IsPlainText && Mark != AnswerMark.Wrong ? "QuizResults" + Mark : "QuizIncorrect");
            }
        }

        public Brush ResultBackground
        {
            get
            {
                if (!_isSubmitted || !HasSelection)
                    return UnansweredBrush;

                return IsCorrect == true ? CorrectBrush : IsPlainText && Mark != AnswerMark.Wrong ? UnansweredBrush : IncorrectBrush;
            }
        }

        /// <summary>The right answer is shown without being asked, to be checked.</summary>
        public bool IsAnswerShown
        {
            get => _isAnswerShown;
            set { if (_isAnswerShown == value) return; _isAnswerShown = value; OnPropertyChanged(); RefreshState(); }
        }

        public bool HasVisibleExplanation => (_isSubmitted || _isAnswerShown) && !string.IsNullOrWhiteSpace(Explanation);

        public string ExplanationText => string.Format(LocalizationService.GetString("QuizExplanationFormat"), Explanation);

        public bool ShowPlainTextCorrectAnswer => IsPlainText && (_isAnswerShown || _isSubmitted && IsCorrect != true);

        public string CorrectPlainTextAnswerDisplay
        {
            get
            {
                var correctAnswer = string.IsNullOrWhiteSpace(PlainTextAnswer)
                    ? LocalizationService.GetString("QuizNoAnswer")
                    : PlainTextAnswer.Trim();

                return string.Format(LocalizationService.GetString("QuizCorrectAnswerFormat"), correctAnswer);
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        public void SelectOption(QuizPreviewOption option)
        {
            if (_isSubmitted || IsPlainText)
                return;

            if (Type == QuizQuestionType.MultipleChoice)
            {
                option.IsSelected = !option.IsSelected;
                option.RefreshState();
            }
            else
            {
                foreach (var item in Options)
                {
                    item.IsSelected = ReferenceEquals(item, option);
                    item.RefreshState();
                }
            }

            OnPropertyChanged(nameof(HasSelection));
        }

        public QuizPreviewOption? AddOption(string text, bool isCorrect)
        {
            if (!CanAddOption)
                return null;

            var option = new QuizPreviewOption(this, text, isCorrect);
            Options.Add(option);
            OnPropertyChanged(nameof(CanReorderOptions));
            OnPropertyChanged(nameof(CanRemoveOption));
            RefreshState();
            return option;
        }

        public void RemoveOption(QuizPreviewOption option)
        {
            if (!CanRemoveOption || !Options.Contains(option))
                return;

            var removedWasCorrect = option.IsCorrect;
            Options.Remove(option);

            if (removedWasCorrect && Options.All(item => !item.IsCorrect))
                Options[0].SetCorrectSilently(true);

            if (Options.Count > 0 && Options.All(item => string.IsNullOrWhiteSpace(item.Text)))
                Options[0].Text = LocalizationService.GetString("NewQuizCorrectAnswer");

            OnPropertyChanged(nameof(CanReorderOptions));
            OnPropertyChanged(nameof(CanRemoveOption));
            RefreshState();
        }

        public void RefreshOptionOrderState()
        {
            OnPropertyChanged(nameof(CanReorderOptions));
            OnPropertyChanged(nameof(CanRemoveOption));
            foreach (var option in Options)
                option.RefreshState();
        }

        public void ResetOptions(IEnumerable<QuizOption> options)
        {
            Options.Clear();
            foreach (var option in options)
                Options.Add(new QuizPreviewOption(this, option.Text, option.IsCorrect));

            _isSubmitted = false;
            IsCorrect = null;
            EnsureValidOptions();
            OnPropertyChanged(nameof(CanReorderOptions));
            OnPropertyChanged(nameof(CanRemoveOption));
            RefreshState();
        }

        public void Submit()
        {
            if (IsPlainText)
            {
                _isSubmitted = true;
                var question = ToModel();
                IsCorrect = AnswerMarker.IsSame(question, PlainTextUserAnswer);
                IsByAi = false;
                Mark = IsCorrect == true ? AnswerMark.Right : HasSelection && AnswerMarker.CanCompare(question) ? AnswerMark.Waiting : AnswerMark.Wrong;
                RefreshState();
                return;
            }

            _isSubmitted = true;
            var selectedOptions = Options.Where(option => option.IsSelected).ToList();
            var correctCount = Options.Count(option => option.IsCorrect);
            IsCorrect = selectedOptions.Count > 0
                && selectedOptions.Count == correctCount
                && selectedOptions.All(option => option.IsCorrect);
            RefreshState();
        }

        /// <summary>Other words than the saved ones count: AI can compare them.</summary>
        public bool TakesOwnWords => IsPlainText && AnswerMarker.CanCompare(ToModel());
        internal void AiChanged() => OnPropertyChanged(nameof(TakesOwnWords));

        /// <summary>The model decided it.</summary>
        internal bool IsByAi { get; private set; }

        internal async Task CompareAsync()
        {
            var given = PlainTextUserAnswer;
            var mark = await AnswerMarker.CompareAsync(ToModel(), given, CancellationToken.None);
            // Cleared, and perhaps answered anew, meanwhile.
            if (Mark != AnswerMark.Waiting || PlainTextUserAnswer != given) return;
            (Mark, IsCorrect, IsByAi) = (mark, mark == AnswerMark.Right, mark != AnswerMark.Unsure);
            RefreshState();
        }

        public void Reset()
        {
            if (IsPlainText)
            {
                _isSubmitted = false;
                IsCorrect = null;
                Mark = AnswerMark.Wrong;
                IsByAi = false;
                _plainTextUserAnswer = string.Empty;
                OnPropertyChanged(nameof(PlainTextUserAnswer));
                OnPropertyChanged(nameof(PlainTextPracticeCharCountText));
                OnPropertyChanged(nameof(HasSelection));
                RefreshState();
                return;
            }

            _isSubmitted = false;
            IsCorrect = null;

            foreach (var option in Options)
            {
                option.IsSelected = false;
                option.RefreshState();
            }

            RefreshState();
        }

        public QuizQuestion ToModel()
        {
            if (IsPlainText)
            {
                return new QuizQuestion
                {
                    // Carried through untouched from the source - the editor UI has no field for
                    // either, they're just identity/progress data that must survive a save.
                    Id = _source.Id,
                    LastAttemptCorrect = _source.LastAttemptCorrect,
                    Type = QuizQuestionType.PlainText,
                    Question = Question.Trim(),
                    Explanation = Explanation.Trim(),
                    Hint = Hint?.Trim() ?? string.Empty,
                    PlainTextAnswer = PlainTextAnswer.Trim(),
                    PlainTextCharLimit = PlainTextCharLimit,
                    PlainTextMatchCase = PlainTextMatchCase,
                    PlainTextIgnorePunctuation = PlainTextIgnorePunctuation,
                    SetIndex = Math.Max(1, _source.SetIndex),
                    Options = new List<QuizOption>()
                };
            }

            var options = Options
                .Where(option => !string.IsNullOrWhiteSpace(option.Text))
                .Select(option => new QuizOption
                {
                    Text = option.Text.Trim(),
                    IsCorrect = option.IsCorrect
                })
                .ToList();
            NormalizeModelOptions(Type, options);
            if (options.Count > 0 && options.All(option => !option.IsCorrect))
                options[0].IsCorrect = true;

            return new QuizQuestion
            {
                Id = _source.Id,
                LastAttemptCorrect = _source.LastAttemptCorrect,
                Type = Type,
                Question = Question.Trim(),
                Explanation = Explanation.Trim(),
                Hint = Hint.Trim(),
                SetIndex = Math.Max(1, _source.SetIndex),
                Options = options,
                PlainTextAnswer = string.Empty,
                PlainTextCharLimit = 500,
                PlainTextMatchCase = false,
                PlainTextIgnorePunctuation = false
            };
        }

        private void EnsureValidOptions()
        {
            if (Options.Count == 0)
            {
                if (Type == QuizQuestionType.TrueFalse)
                    ResetToTrueFalseOptions();
                else
                {
                    Options.Add(new QuizPreviewOption(this, LocalizationService.GetString("NewQuizCorrectAnswer"), true));
                    Options.Add(new QuizPreviewOption(this, LocalizationService.GetString("NewQuizWrongAnswer"), false));
                    Options.Add(new QuizPreviewOption(this, LocalizationService.GetString("NewQuizWrongAnswer"), false));
                }
            }

            NormalizeOptionsForType();
        }

        private void NormalizeOptionsForType()
        {
            if (Type == QuizQuestionType.PlainText)
            {
                Options.Clear();
                return;
            }

            if (Type == QuizQuestionType.TrueFalse)
            {
                ResetToTrueFalseOptions();
                return;
            }

            if (Type == QuizQuestionType.SingleChoice)
            {
                var firstCorrect = Options.FirstOrDefault(option => option.IsCorrect);
                foreach (var option in Options)
                    option.SetCorrectSilently(ReferenceEquals(option, firstCorrect));
            }

            if (Options.Count > 0 && Options.All(option => !option.IsCorrect))
                Options[0].SetCorrectSilently(true);

            OnPropertyChanged(nameof(CanReorderOptions));
            OnPropertyChanged(nameof(CanRemoveOption));
        }

        private void ResetToTrueFalseOptions()
        {
            var falseIsCorrect = Options.Any(option =>
                option.IsCorrect
                && ((option.Text ?? string.Empty).Contains("false", StringComparison.OrdinalIgnoreCase)
                    || (option.Text ?? string.Empty).Contains("klaid", StringComparison.OrdinalIgnoreCase)));

            Options.Clear();
            Options.Add(new QuizPreviewOption(this, LocalizationService.GetString("QuizOptionTrue"), !falseIsCorrect));
            Options.Add(new QuizPreviewOption(this, LocalizationService.GetString("QuizOptionFalse"), falseIsCorrect));
            OnPropertyChanged(nameof(CanReorderOptions));
            OnPropertyChanged(nameof(CanRemoveOption));
        }

        private static void NormalizeModelOptions(QuizQuestionType type, List<QuizOption> options)
        {
            if (type == QuizQuestionType.TrueFalse)
            {
                var falseIsCorrect = options.Any(option =>
                    option.IsCorrect
                    && ((option.Text ?? string.Empty).Contains("false", StringComparison.OrdinalIgnoreCase)
                        || (option.Text ?? string.Empty).Contains("klaid", StringComparison.OrdinalIgnoreCase)));
                options.Clear();
                options.Add(new QuizOption { Text = LocalizationService.GetString("QuizOptionTrue"), IsCorrect = !falseIsCorrect });
                options.Add(new QuizOption { Text = LocalizationService.GetString("QuizOptionFalse"), IsCorrect = falseIsCorrect });
                return;
            }

            if (type != QuizQuestionType.SingleChoice)
                return;

            var foundCorrect = false;
            foreach (var option in options)
            {
                if (!option.IsCorrect)
                    continue;

                if (!foundCorrect)
                    foundCorrect = true;
                else
                    option.IsCorrect = false;
            }
        }

        private void RefreshState()
        {
            OnPropertyChanged(nameof(HasSelection));
            OnPropertyChanged(nameof(IsSubmitted));
            OnPropertyChanged(nameof(IsCorrect));
            OnPropertyChanged(nameof(HasResult));
            OnPropertyChanged(nameof(ResultText));
            OnPropertyChanged(nameof(ResultBackground));
            OnPropertyChanged(nameof(HasVisibleExplanation));
            OnPropertyChanged(nameof(ExplanationText));
            OnPropertyChanged(nameof(IsPlainText));
            OnPropertyChanged(nameof(PlainTextAnswerCharCountText));
            OnPropertyChanged(nameof(PlainTextPracticeCharCountText));
            OnPropertyChanged(nameof(ShowPlainTextCorrectAnswer));
            OnPropertyChanged(nameof(CorrectPlainTextAnswerDisplay));
            OnPropertyChanged(nameof(PlainTextMatchCase));
            OnPropertyChanged(nameof(PlainTextIgnorePunctuation));
            OnPropertyChanged(nameof(TakesOwnWords));

            foreach (var option in Options)
                option.RefreshState();
        }

        private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }
    }

    internal sealed class QuizPreviewOption : INotifyPropertyChanged
    {
        private string _text = string.Empty;
        private bool _isCorrect;
        private bool _isSelected;

        public QuizPreviewOption(QuizPreviewQuestion parent, string text, bool isCorrect)
        {
            Parent = parent;
            Text = text;
            IsCorrect = isCorrect;
        }

        public QuizPreviewQuestion Parent { get; }

        public string Text
        {
            get => _text;
            set
            {
                if (_text == (value ?? string.Empty))
                    return;

                _text = value ?? string.Empty;
                OnPropertyChanged();
            }
        }

        public bool IsCorrect
        {
            get => _isCorrect;
            set
            {
                if (_isCorrect == value)
                    return;

                _isCorrect = value;
                if (value && Parent.Type != QuizQuestionType.MultipleChoice)
                {
                    foreach (var option in Parent.Options.Where(option => !ReferenceEquals(option, this)))
                        option.SetCorrectSilently(false);
                }

                OnPropertyChanged();
                RefreshState();
            }
        }

        public bool IsSelected
        {
            get => _isSelected;
            set
            {
                if (_isSelected == value)
                    return;

                _isSelected = value;
                RefreshState();
            }
        }

        public bool IsCorrectAfterSubmit => Parent.IsSubmitted && IsCorrect;

        public bool IsIncorrectSelectedAfterSubmit => Parent.IsSubmitted && IsSelected && !IsCorrect;

        public string MarkerLetter => QuizOptionMarker.LetterFromIndex(Parent.Options.IndexOf(this));

        public bool HasSquareMark => Parent.Type == QuizQuestionType.MultipleChoice;

        public QuizOptionState Mark => IsCorrectAfterSubmit || Parent.IsAnswerShown && IsCorrect ? QuizOptionState.Right
            : IsIncorrectSelectedAfterSubmit ? QuizOptionState.Wrong
            : IsSelected ? QuizOptionState.Chosen : QuizOptionState.None;

        public event PropertyChangedEventHandler? PropertyChanged;

        public void RefreshState()
        {
            OnPropertyChanged(nameof(IsSelected));
            OnPropertyChanged(nameof(IsCorrectAfterSubmit));
            OnPropertyChanged(nameof(IsIncorrectSelectedAfterSubmit));
            OnPropertyChanged(nameof(MarkerLetter));
            OnPropertyChanged(nameof(HasSquareMark));
            OnPropertyChanged(nameof(Mark));
        }

        public void SetCorrectSilently(bool value)
        {
            if (_isCorrect == value)
                return;

            _isCorrect = value;
            OnPropertyChanged(nameof(IsCorrect));
            RefreshState();
        }

        private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
        }
    }

}

