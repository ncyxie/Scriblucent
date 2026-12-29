using System.IO;
using System.Reflection;

namespace Scriblucent.Services.AI;

internal enum StudyKind { Cards, Quiz, Map }

/// <summary>The prompts, with the language, an example and the note filled in. Their texts are in Prompts, one
/// file each; an example is a note, a line of ###, and what was made of it.</summary>
/// <param name="language">In English, as the prompts are; null when it is not known.</param>
internal sealed class StudyPrompts(StudyKind kind, string? language)
{
    private readonly bool _lithuanian = language == "Lithuanian";
    private string[]? _example;

    private string Name => kind switch { StudyKind.Cards => "cards", StudyKind.Quiz => "quiz", _ => "map" };
    private string[] Example => _example ??= Read($"{Name}.{(_lithuanian ? "lt" : "en")}").Trim().Split("\n###\n");

    /// <summary>What the example makes of its note.</summary>
    public string Made => Example[1];

    public string Items(string note) => Fill(Name, note);

    /// <param name="mains">The main branches to be filled.</param>
    /// <param name="own">The model named them itself, so it may add another.</param>
    public string Map(string note, IEnumerable<string> mains, bool own) => Fill(Name, note, ("{MAIN}",
        "- The main branches (#) are given: " + string.Join(", ", mains) + ". Where there is nothing to learn under one, go straight on to the next."
        + (own ? " What belongs under none of them gets a new main branch at the end; never put it under the last one." : "")));

    public string Topics(string note) => Fill("topics", note);

    public string Exam(string note, string quiz) => Fill("exam", note, ("{QUIZ}", quiz));

    private string Fill(string name, string note, params (string Key, string Value)[] more)
    {
        var text = Read(name).Replace("{LANG}", language ?? "the language of the note")
            .Replace("{EXNOTE}", Example[0]).Replace("{EXQUIZ}", Made).Replace("{EXTITLE}", _lithuanian ? "Bitės" : "Honeybees")
            .Replace("{EXTOPICS}", string.Join("\n", Made.Split('\n').Where(line => line.StartsWith('#'))));
        if (kind == StudyKind.Cards)
            text = text.Replace("{EXCARDSF}", string.Join("\n\n", Made.Split('\n').Select(line => line.Split('|')).Select(card => $"F: {card[2]}\nQ: {card[0]}\nA: {card[1]}")));
        foreach (var (key, value) in more) text = text.Replace(key, value);
        return text.Replace("{NOTE}", note); // last: what a note says is never taken for a place to fill
    }

    internal static string Read(string name)
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream($"Prompts/{name}.txt")!;
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd().Replace("\r", "");
    }
}
