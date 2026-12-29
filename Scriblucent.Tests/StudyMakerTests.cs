using System.Text;
using System.Text.RegularExpressions;
using Scriblucent.Models;
using Scriblucent.Services.AI;
using Scriblucent.Views;

namespace Scriblucent.Tests;

/// <summary>What AI makes from a note. The runs in TestData/Study are real ones of the version that was
/// chosen by ear and by count: whatever changes in the code, they have to come out the same.</summary>
public sealed class StudyMakerTests
{
    private sealed record Run(uint Seed, string Note, List<string> Answers, string Made)
    {
        internal static Run Read(string name)
        {
            var parts = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "TestData", "Study", name + ".txt")).Replace("\r", "").Split("\n=====\n");
            return new(uint.Parse(parts[0]), parts[1], [.. parts[2].Split("\n~~~~\n")], parts[3].Trim());
        }
    }

    /// <summary>Says again what a model once said. What it believes when it is asked its own quiz is up to the test.</summary>
    private sealed class Told(IEnumerable<string> answers, Func<string, float[]>? belief = null) : IStudyModel
    {
        private readonly Queue<string> _answers = new(answers);
        public List<StudyAsk> Asked { get; } = [];

        public async Task<StudyAnswer> AskAsync(StudyAsk ask, Func<string, Task<bool>> line, CancellationToken cancel)
        {
            Asked.Add(ask);
            if (ask.Letters)
                return new(false, belief is null ? [] : [.. Regex.Matches(ask.Prompt[ask.Prompt.LastIndexOf("\n1. ", StringComparison.Ordinal)..], @"\n\d+\. .*(?:\n[A-F]\) .*)+").Select(x => belief(x.Value))]);
            foreach (var written in _answers.TryDequeue(out var answer) ? answer.Split('\n') : [])
                if (!await line(written)) break;
            return new(false, []);
        }
    }

    private static async Task<(List<List<StudyItem>> Items, List<MapBranch> Branches)> Make(StudyKind kind, string note, uint seed, IStudyModel model)
    {
        var (items, branches) = (new List<List<StudyItem>>(), new List<MapBranch>());
        await new StudyMaker(StudyNote.Read(note), model, seed, CancellationToken.None) { Items = x => items.Add([.. x]), Branch = branches.Add }.MakeAsync(kind);
        return (items, branches);
    }

    private static string Text(IEnumerable<StudyItem> items) => string.Join("\n\n", items.Select(x => x.Kind == ""
        ? $"Q: {x.Question}\nA: {x.Answer}\n   = {x.Fact}\n   < {x.Source}"
        : $"{x.Kind}: {x.Question}\n{string.Concat(x.Right.Concat(x.Wrong).Select((option, at) => $"   {(at < x.Right.Count ? '+' : '-')} {option}\n"))}   = {x.Fact}\n   < {x.Source}"));

    private static string Text(string title, IEnumerable<MapBranch> branches)
    {
        var text = new StringBuilder(title);
        foreach (var branch in branches.GroupBy(x => x.Name))
        {
            text.Append($"\n  {branch.Key}");
            foreach (var idea in branch.SelectMany(x => x.Ideas))
                text.Append($"\n      {idea.Text}").Append(string.Concat(idea.Details.Select(x => $"\n          {x}")));
        }
        return text.ToString().Trim();
    }

    [Fact]
    public async Task Cards_are_those_of_the_chosen_version()
    {
        var run = Run.Read("cards");
        var made = await Make(StudyKind.Cards, run.Note, run.Seed, new Told(run.Answers));
        Assert.Equal(run.Made, Text(made.Items.SelectMany(x => x)));
        Assert.All(made.Items, x => Assert.Single(x)); // one by one, as they are written
    }

    [Fact]
    public async Task Questions_are_those_of_the_chosen_version_and_come_in_groups()
    {
        var run = Run.Read("quiz");
        var made = await Make(StudyKind.Quiz, run.Note, run.Seed, new Told(run.Answers));
        // The model's own doubts, which took some options and questions out, are not in what it wrote.
        static string[] Heads(string text) => [.. text.Split("\n\n").Select(x => string.Join("\n", x.Split('\n').Where(line => !line.StartsWith("   -"))))];
        var all = Heads(Text(made.Items.SelectMany(x => x)));
        Assert.Equal(Heads(run.Made).Order(), Heads(run.Made).Intersect(all).Order());
        Assert.True(made.Items.Count > 2);
        Assert.All(made.Items, group => Assert.InRange(group.Count(x => x.Kind is "ONE" or "TRUE" or "FALSE"), 0, StudyMaker.ExamSize));
    }

    [Fact]
    public async Task A_map_is_that_of_the_chosen_version()
    {
        var run = Run.Read("map");
        var made = await Make(StudyKind.Map, run.Note, run.Seed, new Told(run.Answers));
        Assert.Equal(run.Made, Text("", made.Branches));
    }

    [Fact]
    public async Task What_the_model_would_answer_otherwise_itself_is_left_out()
    {
        var run = Run.Read("quiz");
        var sure = (await Make(StudyKind.Quiz, run.Note, run.Seed, new Told(run.Answers))).Items.SelectMany(x => x).ToList();
        var doubted = sure.First(x => x.Kind == "ONE");
        var made = (await Make(StudyKind.Quiz, run.Note, run.Seed, new Told(run.Answers, question =>
        {
            var options = question.Trim('\n').Split('\n').Skip(1).Select(x => x[3..]).ToList();
            var item = sure.First(x => question.Contains($". {x.Question}\n"));
            return [.. options.Select(x => x == item.Right[0] == (item != doubted) ? 1f : 0)];
        }))).Items.SelectMany(x => x).ToList();
        Assert.DoesNotContain(made, x => x.Question == doubted.Question);
        Assert.Equal(sure.Count - 1, made.Count);
    }

    [Fact]
    public void An_idea_under_another_topics_name_joins_that_topic()
    {
        var tidy = new MapTidy();
        tidy.Expect(["Roots", "Leaves"]);
        Assert.Equal(["Roots"], tidy.Finish(new("Roots", [new("Hold the plant", []), new("Leaves", ["Make sugar"])])).Select(x => x.Name));
        var leaves = Assert.Single(tidy.Finish(new("Leaves", [new("Are green", [])])));
        Assert.Equal(["Make sugar", "Are green"], leaves.Ideas.Select(x => x.Text));
    }

    [Theory]
    [InlineData("", false)]
    [InlineData("# Biology", false)]
    [InlineData("Buy milk", false)]
    [InlineData("# Cells\n\nA cell is the smallest unit of life. Plants have a cell wall. Animals do not. Mitochondria make energy. The nucleus holds DNA. Ribosomes build proteins.", true)]
    public void A_note_has_to_say_something(string note, bool enough) => Assert.Equal(enough, StudyRun.HasEnough(note));

    // In the editors

    [Fact]
    public void A_question_with_options_does_not_give_its_answer_away()
    {
        var item = new StudyItem("Where does a river end?", "Its mouth", "A river ends at its mouth.", "") { Kind = "ONE", Right = ["Its mouth"], Wrong = ["Its source", "Its valley", "Its bank"] };
        var made = Enumerable.Range(0, 60).Select(_ => QuizPreviewWindow.ToQuestion(item)).ToList();
        Assert.All(made, x => { Assert.Equal(QuizQuestionType.SingleChoice, x.Type); Assert.Equal(4, x.Options.Count); Assert.Equal("Its mouth", x.Options.Single(o => o.IsCorrect).Text); Assert.Equal(item.Fact, x.Explanation); });
        Assert.Equal(4, made.Select(x => x.Options.FindIndex(o => o.IsCorrect)).Distinct().Count());
    }

    [Theory]
    [InlineData("TRUE", 0)]
    [InlineData("FALSE", 1)]
    public void A_statement_keeps_true_before_false(string kind, int right)
    {
        var made = QuizPreviewWindow.ToQuestion(new("Rivers flow uphill.", kind, "Rivers flow downhill.", "") { Kind = kind, Right = [kind], Wrong = [] });
        Assert.Equal(QuizQuestionType.TrueFalse, made.Type);
        Assert.Equal(right, made.Options.FindIndex(x => x.IsCorrect));
    }

    [Fact]
    public void A_typed_answer_does_not_fail_over_a_dot()
    {
        var made = QuizPreviewWindow.ToQuestion(new("What is H2O?", "Water", "H2O is water.", "") { Kind = "TYPE", Right = ["Water"], Wrong = [] });
        Assert.Equal((QuizQuestionType.PlainText, "Water", true, false), (made.Type, made.PlainTextAnswer, made.PlainTextIgnorePunctuation, made.PlainTextMatchCase));
    }

    /// <summary>The same with the real model on this computer, which takes about a minute.</summary>
    [EnvironmentFact("SCRIBLUCENT_TEST_AI_MODEL")]
    public async Task The_real_model_makes_the_same_again()
    {
        using var worker = new StudyWorker();
        await worker.BeginAsync(AiModel.Faster, AiComputer.CardFor("")?.Name);
        try
        {
            var (cards, map) = (Run.Read("cards"), Run.Read("map"));
            Assert.Equal(cards.Made, Text((await Make(StudyKind.Cards, cards.Note, cards.Seed, worker)).Items.SelectMany(x => x)));
            Assert.Equal(map.Made, Text("", (await Make(StudyKind.Map, map.Note, map.Seed, worker)).Branches));
        }
        finally { worker.End(); }
    }
}
