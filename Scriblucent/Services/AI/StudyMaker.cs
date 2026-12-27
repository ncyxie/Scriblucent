using System.Text.RegularExpressions;

namespace Scriblucent.Services.AI;

/// <param name="Form">A grammar: the only shape the answer can have.</param>
/// <param name="Letters">Each answer is one letter, and how much the model believes in each letter is wanted.</param>
internal sealed record StudyAsk(string Prompt, string Form, uint Seed, bool Letters = false);

/// <param name="Cut">It ended before the model was done, so its last line is missing.</param>
/// <param name="Picks">Answer by answer, the model's belief in A, B, C...</param>
internal sealed record StudyAnswer(bool Cut, IReadOnlyList<float[]> Picks);

internal interface IStudyModel
{
    /// <param name="line">Takes each finished line; false when no more are wanted. It may itself ask the model
    /// something meanwhile: this answer then waits.</param>
    Task<StudyAnswer> AskAsync(StudyAsk ask, Func<string, Task<bool>> line, CancellationToken cancel);
}

/// <summary>Makes a whole set out of one note. Everything handed over is finished: it is never changed or taken back.</summary>
internal sealed class StudyMaker(StudyNote note, IStudyModel model, uint seed, CancellationToken cancel)
{
    /// <summary>A small model writes best from a part this long, in words.</summary>
    private const int PartSize = 400;

    /// <summary>So many questions are checked at once.</summary>
    internal static int ExamSize = 5;

    private readonly string? _language = TextLanguage.EnglishName(TextLanguage.Of(note));

    /// <summary>What it is made from, when that is not the whole note.</summary>
    public IReadOnlyList<NoteSection>? Only { get; init; }
    private IReadOnlyList<NoteSection> Sections => Only ?? note.Sections;

    /// <summary>The main branches of the map it is for: a note without headings gives none.</summary>
    public IReadOnlyList<string>? Mains { get; init; }

    public Action<IReadOnlyList<StudyItem>> Items { get; init; } = _ => { };
    public Action<MapBranch> Branch { get; init; } = _ => { };

    /// <summary>What was dropped and why, for the diagnostics.</summary>
    public Action<string> Log { get; init; } = _ => { };

    public Task MakeAsync(StudyKind kind) => kind == StudyKind.Map ? MapAsync() : ItemsAsync(kind);

    // Cards and quizzes

    private sealed class Part(IReadOnlyList<NoteSection> sections, string body, Random mix)
    {
        public IReadOnlyList<NoteSection> Sections => sections;
        public string Body => body;

        /// <summary>Mixes the options of its questions.</summary>
        public Random Mix => mix;

        /// <summary>Not yet handed over.</summary>
        public List<StudyItem> Waiting { get; } = [];
    }

