using Scriblucent.Library;
using Scriblucent.Localization;
using Scriblucent.Models;
using Scriblucent.Services;

namespace Scriblucent.ViewModels;

public sealed class QuizViewModel(QuizDocument document) : LibraryItemViewModel<QuizDocument>(document)
{
    public override EditorDocumentKind Kind => EditorDocumentKind.Quiz;
    public override int Count => Document.Questions?.Count ?? 0;
    protected override string UntitledKey => "QuizUntitled";
    protected override string GeneratedKey => "QuizGeneratedWithModel";

    public string QuestionCountText => string.Format(LocalizationService.GetString("QuizQuestionCountFormat"), Count);

    protected override void NotifyContentChanged()
    {
        OnPropertyChanged(nameof(Count));
        OnPropertyChanged(nameof(QuestionCountText));
    }
}
