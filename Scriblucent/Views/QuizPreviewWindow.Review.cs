using System.Windows;
using System.Windows.Controls;
using Scriblucent.Controls;
using Scriblucent.Models;
using Scriblucent.Services;
using Scriblucent.Services.AI;

namespace Scriblucent.Views;

/// <summary>What is new in the note, looked through in place of the questions.</summary>
public partial class QuizPreviewWindow
{
    private ReviewList? _review;

    IReadOnlyList<SetPiece> IStudySetEditor.Pieces => [.. _questions.Select(question => new SetPiece(question.Id, ToItem(question.ToModel())))];

    /// <summary>The other way round than <see cref="ToQuestion"/>.</summary>
    internal static StudyItem ToItem(QuizQuestion question)
    {
        string[] Those(bool right) => [.. question.Options.Where(option => option.IsCorrect == right).Select(option => option.Text)];
        var (kind, right, wrong) = question.Type switch
        {
            QuizQuestionType.PlainText => ("TYPE", [question.PlainTextAnswer], []),
            QuizQuestionType.TrueFalse => (question.Options is [{ IsCorrect: true }, ..] ? "TRUE" : "FALSE", Array.Empty<string>(), Array.Empty<string>()),
            QuizQuestionType.MultipleChoice => ("SEVERAL", Those(true), Those(false)),
            _ => ("ONE", Those(true), Those(false))
        };
        if (right.Length == 0) right = [kind];
        return new(question.Question, string.Join(", ", right), question.Explanation, "") { Kind = kind, Right = right, Wrong = wrong };
    }

    /// <summary>The same question with what the note says now.</summary>
    internal static QuizQuestion Updated(QuizQuestion question, StudyUpdate update)
    {
        var (now, was) = (EditorHosting.Clone(question), update.Old!.Item);
        var made = ToQuestion(update.Item);
        (now.Question, now.Explanation, now.LastAttemptCorrect) = (made.Question, made.Explanation, null);
        if (update.Item.Kind == was.Kind && update.Item.Kind is "ONE" or "SEVERAL" && update.Item.Right.Count == was.Right.Count && update.Item.Wrong.Count == was.Wrong.Count)
        {
            // Each option stays where it stood.
            var (right, wrong) = (new Queue<string>(update.Item.Right), new Queue<string>(update.Item.Wrong));
            foreach (var option in now.Options) option.Text = (option.IsCorrect ? right : wrong).Dequeue();
        }
        else (now.Type, now.Options, now.PlainTextAnswer) = (made.Type, made.Options, made.PlainTextAnswer);
        return now;
    }

    void IStudySetEditor.ShowReview(Review? review)
    {
        if (review is null && _review is null) return;
        if (_note?.Shows is ReviewItem) _note.Close();
        _review?.Leave();
        _review = review is null ? null : new ReviewList(review, ListEdge, Bar.NoteFor(null) is null ? null : item =>
        {
            Note.Changed -= OnNoteShown;
            Note.Changed += OnNoteShown;
            Note.Toggle(NoteQuestion.Of(item));
        });
        if (_review is not null)
        {
            BulkSelection.Clear();
            QuestionsHost.Children.Add(_review);
        }
        QuestionsItemsControl.Visibility = _review is null ? Visibility.Visible : Visibility.Hidden;
        ModeToggleButton.IsEnabled = AddQuestionButton.IsEnabled = AnswerLine.IsEnabled = _review is null;
        SyncBulkSelectionChrome();
        ShowEdge();
    }

    private void OnNoteShown() => _review?.ShowNoteOf(_note?.Shows);

    Action IStudySetEditor.Take(ReviewItem item)
    {
        var update = item.Finding.Update!;
        void Hold(IEnumerable<QuizPreviewQuestion> questions)
        {
            CommitQuestionBulk([.. questions]);
            ((IStudySetEditor)this).ShowAnswers(_answersOpen);
        }
        if (update.Old is null)
        {
            var made = new QuizPreviewQuestion(_questions.Count + 1, ToQuestion(update.Item));
            QuestionsItemsControl.Arrive([made]);
            Hold([.. _questions, made]);
            return () => Hold(_questions.Where(question => question.Id != made.Id));
        }
        void Say(QuizQuestion says) => Hold(_questions.Select(question => question.Id == says.Id ? new QuizPreviewQuestion(question.Number, says) : question));
        if (_questions.FirstOrDefault(question => question.Id == update.Old.Id)?.ToModel() is not { } was) return () => { };
        was = EditorHosting.Clone(was);
        Say(Updated(was, update));
        return () => Say(was);
    }
}
