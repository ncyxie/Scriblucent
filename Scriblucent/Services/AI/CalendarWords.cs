using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Scriblucent.Services.AI;

/// <summary>The months and weekdays a text names, in any language the app checks spelling in. The model takes one month
/// for another when two languages meet (13 of 15 wrong ones passed), and which month a word means is no matter of opinion.</summary>
internal static partial class CalendarWords
{
    private static readonly (Dictionary<string, int> Months, Dictionary<string, int> Days) Names = Read();

    /// <summary>Both name a month, and never the same one; or a weekday.</summary>
    public static bool Disagree(string one, string other)
    {
        var (first, second) = (In(one), In(other));
        return Apart(first.Months, second.Months) || Apart(first.Days, second.Days);
        static bool Apart(int a, int b) => a != 0 && b != 0 && (a & b) == 0;
    }

    // One bit for each month or weekday. A word that is June here and July there stands for both.
    private static (int Months, int Days) In(string text)
    {
        var (months, days) = (0, 0);
        foreach (Match date in Dates().Matches(text))
            foreach (var group in date.Groups.Values.Skip(1).Where(group => group.Success))
                if (int.Parse(group.ValueSpan, CultureInfo.InvariantCulture) is >= 1 and <= 12 and var month) months |= 1 << month;
        foreach (Match word in Words().Matches(Bare(text)))
            (months, days) = (months | Find(Names.Months, word.Value), days | Find(Names.Days, word.Value));
        return (months, days);
    }

    // As it stands, or with another ending: birzelis, birzelio, birzelyje.
    private static int Find(Dictionary<string, int> names, string word)
    {
        if (names.TryGetValue(word, out var found)) return found;
        for (var length = word.Length - 1; length >= Math.Max(4, word.Length - 4); length--)
            if (names.TryGetValue(word[..length] + "-", out found)) return found;
        return 0;
    }

    private static (Dictionary<string, int>, Dictionary<string, int>) Read()
    {
        var (months, days) = (new Dictionary<string, int>(), new Dictionary<string, int>());
        foreach (var language in SpellCheckDictionaryService.GetSupportedLanguages())
        {
            var format = CultureInfo.GetCultureInfo(language.Key.Replace('_', '-')).DateTimeFormat;
            for (var i = 0; i < 12; i++) { Add(months, format.MonthNames[i], i + 1); Add(months, format.MonthGenitiveNames[i], i + 1); }
            for (var i = 0; i < 7; i++) Add(days, format.DayNames[i], i);
        }
        return (months, days);

        static void Add(Dictionary<string, int> names, string name, int bit)
        {
            name = Words().Match(Bare(name)).Value;
            names[name] = names.GetValueOrDefault(name) | 1 << bit;
            if (name.Length < 6) return;
            var stem = name[..^2] + "-";
            names[stem] = names.GetValueOrDefault(stem) | 1 << bit;
        }
    }

    // Small letters without their accents, as people type them.
    private static string Bare(string text) => string.Concat(text.ToLowerInvariant().Normalize(NormalizationForm.FormD).Where(ch => CharUnicodeInfo.GetUnicodeCategory(ch) != UnicodeCategory.NonSpacingMark));

    [GeneratedRegex(@"\p{L}+")]
    private static partial Regex Words();

    // 1946-06-14; 14.06.1946 and 06/14/1946, where either number may be the month.
    [GeneratedRegex(@"\b\d{4}[-./](\d{1,2})[-./]\d{1,2}\b|\b(\d{1,2})[-./](\d{1,2})[-./]\d{2,4}\b")]
    private static partial Regex Dates();
}
