using Scriblucent.Services.AI;
using Xunit;

namespace Scriblucent.Tests;

public class NoteRecordTests
{
    private const string Heart = """
        # The heart

        ## Work

        The right side sends the blood to the lungs. The left side sends it to the whole body.

        - At rest the heart beats 60 to 80 times a minute.
        - Smoking does not help the arteries.

        | Animal | Beats a minute |
        | --- | --- |
        | Mouse | 600 |

        The work of one beat is $W = pV$ when $x > 5$.

        Širdies vožtuvai neleidžia kraujui tekėti atgal.
        """;

    private static List<string> After(string was, string now) => [.. NoteRecord.Changed(NoteRecord.Take(Heart), StudyNote.Read(Heart.Replace(was, now))).Select(change => change.Unit.Text)];

    [Theory]
    [InlineData("nothing", "nothing")]
    [InlineData("right side", "**right** side")] // formatting
    [InlineData("the lungs. The", "the lungs; the")] // sentences joined
    [InlineData("a minute.", "a minute")]
    [InlineData("Smoking", "Smokin")] // a letter
    [InlineData("arteries", "arteires")] // two letters in each other's place
    [InlineData("vožtuvai neleidžia", "voztuvai neleidzia")] // without their marks
    [InlineData("lungs", "[lungs](https://example.com/a)")]
    [InlineData("$W = pV$", "$W=pV$")]
    [InlineData("## Work", "## What it does")] // a heading says nothing yet
    [InlineData("- Smoking does not help the arteries.\n", "")] // taken out: nothing new to learn
    public void What_says_the_same_is_no_change(string was, string now)
        => Assert.Empty(After(was.Replace("\n", Heart.Contains("\r\n") ? "\r\n" : "\n"), now));

    [Fact]
    public void Moved_text_is_no_change()
    {
        var lines = Heart.ReplaceLineEndings("\n").Split("\n\n");
        Assert.Empty(NoteRecord.Changed(NoteRecord.Take(Heart), StudyNote.Read(string.Join("\n\n", lines.Take(1).Concat(lines.Skip(1).Reverse())))));
    }

    [Theory]
    [InlineData("60 to 80", "60 to 100", "- At rest")] // a number
    [InlineData("does not help", "does help", "- Smoking")] // a word gone
    [InlineData("right side", "left side", "The left side sends the blood to the lungs")]
    [InlineData("| 600 |", "| 650 |", "| Mouse")]
    [InlineData("$x > 5$", "$x < 5$", "The work")]
    [InlineData("$W = pV$", "$W = p+V$", "The work")]
    [InlineData("neleidžia", "leidžia", "Širdies")]
    public void What_says_something_else_is_a_change(string was, string now, string starts)
        => Assert.StartsWith(starts, Assert.Single(After(was, now)));

    [Fact]
    public void What_is_written_anew_is_a_change()
    {
        var added = Assert.Single(NoteRecord.Changed(NoteRecord.Take(Heart), StudyNote.Read(Heart + "\n\n## Sounds\n\nLeaking valves are heard as a murmur.")));
        Assert.Equal(("Leaking valves are heard as a murmur.", "Sounds"), (added.Unit.Text, added.Unit.Head));
    }

    [Theory]
    [InlineData("")]
    [InlineData("not a record")]
    [InlineData("AAAA")]
    public void Without_a_record_nothing_is_claimed(string record) => Assert.Empty(NoteRecord.Changed(record, StudyNote.Read(Heart)));

    /// <summary>"XX a. Vandenys" is one sentence until the note also says "vandenys".</summary>
    [Fact]
    public void Words_elsewhere_that_part_a_line_anew_do_not_change_it()
    {
        const string note = "Pradžia buvo XX a. Vandenys pakilo aukštai.";
        var change = Assert.Single(NoteRecord.Changed(NoteRecord.Take(note), StudyNote.Read(note + "\n\nČia vandenys labai gilūs.")));
        Assert.Equal("Čia vandenys labai gilūs.", change.Unit.Text);
    }

    [Fact]
    public void An_empty_note_that_is_written_later_is_all_new() => Assert.NotEmpty(NoteRecord.Changed(NoteRecord.Take(""), StudyNote.Read(Heart)));

    [Fact]
    public void A_changed_point_keeps_the_line_it_stands_under()
    {
        var note = StudyNote.Read("Light reactions\n• Happen in the membranes\n\nCalvin cycle\n• Needs no light\n• Happens in the stroma, six turns for one glucose");
        Assert.Equal("Calvin cycle\n• Happens in the stroma, six turns for one glucose", Assert.Single(note.Only(["• Happens in the stroma, six turns for one glucose"])).Body);
    }

    [Fact]
    public void A_changed_sentence_tells_what_stood_in_it()
    {
        var change = Assert.Single(NoteRecord.Changed(NoteRecord.Take(Heart), StudyNote.Read(Heart.Replace("60 to 80 times", "50 to 100 times"))));
        Assert.Equal(["60 > 50", "80 > 100"], change.Swaps.Select(swap => $"{string.Join(' ', swap.Was)} > {swap.Now}"));
    }
}
