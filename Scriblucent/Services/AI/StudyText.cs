using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Scriblucent.Services.AI;

/// <summary>How texts of any language are compared: words cut to their beginnings, numbers, names and
/// formulas. No word lists; what a language needs is asked from Windows.</summary>
internal static class StudyText
{
    private static readonly Regex Word = new(@"[\p{L}\p{Mn}\p{N}-[\u3040-\u30ff\u3400-\u9fff\uac00-\ud7af]]+|[\u3040-\u30ff\u3400-\u9fff\uac00-\ud7af]+", RegexOptions.Compiled);
    private static readonly Regex Number = new(@"(?<![\p{L}\p{N}_-[\u3040-\u30ff\u3400-\u9fff\uac00-\ud7af]])\p{N}+(?:[.,  ]\p{N}{3})*(?:[.,]\p{N}+)?", RegexOptions.Compiled);

    /// <summary>All of it in brackets, "(empty)" or "(Note: this fact...)": the model speaks about its work, not about the note.</summary>
    public static bool IsAside(string text) => text.StartsWith('(') && text.IndexOf(')') == text.Length - 1;

    public static bool IsCjk(char c) => c is >= '\u3040' and <= '\u30ff' or >= '\u3400' and <= '\u9fff' or >= '\uac00' and <= '\ud7af';

