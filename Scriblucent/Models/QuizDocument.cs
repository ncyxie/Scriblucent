using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Unicode;

namespace Scriblucent.Models;

public sealed class QuizDocument : Library.ILibraryDocument
{
    string? Services.ITreeItem.Icon => "Quizzes";
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Title { get; set; } = string.Empty;
    public List<string> Tags { get; set; } = new();
    public bool? IsEditorTagsPanelOpen { get; set; }
    public List<QuizQuestion> Questions { get; set; } = new();
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime LastModified { get; set; } = DateTime.Now;
    public string AiModelDisplayName { get; set; } = string.Empty;
    /// <summary>When true, this quiz's editor no longer shows the AI review warning.</summary>
    public bool AiReviewNoticeDismissed { get; set; }
    public Guid? SourceNoteId { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public NoteSeen? NoteSeen { get; set; }
    public Guid? GroupId { get; set; }
    public List<NoteScheduleEntry> Schedules { get; set; } = new();
    public bool IsPinned { get; set; }
    public bool IsDeleted { get; set; }
    public DateTime? DeletedAt { get; set; }
    public int? TimeLimitSeconds { get; set; } // null = be limito
    public int PassingScorePercent { get; set; } = 70;

    // Quiz-taking preferences - default false/off so existing quizzes behave exactly as before
    // until a user opts in via the Options dialog (QuizStartOptionsDialog).
    public bool ShuffleQuestions { get; set; }
    public bool ShuffleOptions { get; set; }
    public bool PartialCreditMultipleChoice { get; set; }
    /// <summary>For practice: each answer is checked, and explained, before the next question.</summary>
    public bool ShowAnswers { get; set; }

    // Exam conditions: no going back to a previous question once you've moved past it, and no
    // resuming a closed-mid-way attempt (closing it counts as forfeiting - starting over from
    // question 1 is the only option). ProgressSession is never captured while this is on.
    public bool ExamMode { get; set; }

    public List<QuizAttempt> Attempts { get; set; } = new();

    // Set while a quiz attempt is in progress and cleared the moment it's submitted - lets
    // reopening the quiz resume exactly where you left off, mirroring FlashcardStudySession.
    public QuizProgressSession? ProgressSession { get; set; }

    /// <summary>Grades a typed answer of an attempt made before. What its question is known for changes only when no later attempt asked it.</summary>
    /// <returns>The attempt that takes its place: the library may hold the one from before, and tells by it what has changed.</returns>
    internal QuizAttempt Grade(QuizAttempt attempt, int index, AnswerMark mark, bool byAi)
    {
        static double Worth(AnswerMark mark) => mark switch { AnswerMark.Right => 1, AnswerMark.Half => .5, _ => 0 };
        var answers = attempt.Answers!.Read();
        var answer = answers[index];
        var graded = attempt.Copy();
        graded.CorrectCount += (mark == AnswerMark.Right ? 1 : 0) - (answer.Mark == AnswerMark.Right ? 1 : 0);
        graded.EarnedPoints += Worth(mark) - Worth(answer.Mark);
        (answer.Mark, answer.IsByAi) = (mark, byAi);
        graded.Keep(answers);
        Attempts = Attempts.ConvertAll(other => ReferenceEquals(other, attempt) ? graded : other);
        if (!Attempts.Any(other => other.Date > attempt.Date && other.Answers?.Read().Any(later => later.QuestionId == answer.QuestionId) == true))
            foreach (var question in Questions.Where(question => question.Id == answer.QuestionId))
                question.LastAttemptCorrect = answer.IsUngraded ? null : mark == AnswerMark.Right;
        return graded;
    }
}

public sealed class QuizProgressSession
{
    // Full snapshot of the questions as they were actually presented (already shuffled, if
    // shuffle was on) - resuming rebuilds QuizTaking from this exact list instead of the
    // live document, so stored answers/positions stay aligned no matter what shuffle settings
    // say by the time you come back.
    public List<QuizQuestion> Questions { get; set; } = new();
    public int CurrentQuestionIndex { get; set; }

    // QuestionId -> selected option indexes within that question's Questions[i].Options above.
    public Dictionary<Guid, List<int>> SelectedOptionIndexesByQuestionId { get; set; } = new();

    // QuestionId -> raw typed text, for PlainText questions only.
    public Dictionary<Guid, string> PlainTextAnswersByQuestionId { get; set; } = new();

