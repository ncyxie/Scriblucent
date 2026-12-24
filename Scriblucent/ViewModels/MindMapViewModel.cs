using Scriblucent.Library;
using Scriblucent.Localization;
using Scriblucent.Models;
using Scriblucent.Services;

namespace Scriblucent.ViewModels;

public sealed class MindMapViewModel(MindMapDocument document) : LibraryItemViewModel<MindMapDocument>(document)
{
    private const int MaxOutlineItems = 20;
    private int? _count;
    private IReadOnlyList<string>? _outlineItems;
    private string? _branchesText;

    public override EditorDocumentKind Kind => EditorDocumentKind.MindMap;
    /// <summary>Its nodes, counted once: a walk of the whole map.</summary>
    public override int Count => _count ??= CountNodes(Document.Root);
    protected override string UntitledKey => "MindMapUntitled";
    protected override string GeneratedKey => "MindMapGeneratedWithModel";

    public string NodeCountText => LocalizationService.Count("MindMapNodeCountFormat", Count);

    /// <summary>Its first branches, after one another.</summary>
    public string BranchesText => _branchesText ??= string.Join(", ", (Document.Root?.Children ?? [])
        .Select(branch => branch.Text?.Trim()).Where(text => !string.IsNullOrEmpty(text)).Take(12));
    /// <summary>The map from its middle outwards, a step in for each level.</summary>
    public IReadOnlyList<string> OutlineItems => _outlineItems ??= BuildOutline(Document.Root, MaxOutlineItems);

    protected override void NotifyContentChanged()
    {
        _count = null;
        _outlineItems = null;
        _branchesText = null;
        OnPropertyChanged(nameof(Count));
        OnPropertyChanged(nameof(NodeCountText));
        OnPropertyChanged(nameof(BranchesText));
        OnPropertyChanged(nameof(OutlineItems));
    }

    private static int CountNodes(MindMapNode? node)
    {
        if (node is null)
            return 0;

        return 1 + node.Children.Sum(CountNodes);
    }

    private static IReadOnlyList<string> BuildOutline(MindMapNode? root, int maxItems)
    {
        if (root is null || maxItems <= 0)
            return Array.Empty<string>();

        var result = new List<string>(maxItems);
        AppendOutline(root, depth: 0, result, maxItems);
        return result;
    }

    private static void AppendOutline(MindMapNode node, int depth, List<string> result, int maxItems)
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

            AppendOutline(child, depth + 1, result, maxItems);
        }
    }
}