    private async Task ItemsAsync(StudyKind kind)
    {
        var quiz = kind == StudyKind.Quiz;
        var prompts = new StudyPrompts(kind, _language);
        var finder = new NoteFinder(note.Whole);
        var checks = new StudyChecks(note.Whole, finder);
        var said = new HashSet<string>();
        var kept = 0;

        var sections = Sections.ToList();
        if (!quiz)
            foreach (var section in Sections)
                if (StudyNote.Pairs(section) is { } pairs)
                {
                    Items([.. pairs.Select(x => new StudyItem(x.Front, x.Back, $"{x.Front} – {x.Back}", ""))]);
                    foreach (var (front, back) in pairs) said.UnionWith(StudyText.Stems($"{front} {back} {front} – {back}"));
                    kept += pairs.Count;
                    sections.Remove(section);
                }

        var parts = StudyNote.Parts(sections, PartSize).Select(x => new Part(x, note.Render(x.Select(StudyNote.Together)), new((int)seed))).ToList();
        foreach (var part in parts)
        {
            var before = kept;
            var few = Math.Max(1, StudyNote.Units(string.Join("\n", part.Sections.Select(x => x.Body))).Count / 5);
            await Ask(part, part.Body, seed);
            // Once more only when little came out; what is already good stays.
            if (kept - before < few) await Ask(part, part.Body, seed + 100, few - (kept - before));
            // Nothing at all from a note with several paragraphs: one of them may have put the model off (an
            // order to it, a joke), so each is asked alone.
            if (kept == before && Regex.Split(string.Join("\n\n", part.Sections.Select(s => s.Body)), @"\n\s*\n").Where(x => StudyNote.Units(x).Count > 0).ToList() is { Count: > 1 and < 9 } alone)
                foreach (var paragraph in alone) await Ask(part, note.Render([part.Sections[0] with { Body = paragraph }]), seed + 300);
            await HandOver(part, true);
        }

        // Where a good part was passed over, those sentences get one more chance, under their headings, and
        // never more cards than sentences.
        if (kept > 0)
            foreach (var part in parts)
            {
                var left = part.Sections.Select(s => (Section: s, Unsaid: StudyNote.Unsaid(s.Body, said))).Where(x => x.Unsaid.Count > 0).ToList();
                var (missed, all) = (left.Sum(x => x.Unsaid.Count), part.Sections.Sum(s => StudyNote.Units(s.Body).Count));
                if (missed < 2 || missed * 5 < all) continue;
                Log($"{missed} of {all} passed over");
                await Ask(part, note.Render(left.Select(x => StudyNote.Together(x.Section with { Body = x.Unsaid.Text }))), seed + 200, 0, missed);
                await HandOver(part, true);
            }

        async Task Ask(Part part, string body, uint seed, int least = 0, int limit = 0)
        {
            var most = WritingWatch.Ceiling(body);
            var questions = quiz ? new QuizReader(finder, checks, most, prompts.Made) : null;
            IItemReader reader = questions ?? (IItemReader)new CardReader(finder, checks, most);
            var count = 0;
            async Task<bool> Take(Reading reading)
            {
                if (reading.Dropped is { } fault) { count++; Log($"[{fault.Why}] {reading.About}"); }
                if (reading.Kept is { } item)
                {
                    count++;
                    kept++;
                    said.UnionWith(StudyText.Stems($"{item.Question} {item.Answer} {item.Fact}"));
                    part.Waiting.Add(item with { Source = note.AsTyped(item.Source) });
                    await HandOver(part, false);
                }
                if (reading.Stop is { } stop) Log($"stopped: {stop}");
                return reading.Stop is null && (!quiz || limit == 0 || count < limit);
            }
            var stopped = false;
            var answer = await model.AskAsync(new(prompts.Items(body), quiz ? QuizReader.Form(least) : CardReader.Form(least, limit), seed),
                async line => { stopped = !await Take(reader.Line(line)); return !stopped; }, cancel);
            if (!stopped && !answer.Cut) await Take(reader.End());
            foreach (var trimmed in questions?.Trimmed ?? []) Log(trimmed);
        }

        async Task HandOver(Part part, bool rest)
        {
            var asked = quiz ? part.Waiting.Where(x => x.Kind is "ONE" or "TRUE" or "FALSE").ToList() : [];
            if (part.Waiting.Count == 0 || quiz && !rest && asked.Count < ExamSize) return;
            var ready = part.Waiting.ToList();
            part.Waiting.Clear();
            foreach (var group in asked.Chunk(ExamSize))
                foreach (var (item, passed) in await Sit(part, prompts, group))
                {
                    var at = ready.IndexOf(item);
                    if (passed is null) ready.RemoveAt(at); else ready[at] = passed;
                }
            if (ready.Count > 0) Items(ready);
        }
    }

