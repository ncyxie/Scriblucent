using System.Text.Json.Serialization;
using Scriblucent.Services;

namespace Scriblucent.Models;

/// <summary>A document as it was at a moment: what its History lists and brings back.</summary>
public sealed class DocumentVersion
{
    public DateTime Timestamp { get; set; } = DateTime.UtcNow;
    [JsonIgnore]
    internal NoteText Text { get; private set; } = new(string.Empty);
    /// <summary>The version's text. It may have to be read from its file: ask once, and expect null
    /// when that file is missing or damaged.</summary>
    [JsonIgnore]
    public string? Content { get => Text.Read(); set => Text = new(value); }
    /// <summary>How the text is stored: in the note until it has a file, and always in an export.</summary>
    [JsonPropertyName("Content")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? StoredContent { get => Text.Inside; set { if (value is { Length: > 0 }) Text = new(value); } }
    /// <summary>The text's file in the library's history folder.</summary>
    [JsonPropertyName("File")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? StoredFile { get => Text.File; set { if (value is not null && string.IsNullOrEmpty(Text.Inside)) Text = new(null, value); } }
    /// <summary>Encoding of <see cref="Content"/>, as <see cref="NoteDocument.ContentFormat"/>.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Format { get; set; }
    /// <summary>The title and tags it had; null in a version from before they were kept.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Title { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? Tags { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<NoteImageAttachment>? Images { get; set; }
    public List<NoteFileAttachment>? Attachments { get; set; }
    /// <summary>The pictures and sounds a flashcard set's version names, by file name.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<string>? Files { get; set; }

    /// <summary>A copy that shares the text.</summary>
    internal DocumentVersion Clone() => (DocumentVersion)MemberwiseClone();
}
