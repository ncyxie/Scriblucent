namespace Scriblucent.Models;

/// <summary>Appearance only. A heading's level and any inline formatting stay in the note.</summary>
public sealed record NoteHeadingStyle
{
    public string? FontFamily { get; init; }
    public int SizePercent { get; init; }
    public bool Bold { get; init; } = true;
    public bool Italic { get; init; }
    public bool Underline { get; init; }
    public string? Color { get; init; }

    private static readonly NoteHeadingStyle[] Defaults = new[] { 160, 135, 115, 105, 100, 90 }
        .Select(percent => new NoteHeadingStyle { SizePercent = percent }).ToArray();

    internal static NoteHeadingStyle Default(int level) => Defaults[level - 1];

    internal NoteHeadingStyle Validated(int level) => this with
    {
        FontFamily = string.IsNullOrWhiteSpace(FontFamily) || FontFamily.Length > 128 ||
            FontFamily.Any(c => char.IsControl(c) || c is '"' or '\\' or '/' or ':') ? null : FontFamily,
        SizePercent = SizePercent is >= 50 and <= 300 ? SizePercent : Default(level).SizePercent,
        Color = Color is { Length: 7 } && Color[0] == '#' && Color.Skip(1).All(Uri.IsHexDigit) ? Color : null
    };
}
