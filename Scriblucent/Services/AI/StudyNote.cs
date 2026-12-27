using System.Text.RegularExpressions;

namespace Scriblucent.Services.AI;

/// <summary>A part of the note under one heading. Main: the main heading it stands under (its own, or one above it).</summary>
internal sealed record NoteSection(string Heading, string Body, int Level, string Main)
{
    public string Text => Heading.Length > 0 ? $"{new string('#', Level)} {Heading}\n{Body}" : Body;
    public int Size => StudyNote.Size(Body);
}

/// <summary>A note as AI reads it: Markdown, cut into the sections its headings make.</summary>
internal sealed class StudyNote
{
    private readonly List<string> _mains = [];

    public string Title { get; private init; } = "";
    public string Whole { get; private init; } = "";
    private string Typed { get; init; } = "";
    public IReadOnlyList<NoteSection> Sections { get; private init; } = [];

    /// <summary>The headings a mind map's main branches are made of; none when the note has no such headings.</summary>
    public IReadOnlyList<string> Mains => _mains;

    /// <summary>Words; in Chinese, Japanese and Korean two letters count as one.</summary>
    public static int Size(string text)
        => Regex.Matches(text, @"\S+").Count(m => !m.Value.Any(StudyText.IsCjk)) + text.Count(StudyText.IsCjk) / 2;

    /// <summary>A model's own marks, and what cannot be seen, never reach it from a note.</summary>
    public static string Clean(string markdown) => Regex.Replace(Regex.Replace(markdown.Replace("\r", ""),
        @"<\|[^|>\n]{0,40}\|>|</?think>|[\u200B-\u200F\u202A-\u202E\u2060-\u2064\uFEFF\u00AD]|[\p{Cc}-[\n\t]]", ""), @"\n{3,}", "\n\n").Trim();

    /// <summary>A piece of the note as the person typed it, without the letters given back to it.</summary>
    public string AsTyped(string piece) => Whole.IndexOf(piece, StringComparison.Ordinal) is >= 0 and var at ? Typed.Substring(at, piece.Length) : piece;

    /// <param name="markdown">"# Title" is its first line if it has one.</param>
    public static StudyNote Read(string markdown, LetterRepair? repair = null)
    {
        var typed = Clean(markdown);
        var clean = repair?.Mend(typed) ?? typed;
        var lines = clean.Split('\n').ToList();
        var title = "";
        if (lines[0].StartsWith("# ")) { title = lines[0][2..].Trim(); lines.RemoveAt(0); }
        static Match Heading(string line) => Regex.Match(line, @"^(#{1,6}) +(\S.*)$");

        // Main headings: the highest level that has at least two.
        var top = lines.Select(Heading).Where(m => m.Success).Select(m => (Level: m.Groups[1].Length, Text: m.Groups[2].Value.Trim()))
            .GroupBy(h => h.Level).Where(g => g.Select(h => h.Text).Distinct().Count() > 1).Select(g => g.Key).DefaultIfEmpty(0).Min();
        var sections = new List<NoteSection>();
        var note = new StudyNote { Title = title, Whole = clean, Typed = typed, Sections = sections };
        var (heading, main, level) = ("", title, 0);
        var body = new List<string>();
        void Flush()
        {
            var text = string.Join('\n', body).Trim();
            body.Clear();
            if (text.Length == 0) return;
            sections.Add(new(heading, text, level, main));
            if (!note._mains.Contains(main)) note._mains.Add(main);
        }
        foreach (var line in lines)
        {
            if (Heading(line) is not { Success: true } match) { body.Add(line); continue; }
            Flush();
            heading = match.Groups[2].Value.Trim();
            level = match.Groups[1].Length;
            if (level <= top) main = heading;
        }
        Flush();
        if (top == 0) note._mains.Clear();
        return note;
    }

    /// <summary>A list of short pairs (apple – obuolys) already is a set of cards: no model needed.
    /// Null when the section is anything else.</summary>
    public static List<(string Front, string Back)>? Pairs(NoteSection section)
    {
        var lines = section.Body.Split('\n').Select(Item).Where(line => line != "").ToList();
        var pairs = lines.Select(line => Regex.Match(line, @"^([^–—=|]{1,40}?)\s+[–—=-]\s+([^–—=|]{1,40})$"))
            .Where(m => m.Success && new[] { m.Groups[1].Value, m.Groups[2].Value }.All(side => Size(side) <= 4 && !Regex.IsMatch(side, @"[\p{N}.!?$]")))
            .Select(m => (m.Groups[1].Value.Trim(), m.Groups[2].Value.Trim())).ToList();
        return pairs.Count >= 4 && pairs.Count == lines.Count ? pairs : null;
    }

