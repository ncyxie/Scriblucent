using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Scriblucent.Services.AI;

/// <summary>A place in a note, as the note's page finds it again: by its letters and digits alone.</summary>
/// <param name="Before">What stands before it: the same words can stand in a note twice.</param>
/// <param name="Start">What it starts with; empty for the note itself.</param>
/// <param name="End">What it ends with, the same for a single piece.</param>
/// <param name="IsSection">A section with its heading, not one piece.</param>
internal sealed record NotePlace(string Before, string Start, string End, bool IsSection)
{
    /// <summary>As the page takes it (places.ts).</summary>
    internal JsonObject ToJson() => new() { ["before"] = Before, ["start"] = Start, ["end"] = End, ["section"] = IsSection };
}

/// <param name="Places">Best first; none when nothing in the note is about it.</param>
/// <param name="IsSure">False: it may be the place.</param>
internal sealed record PlacesFound(IReadOnlyList<NotePlace> Places, bool IsSure)
{
    internal static readonly PlacesFound Nothing = new([], false);
}

/// <summary>Where in a note stands what a card, a question or a branch of a map says. A search, no AI: how
/// much of their words, rare ones weighing more, stand in one sentence, list item or table row.</summary>
/// <remarks>Measured 2026-12-27 on 84 cards written by hand and 2,674 made by AI, in English and Lithuanian:
/// the right place comes first for 94 of 100, and of cards tried on another note 95 of 100 find nothing.</remarks>
internal sealed partial class NotePlaces
{
    private const double Sure = .4, Maybe = .19;
    /// <summary>The answer tells more about the place than the question does.</summary>
    private const double AnswerWeight = 1.5;
    /// <summary>Breaks the tie between places that say the same under different headings.</summary>
    private const double AroundWeight = .15;
    /// <summary>Another place counts when it fits nearly as well as the best one.</summary>
    private const double AlsoFits = .8;
    /// <summary>How much of two words is the same, from their beginning: "rinkimų" and "rinkimai" (elections)
    /// three quarters, "rinkimų" and "rinkos" (market) little over half. From the first figure on it counts
    /// something, from the second it is one word.</summary>
    private const double Akin = .5, SameWord = .7;
    /// <summary>So many letters before a place tell it from others like it.</summary>
    private const int Enough = 60;

    private readonly string _title;
    private readonly HashSet<string> _titleWords;
    private readonly List<StudyNote.Unit> _units;
    private readonly List<HashSet<string>> _words;
    private readonly List<ILookup<string, string>> _whole;
    private readonly List<(int Line, int Level, string Letters)> _headings;

    /// <param name="markdown">The note as <see cref="WebEditor.ScribDocMarkdown"/> writes it.</param>
    internal NotePlaces(string markdown)
    {
        var note = StudyNote.Read(markdown);
        (_title, _titleWords) = (note.Title, StudyText.Stems(note.Title));
        _units = StudyNote.Units(note.Whole, all: true);
        // The title stands over the note's page, not in it.
        if (note.Title != "") _units.RemoveAt(0);
        _headings = [.. note.Whole.Split('\n').Select((line, i) => (Line: i + 1, Level: line.TakeWhile(c => c == '#').Count(), Letters: Letters(line)))
            .Where(heading => heading.Level > 0 && !(heading.Line == 1 && note.Title != ""))];
        _whole = [.. _units.Select(unit => Whole($"{unit.Text} {unit.Extra}"))];
        _words = [.. _units.Select((unit, i) => WithNumbers([.. _whole[i].Select(word => word.Key)], $"{unit.Text} {unit.Extra}"))];
    }

    /// <param name="around">What it stands under or is explained with; it only helps to choose.</param>
    internal PlacesFound Find(string question, string answer = "", string around = "")
    {
        var said = answer == "" ? [] : Telling(answer);
        var all = Telling(question).Union(said).ToList();
        var asked = Whole($"{question} {answer}");
        // The note's subject is in every card about it and points nowhere.
        var pointing = all.Where(word => said.Contains(word) || !StudyText.Has(_titleWords, word)).ToList();
        var weighed = (pointing.Count > 0 ? pointing : all).Select(word => Fits(word, asked) is var fits ? (Fits: fits, Weight: Rarity(fits) * (said.Contains(word) ? AnswerWeight : 1)) : default).ToList();
        var sum = weighed.Sum(x => x.Weight);
        if (sum == 0) return PlacesFound.Nothing;

        var near = around == "" ? [] : Telling(around);
        var places = new List<(int Unit, double Score)>();
        for (var i = 0; i < _units.Count; i++)
        {
            var score = weighed.Sum(x => x.Fits[i] * x.Weight) / sum;
            if (score == 0) continue;
            if (near.Count > 0) score += AroundWeight * StudyText.Share(near, [.. _words[i], .. StudyText.Stems(_units[i].Head)]);
            places.Add((i, score));
        }
        if (places.Count == 0 || places.Max(x => x.Score) is var best && best < Maybe) return PlacesFound.Nothing;
        var least = Math.Max(best >= Sure ? Sure : Maybe, best * AlsoFits);
        return new([.. places.Where(x => x.Score >= least).OrderByDescending(x => x.Score).Select(x => Place(x.Unit))], best >= Sure);
    }

