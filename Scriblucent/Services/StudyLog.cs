using System.Globalization;
using System.IO;
using System.Text;

namespace Scriblucent.Services;

/// <summary>What an answer was given to: a card never studied before, one that was, or one only practiced.</summary>
internal enum StudiedAs { First, Repeat, Practice }

/// <param name="Day">The day it was for the person, wherever they are now.</param>
internal readonly record struct StudyAnswer(DateOnly Day, Guid Set, Guid Card, StudiedAs Kind, FlashcardReviewGrade Grade)
{
    public bool Known => Grade != FlashcardReviewGrade.Again;
}

/// <summary>
/// Every answer given while studying, a line each in a file beside the library that is only ever added
/// to. Read once, away from the window's thread, which also never waits for a line to be written: one
/// that could not be goes with the next.
/// </summary>
internal sealed class StudyLog
{
    internal const string FileName = "study-log.txt";
    private static readonly string[] Kinds = ["first", "repeat", "practice"];

    private readonly string _path;
    private readonly object _gate = new();
    private readonly List<StudyAnswer> _answers = [];
    private readonly StringBuilder _unwritten = new();
    private Task _work;

    internal StudyLog(string folder)
    {
        _path = Path.Combine(folder, FileName);
        _work = Task.Run(Read);
    }

    internal void Add(Guid set, Guid card, StudiedAs kind, FlashcardReviewGrade grade) => Add(DateTimeOffset.Now, set, card, kind, grade);

    internal void Add(DateTimeOffset at, Guid set, Guid card, StudiedAs kind, FlashcardReviewGrade grade)
    {
        lock (_gate)
        {
            _answers.Add(new(DateOnly.FromDateTime(at.DateTime), set, card, kind, grade));
            _unwritten.Append(CultureInfo.InvariantCulture, $"{at:yyyy-MM-ddTHH:mm:sszzz} {set:N} {card:N} {Kinds[(int)kind]} {(int)grade + 1}\n");
            Then(Append);
        }
    }

    /// <summary>The answers given, in one set or in all.</summary>
    internal IReadOnlyList<StudyAnswer> Answers(Guid? set = null)
    {
        Finish(TimeSpan.FromSeconds(2));
        lock (_gate) return [.. _answers.Where(answer => set is null || answer.Set == set)];
    }

    /// <summary>Forgets the answers given in one set, or in all.</summary>
    internal void Clear(Guid? set = null)
    {
        Finish(TimeSpan.FromSeconds(2));
        lock (_gate)
        {
            _answers.RemoveAll(answer => set is null || answer.Set == set);
            Then(() =>
            {
                Append();
                if (!File.Exists(_path)) return;
                var kept = set is null ? [] : File.ReadLines(_path).Where(line => Parse(line) is { } answer && answer.Set != set).ToList();
                AtomicFileWriter.WriteAllText(_path, string.Concat(kept.Select(line => line + "\n")));
            });
        }
    }

    /// <summary>Waits for what is under way. False when it took longer.</summary>
    internal bool Finish(TimeSpan limit)
    {
        Task work;
        lock (_gate) work = _work;
        return work.Wait(limit < TimeSpan.Zero ? TimeSpan.Zero : limit);
    }

    private void Then(Action work) => _work = _work.ContinueWith(_ =>
    {
        try { work(); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { CrashLog.Append("StudyLog", error); }
    }, TaskScheduler.Default);

    private void Read()
    {
        try
        {
            if (!File.Exists(_path)) return;
            var read = File.ReadLines(_path).Select(Parse).OfType<StudyAnswer>().ToList();
            lock (_gate) _answers.InsertRange(0, read);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { CrashLog.Append("StudyLog", error); }
    }

    private void Append()
    {
        string lines;
        lock (_gate) lines = _unwritten.ToString();
        if (lines.Length == 0) return;
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        using (var file = new FileStream(_path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read))
        {
            // A line cut off by a power failure stays alone.
            var cut = false;
            if (file.Length > 0) { file.Seek(-1, SeekOrigin.End); cut = file.ReadByte() != '\n'; }
            file.Write(Encoding.ASCII.GetBytes(cut ? "\n" + lines : lines));
        }
        lock (_gate) _unwritten.Remove(0, lines.Length);
    }

    /// <summary>A line of the file; null for one that is not whole.</summary>
    private static StudyAnswer? Parse(string line)
        => line.Split(' ') is [var at, var set, var card, var kind, [>= '1' and <= '4'] grade]
            && DateTimeOffset.TryParse(at, CultureInfo.InvariantCulture, DateTimeStyles.None, out var when)
            && Guid.TryParseExact(set, "N", out var setId) && Guid.TryParseExact(card, "N", out var cardId) && Array.IndexOf(Kinds, kind) is var known and >= 0
            ? new(DateOnly.FromDateTime(when.DateTime), setId, cardId, (StudiedAs)known, (FlashcardReviewGrade)(grade[0] - '1')) : null;
}