    /// <summary>Many people type without the marks (Didziausias for Didžiausias): for comparing, both are the
    /// same word. Latin letters only; in other scripts the marks make another letter.</summary>
    public static string Bare(string text)
    {
        var bare = new StringBuilder();
        var latin = false;
        foreach (var c in text.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark) { if (latin) continue; }
            else latin = c is >= 'a' and <= 'z';
            bare.Append(c);
        }
        return bare.ToString().Normalize(NormalizationForm.FormC);
    }

    /// <summary>Words cut to their beginning, so that endings (Lithuanian cases, plurals) do not matter.
    /// Chinese and Japanese: letter pairs.</summary>
    public static HashSet<string> Stems(string text) => [.. Words(text).Select(word => word.Stem)];

    /// <summary>The words with their endings, each beside its beginning.</summary>
    public static IEnumerable<(string Stem, string Word)> Words(string text)
    {
        foreach (Match match in Word.Matches(Bare(text.Normalize(NormalizationForm.FormKC).ToLowerInvariant())))
        {
            var word = match.Value;
            if (word.Any(IsCjk))
            {
                for (var i = 0; i + 1 < word.Length; i++) yield return (word.Substring(i, 2), word.Substring(i, 2));
                if (word.Length == 1) yield return (word, word);
                continue;
            }
            var stem = word.Length <= 4 ? word : word[..Math.Max(4, (int)Math.Ceiling(word.Length * .65))];
            yield return (stem.Length > 6 ? stem[..6] : stem, word);
        }
    }

    /// <summary>Each word as its stem, with its length and what stands after it.</summary>
    public static List<(string Stem, int Length, string After)> Tokens(string text)
    {
        text = text.Normalize(NormalizationForm.FormKC).ToLowerInvariant();
        var words = Word.Matches(text);
        return [.. words.Select((word, i) => (Stems(word.Value).First(), word.Length,
            text[(word.Index + word.Length)..(i + 1 < words.Count ? words[i + 1].Index : text.Length)]))];
    }

    /// <summary>Without the little words (in, the, ir), unless there is nothing else.</summary>
    public static HashSet<string> Telling(HashSet<string> stems)
    {
        var telling = stems.Where(x => x.Length > 3 || x.Any(char.IsDigit) || x.Length > 1 && x.Any(IsCjk)).ToHashSet();
        return telling.Count > 0 ? telling : stems;
    }

    public static HashSet<string> TellingStems(string text) => Telling(Stems(text));

    /// <summary>Etanolis and etanolį are cut at different lengths; one beginning that starts the other is the same word.</summary>
    public static bool Has(HashSet<string> whole, string stem) => whole.Contains(stem)
        || stem.Length > 3 && !stem.Any(IsCjk) && whole.Any(w => OneStem(w, stem));

    public static bool OneStem(string a, string b) => a == b
        || a.Length > 3 && b.Length > 3 && !IsCjk(a[0]) && (a.StartsWith(b, StringComparison.Ordinal) || b.StartsWith(a, StringComparison.Ordinal));

    /// <summary>How much of the part stands in the whole, 0 to 1.</summary>
    public static double Share(HashSet<string> part, HashSet<string> whole) => part.Count == 0 ? 0 : part.Count(x => Has(whole, x)) / (double)part.Count;

    public static double Alike(HashSet<string> a, HashSet<string> b)
    {
        var both = a.Count(b.Contains);
        var all = a.Count + b.Count - both;
        return all == 0 ? 1 : both / (double)all;
    }

    /// <summary>Only its letters and digits, small.</summary>
    public static string Plain(string text) => string.Concat(text.ToLowerInvariant().Where(char.IsLetterOrDigit));

    /// <summary>F = ma, $F = m a$ and v₀ or v_0 are the same formula: only its letters and digits, in order.</summary>
    public static string Formula(string text) => Plain(Regex.Replace(text, @"\\[a-zA-Z]+", "").Normalize(NormalizationForm.FormKC));

    /// <summary>3,100 = 3 100 = 3100, and 6,5 = 6.5.</summary>
    public static IEnumerable<string> Numbers(string text)
        => Number.Matches(text.Normalize(NormalizationForm.FormKC)).Select(m => Norm(m.Value)).Where(x => x.Length > 0);

    private static string Norm(string number)
    {
        number = Regex.Replace(number, @"[  ]", "");
        if (Regex.IsMatch(number, @"^\p{N}{1,3}([.,]\p{N}{3})+$")) number = Regex.Replace(number, "[.,]", "");
        return number.Replace(',', '.').TrimEnd('.');
    }

    /// <summary>How many letters must change to make one word the other.</summary>
    public static int Distance(string a, string b)
    {
        var row = Enumerable.Range(0, b.Length + 1).ToArray();
        for (var i = 1; i <= a.Length; i++)
        {
            var corner = row[0];
            row[0] = i;
            for (var j = 1; j <= b.Length; j++)
                (corner, row[j]) = (row[j], Math.Min(Math.Min(row[j], row[j - 1]) + 1, corner + (a[i - 1] == b[j - 1] ? 0 : 1)));
        }
        return row[^1];
    }

    // Names

    /// <summary>Capital letters inside a sentence.</summary>
    public static IEnumerable<string> Names(string text)
        => Regex.Matches(text, @"(?<=[\p{L}\p{N},;:)""“”„'’\-–] )[""“„'(]*(\p{Lu}[\p{L}\p{Mn}]{2,})").Select(m => m.Groups[1].Value);

    /// <summary>German (and Luxembourgish) write every noun with a capital, so there a capital is no sign of a
    /// name. The language decides: a note typed all in small letters does not show it.</summary>
    public static bool NamesMeanSomething(string note) => TextLanguage.Of(note).FirstOrDefault()?.Split('-')[0] is not ("de" or "lb");

    // "What is the Lithuanian word for...": the note need not name the language. Windows knows them all.
    private static readonly Lazy<HashSet<string>> Languages = new(() => CultureInfo.GetCultures(CultureTypes.NeutralCultures)
        .SelectMany(c => new[] { c.EnglishName, c.NativeName }).Select(n => n.Split('(')[0].Trim().ToLowerInvariant()).ToHashSet());

    public static bool IsLanguage(string name) => Languages.Value.Contains(name.ToLowerInvariant());

    private static readonly Lazy<HashSet<string>> Months = new(() => CultureInfo.GetCultures(CultureTypes.NeutralCultures)
        .SelectMany(c => c.DateTimeFormat.MonthNames.Concat(c.DateTimeFormat.MonthGenitiveNames)).Where(n => n.Length > 3).Select(n => Bare(n.ToLowerInvariant())).ToHashSet());

    /// <summary>"feb" in the note is February, in any language Windows knows.</summary>
    public static bool IsShortMonth(string name, HashSet<string> words)
    {
        var month = Bare(name.ToLowerInvariant());
        return Months.Value.Contains(month) && words.Contains(month[..3]);
    }

    /// <summary>"World War" in a card for a note that says "ww1", and WWII for ww2.</summary>
    public static bool IsInitials(string name, string card, HashSet<string> words)
    {
        foreach (Match match in Regex.Matches(card, @"\p{Lu}[\p{L}]+(?: \p{Lu}[\p{L}]+)+"))
        {
            var parts = match.Value.Split(' ');
            if (!parts.Contains(name)) continue;
            var initials = Bare(string.Concat(parts.Where(w => Roman(w) == w).Select(w => w[0])).ToLowerInvariant());
            if (initials.Length > 1 && words.Any(w => w.StartsWith(initials, StringComparison.Ordinal) && w.Length <= initials.Length + 1)) return true;
        }
        return Regex.Match(name, @"^(\p{Lu}{2,}?)[IVX]*$") is { Success: true } letters
            && words.Contains(letters.Groups[1].Value.ToLowerInvariant() + Roman(name[letters.Groups[1].Length..]));
    }

    private static string Roman(string text) => text switch { "I" => "1", "II" => "2", "III" => "3", "IV" => "4", "V" => "5", _ => text };
}
