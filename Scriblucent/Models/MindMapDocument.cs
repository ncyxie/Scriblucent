namespace Scriblucent.Models;

public sealed class MindMapDocument : Services.ITreeItem
{
    // In the side panel: the kind's own icon, and never under a page.
    string? Services.ITreeItem.Icon => "MindMaps";
    Guid? Services.ITreeItem.ParentNoteId => null;
    public Guid Id { get; set; } = Guid.NewGuid();
    public string Title { get; set; } = string.Empty;
    public List<string> Tags { get; set; } = new();
    public bool? IsEditorTagsPanelOpen { get; set; }
    public MindMapNode Root { get; set; } = new();
    public string LayoutMode { get; set; } = "BalancedTree";
    public bool UseManualPositions { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime LastModified { get; set; } = DateTime.Now;
    public string AiModelDisplayName { get; set; } = string.Empty;
    /// <summary>When true, this map's editor no longer shows the AI review warning.</summary>
    public bool AiReviewNoticeDismissed { get; set; }
    public Guid? SourceNoteId { get; set; }
    public Guid? GroupId { get; set; }
    public List<NoteScheduleEntry> Schedules { get; set; } = new();
    public bool IsPinned { get; set; }

    public bool IsDeleted { get; set; }
    public DateTime? DeletedAt { get; set; }
}
