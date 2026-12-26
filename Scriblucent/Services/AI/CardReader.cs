using System.Text.RegularExpressions;

namespace Scriblucent.Services.AI;

/// <summary>A question that passed its checks. Fact: the model's own sentence it is made from. Source: the note's.</summary>
internal sealed record StudyItem(string Question, string Answer, string Fact, string Source)
{
    /// <summary>ONE, SEVERAL, TRUE, FALSE or TYPE in a quiz, "" for a card.</summary>
    public string Kind { get; init; } = "";
    public IReadOnlyList<string> Right { get; init; } = [];
    public IReadOnlyList<string> Wrong { get; init; } = [];
}

/// <summary>What a finished line gave: an item to keep, or why one was dropped, and why to stop if so.</summary>
internal readonly record struct Reading(StudyItem? Kept, Fault? Dropped, string? Stop, string About = "");

/// <summary>Reads what the model writes, line by line, and decides at once about each finished item.</summary>
internal interface IItemReader
{
    Reading Line(string line);
    Reading End();
}

/// <summary>Flashcards: F the fact, Q the question, A the answer.</summary>
internal sealed class CardReader(NoteFinder finder, StudyChecks checks, int ceiling) : IItemReader
{
    private readonly WritingWatch _watch = new(ceiling);
    private string? _fact, _question;

    /// <summary>The form only: which lines a card has, never how many cards. It may end after any card.</summary>
    /// <param name="least">More cards it has to write after the first.</param>
    /// <param name="most">0: as many as it likes.</param>
    public static string Form(int least, int most = 0) => $"""
        root ::= "NONE" | card {string.Concat(Enumerable.Repeat("\"\\n\"+ card ", least))}("\n"+ card){(most > 0 ? $"{{0,{most - 1}}}" : "*")} "\n"*
        card ::= "F: " line "\n" "Q: " line "\n" "A: " line
        line ::= [^\n |*] [^\n]*

        """.ReplaceLineEndings("\n");

    public Reading Line(string line)
    {
        if (WritingWatch.Line(line) is { } bad) return new(null, null, bad);
        var match = Regex.Match(line.Trim().Trim('*'), @"^(F|Q|A)\**: ?\**(.*)$");
        if (!match.Success) return default;
        var text = match.Groups[2].Value.Trim();
        switch (match.Groups[1].Value)
        {
            case "F": (_fact, _question) = (text, null); return default;
            case "Q": _question = text; return default;
        }
        if (_fact is not { } fact || _question is not { } question) return default;
        (_fact, _question) = (null, null);
        var fault = checks.Card(question, text);
        var stop = _watch.Take(fault);
        return fault is null ? new(new StudyItem(question, text, fact, finder.Source(question, text)), null, stop) : new(null, fault, stop, $"{question} -> {text}");
    }

    public Reading End() => default;
}
