using Scriblucent.Services.AI;
using Xunit;

namespace Scriblucent.Tests;

public class SentencesTests
{
    /// <summary>"|" stands where the line is to be cut.</summary>
    [Theory]
    // Short forms, in any language, without a list of them.
    [InlineData("Gitanas Nausėda gimė 1964 m. gegužės 19 d. Klaipėdoje.|Jis yra prezidentas, jis dirbo banke 15 d. ir dar 3 d. po to.")]
    [InlineData("Rinkimus laimėjo G. Nausėda.|Antra liko I. Šimonytė.")]
    [InlineData("She met Dr. Smith and J. A. Brown at Mt. Mazama.|They were late.")]
    [InlineData("1410 m. Vytauto kariuomenė nugalėjo.|Mūšis truko dieną.")]
    [InlineData("Er wurde am 10. November 1759 in Marbach geboren und lebte dort.|Seine Mutter war die Tochter eines Wirtes.")]
    [InlineData("Das Fest zum 200. Geburtstag fand in Weimar statt.|Viele kamen.")]
    [InlineData("Taip sako Art. 5 ir No. 2.|Daugiau nieko.")]
    [InlineData("Europos Sąjunga (angl. European Union) yra sąjunga.|Ji didelė.")]
    // A unit or a plain number ends a sentence as any word does.
    [InlineData("Jo gylis 62 m. |Aukščiausia vieta yra Aukštojo kalnas.")]
    [InlineData("They race downhill at up to 420 km/h. |Lahars are mudflows.")]
    [InlineData("Dirvos pH yra nuo 6 iki 7. |Per rūgšti dirva kalkinama.")]
    [InlineData("Bankas įsteigtas 1998 m. |Jo tikslas – maža infliacija.")]
    [InlineData("It grew in 1997. |Most people left.")]
    // What closes a sentence stays with it.
    [InlineData("He said \"no.\" |She said nothing.")]
    [InlineData("Jis laimėjo.[3] |Vėliau pralaimėjo (ne visur). |Tada baigė.")]
    [InlineData("1. The right side sends the blood to the lungs.")]
    [InlineData("水是液体。|冰是固体。")]
    public void A_line_is_cut_where_its_sentences_end(string line)
    {
        var expected = line.Split('|').Select(piece => piece.Trim()).ToList();
        var text = string.Join(line.Contains('。') ? "" : " ", expected);
        Assert.Equal(expected, new Sentences(text).Of(text).Select(piece => piece.Trim()).Where(piece => piece != ""));
    }

    [Fact]
    public void The_note_itself_shows_what_begins_a_sentence()
    {
        const string Line = "Pradžia buvo XX a. Vandenys pakilo.";
        Assert.Single(new Sentences(Line).Of(Line));
        Assert.Equal(2, new Sentences(Line + " Čia vandenys gilūs.").Of(Line).Count());
    }

    [Fact]
    public void A_line_without_full_stops_is_still_cut()
    {
        var line = string.Join(", ", Enumerable.Range(0, 30).Select(i => $"žodis{i} ir dar vienas"));
        var pieces = new Sentences(line).Of(line).ToList();
        Assert.True(pieces.Count > 2);
        Assert.All(pieces, piece => Assert.True(StudyNote.Size(piece) <= Sentences.Long));
    }
}
