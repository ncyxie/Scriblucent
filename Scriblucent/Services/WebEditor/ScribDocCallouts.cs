using System.Windows.Media;
using Scriblucent.Localization;

namespace Scriblucent.Services.WebEditor;

/// <summary>
/// Callout kinds as the page knows them (callout.ts): Obsidian's kinds and their other names, the
/// colour each is drawn in, and the name shown when a callout has no title of its own.
/// </summary>
internal static class ScribDocCallouts
{
    internal static readonly string[] Kinds = ["note", "abstract", "info", "todo", "tip", "success", "question", "warning", "failure", "danger", "bug", "example", "quote"];

    private static readonly Dictionary<string, string> Aliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["summary"] = "abstract", ["tldr"] = "abstract", ["hint"] = "tip", ["important"] = "tip", ["check"] = "success", ["done"] = "success",
        ["help"] = "question", ["faq"] = "question", ["caution"] = "warning", ["attention"] = "warning", ["fail"] = "failure", ["missing"] = "failure",
        ["error"] = "danger", ["cite"] = "quote",
    };

    /// <summary>A kind the page draws: one of <see cref="Kinds"/>, an alias of one, or a note.</summary>
    internal static string Kind(string? name)
    {
        var kind = (name ?? string.Empty).Trim().ToLowerInvariant();
        return Kinds.Contains(kind) ? kind : Aliases.TryGetValue(kind, out var alias) ? alias : "note";
    }

    /// <summary>The kind's colour (editor.css), for its title; its box is a tenth of it.</summary>
    internal static Color Color(string? kind) => Kind(kind) switch
    {
        "abstract" or "tip" => System.Windows.Media.Color.FromRgb(0, 175, 172),
        "info" or "todo" => System.Windows.Media.Color.FromRgb(8, 109, 221),
        "success" => System.Windows.Media.Color.FromRgb(8, 160, 70),
        "question" or "warning" => System.Windows.Media.Color.FromRgb(230, 118, 0),
        "failure" or "danger" or "bug" => System.Windows.Media.Color.FromRgb(225, 52, 60),
        "example" => System.Windows.Media.Color.FromRgb(120, 82, 238),
        "quote" => System.Windows.Media.Color.FromRgb(140, 140, 140),
        _ => System.Windows.Media.Color.FromRgb(68, 138, 255)
    };

    /// <summary>The kind's name in the app's language.</summary>
    internal static string Label(string? kind) => LocalizationService.GetString("Callout_" + Kind(kind));

    /// <summary>The callout's title, or its kind's name when it has none.</summary>
    internal static string Title(string? title, string? kind) => string.IsNullOrWhiteSpace(title) ? Label(kind) : title.Trim();
}