    /// <summary>The model sits its own quiz with the note before it. Where it leans to an answer that is meant
    /// to be wrong, that one may well be right too.</summary>
    /// <returns>Each question and what is left of it, null when it does not pass.</returns>
    private async Task<List<(StudyItem Item, StudyItem? Passed)>> Sit(Part part, StudyPrompts prompts, StudyItem[] quiz)
    {
        var options = quiz.Select(x => x.Kind == "ONE" ? x.Right.Concat(x.Wrong).OrderBy(_ => part.Mix.Next()).ToList() : ["TRUE", "FALSE"]).ToList();
        var text = string.Join("\n\n", quiz.Select((x, i) => $"{i + 1}. {x.Question}\n{string.Join("\n", options[i].Select((option, k) => $"{(char)('A' + k)}) {option}"))}"));
        var form = $"root ::= {string.Join(" \"\\n\" ", quiz.Select((_, i) => $"\"{i + 1}: \" [A-{(char)('A' + options[i].Count - 1)}]"))} \"\\n\"*\n";
        var answer = await model.AskAsync(new(prompts.Exam(part.Body, text), form, seed, true), _ => Task.FromResult(true), cancel);
        var results = new List<(StudyItem, StudyItem?)>();
        for (var i = 0; i < Math.Min(quiz.Length, answer.Picks.Count); i++)
        {
            var item = quiz[i];
            var belief = options[i].Zip(answer.Picks[i]).ToDictionary(x => x.First, x => x.Second);
            var wrong = item.Wrong.Where(x => belief[x] < .05).ToList();
            var passes = item.Kind == "ONE" ? belief[item.Right[0]] >= .5 && wrong.Count >= 2 : belief[item.Right[0]] >= .75;
            if (!passes) Log($"[it would answer otherwise itself] {item.Kind} {item.Question} -> {string.Join(" ", belief.Select(x => $"{x.Key}={x.Value:F2}"))}");
            results.Add((item, passes ? item with { Wrong = wrong } : null));
        }
        return results;
    }

    // Mind maps

    private async Task MapAsync()
    {
        var prompts = new StudyPrompts(StudyKind.Map, _language);
        var checks = new StudyChecks(note.Whole, new NoteFinder(note.Whole));
        var own = note.Mains.Count == 0;
        var parts = StudyNote.Parts(Sections, PartSize);
        var tidy = new MapTidy();
        tidy.Expect(note.Mains);
        var seen = new HashSet<string>();
        // Two or three facts need no topics: they hang on the note's own name.
        var few = own && Mains is null && note.Title != "" && note.Sections.Sum(s => StudyNote.Units(s.Body).Count) <= 3;
        void Show(MapBranch? branch)
        {
            foreach (var ready in branch is null ? [] : tidy.Finish(branch)) Branch(ready);
        }
        foreach (var part in parts)
        {
            // Without headings every part names its own topics: one list for the whole note is full before its
            // end, and the rest hangs where it does not belong.
            var mains = own ? Mains?.ToList() ?? await Topics(part) : part.Select(s => s.Main).Distinct().ToList();
            if (mains.Count == 0) continue;
            if (few) mains = [note.Title];
            tidy.Expect(mains);
            foreach (var attempt in new[] { seed, seed + 100 })
            {
                var reader = new MapReader(checks, seen, mains[^1]);
                string? stop = null;
                var answer = await model.AskAsync(new(prompts.Map(note.RenderFlat(part), mains, own), MapReader.Form(mains, own && !few), attempt), line =>
                {
                    (var finished, stop) = reader.Line(line);
                    Show(finished);
                    return Task.FromResult(stop is null);
                }, cancel);
                foreach (var dropped in reader.Dropped) Log(dropped);
                if (stop is null && answer.Cut) stop = "cut";
                if (stop is not null) Log($"stopped: {stop}");
                // Only what is still to come is asked again, and the branch it went wrong in.
                var again = stop is not (null or "cut" or WritingWatch.UsedUp) && attempt == seed;
                if (again) reader.Forget(); else Show(reader.End());
                var at = mains.IndexOf(reader.Main);
                if (stop is null || at < 0 || !again && at + 1 == mains.Count) break;
                mains = mains[(again ? at : at + 1)..];
            }
        }
        foreach (var left in tidy.End()) Branch(left);

        // One "nothing to learn" may be a slip, or a trick in the note: only the second one is believed.
        async Task<List<string>> Topics(List<NoteSection> part)
        {
            var topics = new List<string>();
            foreach (var attempt in new[] { seed, seed + 100 })
                if (topics.Count == 0)
                    await model.AskAsync(new(prompts.Topics(note.RenderFlat(part)), MapReader.TopicForm(parts.Count), attempt), line =>
                    {
                        if (line.StartsWith("# ") && line[2..].Trim() is { Length: > 0 } topic && !topics.Contains(topic)) topics.Add(topic);
                        return Task.FromResult(true);
                    }, cancel);
            return topics;
        }
    }
}
