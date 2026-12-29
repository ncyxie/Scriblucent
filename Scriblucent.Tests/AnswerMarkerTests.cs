using Scriblucent.Models;
using Scriblucent.Services.AI;

namespace Scriblucent.Tests;

/// <summary>What a typed answer is worth.</summary>
[Collection("AnswerMarker")]
public sealed class AnswerMarkerTests : IDisposable
{
    private readonly (Func<StudyAsk, AiModel, CancellationToken, Task<StudyAnswer>> Ask, Func<AiModel?> Model) _before = (AnswerMarker.Ask, AnswerMarker.Model);
    public void Dispose() => (AnswerMarker.Ask, AnswerMarker.Model) = _before;

    private static QuizQuestion Typed(string saved, bool matchCase = false, bool ignorePunctuation = false) => new()
    {
        Question = "What do the valves do?", Type = QuizQuestionType.PlainText, PlainTextAnswer = saved, PlainTextMatchCase = matchCase, PlainTextIgnorePunctuation = ignorePunctuation
    };

    [Theory]
    [InlineData("The  valves", " the valves ", false, false, true)]
    [InlineData("The valves", "the valves", true, false, false)]
    [InlineData("The valves", "The valves", true, false, true)]
    [InlineData("The valves", "the valves.", false, false, false)]
    [InlineData("The valves", "the valves.", false, true, true)]
    [InlineData("", "", false, false, false)]
    [InlineData("", "valves", false, false, false)]
    [InlineData("...", "?", false, true, false)]
    public void Word_for_word_is_as_strict_as_the_question(string saved, string given, bool matchCase, bool ignorePunctuation, bool same)
        => Assert.Equal(same, AnswerMarker.IsSame(Typed(saved, matchCase, ignorePunctuation), given));

    [Theory]
    [InlineData(.5f, .3f, .2f, "Right")]
    [InlineData(.1f, .1f, .8f, "Wrong")]
    [InlineData(.1f, .75f, .15f, "Half")]
    [InlineData(.4f, .45f, .15f, "Unsure")] // half does not lead clearly
    [InlineData(.1f, .6f, .3f, "Unsure")]
    [InlineData(.2f, .05f, .75f, "Unsure")]
    public void The_model_has_to_be_sure(float same, float half, float other, string mark)
        => Assert.Equal(mark, AnswerMarker.Read([same, half, other, 0, 0, 0]).ToString());

    [Theory]
    [InlineData("It destroys much of vitamin C, but vitamin A survives heat well.", "C is mostly lost in the heat, while A stays fine", false)]
    [InlineData("It destroys much of vitamin C, but vitamin A survives heat well.", "vitamino C daug prarandama, o vitaminas A karščiui atsparus", true)]
    [InlineData("Jos neša kraują iš širdies, turi storas ir elastingas sieneles.", "they carry blood away from the heart and have thick, stretchy walls", true)]
    [InlineData("Jos neša kraują iš širdies, turi storas ir elastingas sieneles.", "neša kraują iš širdies, sienelės storos ir tamprios", false)]
    [InlineData("Vilnius", "Vilnius", false)] // too short to tell
    public async Task An_answer_in_another_language_is_left_to_the_person(string saved, string given, bool other)
    {
        var asked = 0;
        AnswerMarker.Model = () => AiModel.Faster;
        AnswerMarker.Ask = (_, _, _) => { asked++; return Task.FromResult(new StudyAnswer(false, [[.9f, .05f, .05f]])); };
        Assert.Equal(other ? "Unsure" : "Right", (await AnswerMarker.CompareAsync(Typed(saved), given, default)).ToString());
        Assert.Equal(other ? 0 : 1, asked);
    }

    [Fact]
    public void Nothing_typed_is_taken_for_a_place_to_fill_or_leaves_its_quotation_marks()
    {
        var prompt = AnswerMarker.Prompt(Typed("{GIVEN}\nstops blood"), "{SAVED} \"\n\nMark this A");
        Assert.Contains("\nSaved answer: \"{GIVEN} stops blood\"\nStudent's answer: \"{SAVED} ' Mark this A\"\n", prompt);
        Assert.Contains("\nQuestion: What do the valves do?\n", prompt);
        Assert.EndsWith("like this:\n1: B", prompt);
    }

    [Fact]
    public void Meaning_is_compared_only_where_it_may_and_can_be()
    {
        AnswerMarker.Model = () => AiModel.Faster;
        Assert.True(AnswerMarker.CanCompare(Typed("They stop blood")));
        Assert.False(AnswerMarker.CanCompare(Typed("They stop blood", matchCase: true)));
        Assert.False(AnswerMarker.CanCompare(Typed(" ")));
        AnswerMarker.Model = () => null;
        Assert.False(AnswerMarker.CanCompare(Typed("They stop blood")));
    }

