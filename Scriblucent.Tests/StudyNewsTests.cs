using System.Text.Json;
using Scriblucent.Library;
using Scriblucent.Models;
using Scriblucent.Services;
using Scriblucent.Services.AI;
using Scriblucent.Views;
using Xunit;

namespace Scriblucent.Tests;

public class StudyNewsTests
{
    private const string Before = "# The heart\n\nThe heart has four chambers and four valves.\n\nAt rest the heart beats 60 to 80 times a minute.\n\nSmoking harms the arteries of the heart.";
    private static readonly SetPiece Chambers = new(Guid.NewGuid(), new("How many chambers does the heart have?", "Four", "", "")),
        Rest = new(Guid.NewGuid(), new("How many times a minute does the heart beat at rest?", "60 to 80", "", "")),
        Smoking = new(Guid.NewGuid(), new("What harms the arteries of the heart?", "Smoking", "", ""));

    private static StudyNews News(string now) => new([Chambers, Rest, Smoking], NoteRecord.Changed(NoteRecord.Take(Before), StudyNote.Read(now)));
    private static StudyItem Item(string question, string answer, string source) => new(question, answer, source, source);

    [Fact]
    public void A_changed_number_changes_its_card_and_no_other()
    {
        var update = Assert.Single(News(Before.Replace("60 to 80", "60 to 100")).Outdated());
        Assert.Equal((Rest, "60 to 100"), (update.Old, update.Item.Answer));
    }

    [Fact]
    public void What_the_set_says_already_is_left_out()
    {
        var news = News(Before.Replace("60 to 80", "60 to 100"));
        news.Outdated();
        Assert.Null(news.Sort(Item("How often does the heart beat at rest in a minute?", "60 to 100 times", "At rest the heart beats 60 to 100 times a minute.")));
        Assert.Null(news.Sort(Item("What harms the heart's arteries?", "Smoking", "Smoking harms the arteries of the heart.")));
    }

    [Fact]
    public void A_new_sentence_gives_a_new_card_once()
    {
        const string sentence = "Leaking valves are heard as a murmur.";
        var news = News(Before + "\n\n" + sentence);
        Assert.Empty(news.Outdated());
        Assert.Null(Assert.IsType<StudyUpdate>(news.Sort(Item("What are leaking valves heard as?", "A murmur", sentence))).Old);
        Assert.Null(news.Sort(Item("As what are leaking valves heard?", "As a murmur", sentence)));
    }

    [Fact]
    public void What_stood_in_a_changed_sentence_before_is_not_new()
    {
        const string sentence = "The heart has four chambers and four valves, and weighs 300 grams.";
        var news = News(Before.Replace("The heart has four chambers and four valves.", sentence));
        Assert.Null(news.Sort(Item("How many valves does the heart have?", "Four", sentence)));
        Assert.NotNull(news.Sort(Item("How much does the heart weigh?", "300 grams", sentence)));
    }

    [Fact]
    public void Another_answer_to_the_same_question_is_put_against_the_old_one()
    {
        const string sentence = "Stress and little sleep harm the arteries of the heart.";
        var news = News(Before.Replace("Smoking harms the arteries of the heart.", sentence));
        var update = news.Outdated().FirstOrDefault() ?? news.Sort(Item("What harms the arteries of the heart?", "Stress and little sleep", sentence));
        Assert.Equal(Smoking, update?.Old);
    }

    private static StudyNews About(string was, string now, params StudyItem[] set)
        => new([.. set.Select(item => new SetPiece(Guid.NewGuid(), item))], NoteRecord.Changed(NoteRecord.Take(was), StudyNote.Read(now)));

    [Fact]
    public void A_false_statement_the_note_says_now_is_true()
    {
        var statement = new StudyItem("At rest the heart beats 60 to 100 times a minute.", "FALSE", "At rest the heart beats 60 to 80 times a minute.", "") { Kind = "FALSE", Right = ["FALSE"] };
        var update = Assert.Single(About(Before, Before.Replace("60 to 80", "60 to 100"), statement).Outdated());
        Assert.Equal(("TRUE", statement.Question, "At rest the heart beats 60 to 100 times a minute."), (update.Item.Kind, update.Item.Question, update.Item.Fact));
    }

    [Fact]
    public void A_wrong_option_that_is_right_now_changes_places_with_the_old_answer()
    {
        var question = new StudyItem("How many times a minute does the heart beat at rest?", "60 to 80", "", "") { Kind = "ONE", Right = ["60 to 80"], Wrong = ["20 to 40", "60 to 100"] };
        var update = Assert.Single(About(Before, Before.Replace("60 to 80", "60 to 100"), question).Outdated());
        Assert.Equal(["60 to 100"], update.Item.Right);
        Assert.Equal(["20 to 40", "60 to 80"], update.Item.Wrong);
    }

    [Fact]
    public void A_new_sentence_nothing_was_made_of_is_asked_for_again()
    {
        const string murmur = "Leaking valves are heard as a murmur.", stent = "A stent keeps a narrow artery open.";
        var news = News($"{Before}\n\n{murmur}\n\n{stent}");
        news.Sort(Item("What are leaking valves heard as?", "A murmur", murmur));
        Assert.Equal(stent, Assert.Single(news.Missed()).Unit.Text);
    }

