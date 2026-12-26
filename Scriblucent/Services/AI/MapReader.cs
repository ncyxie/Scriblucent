using System.Text.RegularExpressions;

namespace Scriblucent.Services.AI;

/// <summary>An idea of a mind map and what hangs under it.</summary>
internal sealed record MapIdea(string Text, IReadOnlyList<string> Details);

/// <summary>Ideas for one main branch; the branch itself is new when nothing came for it before.</summary>
internal sealed record MapBranch(string Name, IReadOnlyList<MapIdea> Ideas);

/// <summary>Mind maps: # a main branch, - an idea, two spaces and - a detail. A main branch is finished when the next begins.</summary>
/// <param name="seen">What the map says already, over all its parts.</param>
/// <param name="last">The last main branch asked for.</param>
internal sealed class MapReader(StudyChecks checks, HashSet<string> seen, string last)
{
    private const string Rest = "nl ::= \"\\n\"+\nline ::= [^\\n #*|-] [^\\n]*\n";

    /// <summary>A line break stands between lines, never after the last one, and a heading may stay empty:
    /// otherwise the model cannot end and goes in circles.</summary>
    /// <param name="more">Own topics may be too few, so the model may open another one at the end; the
    /// note's own headings are all there are.</param>
    public static string Form(IEnumerable<string> mains, bool more)
        => $"root ::= {string.Join(" nl ", mains.Select(main => $"\"# {main.Replace("\\", "\\\\").Replace("\"", "\\\"")}\" branch*"))}{(more ? " (nl \"# \" line branch+){0,8}" : "")} \"\\n\"*\n"
            + "branch ::= nl \"- \" line sub*\nsub ::= nl \"  - \" line\n" + Rest;

    public static string TopicForm(int parts) => $"root ::= \"NONE\" | topic (nl topic){{{(parts == 1 ? "2,11" : "0,7")}}} \"\\n\"*\ntopic ::= \"# \" line\n{Rest}";

    /// <summary>What was dropped, and why.</summary>
    public List<string> Dropped { get; } = [];

    /// <summary>The main branch being written.</summary>
    public string Main { get; private set; } = "";

    // Of the main branch being written. Own: a label the model chose itself.
    private readonly List<string> _said = [];
    private readonly List<(string Text, bool Own, List<string> Details)> _ideas = [];
    private WritingWatch _watch = new(400);
    private int _idle;
    private string _idea = "";
    private bool _skip, _own;

    /// <returns>The main branch this line finished, and why to stop.</returns>
    public (MapBranch? Finished, string? Stop) Line(string line)
    {
        if (WritingWatch.Line(line) is { } bad) return (null, bad);
        var text = line.Trim();
        if (text.Length < 3) return default;
        text = text[2..].Trim(' ', ':');
        if (line.StartsWith('#'))
        {
            var finished = End();
            (Main, _idea, _skip, _watch, _idle) = (text, "", false, new(400), 0);
            _said.Clear();
            return (finished, null);
        }
        var idea = line.StartsWith("- ");
        if (!idea && _skip) return default;
        // "(empty)" or "NONE": the model says there is nothing here.
        if (text == "NONE" || StudyText.IsAside(text)) { if (idea) _skip = true; return default; }

        var above = idea ? Main : _idea;
        var key = above + "/" + StudyText.Plain(text);
        // A label the model chose says nothing about the note, and the capitals of one (Causes, Timeline) are no names.
        Fault? fault;
        if (text.Length > 120) fault = Fault.Bad("long");
        else if (!seen.Add(key)) fault = Fault.Again("repeat");
        else
        {
            _said.Add(key);
            fault = StudyText.Plain(text) == StudyText.Plain(above) ? Fault.Again("repeat") : checks.Outside(idea || _own ? "" : _idea.ToLowerInvariant() + ".", text);
        }
        var own = idea && fault == StudyChecks.NotFromTheNote;
        if (own) fault = null;
        if (idea) (_idea, _own, _skip) = (text, own, fault is not null);
        if (fault is not null) Dropped.Add($"[{fault.Why}] {above} > {text}");
        else if (idea) _ideas.Add((text, own, []));
        else _ideas[^1].Details.Add(text);
        return (null, Stop(fault));
    }

    /// <summary>The last main branch, once the model has ended.</summary>
    public MapBranch? End()
    {
        // A label of the model's own stays only if something from the note hangs under it.
        var ideas = _ideas.Where(x => !x.Own || x.Details.Count > 0).Select(x => new MapIdea(x.Text, x.Details)).ToList();
        _ideas.Clear();
        return ideas.Count > 0 ? new(Main, ideas) : null;
    }

    /// <summary>The main branch being written went wrong: as if it had not been begun.</summary>
    public void Forget()
    {
        seen.ExceptWith(_said);
        _ideas.Clear();
    }

    // An idea told twice under one heading does not mean the headings after it have nothing to say.
    private string? Stop(Fault? fault)
    {
        _idle = fault is null ? 0 : _idle + 1;
        var stop = _watch.Take(fault);
        return stop == WritingWatch.UsedUp && Main != last && _idle < 12 ? null : stop;
    }
}

/// <summary>Puts a map in order branch by branch, so that nothing shown has to be taken back.</summary>
internal sealed class MapTidy
{
    private readonly List<string> _mains = [];
    private readonly HashSet<string> _finished = [], _said = [];
    private readonly Dictionary<string, List<MapIdea>> _moved = [];

    /// <summary>Main branches that will come.</summary>
    public void Expect(IEnumerable<string> mains) => _mains.AddRange(mains.Except(_mains));

    public IEnumerable<MapBranch> Finish(MapBranch branch)
    {
        Expect([branch.Name]);
        _finished.Add(branch.Name);
        var stay = new List<MapIdea>();
        foreach (var idea in (_moved.Remove(branch.Name, out var before) ? before : []).Concat(branch.Ideas))
        {
            // An idea with the name of a main branch is that branch: what is under it goes there.
            if (_mains.FirstOrDefault(main => StudyText.Plain(main) == StudyText.Plain(idea.Text)) is not { } home) { stay.Add(idea); continue; }
            var ideas = idea.Details.Select(x => new MapIdea(x, []));
            if (home == branch.Name) stay.AddRange(ideas);
            else if (!_finished.Contains(home)) (_moved.TryGetValue(home, out var there) ? there : _moved[home] = []).AddRange(ideas);
            else if (Keep(home, ideas) is { } more) yield return more;
        }
        if (Keep(branch.Name, stay) is { } kept) yield return kept;
    }

    /// <summary>What waited for a main branch that never came.</summary>
    public IEnumerable<MapBranch> End() => [.. _moved.Select(x => Keep(x.Key, x.Value)).OfType<MapBranch>()];

    private MapBranch? Keep(string main, IEnumerable<MapIdea> ideas)
    {
        // The same idea again under another heading, with nothing under it, says nothing new.
        var kept = ideas.Where(idea => _said.Add(StudyText.Plain(idea.Text)) || idea.Details.Count > 0).ToList();
        return kept.Count > 0 ? new(main, kept) : null;
    }
}