    private static string Item(string line) => line.Trim().TrimStart('-', '*', '•', ' ');

    // Parts

    /// <summary>Sections joined up to a size, never across a main heading unless both sides are small; one
    /// that is too long alone is cut between its paragraphs, a paragraph between its sentences.</summary>
    public static List<List<NoteSection>> Parts(IReadOnlyList<NoteSection> sections, int max)
    {
        if (sections.Count == 0) return [];
        if (sections.Sum(s => s.Size) <= max * 1.4) return [[.. sections]];
        var parts = new List<List<NoteSection>>();
        var current = new List<NoteSection>();
        int Sum() => current.Sum(s => s.Size);
        foreach (var section in sections.SelectMany(s => Cut(s, max)))
        {
            if (current.Count > 0 && (Sum() + section.Size > max || current[^1].Main != section.Main && Sum() >= max / 2)) { parts.Add(current); current = []; }
            current.Add(section);
        }
        if (parts.Count > 0 && Sum() < max / 4) parts[^1].AddRange(current); else parts.Add(current);
        return parts;
    }

    /// <summary>A section without headings of its own is cut where the words change most: between half a part
    /// and a whole one, the place whose two sides share least.</summary>
    private static IEnumerable<NoteSection> Cut(NoteSection section, int max)
    {
        if (section.Size <= max * 1.4) { yield return section; yield break; }
        var sentences = new Sentences(section.Body);
        var bits = section.Body.Split('\n').SelectMany(line => Size(line) <= max / 4 || line.StartsWith('|') ? [line + "\n"] : sentences.Of(line).Select(x => x + " ").Append("\n")).ToList();
        var size = bits.Select(Size).ToList();
        var stems = bits.Select(StudyText.TellingStems).ToList();
        HashSet<string> Near(int i, int step)
        {
            var near = new HashSet<string>();
            for (var n = 0; i >= 0 && i < bits.Count && n < max / 5; i += step) { near.UnionWith(stems[i]); n += size[i]; }
            return near;
        }
        // A table's column names go with every piece of it.
        string Columns(int i)
        {
            if (!bits[i].StartsWith('|')) return "";
            var first = i;
            while (first > 0 && bits[first - 1].StartsWith('|')) first--;
            return first == i ? "" : bits[first];
        }
        for (var from = 0; from < bits.Count;)
        {
            var best = bits.Count;
            if (size.Skip(from).Sum() > max * 1.4)
            {
                var low = double.MaxValue;
                var sum = size[from];
                for (var i = from + 1; i < bits.Count && (sum <= max || low == double.MaxValue); sum += size[i++])
                {
                    if (size[i] == 0 || sum < max / 2) continue;
                    // Rows of a table and points of a list stay together where they can; an empty line is a hint, not a proof.
                    var score = StudyText.Alike(Near(i - 1, -1), Near(i, 1)) + (Regex.IsMatch(bits[i], @"^\s*([|•*-]|\d+[.)])") ? .1 : 0)
                        - (bits[i - 1].Trim() == "" && bits[i - 1].Contains('\n') && i > 1 && bits[i - 2].EndsWith('\n') ? .05 : 0);
                    if (score < low) { low = score; best = i; }
                }
            }
            yield return section with { Body = (Columns(from) + string.Concat(bits.Skip(from).Take(best - from))).Trim() };
            from = best;
        }
    }

    // What the model is given

    /// <summary>A part that begins under a subheading still says which main heading it belongs to.</summary>
    public string Render(IEnumerable<NoteSection> part)
    {
        var main = Title;
        return (Title != "" ? $"# {Title}\n\n" : "") + string.Join("\n\n", part.Select(section =>
        {
            var above = section.Main != main && section.Main != section.Heading ? $"## {section.Main}\n\n" : "";
            main = section.Main;
            return above + section.Text;
        }));
    }

    /// <summary>For a mind map a table is a list: each row an idea, its columns the details.</summary>
    public string RenderFlat(IEnumerable<NoteSection> part) => Render(part.Select(s => s with { Body = Rows(s.Body) }));

    private static string Rows(string body)
    {
        var lines = new List<string>();
        string[]? columns = null;
        static string[] Cells(string line) => [.. line.Trim().Trim('|').Split('|').Select(c => c.Trim())];
        foreach (var line in body.Split('\n'))
        {
            if (!line.StartsWith('|')) { columns = null; lines.Add(line); continue; }
            if (Regex.IsMatch(line, @"^[|\s:\-]+$")) continue;
            if (columns is null) { columns = Cells(line); continue; }
            var cells = Cells(line);
            lines.Add($"- {columns[0]} {cells[0]}");
            for (var i = 1; i < Math.Min(cells.Length, columns.Length); i++)
                if (cells[i] != "") lines.Add($"  - {columns[i]}: {cells[i]}");
        }
        return string.Join('\n', lines);
    }