    [Fact]
    public void New_ideas_go_under_the_branch_that_is_there()
    {
        SetPiece work = new(Guid.NewGuid(), new("", "Work", "", "")), rest = new(Guid.NewGuid(), new("", "60 to 80 beats at rest", "", ""), "Work");
        var news = new StudyNews([work, rest], NoteRecord.Changed(NoteRecord.Take(Before), StudyNote.Read(Before + "\n\nA stent keeps a narrow artery open.\n\nThe pulse is felt at the wrist.")));
        var here = Assert.Single(news.Sort(new MapBranch("Work", [new("60 to 80 beats at rest", []), new("Pulse felt at the wrist", [])])));
        Assert.Equal((work.Id, "Pulse felt at the wrist"), (here.Under, Assert.Single(here.Ideas).Text));
        Assert.Null(Assert.Single(news.Sort(new MapBranch("Treatment", [new("Stent keeps narrow artery open", [])]))).Under);
    }

    [Fact]
    public void A_new_main_branch_is_one_thing_to_look_at()
    {
        var found = new List<StudyFinding>();
        foreach (var (under, main, idea) in new[] { (default(Guid?), "Treatment", "Stent"), (Guid.NewGuid(), "Work", "Pulse"), (null, "Treatment", "Bypass") }) StudyFinding.Join(found, new(null, new(under, main, [new(idea, [])])));
        Assert.Equal(["Stent, Bypass", "Pulse"], found.Select(x => string.Join(", ", x.Branch!.Ideas.Select(idea => idea.Text))));
    }

    [Fact]
    public async Task A_note_that_says_the_same_is_not_read_by_AI()
    {
        await new StudySet(NoteRecord.Take(Before), [Chambers]).LookAsync(StudyKind.Cards, StudyNote.Read(Before.Replace("four valves", "**four** valves")), new Unasked(), 1, _ => Assert.Fail("found"), _ => { }, default);
    }

    private sealed class Unasked : IStudyModel
    {
        public Task<Scriblucent.Services.AI.StudyAnswer> AskAsync(StudyAsk ask, Func<string, Task<bool>> line, CancellationToken cancel) => throw new InvalidOperationException("asked");
    }

    private static QuizQuestion Question(QuizQuestionType type, params (string Text, bool Right)[] options) => new() { Type = type, Question = "How many?", LastAttemptCorrect = true, Options = [.. options.Select(o => new QuizOption { Text = o.Text, IsCorrect = o.Right })] };

    [Fact]
    public void An_updated_question_keeps_its_place_and_order_and_is_asked_anew()
    {
        var question = Question(QuizQuestionType.SingleChoice, ("Two", false), ("Four", true), ("Six", false));
        var item = QuizPreviewWindow.ToItem(question);
        Assert.Equal(("ONE", "Four", "Two, Six"), (item.Kind, item.Answer, string.Join(", ", item.Wrong)));
        var now = QuizPreviewWindow.Updated(question, new(new(question.Id, item), item with { Answer = "Six", Right = ["Six"], Wrong = ["Two", "Four"] }));
        Assert.Equal(question.Id, now.Id);
        Assert.Equal(["Two", "*Six", "Four"], now.Options.Select(o => (o.IsCorrect ? "*" : "") + o.Text));
        Assert.Null(now.LastAttemptCorrect);
        Assert.Equal("Four", question.Options[1].Text);
    }

    [Fact]
    public void A_question_is_read_the_way_AI_writes_it()
    {
        Assert.Equal("TRUE", QuizPreviewWindow.ToItem(Question(QuizQuestionType.TrueFalse, ("True", true), ("False", false))).Kind);
        Assert.Equal("FALSE", QuizPreviewWindow.ToItem(Question(QuizQuestionType.TrueFalse, ("True", false), ("False", true))).Kind);
        Assert.Equal(["A", "C"], QuizPreviewWindow.ToItem(Question(QuizQuestionType.MultipleChoice, ("A", true), ("B", false), ("C", true))).Right);
        Assert.Equal("Aorta", QuizPreviewWindow.ToItem(new() { Type = QuizQuestionType.PlainText, PlainTextAnswer = "Aorta" }).Answer);
    }

    [Fact]
    public void What_a_set_remembers_of_its_note_is_saved_but_not_given_away()
    {
        var set = new FlashcardSetDocument { Title = "Heart", NoteSeen = new(Guid.NewGuid(), new DateTime(2026, 12, 27), NoteRecord.Take(Before)) };
        Assert.Equal(set.NoteSeen, JsonSerializer.Deserialize<FlashcardSetDocument>(JsonSerializer.Serialize(set))!.NoteSeen);
        Assert.DoesNotContain("chambers", JsonSerializer.Serialize(DocumentExportSnapshot.Capture(set).Document));
        Assert.NotNull(set.NoteSeen);
    }

    [Fact]
    public void A_copy_remembers_the_note_too_and_that_alone_is_no_edit()
    {
        var kind = new FlashcardKind();
        FlashcardSetDocument set = new() { Title = "Heart" }, open = new() { Title = "Heart", NoteSeen = new(Guid.NewGuid(), default, "") };
        Assert.Equal(kind.State(set), kind.State(open));
        kind.Put(set, open);
        Assert.Equal(open.NoteSeen, set.NoteSeen);
        Assert.Equal(open.NoteSeen, kind.Copy(set).NoteSeen);
    }

    [Fact]
    public void An_offered_branch_is_no_part_of_the_map()
    {
        var map = new MindMapNode { Text = "Heart", Children = [new() { Text = "Work", Children = [new() { Text = "Pulse", IsOffered = true }] }, new() { Text = "Stent", IsOffered = true }] };
        Assert.Equal(["Heart", "Work"], MindMapSelectionOperations.Nodes(map).Select(node => node.Text));
        Assert.Empty(MindMapSelectionOperations.CloneForest([map], keepExternalLinks: true)[0].Children[0].Children);
    }
}
