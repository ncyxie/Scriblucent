namespace Scriblucent.Models;

public sealed class QuizStoreData
{
    public List<Guid> ManualOrder { get; set; } = new();

    public List<QuizDocument> Quizzes { get; set; } = new();
    public List<QuizDocument> TrashedQuizzes { get; set; } = new();
    public List<Library.LibraryGroupData> Groups { get; set; } = new();
}
