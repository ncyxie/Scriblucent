using System.Text;
using System.Text.RegularExpressions;

namespace Scriblucent.Services.AI;

/// <summary>Why something the model wrote was not kept.</summary>
/// <param name="Kind">Bad: something is wrong with it. Again: nothing new. Form: only written in a way that cannot be used.</param>
internal sealed record Fault(FaultKind Kind, string Why)
{
    public static Fault Bad(string why) => new(FaultKind.Bad, why);
    public static Fault Again(string why) => new(FaultKind.Again, why);
    public static Fault Form(string why) => new(FaultKind.Form, why);
}

internal enum FaultKind { Bad, Again, Form }

/// <summary>Code's say over what is kept: only what it can truly know.</summary>
internal sealed class StudyChecks(string note, NoteFinder finder)
{
    private readonly HashSet<string> _stems = StudyText.Stems(note);
    private readonly HashSet<string> _numbers = [.. StudyText.Numbers(note)];
    private readonly bool _namesMeanSomething = StudyText.NamesMeanSomething(note);
    private readonly string _formulas = StudyText.Formula(note);
    private readonly string _digits = Regex.Replace(note, @"[^\p{N}]+", " ");
    // The note may leave out marks (sventoji for Šventoji), the card may not: "rūšis" is no source for "Rusija".
    private readonly HashSet<string> _words = [.. Regex.Matches(note.Normalize(NormalizationForm.FormC).ToLowerInvariant(), @"[\p{L}-[\u3040-\u30ff\u3400-\u9fff\uac00-\ud7af]]+").Select(m => m.Value)];

    private readonly List<(HashSet<string> Question, HashSet<string> Answer)> _seen = [];
    private readonly HashSet<string> _questions = [];
    private readonly List<(HashSet<string> Fact, string Answer)> _asked = [];

    private static readonly (string Name, Regex Letters)[] Alphabets =
    [
        ("Cyrillic", new(@"\p{IsCyrillic}")), ("Chinese or Japanese", new(@"[\u3040-\u30ff\u3400-\u9fff]")), ("Korean", new(@"[\uac00-\ud7af]")),
        ("Arabic", new(@"\p{IsArabic}")), ("Hebrew", new(@"\p{IsHebrew}")), ("Thai", new(@"\p{IsThai}"))
    ];

    /// <summary>What is wrong with a question and its answer, null when nothing is.</summary>
    public Fault? Card(string question, string answer)
    {
        if (question.Length < 4 || answer.Length == 0) return Fault.Bad("form");
        if (StudyText.IsAside(answer) && !IsFormula(answer)) return Fault.Bad("a remark");
        if (answer.Length > 400 || question.Length > 300) return Fault.Bad("long");
        if (Outside(question, answer) is { } outside) return outside;

        // The answer brings nothing: it only says the question again, or it stands in a question that asks
        // nothing about the note. A number, unit or formula always counts as something.
        var (asked, said) = (StudyText.TellingStems(question), StudyText.TellingStems(answer));
        if (!answer.Split(' ').Any(word => Regex.IsMatch(word, @"[\p{N}/=$%°]") && !question.Contains(word)))
        {
            if (said.Count > 0 && StudyText.Share(said, asked) >= 1 && (said.Count > 1 || !asked.Except(said).Any(_stems.Contains))) return Fault.Bad("answer in question");
            // "Why do we tire quickly? Therefore we tire quickly": one word in front, the rest is the question again.
            var words = StudyText.Tokens(answer).Select(t => t.Stem).Where(said.Contains).ToList();
            if (words.Count > 2 && !StudyText.Has(asked, words[0]) && finder.Often(words[0]) < 2 && words.Skip(1).All(x => StudyText.Has(asked, x))) return Fault.Bad("answer repeats the question");
        }
        return Repeat(question, answer);
    }

