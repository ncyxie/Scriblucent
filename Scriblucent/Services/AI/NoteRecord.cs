using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;

namespace Scriblucent.Services.AI;

/// <summary>A sentence, point or row that says something it did not say before.</summary>
/// <param name="Was">The words of the one it was, small and bare; empty when it is new.</param>
/// <param name="Swaps">What stood in it, and what stands there now.</param>
internal sealed record NoteChange(StudyNote.Unit Unit, string Was, IReadOnlyList<(string[] Was, string Now)> Swaps);

/// <summary>What a note said when a set was made from it, kept in the set, and what it says beyond that now.
/// Code alone tells: moved text, other formatting, commas and a corrected letter are no change.</summary>
internal static partial class NoteRecord
{
    /// <summary>Shorter pieces ("yes", "12") stand by chance inside others.</summary>
    private const int TellingLength = 12;

    /// <summary>Its first line: anything else is no record.</summary>
    private const string Mark = "note 1";

    // A formula whole; a number with its fraction; a word; the signs that change what is said.
    [GeneratedRegex(@"\$\$?([^$]+)\$\$?|\p{N}+(?:[.,]\p{N}+)*|[\p{L}\p{Mn}]+|[%‰<>≤≥±≠≈→←]|(?<=^|[\s(|])[-−](?=\p{N})")]
    private static partial Regex Word { get; }

    // The address of a link or picture, and tags.
    [GeneratedRegex(@"(?<=\])\([^)\s]*\)|</?[a-zA-Z][^>]*>")]
    private static partial Regex Unread { get; }

    internal static string Readable(string text) => Unread.Replace(text, "");

    /// <summary>The words of a readable text, each as it is compared and where it stands.</summary>
    internal static List<(string Word, int At, int End)> WordsAt(string text) => [.. Word.Matches(text).Select(word => (Fold(word), word.Index, word.Index + word.Length))];

    private static string Fold(Match word)
    {
        var text = StudyText.Bare(word.Value.Normalize(NormalizationForm.FormKC).ToLowerInvariant());
        return word.Groups[1].Success ? string.Concat(text.Where(c => !char.IsWhiteSpace(c))) : text.Replace(',', '.').Replace('−', '-');
    }

    private static List<(StudyNote.Unit Unit, string[] Words)> Pieces(StudyNote note)
        => [.. StudyNote.Units(string.Join("\n", note.Sections.Select(section => section.Text))).Select(unit => (unit, WordsAt(Readable(unit.Text)).Select(word => word.Word).ToArray())).Where(piece => piece.Item2.Length > 0)];

    /// <summary>The note as it is now, to be kept.</summary>
    public static string Take(string markdown)
    {
        using var packed = new MemoryStream();
        using (var pack = new BrotliStream(packed, CompressionLevel.Optimal))
            pack.Write(Encoding.UTF8.GetBytes(string.Join('\n', Pieces(StudyNote.Read(markdown)).Select(piece => string.Join(' ', piece.Words)).Prepend(Mark))));
        return Convert.ToBase64String(packed.ToArray());
    }

    /// <summary>The sentences, points and rows that are new or say something else than then, in the note's order.
    /// None when the record cannot be read: nothing is claimed that is not known.</summary>
    public static List<NoteChange> Changed(string record, StudyNote note)
    {
        if (Read(record) is not { } old) return [];
        var keys = old.Select(words => string.Concat(words)).ToHashSet();
        // Sentences joined or parted anew still stand in it one after another.
        var whole = string.Concat(old.SelectMany(words => words));
        var byLength = old.ToLookup(words => words.Length);
        var pieces = Pieces(note);
        var changed = pieces.Where(piece =>
        {
            var key = string.Concat(piece.Words);
            return !keys.Contains(key) && !(key.Length >= TellingLength && whole.Contains(key, StringComparison.Ordinal))
                && !byLength[piece.Words.Length].Any(words => words.Zip(piece.Words).All(pair => pair.First == pair.Second || IsCorrected(pair.First, pair.Second)));
        }).ToList();
        if (changed.Count == 0) return [];
        // What a sentence was: the one most like it that does not stand in the note any more.
        var there = pieces.Select(piece => string.Concat(piece.Words)).ToHashSet();
        var gone = old.Where(words => !there.Contains(string.Concat(words))).ToList();
        return [.. changed.Select(piece =>
        {
            var words = StudyText.TellingStems(string.Join(' ', piece.Words));
            var was = gone.Select(old => (Words: old, Shared: Shared(StudyText.TellingStems(string.Join(' ', old)), words))).DefaultIfEmpty().MaxBy(x => x.Shared);
            return was.Shared < SameSentence ? new NoteChange(piece.Unit, "", []) : new(piece.Unit, string.Join(' ', was.Words), Swaps(was.Words, piece.Unit.Text));
        })];
    }

    /// <summary>Two sentences are one that was changed when so much of the shorter stands in the longer.</summary>
    private const double SameSentence = .6;

    private static double Shared(HashSet<string> a, HashSet<string> b) => a.Count < b.Count ? StudyText.Share(a, b) : StudyText.Share(b, a);

    /// <summary>The runs of words that gave place to others, between the words both sentences have.</summary>
    private static List<(string[] Was, string Now)> Swaps(string[] was, string text)
    {
        text = Readable(text);
        var now = WordsAt(text);
        var same = new int[was.Length + 1, now.Count + 1];
        for (var i = was.Length - 1; i >= 0; i--)
            for (var j = now.Count - 1; j >= 0; j--)
                same[i, j] = was[i] == now[j].Word ? same[i + 1, j + 1] + 1 : Math.Max(same[i + 1, j], same[i, j + 1]);
        var swaps = new List<(string[], string)>();
        for (int i = 0, j = 0; i < was.Length || j < now.Count;)
        {
            if (i < was.Length && j < now.Count && was[i] == now[j].Word) { i++; j++; continue; }
            var (fromWas, fromNow) = (i, j);
            while ((i < was.Length || j < now.Count) && !(i < was.Length && j < now.Count && was[i] == now[j].Word))
                if (j == now.Count || i < was.Length && same[i + 1, j] >= same[i, j + 1]) i++; else j++;
            if (i > fromWas && j > fromNow) swaps.Add((was[fromWas..i], text[now[fromNow].At..now[j - 1].End]));
        }
        return swaps;
    }

    private static List<string[]>? Read(string record)
    {
        try
        {
            using var text = new StreamReader(new BrotliStream(new MemoryStream(Convert.FromBase64String(record)), CompressionMode.Decompress), Encoding.UTF8);
            var lines = text.ReadToEnd().Split('\n');
            return lines[0] == Mark ? [.. lines.Skip(1).Select(line => line.Split(' '))] : null;
        }
        catch (Exception error) when (error is FormatException or InvalidDataException or InvalidOperationException) { return null; }
    }

    /// <summary>One letter put right, or two that had changed places. Never in numbers, formulas or short words,
    /// where one letter makes another word.</summary>
    private static bool IsCorrected(string was, string now)
    {
        if (Math.Min(was.Length, now.Length) < 4 || Math.Abs(was.Length - now.Length) > 1 || was[0] != now[0]) return false;
        if (!was.Concat(now).All(c => char.IsLetter(c) && !StudyText.IsCjk(c))) return false;
        if (StudyText.Distance(was, now) == 1) return true;
        if (was.Length != now.Length) return false;
        var at = Enumerable.Range(0, was.Length).Where(i => was[i] != now[i]).ToList();
        return at.Count == 2 && at[1] == at[0] + 1 && was[at[0]] == now[at[1]] && was[at[1]] == now[at[0]];
    }
}
