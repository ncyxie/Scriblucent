using System.Collections.Concurrent;
using System.Globalization;
using System.Text.RegularExpressions;
using WeCantSpell.Hunspell;

namespace Scriblucent.Services.AI;

/// <summary>Many people type without their language's letters (zmogus for žmogus), and a small model then
/// guesses words wrong. One rule for every language: a word is mended only when every reading its dictionary
/// knows agrees on all but the last two letters. Words keep their length, so places in the text stay the same.</summary>
internal sealed class LetterRepair
{
    private readonly WordList _words;
    private readonly Dictionary<char, string> _letters = [];
    private readonly ConcurrentDictionary<string, string[]> _known = [];
    private readonly CancellationToken _stop;

    public LetterRepair(WordList words, CancellationToken stop = default)
    {
        (_words, _stop) = (words, stop);
        // A language's own letters: those found at least once in a thousand of its words and endings (ų often stands in endings only).
        var used = new Dictionary<char, int>();
        var count = 0;
        foreach (var piece in words.RootWords.Concat(words.Affix.Suffixes.SelectMany(group => group).SelectMany(ending => new[] { ending.Strip, ending.Append })))
        {
            count++;
            foreach (var letter in piece)
                if (letter > 127 && char.IsLetter(letter)) { var small = char.ToLowerInvariant(letter); used[small] = used.GetValueOrDefault(small) + 1; }
        }
        foreach (var letter in used.Where(x => x.Value * 1000 > count).Select(x => x.Key).Order())
        {
            var plain = letter == 'ł' ? 'l' : letter.ToString().Normalize(System.Text.NormalizationForm.FormD)[0];
            if (plain is >= 'a' and <= 'z') _letters[plain] = _letters.GetValueOrDefault(plain, $"{plain}") + letter;
        }
    }

    /// <summary>Which dictionary a language needs; null when none is offered or the language has no such letters.</summary>
    public static string? Dictionary(CultureInfo? language) => language is null || language.TwoLetterISOLanguageName == "en" ? null
        : SpellCheckDictionaryService.KeyFor(language.TwoLetterISOLanguageName);

    /// <summary>A text with letters outside a to z all over was typed with its own.</summary>
    public static bool IsWorthTrying(string text) => text.Count(char.IsLetter) is > 0 and var letters && text.Count(c => c > 127 && char.IsLetter(c)) * 50 < letters;

    /// <summary>The text with its letters back; as it is when it already was typed with them.</summary>
    public string Mend(string text)
    {
        var names = Regex.Matches(text, @"\p{Lu}\p{L}*").Select(m => m.Value.ToLowerInvariant()).ToHashSet();
        // A Czech word can have thousands of readings, so those of many words are looked up at once.
        Parallel.ForEach(Regex.Matches(text, @"\p{L}{3,}").Select(match => match.Value).Distinct().Where(word => !names.Contains(word) && IsPlain(word)).ToList(),
            new ParallelOptions { CancellationToken = _stop, MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount - 2) }, word => Readings(word));
        var (typed, mended) = (0, 0);
        var done = Regex.Replace(text, @"\p{L}{3,}", match =>
        {
            var word = names.Contains(match.Value) ? match.Value : Word(match.Value);
            if (word != match.Value) mended++;
            else if (HasLetters(word)) typed++;
            return word;
        });
        return mended > typed ? done : text;
    }

    internal string Letters => string.Join(' ', _letters.OrderBy(x => x.Key).Select(x => x.Value));

    private bool HasLetters(string word) => word.Any(c => c > 127 && _letters.Values.Any(set => set.Contains(char.ToLowerInvariant(c))));

    // Words with a capital are often names, and those are left as they are.
    private bool IsPlain(string word) => !HasLetters(word) && !word.Any(char.IsUpper);

    internal string Word(string word)
    {
        if (!IsPlain(word)) return word;
        var readings = Readings(word);
        if (readings.Length == 0 || !readings.All(x => x.AsSpan(0, x.Length - 2).SequenceEqual(readings[0].AsSpan(0, word.Length - 2)))) return word;
        var mended = string.Concat(word.Select((c, i) => readings.All(x => x[i] == readings[0][i]) ? readings[0][i] : c));
        return mended[..^1] == word[..^1] ? word : mended;
    }

    /// <summary>All real words that look like this one without their letters.</summary>
    private string[] Readings(string word)
    {
        if (_known.TryGetValue(word, out var known)) return known;
        double count = 1;
        foreach (var c in word) count *= _letters.TryGetValue(c, out var set) ? set.Length : 1;
        if (count > 30000) return _known[word] = [];
        IEnumerable<string> all = [""];
        foreach (var c in word)
        {
            var set = _letters.GetValueOrDefault(c, $"{c}");
            all = all.SelectMany(start => set.Select(letter => start + letter)).ToList();
        }
        return _known[word] = [.. all.Where(x => _words.Check(x) || _words.Check(char.ToUpper(x[0]) + x[1..]))];
    }
}