    // QuestionIds the student flagged for later review (Moodle-style).
    public List<Guid> FlaggedQuestionIds { get; set; } = new();

    // Checked one by one (ShowAnswers): their answers stay. What the person said of a typed one.
    public List<Guid> CheckedQuestionIds { get; set; } = new();
    public Dictionary<Guid, bool> SaidRightByQuestionId { get; set; } = new();

    public int TimeLimitSeconds { get; set; }
    public long ElapsedSeconds { get; set; }
}

/// <summary>What an answer is worth. Unsure is the person's to decide; Waiting is still being compared. Files keep these as numbers.</summary>
public enum AnswerMark { Waiting, Unsure, Half, Wrong, Right }

/// <summary>A question as it was asked, and what was answered: the quiz may be changed since.</summary>
public sealed class AttemptAnswer
{
    public Guid QuestionId { get; set; }
    public string Question { get; set; } = string.Empty;
    /// <summary>None where nothing was answered.</summary>
    public string? Given { get; set; }
    /// <summary>None, like the explanation, where there is nothing to look into: right, and chosen or word for word.</summary>
    public string? Right { get; set; }
    public string? Explanation { get; set; }
    /// <summary>Typed, and not word for word the saved answer: the person has the last word on it.</summary>
    public bool IsOwnWords { get; set; }
    public AnswerMark Mark { get; set; }
    /// <summary>The model decided it, and the person has not said otherwise.</summary>
    public bool IsByAi { get; set; }
    [JsonIgnore] public bool IsUngraded => Mark is AnswerMark.Waiting or AnswerMark.Unsure;
}

/// <summary>The answers of an attempt, held as the text they are saved as: every save writes those of the whole library, and they are
/// read only where an attempt is opened.</summary>
[JsonConverter(typeof(AsText))]
public sealed class AttemptAnswers
{
    private static readonly JsonSerializerOptions Options = new() { DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault, Encoder = JavaScriptEncoder.Create(UnicodeRanges.All) };
    private readonly byte[] _text;

    private AttemptAnswers(byte[] text) => _text = text;
    public AttemptAnswers(IReadOnlyList<AttemptAnswer> answers) : this(JsonSerializer.SerializeToUtf8Bytes(answers, Options)) { }
    public List<AttemptAnswer> Read() => JsonSerializer.Deserialize<List<AttemptAnswer>>(_text)!;

    private sealed class AsText : JsonConverter<AttemptAnswers>
    {
        public override AttemptAnswers Read(ref Utf8JsonReader reader, Type type, JsonSerializerOptions options)
        {
            using var text = JsonDocument.ParseValue(ref reader);
            return new(JsonSerializer.SerializeToUtf8Bytes(text.RootElement, Options));
        }
        public override void Write(Utf8JsonWriter writer, AttemptAnswers value, JsonSerializerOptions options) => writer.WriteRawValue(value._text, skipInputValidation: true);
    }
}

public sealed class QuizAttempt
{
    public DateTime Date { get; set; } = DateTime.Now;
    public int CorrectCount { get; set; }
    public int TotalQuestions { get; set; }

    // With the parts of points; 0 in attempts recorded before this field existed.
    public double EarnedPoints { get; set; }

    /// <summary>A right answer is a whole point, so there are never fewer points than right answers.</summary>
    [JsonIgnore] public double Points => Math.Max(CorrectCount, EarnedPoints);

    /// <summary>None in attempts recorded before they were kept.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public AttemptAnswers? Answers { get; set; }

    /// <summary>How many of them nobody graded: they count neither as right nor as missed.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] public int Ungraded { get; set; }
    [JsonIgnore] public int Graded => TotalQuestions - Ungraded;

    public double Percentage => Graded <= 0 ? 0 : Points / Graded * 100;

    /// <summary>Not said before everything is graded, unless what is left cannot change it.</summary>
    [JsonIgnore] public bool? Passed
        => Points * 100 >= PassingScorePercent * (double)TotalQuestions ? true : (Points + Ungraded) * 100 < PassingScorePercent * (double)TotalQuestions ? false : null;

    internal QuizAttempt Copy() => (QuizAttempt)MemberwiseClone();
    internal void Keep(IReadOnlyList<AttemptAnswer> answers) => (Answers, Ungraded) = (new(answers), answers.Count(answer => answer.IsUngraded));

    public TimeSpan TimeTaken { get; set; }
    public string QuizTitle { get; set; } = string.Empty;
    public int PassingScorePercent { get; set; } = 50;
}
