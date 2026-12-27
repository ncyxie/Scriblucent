using System.Text.Json.Nodes;
using Scriblucent.Services.AI;
using Scriblucent.Services.WebEditor;
using Xunit;

namespace Scriblucent.Tests;

public class NotePlacesTests
{
    private const string Heart = """
        # The heart

        ## Build

        The heart is a hollow muscle, about as large as a fist. It has **four chambers**: two atria above and two ventricles below.

        The valves stop the blood from flowing back when a chamber empties.

        ## Work

        1. The right side sends the blood to the lungs.
        2. At rest the heart beats 60 to 100 times a minute.

        The work of one beat is $W = pV$.

        ## Supply

        The heart feeds itself through the coronary arteries.

        ### Prevention

        Moving every day and not smoking keep the arteries open.

        ## Sounds

        Leaking valves no longer stop the blood from flowing back: that is heard as a murmur.
        """;

    private static readonly NotePlaces Places = new(Heart);

    private static void AssertAt(string expected, PlacesFound found)
    {
        Assert.NotEmpty(found.Places);
        Assert.StartsWith(expected, found.Places[0].Start); // letters and digits alone
    }

    [Fact]
    public void A_card_is_found_where_the_note_says_it()
    {
        var found = Places.Find("How many times a minute does the heart beat at rest?", "60 to 100");
        Assert.True(found.IsSure);
        AssertAt("atrest", found);
    }

    [Fact]
    public void A_word_that_only_begins_the_same_is_another_word()
    {
        var note = new NotePlaces("""
            # Gitanas Nausėda

            Konkurencijos tarnybos Finansų rinkos skyriaus viršininkas.

            Įsijungė į Valdo Adamkaus rinkiminę kampaniją.

            2019 m. laimėjo Lietuvos prezidento rinkimų II turą.

            Dirbo banko valdybos pirmininko patarėju.
            """);
        AssertAt("2019mlaimėjo", note.Find("Rinkimų rezultatas"));
        AssertAt("2019mlaimėjo", note.Find("Rinkimai"));
        AssertAt("konkurencijos", note.Find("Rinka"));
    }

    [Fact]
    public void Every_place_that_fits_is_given()
        => Assert.Equal(2, Places.Find("What stops the blood from flowing back?", "The valves").Places.Count);

    [Theory]
    [InlineData("When did the French Revolution begin?", "1789")]
    [InlineData("Kas parašė „Metus“?", "Kristijonas Donelaitis")]
    [InlineData("", "")]
    public void What_the_note_does_not_say_is_not_found(string question, string answer)
        => Assert.Empty(Places.Find(question, answer).Places);

    [Theory]
    [InlineData("The murmur is heard.")] [InlineData("## The murmur is heard")] [InlineData("- The murmur is heard")]
    [InlineData("```\nThe murmur is heard\n```")] [InlineData("| The murmur is heard |\n|---|")] [InlineData("| Sound |\n|---|\n| The murmur is heard |")]
    public void Whatever_the_words_stand_in_they_are_found(string block)
    {
        var found = new NotePlaces($"# The heart\n\nIt is a muscle.\n\n{block}\n\nThe valves close.").FindBranch("Murmur", "The heart", false);
        Assert.True(found.IsSure);
        var place = Assert.Single(found.Places);
        Assert.Equal("themurmurisheard", place.Start);
        Assert.StartsWith("itisamuscle", place.Before);
    }

    [Fact]
    public void A_heading_inside_a_quote_is_found()
    {
        const string Said = "Gitanas Nausėda (g. 1964 m. gegužės 19 d. Klaipėdoje) – Lietuvos politikas, finansininkas, dėstytojas.";
        static JsonObject Block(string type, JsonObject inner) => new() { ["type"] = type, ["content"] = new JsonArray(inner) };
        static JsonObject Text(string text) => new() { ["type"] = "text", ["text"] = text };
        var heading = Block("heading", Text(Said)); heading["attrs"] = new JsonObject { ["level"] = 2 };
        var note = ScribDocMarkdown.Write(ScribDoc.Doc([Block("blockquote", heading), Block("paragraph", Text("Dirbo banke patarėju."))]), "Gitanas Nausėda");
        var found = new NotePlaces(note).FindBranch("Finansininkas", "Gitanas Nausėda", false);
        Assert.True(found.IsSure);
        Assert.Contains("finansininkas", Assert.Single(found.Places).Start);
    }

    [Fact]
    public void An_empty_note_has_nothing()
    {
        Assert.Empty(new NotePlaces("").Find("What is it?", "Something").Places);
        Assert.Empty(new NotePlaces("").FindBranch("Build", "", true).Places);
    }

    [Fact]
    public void A_big_branch_is_its_whole_part_with_what_is_under_it()
    {
        var place = Assert.Single(Places.FindBranch("Supply", "The heart", hasBranches: true).Places);
        Assert.True(place.IsSection);
        Assert.Contains("open", place.End);
        Assert.DoesNotContain("murmur", place.End);
    }

    [Fact]
    public void A_small_branch_is_its_sentence()
    {
        var found = Places.FindBranch("60 to 100 beats", "Work", hasBranches: false);
        AssertAt("atrest", found);
        Assert.False(found.Places[0].IsSection);
    }

    [Fact]
    public void Lithuanian_endings_do_not_matter()
    {
        var note = new NotePlaces("# Širdis\n\nŠirdies vožtuvai neleidžia kraujui tekėti atgal.\n\nRamybėje širdis susitraukia 60 kartų per minutę.");
        var found = note.Find("Kas neleidžia kraujui grįžti atgal?", "Vožtuvai");
        Assert.NotEmpty(found.Places);
        Assert.Contains("ožtuvai", found.Places[0].Start);
    }
}
