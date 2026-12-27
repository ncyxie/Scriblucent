using Scriblucent.Services;
using WeCantSpell.Hunspell;

namespace Scriblucent.Tests;

/// <summary>Tests against a real Hunspell dictionary (TestData\en_US, the same LibreOffice source
/// SpellCheckDictionaryService downloads at runtime) so tokenization/checking is verified against
/// genuine dictionary behavior, not a hand-rolled fake. Loaded once and shared across tests via
/// IClassFixture - WordList construction from the ~550KB word list isn't free.</summary>
public class SpellCheckServiceTests : IClassFixture<SpellCheckServiceTests.EnglishDictionaryFixture>
{
    public sealed class EnglishDictionaryFixture
    {
        public WordList English { get; } = WordList.CreateFromFiles(
            Path.Combine(AppContext.BaseDirectory, "TestData", "en_US", "en_US.dic"),
            Path.Combine(AppContext.BaseDirectory, "TestData", "en_US", "en_US.aff"));
    }

    private readonly WordList _english;

    public SpellCheckServiceTests(EnglishDictionaryFixture fixture)
    {
        _english = fixture.English;
    }

    [Fact]
    public void FindMisspelledWordSpans_ObviousMisspelling_IsFlagged()
    {
        var spans = SpellCheckService.FindMisspelledWordSpans("This is a mispelled wrod.", [_english]);

        Assert.Equal(2, spans.Count);
        Assert.Equal("mispelled", "This is a mispelled wrod.".Substring(spans[0].Start, spans[0].Length));
        Assert.Equal("wrod", "This is a mispelled wrod.".Substring(spans[1].Start, spans[1].Length));
    }

    [Fact]
    public void FindMisspelledWordSpans_CorrectlySpelledSentence_ReturnsEmpty()
    {
        var spans = SpellCheckService.FindMisspelledWordSpans("The quick brown fox jumps over the lazy dog.", [_english]);

        Assert.Empty(spans);
    }

    [Fact]
    public void FindMisspelledWordSpans_WordInCustomList_IsNotFlagged()
    {
        var customWords = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Scriblucent" };

        var spans = SpellCheckService.FindMisspelledWordSpans("Welcome to Scriblucent.", [_english], customWords);

        Assert.Empty(spans);
    }

    [Fact]
    public void FindMisspelledWordSpans_UrlAndEmail_AreExcludedEvenThoughFragmentsAreNotDictionaryWords()
    {
        var spans = SpellCheckService.FindMisspelledWordSpans(
            "See https://example.com/xyzzy or email plugh@example.com for help.",
            [_english]);

        Assert.Empty(spans);
    }

    [Fact]
    public void FindMisspelledWordSpans_NoActiveDictionary_ReturnsEmpty()
    {
        var spans = SpellCheckService.FindMisspelledWordSpans("mispelled", []);

        Assert.Empty(spans);
    }

    [Theory]
    [InlineData("ąžuolas", true)]
    [InlineData("don't", true)]
    [InlineData("well-known", true)]
    [InlineData("two words", false)]
    [InlineData("word!", false)]
    [InlineData("123", false)]
    [InlineData("", false)]
    public void Custom_dictionary_accepts_one_complete_word(string word, bool accepted)
        => Assert.Equal(accepted, SpellCheckService.IsDictionaryWord(word));

    [Fact]
    public void Reversal_actions_resolve_the_word_at_a_text_position()
    {
        const string text = "ąžuolas and well-known";
        var first = SpellCheckService.WordAtOffset(text, 3)!.Value;
        Assert.Equal("ąžuolas", text.Substring(first.Start, first.Length));
        var last = SpellCheckService.WordAtOffset(text, text.Length)!.Value;
        Assert.Equal("well-known", text.Substring(last.Start, last.Length));
        Assert.Null(SpellCheckService.WordAtOffset(text, -1));
        Assert.Null(SpellCheckService.WordAtOffset(text, text.Length + 1));
        Assert.Null(SpellCheckService.WordAtOffset("  word", 0));
    }

