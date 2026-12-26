using System.Text.RegularExpressions;

namespace Scriblucent.Services.AI;

/// <summary>Quiz questions: F the fact, K the kind, Q the question, + right, - wrong. A question is finished
/// when the next one begins.</summary>
/// <param name="example">The prompt's example, whose own options have no place in anyone's quiz.</param>
internal sealed class QuizReader(NoteFinder finder, StudyChecks checks, int ceiling, string example) : IItemReader
{
    /// <summary>Statements may stand anywhere, but true and false take turns, so neither is the safe guess.
    /// Typed ones never stand in a row.</summary>
    public static string Form(int least) => $"""
        root ::= "NONE" | {string.Concat(Enumerable.Repeat("choice nl ", least))}(t | f)
        t ::= (typed nl)? (choice (nl t | nl typed)? | true (nl f | nl typed)?) "\n"*
        f ::= (typed nl)? (choice (nl f | nl typed)? | false (nl t | nl typed)?) "\n"*
        true ::= "F: " line "\nK: TRUE\nQ: " line
        false ::= "F: " line "\nK: FALSE\nQ: " line
        nl ::= "\n"+
        choice ::= "F: " line "\nK: " (one | several)
        one ::= "ONE\nQ: " line "\n+ " line "\n- " line "\n- " line ("\n- " line)?
        several ::= "SEVERAL\nQ: " line "\n+ " line "\n+ " line ("\n+ " line)? "\n- " line ("\n- " line)? ("\n- " line)?
        typed ::= "F: " line "\nK: TYPE\nQ: " line "\n+ " line
        line ::= [^\n |*] [^\n]*

        """.ReplaceLineEndings("\n");

    /// <summary>Answers that were taken out of questions that stayed, and why.</summary>
    public List<string> Trimmed { get; } = [];

    private readonly HashSet<string> _example = [.. example.Split('\n').Where(l => l.StartsWith("+ ") || l.StartsWith("- ")).Select(StudyText.Plain)];
    private readonly WritingWatch _watch = new(ceiling);
    private readonly List<string> _right = [], _wrong = [];
    private string _fact = "", _kind = "", _question = "";

    public Reading Line(string line)
    {
        if (WritingWatch.Line(line) is { } bad) return new(null, null, bad);
        line = line.Trim();
        if (line.Length < 3) return default;
        var rest = line[2..].Trim();
        switch (line[..2])
        {
            case "F:": var finished = End(); _fact = rest; return finished;
            case "K:": _kind = rest; break;
            case "Q:": _question = rest; break;
            case "+ ": _right.Add(rest); break;
            case "- ": _wrong.Add(rest); break;
        }
        return default;
    }

    public Reading End()
    {
        if (_kind is "TRUE" or "FALSE") _right.Add(_kind);
        if (_question == "" || _right.Count == 0) { Clear(); return default; }
        var about = $"{_kind} {_question} -> {string.Join("; ", _right)} / {string.Join("; ", _wrong)}";
        var fault = Check();
        var answer = string.Join("; ", _right);
        var stop = _watch.Take(fault);
        var reading = fault is null
            ? new Reading(new StudyItem(_question, answer, _fact, finder.Source(_fact, answer)) { Kind = _kind, Right = [.. _right], Wrong = [.. _wrong] }, null, stop)
            : new Reading(null, fault, stop, about);
        Clear();
        return reading;
    }

    private void Clear() { _fact = _kind = _question = ""; _right.Clear(); _wrong.Clear(); }

    private Fault? Check()
    {
        if (_kind is "TRUE" or "FALSE") // whether it is true, the exam tells
            return (_question.TrimEnd()[^1] is '?' or '？' or '؟' ? Fault.Form("a question, not a statement") : null)
                ?? checks.Outside(_fact, "") ?? (_kind == "TRUE" ? checks.Outside(_question, "") : null) ?? checks.Asked(_fact, "") ?? checks.Repeat(_question, _kind);

        // The same answer twice, "4" and "4 metams", goes; the question stays if enough are left.
        KeepOneOfEach(_right);
        _wrong.RemoveAll(w => _right.Any(r => IsSame(r, w)));
        KeepOneOfEach(_wrong);
        // "Worker bees" in a quiz on yeast: the example's own options.
        Drop(_wrong, w => _example.Contains(StudyText.Plain(w)), "from the example");
        // "etanolį ir CO2": a wrong answer the fact names side by side with the right one is right too.
        Drop(_wrong, w => !checks.IsFormula(w) && _right.Any(r => AreTogether(_fact, r, w) || AreTogether(finder.Source(_question, r), r, w)), "right as well");
        if (_kind == "SEVERAL")
        {
            // What its own fact names cannot safely be called wrong, and what the question already says is no
            // answer to it. The model likes to add one more "right" answer from another fact: only what this
            // fact itself names stays right.
            Drop(_wrong, w => IsSaid(w, _fact), "its fact names it");
            Drop(_right, r => IsSaid(r, _question), "the question says it");
            Drop(_right, r => !_fact.Contains(r, StringComparison.OrdinalIgnoreCase) && StudyText.Share(StudyText.TellingStems(r), StudyText.Stems(_fact)) < .6, "not in its fact");
            if (_right.Count < 2) return Fault.Form("too few right answers");
        }
        if (_right.Concat(_wrong).Any(x => x.Length > 120)) return Fault.Bad("long");
        if (_kind == "ONE" && _wrong.Count < 2 || _kind == "SEVERAL" && _wrong.Count < 1) return Fault.Form("too few wrong answers");
        if (_question.TrimEnd().EndsWith('.') && _kind == "ONE" || _question.Contains('[')) return Fault.Bad("a statement, not a question");
        if (_kind == "TYPE")
        {
            // "ATP and NADPH": whoever types the other one of a pair would be marked wrong.
            if (IsOneOfAList(_fact, _right[0], _question)) return Fault.Bad("one of a list");
            if (IsSaid(_right[0], _question)) return Fault.Bad("answer in question");
            if (_right[0].Split(' ').Length > 3 || _right[0].Length > 30) return Fault.Form("too long to type");
        }
        // Typed and several (the exam asks only the others): a right answer must follow from the fact the
        // model wrote first, or stand in the note's line the question is about.
        var fact = StudyText.Stems(_fact + " " + _question);
        if (_kind != "ONE" && _right.FirstOrDefault(r => StudyText.Share(StudyText.TellingStems(r), fact) < .5 && !_fact.Contains(r) && !finder.SameLine(_question, r)
                && !(checks.IsFormula(r) || StudyText.Formula(r).Length > 2 && StudyText.Formula(_fact).Contains(StudyText.Formula(r)))) is { } odd)
            return Fault.Bad($"does not follow from the fact: {odd}");
        return checks.Asked(_fact, string.Concat(_right)) ?? checks.Card(_question, string.Join(". ", _right));
    }

