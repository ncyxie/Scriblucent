using Scriblucent.Services.AI;
using WeCantSpell.Hunspell;

namespace Scriblucent.Services;

/// <summary>Finds the languages a note is written in, so that each is checked with its own dictionary.
/// Windows says which language a text is in, and the dictionaries tell whether that is so: in a list of
/// words it is often wrong, while a dictionary knows its own words.</summary>
internal static class NoteLanguages
{
    /// <param name="Keys">The dictionaries to check with: a word is right when one of them knows it.</param>
    /// <param name="Missing">A language of the note whose dictionary is not here ("lt").</param>
    /// <param name="Unknown">The words none of those dictionaries knew.</param>
    internal sealed record Found(IReadOnlyList<string> Keys, string? Missing = null, IReadOnlySet<string>? Unknown = null);

    /// <param name="here">The dictionaries on this computer. Only those needed are asked for.</param>
    /// <param name="before">What was found the last time, with the same dictionaries here. It stays until enough new
    /// unknown words come: asking every dictionary means loading those the note does not use.</param>
    public static async Task<Found> FindAsync(string text, IReadOnlyList<string> here, Func<string, Task<WordList?>> dictionary, Found? before = null)
    {
        var words = await Task.Run(() => SpellCheckService.Words(text).Where(word => word.Length > 1).Distinct().ToList());
        // Told only: a note in Chinese has no dictionary, and the words of ours it may hold are judged without it.
        var readable = SpellCheckService.Readable(text);
        var apart = readable == text ? null : await Task.Run(() => TextLanguage.Of(text).FirstOrDefault(language => SpellCheckDictionaryService.KeyFor(language) is null));
        if (words.Count == 0) return new([], apart);
        if (before?.Unknown is { } asked)
        {
            var (unknown, oneIsEnough) = (words, false);
            foreach (var key in before.Keys)
            {
                oneIsEnough |= before.Keys.Count > 1 && (await LeftAsync(key, words)).Count < 3;
                unknown = await LeftAsync(key, unknown);
            }
            if (!oneIsEnough && unknown.Count(word => !asked.Contains(word)) < Math.Max(3, asked.Count / 10)) return before;
        }
        var said = await Task.Run(() => TextLanguage.Of(readable).FirstOrDefault());
        var main = SpellCheckDictionaryService.KeyFor(said);
        var isHere = main is not null && here.Contains(main);
        // Most notes are in one language and end here, with one dictionary loaded.
        if (isHere && await LeftAsync(main!, words) is var few && few.Count < 3) return new([main!], null, few.ToHashSet());

        var keys = new List<string>();
        var left = words;
        while (keys.Count < 2 && left.Count > 2)
        {
            (string? Key, List<string> Left, int Told) best = (null, left, 0);
            foreach (var key in here.Except(keys).OrderByDescending(key => key == main))
                if (await LeftAsync(key, left) is var rest && await ToldAsync(key, left.Except(rest)) is var told && told > best.Told) best = (key, rest, told);
            if (best.Key is null || best.Told < 3 || best.Told * 5 < left.Count * 2) break;
            keys.Add(best.Key);
            left = best.Left;
        }
        keys.Sort(); // the same two are always told in the same order
        if (left.Count < 8 || left.Count * 100 < words.Count * 15) return new(keys, keys.Count > 0 ? null : apart, keys.Count > 0 || apart is not null ? left.ToHashSet() : null); // with none yet, the next words may tell
        if (!isHere && said is not null) return new([], said, words.ToHashSet());
        var other = await Task.Run(() => TextLanguage.Of(string.Join(" ", left)).FirstOrDefault());
        return new(keys, SpellCheckDictionaryService.KeyFor(other) is { } missing && !here.Contains(missing) ? other : null, left.ToHashSet());

        // Names are in many dictionaries (Otto, Benz) and tell no language, so a word counts when it is also known in
        // small letters. German writes all its nouns with a capital: there every word does.
        async Task<int> ToldAsync(string key, IEnumerable<string> known) => key == "de_DE" ? known.Count()
            : await dictionary(key) is { } words ? known.Count(word => !char.IsUpper(word[0]) || words.Check(word.ToLowerInvariant())) : 0;

        async Task<List<string>> LeftAsync(string key, List<string> of) => await dictionary(key) is not { } known ? of
            : await Task.Run(() => of.Where(word => !known.Check(word) && !known.Check(char.ToUpper(word[0]) + word[1..])).ToList());
    }
}
