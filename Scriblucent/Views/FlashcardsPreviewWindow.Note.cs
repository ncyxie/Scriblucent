using System.Windows;
using Scriblucent.Controls;

namespace Scriblucent.Views;

/// <summary>Studying with the note at hand: the place a turned card comes from, beside it.</summary>
public partial class FlashcardsPreviewWindow
{
    private NotePanel? _note;

    private Guid? NoteOf(FlashcardPreviewItem? card) => Bar.NoteFor(card is null ? null : _cardNoteLinks.GetValueOrDefault(card.Id));

    private void StudyModeNoteButton_Click(object sender, RoutedEventArgs e) => ToggleNote();

    private NotePanel Note
    {
        get
        {
            if (_note is not null) return _note;
            _note = new NotePanel(Bar, ContentRoot, ListEdge, row: 2);
            _note.Changed += () => { EditorChromeContext.SetIsActive(StudyModeNoteButton, _note.IsOpen); _review?.ShowNoteOf(_note.Shows); };
            _note.Left += () => { if (_isStudyMode) FocusStudy(); };
            return _note;
        }
    }

    private void ToggleNote()
    {
        if (StudyModeNoteButton.Visibility != Visibility.Visible || StudyModeCard.DataContext is not FlashcardPreviewItem card) return;
        Note.Toggle(new(card.Id, places => places.Find(card.Question, card.Answer), _cardNoteLinks.GetValueOrDefault(card.Id),
            note => { _cardNoteLinks[card.Id] = note; NotifyEdited(); }));
    }

    /// <summary>Only a turned card shows its place, and the note goes with it: it never gives the next answer away.</summary>
    private void ShowNoteButton(bool turned)
    {
        StudyModeNoteButton.Visibility = NoteOf(StudyModeCard.DataContext as FlashcardPreviewItem) is null ? Visibility.Collapsed : turned ? Visibility.Visible : Visibility.Hidden;
        if (!turned) _note?.Close();
    }
}