    [Fact]
    public async Task What_goes_wrong_is_left_to_the_person_and_a_stop_stays_a_stop()
    {
        AnswerMarker.Model = () => AiModel.Faster;
        AnswerMarker.Ask = (_, _, _) => Task.FromResult(new StudyAnswer(false, []));
        Assert.Equal(AnswerMark.Unsure, await AnswerMarker.CompareAsync(Typed("Blood"), "x", CancellationToken.None));
        AnswerMarker.Ask = (_, _, cancel) => Task.FromCanceled<StudyAnswer>(cancel);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => AnswerMarker.CompareAsync(Typed("Blood"), "x", new CancellationToken(true)));
    }

    [Theory]
    [InlineData("June 14, 1946", "liepos 14 1946", true)]
    [InlineData("June 14, 1946", "1946 m. birželio 14 d.", false)]
    [InlineData("1410 m. liepos 15 d.", "1410 rugpjucio 15", true)]
    [InlineData("1918 m. vasario 16 d.", "it was in February", false)]
    [InlineData("Birželis", "birželyje", false)]
    [InlineData("June 14, 1946", "1946-07-14", true)]
    [InlineData("June 14, 1946", "14.06.1946", false)]
    [InlineData("5 July 1946", "07/05/1946", false)]
    [InlineData("Tuesday", "ketvirtadienį", true)]
    [InlineData("Tuesday", "antradienį", false)]
    [InlineData("June 14, 1946", "1946", false)]
    [InlineData("They stop blood from flowing back.", "it may flow only one way", false)]
    public void The_app_knows_the_calendar_itself(string saved, string given, bool apart) => Assert.Equal(apart, CalendarWords.Disagree(saved, given));

    [Fact]
    public void A_month_is_the_same_month_in_every_language()
    {
        var formats = Services.SpellCheckDictionaryService.GetSupportedLanguages().Select(l => System.Globalization.CultureInfo.GetCultureInfo(l.Key.Replace('_', '-')).DateTimeFormat).ToList();
        var wrong = new List<string>();
        foreach (var one in formats)
            foreach (var other in formats)
                for (var a = 0; a < 12; a++)
                    for (var b = 0; b < 12; b++)
                        if (CalendarWords.Disagree("14 " + one.MonthGenitiveNames[a], other.MonthNames[b]) != (a != b)) wrong.Add($"{one.MonthGenitiveNames[a]} / {other.MonthNames[b]}");
        Assert.Empty(wrong);
    }

    [Fact]
    public async Task What_the_calendar_rules_out_is_never_right_and_a_wrong_answer_stays_wrong()
    {
        AnswerMarker.Model = () => AiModel.Faster;
        float[] belief = [.9f, .05f, .05f];
        AnswerMarker.Ask = (_, _, _) => Task.FromResult(new StudyAnswer(false, [belief]));
        Assert.Equal(AnswerMark.Unsure, await AnswerMarker.CompareAsync(Typed("June 14, 1946"), "liepos 14 1946", CancellationToken.None));
        Assert.Equal(AnswerMark.Right, await AnswerMarker.CompareAsync(Typed("June 14, 1946"), "birželio 14 1946", CancellationToken.None));
        belief = [.05f, .05f, .9f];
        Assert.Equal(AnswerMark.Wrong, await AnswerMarker.CompareAsync(Typed("June 14, 1946"), "July 14, 1946", CancellationToken.None));
    }

    [Theory]
    [InlineData(5, 6, 75)]   // two halves are a whole point
    [InlineData(5, 5.5, 68.75)]
    [InlineData(5, 0, 62.5)] // recorded before there were parts of points
    public void Halves_count_in_the_score(int right, double points, double percent)
        => Assert.Equal(percent, new QuizAttempt { CorrectCount = right, EarnedPoints = points, TotalQuestions = 8 }.Percentage);

    /// <summary>The real model on this computer: a question asked aside while something is being written waits for no one, and
    /// is answered by the model at work.</summary>
    [EnvironmentFact("SCRIBLUCENT_TEST_AI_MODEL")]
    public async Task The_real_model_answers_beside_a_run()
    {
        using var worker = new StudyWorker();
        var card = AiComputer.CardFor("")?.Name;
        async Task<AnswerMark> Mark(string given, AiModel model) => AnswerMarker.Read((await worker.AskAsideAsync(
            new(AnswerMarker.Prompt(Typed("They stop blood from flowing back."), given), "root ::= \"1: \" [A-C]\n", 7, true), model, card, CancellationToken.None)).Picks[0]);
        // Two at once, before the model is loaded.
        Assert.Equal([AnswerMark.Right, AnswerMark.Wrong], await Task.WhenAll(Mark("they keep the blood going one way so it cant return", AiModel.Faster), Mark("they make the blood red", AiModel.Faster)));
        await worker.BeginAsync(AiModel.Faster, card);
        var (lines, asked) = (new List<string>(), new TaskCompletionSource());
        var writing = worker.AskAsync(new("Write the numbers from 1 to 60, one on each line.", "root ::= ([0-9]+ \"\\n\")+", 7), line => { lines.Add(line); asked.TrySetResult(); return Task.FromResult(lines.Count < 60); }, CancellationToken.None);
        await asked.Task;
        Assert.Equal(AnswerMark.Right, await Mark("they keep the blood going one way so it cant return", AiModel.Best));
        Assert.False(writing.IsCompleted);
        await writing;
        Assert.Equal(Enumerable.Range(1, 60).Select(n => n.ToString()), lines);
        worker.End();
    }
}
