namespace Scriblucent.Models;

public class NoteDocument : Services.ITreeItem
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public Guid? ParentNoteId { get; set; }
    public Guid? GroupId { get; set; }
    public string Title { get; set; } = string.Empty;
    /// <summary>The text, shared by every copy of the note. Once saved it lives in a file of its own.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    internal Services.NoteText Text { get; set; } = new(string.Empty);
    /// <summary>The note's text. It may have to be read from its file, and is empty when that file is
    /// lost or damaged: <see cref="Services.NoteText.Read"/> tells which.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string Content { get => Text.Read(kept: true) ?? string.Empty; set => Text = new(value ?? string.Empty); }
    /// <summary>How the text is stored: in the note until it has a file, and always in an export.</summary>
    [System.Text.Json.Serialization.JsonInclude, System.Text.Json.Serialization.JsonPropertyName("Content")]
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    internal string? StoredContent { get => Text.Inside; set { if (value is not null) Text = new(value); } }
    /// <summary>The text's file in the library's text folder.</summary>
    [System.Text.Json.Serialization.JsonInclude, System.Text.Json.Serialization.JsonPropertyName("ContentFile")]
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    internal string? StoredContentFile { get => Text.File; set { if (value is not null && string.IsNullOrEmpty(Text.Inside)) Text = new(null, value); } }
    /// <summary>The length of the text in that file, so that a long note is known without opening it. After the file: setting that makes the text anew.</summary>
    [System.Text.Json.Serialization.JsonInclude, System.Text.Json.Serialization.JsonPropertyName("ContentLength")]
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    internal int? StoredContentLength { get => Text.File is null ? null : Text.KnownLength; set => Text.KnownLength = value; }
    /// <summary>How <see cref="Content"/> is encoded: null for the RichTextBox formats (Base64
    /// XamlPackage or RTF, or plain text), <c>scribdoc/1</c> for the web editor's JSON.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? ContentFormat { get; set; }
    /// <summary>Original imported content fingerprint, retained through format migration.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? SourceContentHash { get; set; }
    /// <summary>Legacy cached excerpt. Current saves store the versioned <see cref="CardPreview"/> instead.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? SearchablePreview { get; set; }
    public NotePreviewSnapshot? CardPreview { get; set; }
    public double? PreviewLayoutWidth { get; set; }
    public List<NoteImageAttachment> Images { get; set; } = new();
    public List<NoteFileAttachment> Attachments { get; set; } = new();
    public List<string> Tags { get; set; } = new();
    public string FontFamily { get; set; } = "Calibri";
    public double FontSize { get; set; } = 14;
    /// <summary>List step for this note, in device-independent pixels. Null until the note
    /// is created or saved, so older notes keep using the default template until then.</summary>
    public double? IndentSize { get; set; }
    public bool? IsEditorFontPanelOpen { get; set; }
    public bool? IsEditorTagsPanelOpen { get; set; }
    public bool? IsWordWrapEnabled { get; set; }
    /// <summary>When true, this note's convert menu no longer shows the AI review warning.</summary>
    public bool AiReviewNoticeDismissed { get; set; }
    public DateTime LastModified { get; set; } = DateTime.Now;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? ScheduledAt { get; set; }
    public string ScheduleNote { get; set; } = string.Empty;
    public List<NoteScheduleEntry> Schedules { get; set; } = new();
    public bool IsPinned { get; set; } = false;
    /// <summary>The page's own icon in the pages tree, its tab and its breadcrumb: an
    /// <see cref="Scriblucent.Icons.AppIconKind"/> name, or null for the default page icon.</summary>
    public string? Icon { get; set; }
    public List<NoteEditHistoryEntry> EditHistory { get; set; } = new();
    public bool IsDeleted { get; set; } = false;
    public DateTime? DeletedAt { get; set; }
    /// <summary>Where an imported note came from, so importing again can update it.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public NoteImportOrigin? ImportOrigin { get; set; }
}

/// <summary>An imported note's source, as the import last read it.</summary>
public class NoteImportOrigin
{
    /// <summary>The source file: "obsidian:" + the vault folder + "|" + the note's path in it.</summary>
    public string Source { get; set; } = string.Empty;
    /// <summary>The source file's SHA-256 when it was imported: unchanged files are skipped.</summary>
    public string FileHash { get; set; } = string.Empty;
    /// <summary>The note's content as imported: content that differs was edited in Scriblucent.</summary>
    public string ContentHash { get; set; } = string.Empty;
    /// <summary>The import that added the note; undoing that import moves the note to Trash.</summary>
    public Guid BatchId { get; set; }
}