    /// <summary>One fact, one question: again only when it asks for something else in it. A statement (no
    /// answer) about a fact already asked adds nothing.</summary>
    public Fault? Asked(string fact, string answer)
    {
        var (stems, plain) = (StudyText.TellingStems(fact), StudyText.Plain(answer));
        if (_asked.Any(x => (StudyText.Alike(stems, x.Fact) >= .75 || Math.Max(StudyText.Share(stems, x.Fact), StudyText.Share(x.Fact, stems)) >= .85)
                && (plain == "" || x.Answer == "" || plain.Contains(x.Answer) || x.Answer.Contains(plain))))
            return Fault.Again("asked already");
        _asked.Add((stems, plain));
        return null;
    }

    public Fault? Repeat(string question, string answer)
    {
        var (asked, said) = (StudyText.TellingStems(question), StudyText.TellingStems(answer));
        // Two cards with the same front cannot be learned, whatever stands on the back.
        if (!_questions.Add(StudyText.Plain(question))) return Fault.Again("repeat");
        foreach (var (question2, answer2) in _seen)
            if (StudyText.Alike(asked, question2) >= .8 && StudyText.Alike(said, answer2) >= .6
                || StudyText.Alike(asked, question2) >= .5 && StudyText.Alike(said, answer2) >= .9 && said.Count > 2)
                return Fault.Again("repeat");
        _seen.Add((asked, said));
        return null;
    }

    /// <summary>A formula of the note, however it is written; the formula inside a sentence counts too.</summary>
    public bool IsFormula(string answer) => Regex.IsMatch(answer, "[=/]")
        && new[] { answer, Regex.Match(answer, @"\(?\S+ [-+=/].*").Value }.Any(x => StudyText.Formula(x) is { Length: > 1 } formula && _formulas.Contains(formula));

    /// <summary>Something the note does not say.</summary>
    public Fault? Outside(string question, string answer)
    {
        var all = Regex.IsMatch(question, @"[.?!:]$") ? $"{question} {answer}" : $"{question}. {answer}"; // the answer starts a sentence: its first capital is no name
        // Small models sometimes slip into another alphabet inside a word.
        foreach (var (alphabet, letters) in Alphabets)
            if (letters.IsMatch(all) && !letters.IsMatch(note)) return Fault.Bad($"{alphabet} letters");
        foreach (var number in StudyText.Numbers(all))
            if (!_numbers.Contains(number) && !$" {_digits} ".Contains($" {number} ") && !IsDecade(number, all)) return Fault.Bad($"number {number}");
        if (_namesMeanSomething)
            foreach (var name in StudyText.Names(question).Where(n => !StudyText.IsLanguage(n) && !IsInFull(n, question)).Concat(StudyText.Names(answer)))
                if (!IsNear(name) && !StudyText.IsShortMonth(name, _stems) && !StudyText.IsInitials(name, all, _stems)) return Fault.Bad($"name {name}");
        return !IsFormula(answer) && !finder.SameLine(question, answer) && StudyText.Share(StudyText.TellingStems(all), _stems) < .3 ? NotFromTheNote : null;
    }

    public static readonly Fault NotFromTheNote = Fault.Bad("not from the note");

    /// <summary>"1920s", "1920er", "1920-ieji" for a note that has 1924.</summary>
    private bool IsDecade(string number, string all) => number.Length == 4 && number[3] == '0'
        && Regex.IsMatch(all, number + @"['’-]?\p{L}") && _numbers.Any(x => x.Length == 4 && x[..3] == number[..3]);

    /// <summary>"Winston Churchill", "Cuban Missile Crisis" for a note that says Churchill and Cuba: a name in
    /// full, as long as no word of it is one of the note's misspelt. Only a question may do so, an answer
    /// says what the note says.</summary>
    private bool IsInFull(string name, string question)
        => Regex.Matches(question, @"(?<=\s)\p{Lu}\p{L}+(?: \p{Lu}\p{L}+)+").Select(m => m.Value.Split(' ')).Any(words => words.Contains(name) && words.Any(x => x != name && x.Length > 2 && IsNear(x)))
            && !_words.Any(x => x.Length > 3 && StudyText.Distance(x, name.ToLowerInvariant()) <= 2);