    [Fact]
    public void FindMisspelledWordSpans_WordNotInActiveDictionary_IsFlagged()
    {
        // A synthetic single-word dictionary, not the real English one - isolates the "checked
        // against exactly one active dictionary" behavior from real dictionary content.
        var dictionary = WordList.CreateFromWords(["foo"]);

        var spans = SpellCheckService.FindMisspelledWordSpans("foo bar", [dictionary]);

        Assert.Single(spans);
        Assert.Equal("bar", "foo bar".Substring(spans[0].Start, spans[0].Length));
    }

    [Fact]
    public void GetSuggestions_MisspelledWord_ReturnsNonEmptySuggestions()
    {
        var suggestions = SpellCheckService.GetSuggestions("mispelled", [_english]);

        Assert.NotEmpty(suggestions);
        Assert.Contains(suggestions, suggestion => string.Equals(suggestion, "misspelled", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void A_word_is_right_in_either_language_and_both_suggest()
    {
        WordList[] both = [WordList.CreateFromWords(["house"]), WordList.CreateFromWords(["namas"])];

        Assert.Empty(SpellCheckService.FindMisspelledWordSpans("house namas", both));
        Assert.Single(SpellCheckService.FindMisspelledWordSpans("house namass", both));
        Assert.Contains("house", SpellCheckService.GetSuggestions("housse", both));
        Assert.Contains("namas", SpellCheckService.GetSuggestions("namass", both));
    }

    [Theory]
    [InlineData("house 心脏 心臓 심장 हृदय หัวใจ قلب καρδιά сердце hous", "hous")]
    [InlineData("hous是房子，house也是", "hous")]
    [InlineData("сердце", "")]
    public void A_dictionary_judges_only_words_in_its_own_alphabet(string text, string wrong)
        => Assert.Equal(wrong, string.Join(" ", SpellCheckService.FindMisspelledWordSpans(text, [_english]).Select(span => text.Substring(span.Start, span.Length))));

    [Fact]
    public void Words_in_two_alphabets_are_judged_each_by_its_own()
    {
        WordList[] both = [WordList.CreateFromWords(["house"]), WordList.CreateFromWords(["дом", "п'ять"])];
        const string text = "house дом п'ять hous дмо";

        Assert.Equal(["hous", "дмо"], SpellCheckService.FindMisspelledWordSpans(text, both).Select(span => text.Substring(span.Start, span.Length)));
        Assert.Equal(["house"], SpellCheckService.GetSuggestions("hous", both));
    }

    [Fact]
    public void GetSuggestions_NoActiveDictionary_ReturnsEmpty()
    {
        var suggestions = SpellCheckService.GetSuggestions("mispelled", []);

        Assert.Empty(suggestions);
    }

    [Fact]
    public async Task A_dictionary_in_an_older_encoding_keeps_its_letters()
    {
        // The Polish dictionary is in ISO 8859-2. Its bytes are written out here, so that the
        // test itself does not switch that encoding on.
        var folder = Directory.CreateTempSubdirectory("scriblucent-dictionary-");
        try
        {
            var dic = Path.Combine(folder.FullName, "pl.dic");
            var aff = Path.Combine(folder.FullName, "pl.aff");
            File.WriteAllBytes(aff, "SET ISO8859-2\n"u8.ToArray());
            File.WriteAllBytes(dic, [.. "2\nsi"u8, 0xEA, .. "\ncz"u8, 0xEA, 0xB6, 0xE6, .. "\n"u8]);

            var words = await SpellCheckDictionaryService.LoadWordListAsync(dic, aff);

            Assert.Empty(SpellCheckService.FindMisspelledWordSpans("się część", [words]));
        }
        finally
        {
            folder.Delete(recursive: true);
        }
    }
}