/// <summary>
/// Floating image attachment stored with a note. Geometry is in document space (DIPs).
/// The image bytes live as a file in the notes media directory (see <see cref="DataFilePath"/>,
/// resolved against the store's <c>NotesMedia</c> folder) - keeping the Base64 out of the JSON
/// keeps the store small and saves fast. <see cref="Data"/> is the legacy inline Base64 form
/// (old stores and self-contained exports/packages); new saves use the file path instead.
/// </summary>
public class NoteImageAttachment
{
    public Guid Id { get; set; } = Guid.NewGuid();
    /// <summary>Legacy inline Base64 of the image bytes. Empty for file-backed attachments.</summary>
    public string Data { get; set; } = string.Empty;
    /// <summary>File name (e.g. <c>6f1c….png</c>) inside the notes media directory. Empty for
    /// legacy inline-Base64 attachments.</summary>
    public string DataFilePath { get; set; } = string.Empty;
    public double Width { get; set; }
    public double Height { get; set; }
    public double Left { get; set; }
    public double Top { get; set; }
    /// <summary>When true, resize keeps aspect ratio. Missing on old notes → treated as true.</summary>
    public bool LockAspectRatio { get; set; } = true;
    /// <summary>Text wrap mode. Missing on old notes → treated as None.</summary>
    public NoteImageWrapMode WrapMode { get; set; } = NoteImageWrapMode.None;
    /// <summary>
    /// For <see cref="NoteImageWrapMode.Inline"/>: character offset of the image's anchor in
    /// the document's plain text. Null for floating modes and old notes.
    /// </summary>
    public int? InlineAnchorOffset { get; set; }
    /// <summary>Stacking position among the floating images (0 = bottom). Missing on old notes
    /// → the saved attachment order is the order.</summary>
    public int ZIndex { get; set; }
    /// <summary>Caption label (category, e.g. "Figure"); null means the image has no caption.</summary>
    public string? CaptionLabel { get; set; }
    public string CaptionText { get; set; } = string.Empty;
    public CaptionNumbering CaptionNumbering { get; set; } = CaptionNumbering.Arabic;
    public string CaptionSeparator { get; set; } = ": ";
    public CaptionPosition CaptionPosition { get; set; } = CaptionPosition.Below;
    public bool CaptionExcludeLabel { get; set; }
}

public class NoteScheduleEntry
{
    public DateTime ScheduledAt { get; set; }
    public string Note { get; set; } = string.Empty;
}

public class NoteEditHistoryEntry
{
    public DateTime Timestamp { get; set; } = DateTime.UtcNow;
    [System.Text.Json.Serialization.JsonIgnore]
    internal Services.NoteText Text { get; private set; } = new(string.Empty);
    /// <summary>The version's text. It may have to be read from its file: ask once, and expect null
    /// when that file is missing or damaged.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public string? Content { get => Text.Read(); set => Text = new(value); }
    /// <summary>How the text is stored: in the note until it has a file, and always in an export.</summary>
    [System.Text.Json.Serialization.JsonPropertyName("Content")]
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? StoredContent { get => Text.Inside; set { if (value is { Length: > 0 }) Text = new(value); } }
    /// <summary>The text's file in the library's history folder.</summary>
    [System.Text.Json.Serialization.JsonPropertyName("File")]
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? StoredFile { get => Text.File; set { if (value is not null && string.IsNullOrEmpty(Text.Inside)) Text = new(null, value); } }
    /// <summary>Encoding of <see cref="Content"/>, as <see cref="NoteDocument.ContentFormat"/>.</summary>
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? Format { get; set; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public List<NoteImageAttachment>? Images { get; set; }
    public List<NoteFileAttachment>? Attachments { get; set; }

    /// <summary>A copy that shares the text.</summary>
    internal NoteEditHistoryEntry Clone() => (NoteEditHistoryEntry)MemberwiseClone();
}

/// <summary>Original, immutable file bytes; the editor stores only this local reference.</summary>
public class NoteFileAttachment
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string DataFilePath { get; set; } = string.Empty;
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? Data { get; set; }
    public string Name { get; set; } = string.Empty;
    public string Mime { get; set; } = "application/octet-stream";
    public long Size { get; set; }
    public NoteFileAttachment Clone() => (NoteFileAttachment)MemberwiseClone();
}
