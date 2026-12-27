using Scriblucent.Services;
using WeCantSpell.Hunspell;

namespace Scriblucent.Tests;

public sealed class NoteLanguagesTests
{
    private const string English = "The heart pumps blood through the whole body. It has four chambers and beats about seventy times every minute.";
    private const string Lithuanian = "Širdis varinėja kraują po visą kūną. Ji turi keturias kameras ir per minutę suplaka apie septyniasdešimt kartų.";
    private static readonly string[] Pairs = ["apple - obuolys", "water - vanduo", "house - namas", "book - knyga", "bread - duona", "window - langas"];
    private static readonly Dictionary<string, WordList> Dictionaries = new()
    {
        ["en_US"] = WordList.CreateFromWords(SpellCheckService.Words(English + " apple water house book bread window").Distinct()),
        ["lt_LT"] = WordList.CreateFromWords(SpellCheckService.Words(Lithuanian + " obuolys vanduo namas knyga duona langas").Distinct()),
        ["es_ES"] = WordList.CreateFromWords(["corazón", "sangre", "apple"])
    };

    private static async Task<(string Keys, string? Missing, string Asked)> Find(string text, params string[] here)
    {
        var asked = new HashSet<string>();
        var found = await NoteLanguages.FindAsync(text, here, key => { asked.Add(key); return Task.FromResult<WordList?>(Dictionaries[key]); });
        return (string.Join(" ", found.Keys), found.Missing, string.Join(" ", asked));
    }

    [Fact]
    public async Task A_note_in_one_language_needs_only_its_dictionary()
    {
        Assert.Equal(("en_US", null, "en_US"), await Find(English, "es_ES", "en_US", "lt_LT"));
        Assert.Equal(("lt_LT", null, "lt_LT"), await Find(Lithuanian, "es_ES", "en_US", "lt_LT"));
    }

    [Fact]
    public async Task A_note_in_two_languages_gets_both()
    {
        Assert.Equal("en_US lt_LT", (await Find(English + "\n" + English + "\n" + Lithuanian, "es_ES", "en_US", "lt_LT")).Keys);
        Assert.Equal(["en_US", "lt_LT"], (await Find(string.Join("\n", Pairs), "es_ES", "en_US", "lt_LT")).Keys.Split(' ').Order());
    }

    [Fact]
    public async Task While_a_note_is_written_the_other_dictionaries_are_not_asked_again()
    {
        var asked = new HashSet<string>();
        Task<NoteLanguages.Found> Again(string text, NoteLanguages.Found? before)
        {
            asked.Clear();
            return NoteLanguages.FindAsync(text, ["es_ES", "en_US", "lt_LT"], key => { asked.Add(key); return Task.FromResult<WordList?>(Dictionaries[key]); }, before);
        }
        var messy = English + " hart bluud qwer zxcv";
        var found = await Again(messy, null);
        Assert.Equal(3, asked.Count);
        Assert.Same(found, await Again(messy + " asdf ghjk", found));
        Assert.Equal(["en_US"], asked);

        // Another language comes in, and goes again.
        found = await Again(messy + "\n" + Lithuanian, found);
        Assert.Equal(["en_US", "lt_LT"], found.Keys);
        Assert.Equal(["en_US"], (await Again(English, found)).Keys);
    }

    [Theory]
    [InlineData(English)]
    [InlineData(Lithuanian)]
    public async Task Written_word_by_word_a_note_gets_the_language_it_has_when_opened(string text)
    {
        NoteLanguages.Found? found = null;
        var words = text.Split(' ');
        for (var count = 1; count <= words.Length; count++)
        {
            var written = string.Join(' ', words[..count]);
            Task<NoteLanguages.Found> Look(NoteLanguages.Found? before) => NoteLanguages.FindAsync(written, ["en_US", "lt_LT"], key => Task.FromResult<WordList?>(Dictionaries[key]), before);
            found = await Look(found);
            if (count >= 5) Assert.Equal((await Look(null)).Keys, found.Keys);
        }
    }

    [Fact]
    public async Task A_language_without_its_dictionary_is_told_and_nothing_is_called_wrong()
    {
        Assert.Equal(("", "lt"), await Find(Lithuanian, "en_US") is var one ? (one.Keys, one.Missing) : default);
        Assert.Equal(("en_US", "lt"), await Find(English + "\n" + Lithuanian, "en_US") is var second ? (second.Keys, second.Missing) : default);
        Assert.Equal(("", "sv"), await Find("Hjärtat pumpar blodet genom hela kroppen och slår ungefär sjuttio gånger varje minut.", "en_US") is var none ? (none.Keys, none.Missing) : default);
        Assert.Equal(("", null, ""), await Find("", "en_US"));
    }

    [Theory]
    [InlineData("lt", "lt_LT")]
    [InlineData("pt-BR", "pt_PT")]
    [InlineData("de_DE", "de_DE")]
    [InlineData("sv", null)]
    [InlineData(null, null)]
    public void A_language_has_its_dictionary(string? language, string? key) => Assert.Equal(key, SpellCheckDictionaryService.KeyFor(language));
}