    /// <summary>Thirty museums one under another teach one thing, not thirty: five or more bare names in a row become one line.</summary>
    public static NoteSection Together(NoteSection section)
    {
        var lines = new List<string>();
        var run = new List<string>();
        void End() { lines.AddRange(run.Count >= 5 ? [string.Join("; ", run.Select(Item))] : run); run.Clear(); }
        foreach (var line in section.Body.Split('\n'))
        {
            var text = line.Trim();
            if (text.Length > 2 && Size(text) <= 8 && !Regex.IsMatch(text, @"[.!?:;,]$|\p{N}|[|=$→]| [-–—] ")) run.Add(line);
            else { End(); lines.Add(line); }
        }
        End();
        return section with { Body = string.Join('\n', lines) };
    }

    // Its smallest pieces

    /// <summary>What one card can come from: a sentence, a list item, a table row. Extra: the column names, or
    /// the "In 2011:" its list stands under. Line: which line it stands in. Head: the heading above.</summary>
    public readonly record struct Unit(string Text, string Extra, string Head, int Line);

    /// <param name="all">Every line there is to read, also what tells no facts: headings, column names, program code.</param>
    public static List<Unit> Units(string text, bool all = false)
    {
        var units = new List<Unit>();
        var sentences = new Sentences(text);
        string? columns = null;
        var (head, lead, number, code) = ("", "", 0, false);
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.Trim();
            number++;
            // Program code is there to be read, not a list of facts.
            if (line.StartsWith("```")) { code = !code; continue; }
            if (code)
            {
                if (all && line != "") units.Add(new(line, "", head, number));
                continue;
            }
            if (line.StartsWith('#'))
            {
                (head, lead) = (line.TrimStart('#').Trim(), "");
                if (all) units.Add(new(line, "", "", number));
            }
            if (line == "" || line.StartsWith('#')) { columns = null; continue; }
            if (line.StartsWith('|'))
            {
                if (Regex.IsMatch(line, @"^[|\s:\-]+$")) continue;
                if (columns is null)
                {
                    columns = line;
                    if (all) units.Add(new(line, "", head, number));
                    continue;
                }
                units.Add(new(line, columns, head, number));
                continue;
            }
            columns = null;
            if (line.EndsWith(':') && Size(line) <= 12) lead = line;
            else if (Size(line) > 12) lead = "";
            foreach (var sentence in sentences.Of(line, all ? 80 : Sentences.Long))
                if (all || StudyText.Stems(sentence).Count > 0) units.Add(new(sentence.Trim(), line == lead ? "" : lead, head, number));
        }
        return units;
    }

    /// <summary>The pieces nothing was said about yet, each with the one before it in the same line, so that
    /// "he" and "this" stay clear.</summary>
    public static (string Text, int Count) Unsaid(string body, HashSet<string> said)
        => Pick(body, unit => StudyText.TellingStems(unit.Text) is { Count: > 2 } telling && StudyText.Share(telling, said) < .6);

    /// <summary>The sections with only those pieces in them, each under the short line its paragraph or list
    /// begins with: many notes have such lines for headings, and "happens in the stroma" says nothing without.</summary>
    public List<NoteSection> Only(HashSet<string> texts)
        => [.. Sections.Select(section =>
        {
            var lines = section.Body.Split('\n');
            string Above(int line)
            {
                var first = line - 1;
                while (first > 0 && lines[first - 1].Trim() != "") first--;
                return first < line - 1 && !lines[first].StartsWith('|') && Size(lines[first]) <= 8 ? lines[first].Trim() : "";
            }
            return section with { Body = Pick(section.Body, unit => texts.Contains(unit.Text), Above).Text };
        }).Where(section => section.Body != "")];

    private static (string Text, int Count) Pick(string body, Func<Unit, bool> wanted, Func<int, string>? above = null)
    {
        var units = Units(body);
        var left = new List<string>();
        var (last, count) = (-1, 0);
        for (var i = 0; i < units.Count; i++)
        {
            if (!wanted(units[i])) continue;
            if (units[i].Extra != "" && (last < 0 || units[last].Extra == "")) left.Add(units[i].Extra);
            if (above?.Invoke(units[i].Line) is { Length: > 0 } heading && !left.Contains(heading)) left.Add(heading);
            if (i > 0 && last != i - 1 && units[i - 1].Line == units[i].Line) left.Add(units[i - 1].Text);
            left.Add(units[i].Text);
            last = i;
            count++;
        }
        return (string.Join('\n', left), count);
    }
}
