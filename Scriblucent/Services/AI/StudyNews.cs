using System.Text.RegularExpressions;

namespace Scriblucent.Services.AI;

/// <summary>A card, a question or a branch of a set, as it is compared with its note.</summary>
/// <param name="Item">Of a branch only the answer: its text.</param>
/// <param name="Above">The branch it stands under, if it is not a main one.</param>
internal sealed record SetPiece(Guid Id, StudyItem Item, string Above = "");

/// <summary>Something to look at after the note changed.</summary>
/// <param name="Old">The piece that no longer fits the note; null when this is new.</param>
/// <param name="Item">What the note says now.</param>
internal sealed record StudyUpdate(SetPiece? Old, StudyItem Item);

/// <summary>New ideas for a map.</summary>
/// <param name="Under">The branch they belong under; null when <paramref name="Main"/> is to be made for them.</param>
internal sealed record MapNews(Guid? Under, string Main, IReadOnlyList<MapIdea> Ideas);

/// <summary>Sorts what AI makes from the changed parts of a note against the set that is there: what the set
/// already says is left out, what answers a question of the set otherwise is put against it, the rest is new.</summary>
internal sealed partial class StudyNews(IReadOnlyList<SetPiece> set, IReadOnlyList<NoteChange> changes)
{
    /// <summary>So much of a piece stands in the sentence it was made from.</summary>
    private const double FromIt = .6;
    /// <summary>Two questions about the same.</summary>
    private const double SameQuestion = .5;
    /// <summary>So much of it is said already.</summary>
    private const double SaidIt = .8;

    /// <summary>The words each changed sentence did not have; all of them when it is new.</summary>
    private readonly List<(NoteChange Change, HashSet<string> Words, HashSet<string> Added)> _changes = [.. changes.Select(change => (change, Telling(change.Unit.Text), Telling(change.Unit.Text).Except(Was(change)).ToHashSet()))];
    private readonly HashSet<Guid> _outdated = [];
    private readonly List<StudyItem> _given = [];

    /// <summary>Changed sentences that nothing was made of: worth a second try.</summary>
    public List<NoteChange> Missed()
        => [.. _changes.Where(x => x.Added.Count > 1 && !_given.Any(given => Telling(Said(given)) is var said && x.Added.Any(word => StudyText.Has(said, word)))).Select(x => x.Change)];

    /// <summary>Pieces whose very words were changed in the note need no AI: they change the same way.</summary>
    public List<StudyUpdate> Outdated()
    {
        var found = new List<StudyUpdate>();
        foreach (var piece in set)
            foreach (var change in changes.Where(change => change.Swaps.Count > 0 && ComesFrom(piece, change)))
            {
                if (Changed(piece.Item, change) is not { } now) continue;
                found.Add(new(piece, now));
                _outdated.Add(piece.Id);
                break;
            }
        _given.AddRange(found.Select(update => update.Item));
        return found;
    }

    private static StudyItem? Changed(StudyItem item, NoteChange change)
    {
        string Swapped(string text) => change.Swaps.Aggregate(text, (text, swap) => Swap(text, swap.Was, swap.Now));
        var now = item with { Question = Swapped(item.Question), Answer = Swapped(item.Answer), Fact = Swapped(item.Fact), Right = [.. item.Right.Select(Swapped)], Source = change.Unit.Text };
        // The false "It is 7 m long" is true once the note says so.
        if (item.Kind == "FALSE" && now.Question == item.Question && change.Swaps.Any(swap => Holds(item.Question, swap.Now))) now = now with { Kind = "TRUE", Answer = "TRUE", Right = ["TRUE"] };
        // What was a wrong answer is the right one now, and the other way round.
        now = now with { Wrong = [.. item.Wrong.Select(wrong => now.Right.Any(right => QuizReader.IsSame(right, wrong)) ? item.Right.Except(now.Right).FirstOrDefault(wrong) : wrong)] };
        return now.Question == item.Question && now.Answer == item.Answer && now.Fact == item.Fact && now.Kind == item.Kind ? null : now;
    }

