using System.Windows;
using System.Windows.Controls;
using Scriblucent.Controls;
using Scriblucent.Services.AI;

namespace Scriblucent.Views;

/// <summary>What is new in the note, looked through in place of the cards.</summary>
public partial class FlashcardsPreviewWindow
{
    private ReviewList? _review;

    IReadOnlyList<SetPiece> IStudySetEditor.Pieces => [.. _allItems.Select(card => new SetPiece(card.Id, new StudyItem(card.Question, card.Answer, "", "")))];

    void IStudySetEditor.ShowReview(Review? review)
    {
        if (review is null && _review is null) return;
        if (_note?.Shows is ReviewItem) _note.Close();
        _review?.Leave();
        _review = review is null ? null : new ReviewList(review, ListEdge, Bar.NoteFor(null) is null ? null : item => Note.Toggle(NoteQuestion.Of(item)));
        if (_review is not null)
        {
            BulkSelection.Clear();
            CloseFlashcardHint();
            ((Panel)FlashcardsItemsControl.Parent).Children.Add(_review);
        }
        // What works on the list has none to work on.
        FlashcardsItemsControl.Visibility = _review is null ? Visibility.Visible : Visibility.Hidden;
        FiltersButton.IsEnabled = AddCardToolButton.IsEnabled = FilterRow.IsEnabled = _review is null;
        SyncBulkSelectionChrome();
        ShowEdge();
    }

    Action IStudySetEditor.Take(ReviewItem item)
    {
        var update = item.Finding.Update!;
        if (update.Old is null)
        {
            var made = Made(update.Item);
            Join([made]);
            return () => CommitFlashcardBulk(() => _allItems.Remove(made));
        }
        if (_allItems.Find(card => card.Id == update.Old.Id) is not { } card) return () => { };
        var (question, answer, due) = (card.Question, card.Answer, card.DueDate);
        void Say(string asks, string answers, DateTime? comes) => CommitFlashcardBulk(() => (card.Question, card.Answer, card.DueDate) = (asks, answers, comes));
        // One that was learned the old way comes again today.
        Say(update.Item.Question, update.Item.Answer, due > DateTime.Now ? DateTime.Now : due);
        return () => Say(question, answer, due);
    }
}