    private bool IsNear(string name)
    {
        name = name.Normalize(NormalizationForm.FormC).ToLowerInvariant();
        var start = Math.Clamp(name.Length - 2, 2, 4);
        return _words.Any(word => word.Length >= Math.Max(start, name.Length > 5 ? 0 : name.Length - 1)
            && Enumerable.Range(0, start).All(i => word[i] == name[i] || word[i].ToString() == StudyText.Bare(name[i].ToString())));
    }
}

/// <summary>Finds where in the note a card came from, after it is written.</summary>
internal sealed class NoteFinder
{
    private readonly List<(string Text, HashSet<string> Stems, HashSet<string> Numbers)> _units;
    private readonly Dictionary<string, double> _rare = [];

    public NoteFinder(string text)
    {
        _units = [.. StudyNote.Units(text).Select(u => (u.Text, StudyText.Stems(u.Text + " " + u.Extra),
            StudyText.Numbers(u.Extra.StartsWith('|') ? u.Text : u.Extra + " " + u.Text).ToHashSet()))];
        foreach (var stem in _units.SelectMany(u => u.Stems).GroupBy(x => x)) _rare[stem.Key] = Math.Log(1 + _units.Count / (double)stem.Count());
    }

    /// <summary>The note's own words for it, "" when nothing fits.</summary>
    public string Source(string question, string answer)
    {
        var (asked, said, numbers) = (StudyText.Stems(question), StudyText.Stems(answer), StudyText.Numbers(answer).ToHashSet());
        var (best, top) = ("", 0.0);
        foreach (var unit in _units)
        {
            var score = unit.Stems.Sum(x => _rare[x] * ((said.Contains(x) ? 1.5 : 0) + (asked.Contains(x) ? 1 : 0))) / Math.Sqrt(4 + unit.Stems.Count)
                + numbers.Count(unit.Numbers.Contains) * 1.5;
            if (score > top) (best, top) = (unit.Text, score);
        }
        return best;
    }

    /// <summary>The whole answer and a telling word of the question stand in one line (word lists, short facts).</summary>
    public bool SameLine(string question, string answer)
    {
        var said = StudyText.TellingStems(answer);
        var asked = StudyText.TellingStems(question);
        asked.ExceptWith(said);
        return said.Count > 0 && _units.Any(u => said.All(x => StudyText.Has(u.Stems, x)) && asked.Any(x => StudyText.Has(u.Stems, x)));
    }

    /// <summary>In how many places of the note a word stands: what the note is about comes up more than once.</summary>
    public int Often(string stem) => _units.Count(u => StudyText.Has(u.Stems, stem));
}

/// <summary>Notices while the model writes that it is going bad. One odd card never stops it.</summary>
/// <param name="ceiling">Never a goal, only the point where it is surely going in circles.</param>
internal sealed class WritingWatch(int ceiling)
{
    /// <summary>Not a failure: the note has nothing left to give.</summary>
    public const string UsedUp = "nothing new any more";

    private readonly Queue<FaultKind?> _last = new();
    private int _cards;

    /// <returns>Why to stop, null to go on.</returns>
    public string? Take(Fault? fault)
    {
        _cards++;
        _last.Enqueue(fault?.Kind);
        if (_last.Count > 6) _last.Dequeue();
        return _last.Count(x => x is FaultKind.Bad) >= 4 ? "many bad cards"
            : _last.Count(x => x is FaultKind.Again or FaultKind.Bad) >= 4 ? UsedUp
            : _cards > ceiling ? "too many cards" : null;
    }

    public static string? Line(string line) => line.Length > 700 ? "endless line"
        : line.Contains("<think") || line.Contains("<|im_") ? "leaked marks"
        : line.Length > 120 && Regex.IsMatch(line, @"(.{4,60}?)\1{4,}") ? "going in circles" : null;

    /// <summary>A single sentence gives six cards at most, a dense table many.</summary>
    public static int Ceiling(string body) => Math.Max(4 + StudyNote.Units(body).Count * 2, StudyNote.Size(body) / 3);
}
