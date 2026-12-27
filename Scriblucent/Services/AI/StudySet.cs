namespace Scriblucent.Services.AI;

/// <summary>Something to look at after the note changed: a piece of the set, or a new branch for a map.</summary>
internal sealed record StudyFinding(StudyUpdate? Update, MapNews? Branch = null)
{
    /// <summary>One more; ideas for a main branch that is not there yet come as one, the branch with all of them.</summary>
    public static void Join(List<StudyFinding> found, StudyFinding more)
    {
        var at = more.Branch is { Under: null, Main: var main } ? found.FindIndex(x => x.Branch is { Under: null } branch && branch.Main == main) : -1;
        if (at < 0) found.Add(more);
        else found[at] = found[at] with { Branch = found[at].Branch! with { Ideas = [.. found[at].Branch!.Ideas, .. more.Branch!.Ideas] } };
    }
}

/// <summary>A set as it is, and what its note said when it was made (see <see cref="NoteRecord"/>).</summary>
/// <param name="Mains">The main branches of a map.</param>
internal sealed record StudySet(string Record, IReadOnlyList<SetPiece> Pieces, IReadOnlyList<string>? Mains = null)
{
    /// <summary>AI reads only what the note says otherwise now, and only what the set does not say yet is told.</summary>
    public async Task LookAsync(StudyKind kind, StudyNote note, IStudyModel model, uint seed, Action<StudyFinding> found, Action<string> log, CancellationToken stop)
    {
        var changes = NoteRecord.Changed(Record, note);
        if (changes.Count == 0) return;
        var news = new StudyNews(Pieces, changes);
        foreach (var update in news.Outdated()) found(new(update));
        // What nothing was made of the first time is asked for once more.
        for (var again = 0u; again < 2 && changes.Count > 0; again++, changes = news.Missed())
            await new StudyMaker(note, model, seed + again, stop)
            {
                Only = note.Only([.. changes.Select(change => change.Unit.Text)]), Mains = Mains, Log = log,
                Items = items => { foreach (var item in items) if (news.Sort(item) is { } update) found(new(update)); },
                Branch = branch =>
                {
                    foreach (var more in news.Sort(branch))
                        if (more.Under is null) found(new(null, more));
                        else foreach (var idea in more.Ideas) found(new(null, more with { Ideas = [idea] }));
                }
            }.MakeAsync(kind);
    }
}
