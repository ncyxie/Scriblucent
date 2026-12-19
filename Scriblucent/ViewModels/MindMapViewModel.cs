using Scriblucent.Library;
using Scriblucent.Localization;
using Scriblucent.Models;
using Scriblucent.Services;

namespace Scriblucent.ViewModels;

public sealed class MindMapViewModel(MindMapDocument document) : LibraryItemViewModel<MindMapDocument>(document)
{
    private const int MaxPreviewItems = 7;
    private const int MaxHoverPreviewItems = 20;
    private int? _count;
    private IReadOnlyList<string>? _contentPreviewItems;
    private IReadOnlyList<string>? _hoverContentPreviewItems;

    public override EditorDocumentKind Kind => EditorDocumentKind.MindMap;
    /// <summary>Its nodes, counted once: a walk of the whole map.</summary>
    public override int Count => _count ??= CountNodes(Document.Root);
    protected override string UntitledKey => "MindMapUntitled";
    protected override string GeneratedKey => "MindMapGeneratedWithModel";

    public string NodeCountText => string.Format(LocalizationService.GetString("MindMapNodeCountFormat"), Count);
    public int BranchCount => Document.Root?.Children?.Count ?? 0;
    public string BranchCountText => string.Format(LocalizationService.GetString("MindMapBranchCountFormat"), BranchCount);

    public IReadOnlyList<string> ContentPreviewItems => _contentPreviewItems ??= BuildContentPreviewItems(Document.Root, MaxPreviewItems);
    public IReadOnlyList<string> HoverContentPreviewItems => _hoverContentPreviewItems ??= BuildContentPreviewItems(Document.Root, MaxHoverPreviewItems);
    public bool HasContentPreview => ContentPreviewItems.Count > 0;
    public bool HasHoverContentPreview => HoverContentPreviewItems.Count > 0;

    protected override void NotifyContentChanged()
    {
        _count = null;
        _contentPreviewItems = null;
        _hoverContentPreviewItems = null;
        OnPropertyChanged(nameof(Count));
        OnPropertyChanged(nameof(NodeCountText));
        OnPropertyChanged(nameof(BranchCount));
        OnPropertyChanged(nameof(BranchCountText));
        OnPropertyChanged(nameof(ContentPreviewItems));
        OnPropertyChanged(nameof(HoverContentPreviewItems));
        OnPropertyChanged(nameof(HasContentPreview));
        OnPropertyChanged(nameof(HasHoverContentPreview));
    }

    private static int CountNodes(MindMapNode? node)
    {
        if (node is null)
            return 0;

        return 1 + node.Children.Sum(CountNodes);
    }

    private static IReadOnlyList<string> BuildContentPreviewItems(MindMapNode? root, int maxItems)
    {
        if (root is null || maxItems <= 0)
            return Array.Empty<string>();

        var result = new List<string>(maxItems);
        AppendPreviewItems(root, depth: 0, result, maxItems);
        return result;
    }

    private static void AppendPreviewItems(MindMapNode node, int depth, List<string> result, int maxItems)
    {
        if (result.Count >= maxItems)
            return;

        if (!string.IsNullOrWhiteSpace(node.Text))
        {
            var level = Math.Clamp(depth, 0, 3);
            var prefix = level == 0
                ? "• "
                : string.Concat(Enumerable.Repeat("› ", level));

            result.Add($"{prefix}{node.Text.Trim()}");
        }

        foreach (var child in node.Children)
        {
            if (result.Count >= maxItems)
                return;

            AppendPreviewItems(child, depth + 1, result, maxItems);
        }
    }
}
