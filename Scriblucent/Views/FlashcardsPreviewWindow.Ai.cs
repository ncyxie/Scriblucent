using System.Windows;
using Scriblucent.Controls;
using Scriblucent.Localization;
using Scriblucent.Services.AI;

namespace Scriblucent.Views;

/// <summary>Cards that AI makes: they join at the end as they come, with their answers open to be checked.</summary>
public partial class FlashcardsPreviewWindow : IStudySetEditor
{
    private bool _answersOpen;

    StudyKind IStudySetEditor.Makes => StudyKind.Cards;
    AiLine IStudySetEditor.Line => Bar.Ai;
    NewsLine IStudySetEditor.News => Bar.News;
    UndoNotice IStudySetEditor.Undone => Undone;
    bool IStudySetEditor.IsEmpty => _allItems.Count == 0;
    string IStudySetEditor.CountText => LocalizationService.Count("FlashcardCardsCountFormat", _allItems.Count);

    void IStudySetEditor.MadeWith(AiModel model)
    {
        _modelDisplayName = model.FullName;
        ShowAiMade();
    }

    void IStudySetEditor.AddMade(IReadOnlyList<StudyItem> items)
    {
        Join([.. items.Select(Made)]);
    }

    private FlashcardPreviewItem Made(StudyItem item) => new(Guid.NewGuid(), item.Question, item.Answer, DefaultSetIndex) { IsAnswerOpen = _answersOpen };

    private void Join(List<FlashcardPreviewItem> cards)
    {
        _allItems.AddRange(cards);
        // While something is looked for or studied they wait with the rest that is not shown.
        var shown = _isStudyMode ? [] : GetItemsMatchingNonDueFilters().ToHashSet();
        var visible = cards.Where(shown.Contains).ToList();
        FlashcardsItemsControl.Arrive(visible);
        foreach (var card in visible) _items.Add(card);
        BulkSelection.SetItems(_items.Select(item => item.Id));
        UpdateQuestionAnswerToggleButton();
        UpdateEmptyGridState();
        UpdateFilterRow();
        UpdateShuffleButtonState();
        NotifyEdited();
    }

    void IStudySetEditor.AddMade(MapBranch branch) => throw new NotSupportedException();

    Action IStudySetEditor.PutAway()
    {
        var old = _allItems.ToList();
        void Hold(IEnumerable<FlashcardPreviewItem> cards) => CommitFlashcardBulk(() => { _allItems.Clear(); _allItems.AddRange(cards); });
        Hold([]);
        return () => Hold(old);
    }

    void IStudySetEditor.ShowComing(bool coming)
    {
        FlashcardsItemsControl.IsComing = coming;
        UpdateEmptyGridState();
    }

    void IStudySetEditor.ShowAnswers(bool shown)
    {
        _answersOpen = shown;
        foreach (var item in _allItems) item.IsAnswerOpen = shown;
        ShowEdge();
        UpdateQuestionAnswerToggleButton();
    }

    private void DeleteCardButton_Click(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is FlashcardPreviewItem card) DeleteCard(card);
        e.Handled = true;
    }

    private void DeleteCard(FlashcardPreviewItem card)
    {
        var (at, note) = (_allItems.IndexOf(card), _cardNoteLinks.GetValueOrDefault(card.Id));
        DeleteSelectedFlashcards(new HashSet<Guid> { card.Id });
        Undone.Show(LocalizationService.GetString("CardDeleted"), card.Question, () => CommitFlashcardBulk(() =>
        {
            _allItems.Insert(Math.Min(at, _allItems.Count), card);
            _cardNoteLinks[card.Id] = note;
        }));
    }
}
