using System.Text.RegularExpressions;

namespace Scriblucent.Services.AI;

/// <summary>
/// Cuts a note's lines into sentences. A dot also stands after "m.", "Dr.", "J." and "19.", in every
/// language after others, so the note itself is asked: after such a dot a sentence begins only with a word
/// the note writes with a small letter too ("Jis", not "Klaipėdoje").
/// </summary>
internal sealed partial class Sentences(string note)
{
    public const int Long = 50;

    private HashSet<string>? _small, _short;

    /// <summary>Hurried notes have no full stops: what stays too long is cut at any end mark, then at commas,
    /// then simply by length.</summary>
    /// <param name="most">So many words are not too long yet.</param>
    public IEnumerable<string> Of(string line, int most = Long)
    {
        foreach (var sentence in Cut(line, Ends()))
        {
            if (StudyNote.Size(sentence) <= most) { yield return sentence; continue; }
            foreach (var piece in Cut(sentence, AnyEnds()))
            {
                if (StudyNote.Size(piece) <= most) { yield return piece; continue; }
                var current = "";
                foreach (var word in Regex.Split(piece, @"(?<=\s)"))
                {
                    current += word;
                    if (StudyNote.Size(current) < 30 && (StudyNote.Size(current) < 12 || !Regex.IsMatch(word, @"[,;:]\s*$"))) continue;
                    yield return current.Trim();
                    current = "";
                }
                if (current.Trim() != "") yield return current.Trim();
            }
        }
    }

    private IEnumerable<string> Cut(string line, Regex ends)
    {
        var from = 0;
        foreach (Match gap in ends.Matches(line))
        {
            if (!IsEnd(line, from, gap)) continue;
            yield return line[from..gap.Index];
            from = gap.Index + gap.Length;
        }
        yield return line[from..];
    }

    private bool IsEnd(string line, int from, Match gap)
    {
        // Inside brackets that are closed further on: "(angl. European Union)".
        var open = 0;
        for (var i = from; i < gap.Index; i++) open = line[i] == '(' ? open + 1 : line[i] == ')' && open > 0 ? open - 1 : open;
        if (open > 0 && line.IndexOf(')', gap.Index) is > 0 and var close && close - gap.Index < 300) return false;

        if (LastWord().Match(line, from, gap.Index - from) is not { Success: true } last) return true;
        var word = last.Groups[1].Value;
        var isNumber = word.All(char.IsDigit);
        // The number of a list's line.
        if (isNumber && from == 0 && last.Index == 0) return false;
        // "No. 2", "Art. 5"
        if (word.Length <= 4 && char.IsUpper(word[0]) && char.IsDigit(line[Math.Min(line.Length - 1, gap.Index + gap.Length)])) return false;
        if (!(isNumber ? word.Length <= 3 && IsGerman : IsDoubtful(word, IsUnit(line[from..last.Index].TrimEnd())))) return true;

        var next = NextWord().Match(line, gap.Index + gap.Length);
        if (!next.Success) return false;
        // "J. A. Smith"
        if (next.Groups[2].Success) return false;
        var first = next.Groups[1].Value;
        // So short a word ("Jo", "The") is hardly a name.
        return Small.Contains(first.ToLowerInvariant()) || !isNumber && char.IsLower(word[0]) && first.Length is > 1 and < 4;
    }

    /// <summary>What stands after this is a unit ("55 m", "U / R"), but not after a year ("1410 m. liepos").</summary>
    private static bool IsUnit(string before) => before != "" && (char.IsDigit(before[^1]) ? !Year().IsMatch(before) : "=+/·×*−".Contains(before[^1]));

    /// <summary>A dot after it may belong to it.</summary>
    private bool IsDoubtful(string word, bool isUnit)
    {
        var small = word.ToLowerInvariant();
        if (isUnit) return Short.Contains(small);
        return word.Length == 1 || word.Contains('.') || word.All(c => "IVXLC".Contains(c))
            || word.Length <= 4 && NoVowel().IsMatch(StudyText.Bare(small)) && !word.Skip(1).Any(char.IsUpper)
            || word.Length <= 5 && Short.Contains(small);
    }

    /// <summary>There a dot makes a number "the 19th", and the month after it has a capital.</summary>
    private bool IsGerman => _german ??= !StudyText.NamesMeanSomething(note.Length > 4000 ? note[..4000] : note);
    private bool? _german;

    /// <summary>The words the note writes with a small letter somewhere.</summary>
    private HashSet<string> Small => _small ??= [.. SmallWord().Matches(note).Select(word => word.Value)];

    /// <summary>The note's own short forms: a small letter or a comma follows their dot, or they never stand without it.</summary>
    private HashSet<string> Short
    {
        get
        {
            if (_short is not null) return _short;
            var bare = new HashSet<string>();
            var dotted = new Dictionary<string, int>();
            foreach (Match word in UpToFive().Matches(note))
            {
                var text = word.Groups[1].Value.ToLowerInvariant();
                if (!word.Groups[2].Success) bare.Add(text);
                else dotted[text] = dotted.GetValueOrDefault(text) + (word.Groups[3].Success ? 100 : 1);
            }
            return _short = [.. dotted.Where(word => word.Value >= 100 || word.Value > 3 && !bare.Contains(word.Key)).Select(word => word.Key)];
        }
    }

    // What closes a sentence's quotation or brackets, and the number of a source ("[3]"), still belong to it.
    [GeneratedRegex(@"(?<=[.!?…][)""”“’»\]]*(?:\[[^\[\]\s]{1,12}\])*)\s+(?=[\p{Lu}\p{N}$(""„“«¿¡])|(?<=[。！？][」』）”]*)(?![」』）”])")] private static partial Regex Ends();
    [GeneratedRegex(@"(?<=[.!?…][)""”“’»\]]*(?:\[[^\[\]\s]{1,12}\])*)\s+")] private static partial Regex AnyEnds();
    [GeneratedRegex(@"(?<=^|[\s(\[""„“«']|\p{Lu}\.-?)([\p{L}\p{M}\p{N}]+(?:\.[\p{L}\p{M}\p{N}]+)*)\.$")] private static partial Regex LastWord();
    [GeneratedRegex(@"(?<![\d.,])\d{4}$")] private static partial Regex Year();
    [GeneratedRegex(@"\G[^\p{L}\p{N}]*([\p{L}\p{M}]+)(?:(?<=\G[^\p{L}\p{N}]*\p{L})(\.))?")] private static partial Regex NextWord();
    [GeneratedRegex(@"(?<![\p{L}\p{M}\p{N}])\p{Ll}[\p{L}\p{M}]*")] private static partial Regex SmallWord();
    [GeneratedRegex(@"(?<!\d{4}\s)(?<=^|[\s(])([\p{L}\p{M}]{1,5})(?![\p{L}\p{M}\p{N}])(\.(?:(,|\s+\p{Ll})|(?=\s)))?")] private static partial Regex UpToFive();
    [GeneratedRegex(@"^[b-df-hj-np-tv-xz]+$")] private static partial Regex NoVowel();
}