    private void Drop(List<string> from, Predicate<string> which, string why)
    {
        foreach (var answer in from.Where(x => which(x))) Trimmed.Add($"{why}: {_question} -> {(from == _right ? "+" : "-")} {answer} [{_fact}]");
        from.RemoveAll(which);
    }

    // "at²/2" and "a t^2" differ in signs only, so signs count here.
    private static string Key(string answer) => string.Concat(answer.ToLowerInvariant().Where(c => !char.IsWhiteSpace(c) && c is not ('.' or '$' or ',')));

    /// <summary>The same answer, or the same number with its unit written out only once.</summary>
    internal static bool IsSame(string a, string b)
    {
        if (Key(a) == Key(b)) return true;
        var (less, more) = a.Length < b.Length ? (a.Trim(), b.Trim()) : (b.Trim(), a.Trim());
        return Regex.IsMatch(less, @"^\p{N}[\p{N}.,]*$") && more.StartsWith(less, StringComparison.Ordinal) && Regex.IsMatch(more[less.Length..], @"^\s*[\p{L}%°]+\.?$");
    }

    /// <summary>Of the same answers the fuller one stays, in the first one's place.</summary>
    private static void KeepOneOfEach(List<string> answers)
    {
        for (var i = 0; i < answers.Count; i++)
            for (var j = answers.Count - 1; j > i; j--)
                if (IsSame(answers[i], answers[j])) { if (Key(answers[j]).Length > Key(answers[i]).Length) answers[i] = answers[j]; answers.RemoveAt(j); }
    }

    /// <summary>Both named in one list: only a comma or one little word ("and", "ir") stands between them.</summary>
    private static bool AreTogether(string line, string right, string wrong)
    {
        var words = StudyText.Tokens(line);
        List<int> At(string answer)
        {
            var telling = StudyText.TellingStems(answer);
            return [.. Enumerable.Range(0, words.Count).Where(i => StudyText.Has(telling, words[i].Stem))];
        }
        var (r, w) = (At(right), At(wrong));
        if (r.Count == 0 || w.Count == 0 || r.Intersect(w).Any() || StudyText.Share(StudyText.TellingStems(wrong), [.. words.Select(x => x.Stem)]) < 1) return false;
        bool Listed(int x, int y) => y - x == 1 && words[x].After.Contains(',') || y - x == 2 && words[x + 1].Length <= 3 && words[x + 1].After.Trim() == "";
        return r.Any(x => w.Any(y => Listed(Math.Min(x, y), Math.Max(x, y))));
    }

    /// <summary>The answer stands in its fact beside another thing the question does not name, with only one
    /// little word between.</summary>
    private static bool IsOneOfAList(string fact, string answer, string question)
    {
        var words = StudyText.Tokens(fact);
        var (said, asked) = (StudyText.TellingStems(answer), StudyText.Stems(question));
        var at = Enumerable.Range(0, words.Count).Where(i => StudyText.Has(said, words[i].Stem)).ToList();
        if (at.Count == 0 || answer.Any(char.IsDigit)) return false;
        bool Other(int i) => i >= 0 && i < words.Count && words[i].Length > 3 && !StudyText.Has(asked, words[i].Stem) && !StudyText.Has(said, words[i].Stem);
        bool Little(int i) => i >= 0 && i < words.Count && words[i].Length is 1 or 2 or 3 && words[i].After.Trim() == "";
        return Little(at[^1] + 1) && words[at[^1]].After.Trim() == "" && Other(at[^1] + 2)
            || Little(at[0] - 1) && at[0] > 1 && words[at[0] - 2].After.Trim() == "" && Other(at[0] - 2);
    }

    /// <summary>All of it is said there; the single letter counts too (vitamin A is not vitamin C).</summary>
    private static bool IsSaid(string answer, string where)
    {
        var (stems, there) = (StudyText.Stems(answer), StudyText.Stems(where));
        return StudyText.Share(StudyText.Telling(stems), there) >= 1 && stems.Where(x => x.Length == 1).All(there.Contains);
    }
}
