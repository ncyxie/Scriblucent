using System.Text.RegularExpressions;
using WeCantSpell.Hunspell;

namespace Scriblucent.Services;

/// <summary>
/// The actual spell-checking logic, kept separate from SpellCheckDictionaryService's file/download
/// management. A word is right when any of the note's dictionaries knows it, and a dictionary judges
/// only words in its own alphabet: a Russian or a Chinese word in an English note is no misspelling.
/// </summary>
public static partial class SpellCheckService
{
    public readonly record struct WordSpan(int Start, int Length);

    // URLs/emails are excluded before tokenization - otherwise fragments like "https"/"com" from
    // inside a URL would get flagged individually, which real editors avoid too.
    [GeneratedRegex(@"\b(?:https?://\S+|www\.\S+|[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,})\b")]
    private static partial Regex UrlOrEmailPattern();

    private const string Latin = @"[\p{L}-[^\u0000-\u024F\u1E00-\u1EFF]]", Cyrillic = @"[\p{L}-[^\u0400-\u052F]]";

    // A "word" is a run of letters that may contain internal apostrophes/hyphens (don't, well-known)
    // but must start and end on a letter, all in one of the alphabets the offered dictionaries are
    // written in. Letters of any other are not looked at, also right beside a word (apple是苹果).
    [GeneratedRegex($"{Latin}(?:['’ʼ-]*{Latin})*|{Cyrillic}(?:['’ʼ-]*{Cyrillic})*")]
    private static partial Regex WordPattern();

    [GeneratedRegex($"[\\p{{L}}-[\\u0000-\\u024F\\u1E00-\\u1EFF\\u0400-\\u052F]]+")]
    private static partial Regex OtherAlphabets();

    /// <summary>The text without what no offered dictionary is written in.</summary>
    internal static string Readable(string text) => OtherAlphabets().Replace(text, " ");

    private static bool IsCyrillic(string word) => word[0] is >= '\u0400' and < '\u0530';

    // A dictionary may hold a few words of another alphabet, so more than the first is looked at.
    private static bool IsCyrillic(WordList dictionary) => dictionary.RootWords.Take(50).Where(word => word.Length > 0).Sum(word => IsCyrillic(word) ? 1 : -1) > 0;

    internal static IEnumerable<string> Words(string text)
        => WordPattern().Matches(UrlOrEmailPattern().Replace(text, " ")).Select(match => match.Value);

    internal static bool IsDictionaryWord(string word)
    {
        var match = WordPattern().Match(word);
        return match.Success && match.Index == 0 && match.Length == word.Length;
    }

    internal static WordSpan? WordAtOffset(string text, int offset)
    {
        if (offset < 0 || offset > text.Length) return null;
        foreach (Match match in WordPattern().Matches(text))
        {
            if (match.Index > offset) break;
            if (offset <= match.Index + match.Length) return new WordSpan(match.Index, match.Length);
        }
        return null;
    }

    public static IReadOnlyList<WordSpan> FindMisspelledWordSpans(
        string text,
        IReadOnlyList<WordList> dictionaries,
        IReadOnlySet<string>? customWords = null)
    {
        if (string.IsNullOrEmpty(text) || dictionaries.Count == 0)
            return [];

        var excludedRanges = UrlOrEmailPattern()
            .Matches(text)
            .Select(match => (match.Index, End: match.Index + match.Length))
            .ToList();

        var misspelled = new List<WordSpan>();
        var alphabets = dictionaries.ToLookup(IsCyrillic);

        foreach (Match match in WordPattern().Matches(text))
        {
            if (excludedRanges.Any(range => match.Index >= range.Index && match.Index < range.End))
                continue;

            var word = match.Value;
            if (customWords is not null && customWords.Contains(word))
                continue;

            var own = alphabets[IsCyrillic(word)];
            if (own.Any() && !own.Any(dictionary => dictionary.Check(word)))
                misspelled.Add(new WordSpan(match.Index, match.Length));
        }

        return misspelled;
    }

    /// <summary>Suggestions are noticeably slower than Check (Hunspell's own benchmarks put it at
    /// roughly 1000x per-word) - only ever called on-demand for the single word under a right-
    /// click, never during the bulk document scan.</summary>
    public static IReadOnlyList<string> GetSuggestions(string word, IReadOnlyList<WordList> dictionaries, int maxSuggestions = 8)
        // Of two languages in turn, the best of each first.
        => dictionaries.Where(dictionary => IsCyrillic(dictionary) == IsCyrillic(word)).SelectMany(dictionary => dictionary.Suggest(word).Select((suggestion, place) => (suggestion, place)))
            .OrderBy(item => item.place)
            .Select(item => item.suggestion)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(maxSuggestions)
            .ToList();
}