    /// <summary>What a made piece is to the set; null when it says nothing the set does not say.</summary>
    public StudyUpdate? Sort(StudyItem item)
    {
        var (all, answer) = (Telling(Said(item)), Telling(Answer(item)));
        var added = _changes.Where(x => x.Change.Unit.Text.Contains(item.Source, StringComparison.Ordinal)).SelectMany(x => x.Added).Where(word => StudyText.Has(all, word)).ToHashSet();
        if (_given.Any(Says) || set.Any(piece => !_outdated.Contains(piece.Id) && Says(piece.Item))) return null;
        // It answers a question of the set otherwise, and the sentence that one came from is gone.
        var old = set.Where(piece => !_outdated.Contains(piece.Id) && changes.Any(change => change.Was != "" && change.Unit.Text.Contains(item.Source, StringComparison.Ordinal) && ComesFrom(piece, change)
                && StudyText.Share(Telling(Answer(piece.Item)), Telling(change.Unit.Text)) < 1))
            .Select(piece => (Piece: piece, Alike: StudyText.Alike(Telling(piece.Item.Question), Telling(item.Question)))).DefaultIfEmpty().MaxBy(x => x.Alike);
        var update = new StudyUpdate(old.Alike >= SameQuestion ? old.Piece : null, item);
        // Its sentence changed, but this stood in it before: the set went without it, and it is not new.
        if (update.Old is null && added.Count == 0) return null;
        if (update.Old is { } outdated) _outdated.Add(outdated.Id);
        _given.Add(item);
        return update;

        bool Says(StudyItem other)
            => Telling(Said(other)) is var said && (answer.Count == 0 || StudyText.Share(answer, said) == 1)
                && (StudyText.Share(all, said) >= SaidIt || added.All(word => StudyText.Has(said, word)) || IsAskedAgain(other));

        // The same answer to nearly the same question: "take place" for "occur" is no news.
        bool IsAskedAgain(StudyItem other)
            => answer.Count > 0 && !answer.Overlaps(added) && answer.SetEquals(Telling(Answer(other))) && StudyText.Share(Telling(other.Question), Telling(item.Question)) >= SameQuestion;
    }

    /// <summary>What of a made branch the map does not have, each idea where it belongs.</summary>
    public List<MapNews> Sort(MapBranch branch)
    {
        bool IsNew(string text, string above)
        {
            var words = Telling(text);
            // Something its sentence did not say before, and not one stray word of it.
            if (!_changes.Any(x => words.Any(word => StudyText.Has(x.Added, word)) && StudyText.Share(words, x.Words) >= FromIt)) return false;
            var isSaid = set.Any(piece => StudyText.Share(words, Telling($"{piece.Above} {piece.Item.Answer}")) >= SaidIt) || _given.Any(given => StudyText.Share(words, Telling(Said(given))) >= SaidIt);
            if (!isSaid) _given.Add(new(above, text, "", ""));
            return !isSaid;
        }
        SetPiece? Find(string text, string? above) => set.FirstOrDefault(piece => StudyText.Plain(piece.Item.Answer) == StudyText.Plain(text) && (above is null || StudyText.Plain(piece.Above) == StudyText.Plain(above)));

        var main = Find(branch.Name, "") ?? Find(branch.Name, null);
        var (news, own) = (new List<MapNews>(), new List<MapIdea>());
        foreach (var idea in branch.Ideas)
        {
            var isNew = IsNew(idea.Text, branch.Name);
            var details = idea.Details.Where(detail => IsNew(detail, idea.Text)).ToList();
            if (Find(idea.Text, branch.Name) is { } there) { if (details.Count > 0) news.Add(new(there.Id, branch.Name, [.. details.Select(detail => new MapIdea(detail, []))])); }
            else if (isNew || details.Count > 0) own.Add(new(idea.Text, details));
        }
        if (own.Count > 0) news.Insert(0, new(main?.Id, branch.Name, own));
        return news;
    }

    /// <summary>A statement says what is so in its explanation.</summary>
    private static string Said(StudyItem item) => IsStatement(item) ? item.Fact == "" ? item.Question : item.Fact : $"{item.Question} {item.Answer}";
    private static string Answer(StudyItem item) => IsStatement(item) ? "" : item.Answer;
    private static bool IsStatement(StudyItem item) => item.Kind is "TRUE" or "FALSE";

    private static bool ComesFrom(SetPiece piece, NoteChange change)
        => Telling($"{piece.Above} {Said(piece.Item)}") is var said && (StudyText.Share(said, Was(change)) >= FromIt || StudyText.Share(Telling(change.Was), said) >= FromIt);

    /// <summary>It is kept in small letters, so its short words count too: one may be "ATP".</summary>
    private static HashSet<string> Was(NoteChange change) => [.. Telling(change.Was), .. change.Was.Split(' ')];

    private static HashSet<string> Telling(string text)
    {
        var words = StudyText.TellingStems(text);
        words.RemoveWhere(word => word.All(char.IsDigit));
        foreach (var number in StudyText.Numbers(text)) words.Add("#" + number);
        foreach (Match name in ShortName().Matches(text)) words.Add(name.Value.ToLowerInvariant());
        return words;
    }

    [GeneratedRegex(@"(?<![\p{L}\p{N}])\p{Lu}[\p{Lu}\p{N}]{1,2}(?![\p{L}\p{N}])")] private static partial Regex ShortName(); // ATP, CO2, C4

    private static bool Holds(string text, string words) => Swap(text, [.. NoteRecord.WordsAt(words).Select(word => word.Word)], "") != text;

    private static string Swap(string text, string[] was, string now)
    {
        var words = NoteRecord.WordsAt(text);
        for (var i = 0; i + was.Length <= words.Count; i++)
            if (words.Skip(i).Take(was.Length).Select(word => word.Word).SequenceEqual(was))
                return text[..words[i].At] + now + text[words[i + was.Length - 1].End..];
        return text;
    }
}
