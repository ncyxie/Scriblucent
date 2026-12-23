using System.IO;
using System.Text.Json;
using Scriblucent.Models;
using Scriblucent.Services;
using Scriblucent.ViewModels;

namespace Scriblucent.Library;

/// <summary>Quizzes: counted by their questions.</summary>
internal sealed class QuizKind : LibraryKind<QuizDocument, QuizViewModel>
{
    internal override EditorDocumentKind Document => EditorDocumentKind.Quiz;
    internal override DashboardMotionScope Scope => DashboardMotionScope.Quizzes;
    internal override string FileName => "quizzes.json";

    internal override string UntitledKey => "QuizUntitled";
    internal override string CountFormatKey => "QuizCountFormat";
    internal override string DeleteKey => "DeleteQuiz";
    internal override string EmptyPromptKey => "QuizzesEmptyDashboardPrompt";
    internal override string EmptyPromptWithoutAiKey => "QuizzesEmptyDashboardPromptNoAi";
    internal override (string Key, string Name) MostFirst => ("quiz-questions-desc", "SortByQuizQuestionsDesc");
    internal override (string Key, string Name) FewestFirst => ("quiz-questions-asc", "SortByQuizQuestionsAsc");

    internal override LibrarySections ReadSections(AppSettings settings) => new()
    {
        Visible = settings.IsQuizGroupsSectionVisible, Expanded = settings.IsQuizGroupsSectionExpanded,
        GroupsVisible = settings.IsQuizDashboardGroupsSectionVisible, GroupsExpanded = settings.IsQuizDashboardGroupsSectionExpanded,
        UngroupedVisible = settings.IsQuizDashboardUngroupedSectionVisible, UngroupedExpanded = settings.IsQuizDashboardUngroupedSectionExpanded,
        GroupsFirst = settings.IsQuizDashboardGroupsFirst, Sort = settings.QuizSortOptionKey
    };

    internal override void WriteSections(AppSettings settings, in LibrarySections sections)
    {
        settings.IsQuizGroupsSectionVisible = sections.Visible; settings.IsQuizGroupsSectionExpanded = sections.Expanded;
        settings.IsQuizDashboardGroupsSectionVisible = sections.GroupsVisible; settings.IsQuizDashboardGroupsSectionExpanded = sections.GroupsExpanded;
        settings.IsQuizDashboardUngroupedSectionVisible = sections.UngroupedVisible; settings.IsQuizDashboardUngroupedSectionExpanded = sections.UngroupedExpanded;
        settings.IsQuizDashboardGroupsFirst = sections.GroupsFirst; settings.QuizSortOptionKey = sections.Sort;
    }

    internal override LibraryFile<QuizDocument>? ReadStore(Stream stream)
        => JsonSerializer.Deserialize<QuizStoreData>(stream) is { Quizzes: not null } store
            ? new(store.Quizzes, store.TrashedQuizzes ?? [], store.Groups ?? [], store.ManualOrder) : null;

    internal override object MakeStore(LibraryFile<QuizDocument> file)
        => new QuizStoreData { ManualOrder = file.Order!, Quizzes = file.Items, TrashedQuizzes = file.Trash, Groups = file.Groups! };

    protected override void ClearLearning(QuizDocument copy)
    {
        copy.Attempts = [];
        copy.ProgressSession = null;
        copy.Questions = copy.Questions.ConvertAll(question => Answered(question, null));
    }

    protected override void KeepLearning(QuizDocument document, QuizDocument now)
    {
        var known = now.Questions.DistinctBy(question => question.Id).ToDictionary(question => question.Id);
        document.Questions = document.Questions.ConvertAll(question => known.TryGetValue(question.Id, out var answered) ? Answered(question, answered.LastAttemptCorrect) : question);
        document.Attempts = now.Attempts;
        document.ProgressSession = now.ProgressSession;
    }

    private static QuizQuestion Answered(QuizQuestion question, bool? correct)
    {
        var copy = EditorHosting.Copy(question);
        copy.LastAttemptCorrect = correct;
        return copy;
    }

    internal override IEnumerable<Guid> Parts(QuizDocument document) => document.Questions.Select(question => question.Id);
    internal override string Describe(QuizDocument document) => Line(CreateItem(document).QuestionCountText, document.Questions.Select(question => question.Question));

    internal override QuizDocument New() => NewDocumentDefaults.Quiz();
    internal override QuizViewModel CreateItem(QuizDocument document) => new(document);

    internal override bool ContainsText(QuizDocument document, string query)
        => document.Questions.Any(question => Holds(question.Question, query) || Holds(question.Explanation, query)
            || Holds(question.PlainTextAnswer, query) || question.Options.Any(option => Holds(option.Text, query)));

    // Its options (time limit, passing score, shuffling, exam mode) and attempts are not copied.
    internal override QuizDocument Copy(QuizDocument source) => AsCopy(new()
    {
        Questions = source.Questions.Select(CopyQuestion).ToList(),
        Schedules = source.Schedules?.Select(schedule => new NoteScheduleEntry { ScheduledAt = schedule.ScheduledAt, Note = schedule.Note }).ToList() ?? []
    }, source);

    protected override void PutContent(QuizDocument target, QuizDocument source)
    {
        target.Questions = source.Questions;
        target.TimeLimitSeconds = source.TimeLimitSeconds;
        target.PassingScorePercent = source.PassingScorePercent;
        target.ShuffleQuestions = source.ShuffleQuestions;
        target.ShuffleOptions = source.ShuffleOptions;
        target.PartialCreditMultipleChoice = source.PartialCreditMultipleChoice;
        target.ExamMode = source.ExamMode;
        target.Attempts = source.Attempts;
        target.ProgressSession = source.ProgressSession;
    }

    protected override void TidyContent(QuizDocument document)
        => document.Questions = document.Questions?
            .Where(question => question != null)
            .Select(TidyQuestion)
            .Where(question => !string.IsNullOrWhiteSpace(question.Question) && (question.Type == QuizQuestionType.PlainText || question.Options.Count > 0))
            .ToList() ?? [];

    private static QuizQuestion TidyQuestion(QuizQuestion question)
    {
        question.Question = question.Question?.Trim() ?? string.Empty;
        question.Explanation = question.Explanation?.Trim() ?? string.Empty;
        question.Hint = question.Hint?.Trim() ?? string.Empty;
        question.PlainTextAnswer = question.PlainTextAnswer?.Trim() ?? string.Empty;
        question.Options = question.Options?
            .Where(option => option != null && !string.IsNullOrWhiteSpace(option.Text))
            .Select(option => new QuizOption
            {
                Text = option.Text.Trim(),
                IsCorrect = option.IsCorrect
            })
            .ToList() ?? new List<QuizOption>();
        question.SetIndex = Math.Max(1, question.SetIndex);
        return question;
    }

    private static QuizQuestion CopyQuestion(QuizQuestion source)
    {
        return new QuizQuestion
        {
            Type = source.Type,
            Question = source.Question,
            Options = source.Options.Select(o => new QuizOption
            {
                Text = o.Text,
                IsCorrect = o.IsCorrect
            }).ToList(),
            Explanation = source.Explanation,
            Hint = source.Hint,
            SetIndex = source.SetIndex,
            PlainTextAnswer = source.PlainTextAnswer,
            PlainTextCharLimit = source.PlainTextCharLimit,
            PlainTextMatchCase = source.PlainTextMatchCase,
            PlainTextIgnorePunctuation = source.PlainTextIgnorePunctuation
        };
    }
}
