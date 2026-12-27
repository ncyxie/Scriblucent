using System.Windows;
using Scriblucent.Controls;
using Scriblucent.Localization;
using Scriblucent.Models;
using Scriblucent.Services.AI;

namespace Scriblucent.Views;

/// <summary>Questions that AI makes: they join at the end as they come, with their answers open to be checked.</summary>
public partial class QuizPreviewWindow : IStudySetEditor
{
    private bool _answersOpen;

    StudyKind IStudySetEditor.Makes => StudyKind.Quiz;
    AiLine IStudySetEditor.Line => Bar.Ai;
    NewsLine IStudySetEditor.News => Bar.News;
    UndoNotice IStudySetEditor.Undone => Undone;
    bool IStudySetEditor.IsEmpty => _questions.Count == 0;
    string IStudySetEditor.CountText => LocalizationService.Count("QuizQuestionCountFormat", _questions.Count);

    void IStudySetEditor.MadeWith(AiModel model)
    {
        _modelDisplayName = model.FullName;
        ShowAiMade();
    }

    void IStudySetEditor.AddMade(IReadOnlyList<StudyItem> items)
    {
        var added = items.Select((item, index) => new QuizPreviewQuestion(_questions.Count + index + 1, ToQuestion(item)) { IsAnswerShown = _answersOpen }).ToList();
        QuestionsItemsControl.Arrive(added);
        foreach (var question in added) _questions.Add(question);
        UpdateSummary();
    }

    internal static QuizQuestion ToQuestion(StudyItem item)
    {
        var question = new QuizQuestion { Question = item.Question, Explanation = item.Fact };
        if (item.Kind == "TYPE")
        {
            question.Type = QuizQuestionType.PlainText;
            question.PlainTextAnswer = item.Right[0];
            question.PlainTextIgnorePunctuation = true;
            return question;
        }
        if (item.Kind is "TRUE" or "FALSE")
        {
            question.Type = QuizQuestionType.TrueFalse;
            question.Options = [new() { Text = LocalizationService.GetString("QuizOptionTrue"), IsCorrect = item.Kind == "TRUE" }, new() { Text = LocalizationService.GetString("QuizOptionFalse"), IsCorrect = item.Kind == "FALSE" }];
            return question;
        }
        question.Type = item.Kind == "SEVERAL" ? QuizQuestionType.MultipleChoice : QuizQuestionType.SingleChoice;
        // The right ones come first from the model; where they stand must not tell them.
        question.Options = [.. item.Right.Select(text => new QuizOption { Text = text, IsCorrect = true }), .. item.Wrong.Select(text => new QuizOption { Text = text })];
        Random.Shared.Shuffle(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(question.Options));
        return question;
    }

    void IStudySetEditor.AddMade(MapBranch branch) => throw new NotSupportedException();

    Action IStudySetEditor.PutAway()
    {
        var old = _questions.ToList();
        CommitQuestionBulk([]);
        return () => { CommitQuestionBulk(old); ((IStudySetEditor)this).ShowAnswers(_answersOpen); };
    }

    void IStudySetEditor.ShowComing(bool coming) => QuestionsItemsControl.IsComing = coming;

    void IStudySetEditor.ShowAnswers(bool shown)
    {
        _answersOpen = shown;
        foreach (var question in _questions) question.IsAnswerShown = shown;
        ShowEdge();
        if (!_isInitializing) UpdateModeChrome();
    }

    /// <summary>The bar alone ends in its own line.</summary>
    private void ShowEdge() => ListEdge.Visibility = Bar.HasLine && _taking is null ? Visibility.Visible : Visibility.Collapsed;

    private void EditQuestionButton_Click(object sender, RoutedEventArgs e)
    {
        if (QuestionOf((DependencyObject)sender) is not { } question) return;
        IsEditMode = true;
        SetQuestionFocus(_questions.IndexOf(question));
        e.Handled = true;
    }

    private void DeleteQuestionButton_Click(object sender, RoutedEventArgs e)
    {
        if (QuestionOf((DependencyObject)sender) is { } question) DeleteQuestion(question);
        e.Handled = true;
    }

    private void DeleteQuestion(QuizPreviewQuestion question)
    {
        var index = _questions.IndexOf(question);
        // A quiz made by hand always has a question to begin with.
        var begin = _questions.Count == 1 && !Bar.Ai.IsOpen ? new QuizPreviewQuestion(1, CreateDefaultQuestion()) : null;
        _questions.Remove(question);
        if (begin is not null) _questions.Add(begin);
        RenumberQuestions();
        UpdateSummary();
        Undone.Show(LocalizationService.GetString("QuestionDeleted"), question.Question, () =>
        {
            if (begin is not null) _questions.Remove(begin);
            question.IsAnswerShown = _answersOpen;
            _questions.Insert(Math.Min(index, _questions.Count), question);
            RenumberQuestions();
            UpdateSummary();
        });
    }
}
