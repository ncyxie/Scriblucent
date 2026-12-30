using System.Globalization;
using System.IO;
using System.Text;

namespace Scriblucent.Services.Import;

/// <summary>
/// The YAML block at the top of a Markdown note (Obsidian's "properties"): the subset notes use,
/// which is scalars, inline lists, dash lists and block text. Anything deeper is kept as text.
/// </summary>
internal static class MarkdownFrontMatter
{
    internal sealed record Property(string Key, IReadOnlyList<string> Values);

    /// <summary>The properties and the Markdown after them; without a front matter block, none and all of it.</summary>
    internal static (List<Property> Properties, string Body) Split(string text)
    {
        var start = text.StartsWith('﻿') ? 1 : 0;
        var lines = new List<string>();
        var position = start;
        if (!NextLine(text, ref position, out var first) || first.TrimEnd() != "---") return ([], text[start..]);
        while (NextLine(text, ref position, out var line))
        {
            var trimmed = line.TrimEnd();
            if (trimmed is "---" or "...") return (Parse(lines), text[position..]);
            lines.Add(line);
        }
        return ([], text[start..]);
    }

    private static bool NextLine(string text, ref int position, out string line)
    {
        if (position >= text.Length) { line = string.Empty; return false; }
        var end = text.IndexOf('\n', position);
        var next = end < 0 ? text.Length : end + 1;
        line = text[position..(end < 0 ? text.Length : end)].TrimEnd('\r');
        position = next;
        return true;
    }

    private static List<Property> Parse(List<string> lines)
    {
        var properties = new List<Property>();
        for (var i = 0; i < lines.Count; i++)
        {
            var line = lines[i];
            if (line.Length == 0 || char.IsWhiteSpace(line[0]) || line.TrimStart().StartsWith('#')) continue;
            var colon = KeyEnd(line);
            if (colon <= 0) continue;
            var key = Unquote(line[..colon].Trim());
            var rest = line[(colon + 1)..].Trim();
            var values = new List<string>();
            if (rest.Length == 0)
            {
                // A dash list, or nested lines kept as text.
                var nested = new List<string>();
                while (i + 1 < lines.Count && (lines[i + 1].Length == 0 || char.IsWhiteSpace(lines[i + 1][0]) || lines[i + 1].StartsWith('-')))
                {
                    var item = lines[++i].Trim();
                    if (item.Length == 0) continue;
                    if (item == "-" || item.StartsWith("- ", StringComparison.Ordinal)) values.Add(Unquote(item[1..].Trim()));
                    else nested.Add(item);
                }
                if (nested.Count > 0) values.Add(string.Join(", ", nested));
            }
            else if (rest.StartsWith('[') && rest.EndsWith(']')) values.AddRange(SplitInline(rest[1..^1]));
            else if (rest[0] is '|' or '>')
            {
                var block = new List<string>();
                while (i + 1 < lines.Count && (lines[i + 1].Length == 0 || char.IsWhiteSpace(lines[i + 1][0]))) block.Add(lines[++i].Trim());
                values.Add(string.Join(rest[0] == '|' ? "\n" : " ", block).Trim());
            }
            else values.Add(Unquote(StripComment(rest)));
            properties.Add(new Property(key, values.Where(v => v.Length > 0).ToList()));
        }
        return properties;
    }

    // A key ends at the first colon followed by a space or the line's end, outside quotes.
    private static int KeyEnd(string line)
    {
        char quote = '\0';
        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (quote != '\0') { if (c == quote) quote = '\0'; continue; }
            if (c is '"' or '\'' && i == 0) { quote = c; continue; }
            if (c == ':' && (i + 1 == line.Length || line[i + 1] == ' ' || line[i + 1] == '\t')) return i;
        }
        return -1;
    }

    private static IEnumerable<string> SplitInline(string text)
    {
        var current = new StringBuilder();
        char quote = '\0';
        foreach (var c in text)
        {
            if (quote != '\0') { if (c == quote) quote = '\0'; current.Append(c); continue; }
            if (c is '"' or '\'') { quote = c; current.Append(c); continue; }
            if (c == ',') { yield return Unquote(current.ToString().Trim()); current.Clear(); continue; }
            current.Append(c);
        }
        if (current.Length > 0) yield return Unquote(current.ToString().Trim());
    }

    private static string StripComment(string value)
    {
        if (value.StartsWith('"') || value.StartsWith('\'')) return value;
        var hash = value.IndexOf(" #", StringComparison.Ordinal);
        return hash < 0 ? value : value[..hash].TrimEnd();
    }

    private static string Unquote(string value)
    {
        if (value.Length >= 2 && value[0] == '"' && value[^1] == '"')
            return value[1..^1].Replace("\\\"", "\"", StringComparison.Ordinal).Replace("\\\\", "\\", StringComparison.Ordinal);
        if (value.Length >= 2 && value[0] == '\'' && value[^1] == '\'') return value[1..^1].Replace("''", "'", StringComparison.Ordinal);
        return value;
    }

    private static readonly string[] CreatedKeys = ["created", "date created", "created at", "created_at", "creation date", "date"];
    private static readonly string[] ModifiedKeys = ["updated", "modified", "last modified", "date modified", "updated at", "updated_at", "modified_at"];

    internal static DateTime? Created(IEnumerable<Property> properties) => Date(properties, CreatedKeys);
    internal static DateTime? Modified(IEnumerable<Property> properties) => Date(properties, ModifiedKeys);

    private static DateTime? Date(IEnumerable<Property> properties, string[] keys)
    {
        foreach (var key in keys)
            foreach (var property in properties)
                if (string.Equals(property.Key, key, StringComparison.OrdinalIgnoreCase) && property.Values.Count > 0
                    && DateTime.TryParse(property.Values[0].Trim('[', ']'), CultureInfo.InvariantCulture, DateTimeStyles.AssumeLocal | DateTimeStyles.AllowWhiteSpaces, out var date))
                    return date;
        return null;
    }

    /// <summary>The note's own properties: those the import reads into the note itself are left out.</summary>
    internal static bool IsReadIntoNote(string key)
        => key.ToLowerInvariant() is "tags" or "tag" or "aliases" or "alias" or "cssclasses" or "cssclass" or "position"
            || CreatedKeys.Contains(key.ToLowerInvariant()) || ModifiedKeys.Contains(key.ToLowerInvariant());

    internal static IEnumerable<string> Tags(IEnumerable<Property> properties)
        => Values(properties, "tags", "tag").SelectMany(value => value.Split([',', ' '], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .Select(tag => tag.TrimStart('#')).Where(tag => tag.Length > 0);

    /// <summary>Tags that may hold spaces, as Notion's do.</summary>
    internal static IEnumerable<string> TagNames(IEnumerable<Property> properties)
        => Values(properties, "tags").SelectMany(value => value.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

    internal static IEnumerable<string> Aliases(IEnumerable<Property> properties)
        => Values(properties, "aliases", "alias").Where(alias => alias.Length > 0);

    private static IEnumerable<string> Values(IEnumerable<Property> properties, params string[] keys)
        => properties.Where(p => keys.Contains(p.Key, StringComparer.OrdinalIgnoreCase)).SelectMany(p => p.Values);
}
