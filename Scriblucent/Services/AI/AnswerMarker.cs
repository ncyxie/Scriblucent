using System.Text.RegularExpressions;
using Scriblucent.Models;

namespace Scriblucent.Services.AI;

/// <summary>What an answer is worth. Unsure is the person's to decide; Waiting is still being compared.</summary>
internal enum AnswerMark { Waiting, Unsure, Half, Wrong, Right }

/// <summary>Compares an answer typed in a quiz with the saved one: word for word, and by its meaning where a model is
/// on this computer. It never downloads one.</summary>
internal static partial class AnswerMarker
{
    // How sure the model has to be, from 377 answers in five languages.
    private const float Right = .5f, Wrong = .8f, HalfAtMostWrong = .2f, HalfLead = .1f;

    /// <summary>Tests put another in its place.</summary>
    internal static Func<StudyAsk, AiModel, CancellationToken, Task<StudyAnswer>> Ask { get; set; } = StudyRun.AskAsync;
    internal static Func<AiModel?> Model { get; set; } = () => !AiFeatureGate.IsEnabled ? null
        : AiModel.Find(AppSettingsService.Load().AiModelKey) is { } chosen && AiModelFiles.IsHere(chosen) ? chosen : AiModel.All.LastOrDefault(AiModelFiles.IsHere);

    /// <summary>Word for word, as strictly as the question asks for.</summary>
    public static bool IsSame(QuizQuestion question, string given)
    {
        var (typed, saved) = (Plain(given, question.PlainTextIgnorePunctuation), Plain(question.PlainTextAnswer, question.PlainTextIgnorePunctuation));
        return typed.Length > 0 && string.Equals(typed, saved, question.PlainTextMatchCase ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Its meaning can be compared. Where even the letters' size has to match, only the same words will do.</summary>
    public static bool CanCompare(QuizQuestion question) => !question.PlainTextMatchCase && !string.IsNullOrWhiteSpace(question.PlainTextAnswer) && Model() is not null;

    /// <summary>By its meaning, but not against the calendar. What goes wrong leaves it to the person.</summary>
    public static async Task<AnswerMark> CompareAsync(QuizQuestion question, string given, CancellationToken cancel)
    {
        try
        {
            if (Model() is not { } model) return AnswerMark.Unsure;
            var answer = await Ask(new(Prompt(question, given), "root ::= \"1: \" [A-C]\n", 7, true), model, cancel);
            var mark = answer.Picks is [var belief, ..] ? Read(belief) : AnswerMark.Unsure;
            return mark is AnswerMark.Right or AnswerMark.Half && CalendarWords.Disagree(question.PlainTextAnswer ?? "", given) ? AnswerMark.Unsure : mark;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            CrashLog.Append("AnswerMarker", ex);
            return AnswerMark.Unsure;
        }
    }

    /// <param name="belief">In A, the same; B, half of it; C, something else.</param>
    internal static AnswerMark Read(float[] belief) => belief switch
    {
        [>= Right, ..] => AnswerMark.Right,
        [_, _, >= Wrong, ..] => AnswerMark.Wrong,
        [var same, var half, < HalfAtMostWrong, ..] when half - same > HalfLead => AnswerMark.Half,
        _ => AnswerMark.Unsure
    };

    // In one pass, so that nothing typed is taken for a place to fill; and nothing typed ends its quotation marks.
    internal static string Prompt(QuizQuestion question, string given) => Places().Replace(StudyPrompts.Read("answer").Trim(), place => place.Value switch
    {
        "{Q}" => Plain(question.Question, false),
        "{SAVED}" => Plain(question.PlainTextAnswer, false).Replace('"', '\''),
        _ => Plain(given, false).Replace('"', '\'')
    });

    [GeneratedRegex(@"\{(Q|SAVED|GIVEN)\}")]
    private static partial Regex Places();

    private static string Plain(string? value, bool ignorePunctuation)
    {
        var text = ignorePunctuation ? string.Concat((value ?? "").Select(ch => char.IsPunctuation(ch) || char.IsSymbol(ch) ? ' ' : ch)) : value ?? "";
        return string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
    }
}