    /// <summary>A piece whose words are known; null when it is not there any more.</summary>
    internal PlacesFound? FindPiece(string text)
        => Letters(text) is { Length: > 0 } letters && _units.FindIndex(unit => Letters(unit.Text).Contains(letters, StringComparison.Ordinal)) is >= 0 and var at ? new([Place(at)], true) : null;

    /// <summary>A branch of a map: one with branches of its own that is a heading of the note stands for the
    /// whole section, and the map's middle for the note.</summary>
    internal PlacesFound FindBranch(string text, string above, bool hasBranches)
    {
        var plain = Letters(text);
        if (above == "" && plain == Letters(_title)) return new([new("", "", "", false)], true);
        if (hasBranches && _headings.Find(heading => heading.Letters == plain) is { Line: > 0 } start)
        {
            var end = _headings.Find(heading => heading.Line > start.Line && heading.Level <= start.Level) is { Line: > 0 } next ? next.Line : int.MaxValue;
            if (_units.FindLastIndex(unit => unit.Line > start.Line && unit.Line < end) is >= 0 and var last)
                return new([new(Before(_units.FindLastIndex(unit => unit.Line < start.Line)), plain, Letters(_units[last].Text), true)], true);
        }
        return Find(text, around: above);
    }

    private NotePlace Place(int at)
    {
        var text = Letters(_units[at].Text);
        return new(Before(at - 1), text, text, false);
    }

    /// <summary>The last letters up to the end of a piece.</summary>
    private string Before(int unit)
    {
        var text = "";
        while (text.Length < Enough && unit >= 0) text = Letters(_units[unit--].Text) + text;
        return text;
    }

    private double Rarity(double[] fits) => Math.Log(1 + _units.Count / (double)Math.Max(1, fits.Count(fit => fit >= .5)));

    /// <summary>How well each piece of the note has the word, 0 to 1.</summary>
    private double[] Fits(string stem, ILookup<string, string> asked)
        => [.. _words.Select((words, i) => !StudyText.Has(words, stem) ? 0
            : asked[stem].SelectMany(word => _whole[i].Where(there => StudyText.OneStem(there.Key, stem)).SelectMany(there => there).Select(there => Same(word, there))).DefaultIfEmpty(1).Max())];

    private static double Same(string a, string b)
    {
        var same = a.AsSpan().CommonPrefixLength(b) / (double)Math.Max(a.Length, b.Length);
        // Of places that fit alike the one with the very word comes first: "Geburtsort" before "Geburtstag".
        return Math.Clamp((same - Akin) / (SameWord - Akin), 0, 1) * (.98 + .02 * same);
    }

    private static ILookup<string, string> Whole(string text) => StudyText.Words(text).Distinct().ToLookup(word => word.Stem, word => word.Word);

    private static HashSet<string> Telling(string text) => WithNumbers(StudyText.TellingStems(text), text);

    /// <summary>1,480 and 1480 are one number, and a number is no beginning of another.</summary>
    private static HashSet<string> WithNumbers(HashSet<string> words, string text)
    {
        words.RemoveWhere(word => word.All(char.IsDigit));
        foreach (var number in StudyText.Numbers(text)) words.Add("#" + number);
        return words;
    }

    /// <summary>As the page compares them (places.ts); a formula by the letters it is written with.</summary>
    private static string Letters(string text) => NoLetter().Replace(ListMark().Replace(text, "").ToLowerInvariant(), "");

    [GeneratedRegex(@"^\s*(\d+[.)]|[-*•])(\s+|$)")] private static partial Regex ListMark();
    [GeneratedRegex(@"[^\p{L}\p{N}]+")] private static partial Regex NoLetter();
}
