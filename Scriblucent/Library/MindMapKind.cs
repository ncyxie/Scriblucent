using Scriblucent.Icons;
using System.IO;
using System.Text.Json;
using Scriblucent.Models;
using Scriblucent.Services;
using Scriblucent.ViewModels;

namespace Scriblucent.Library;

/// <summary>Mind maps: counted by their nodes.</summary>
internal sealed class MindMapKind : LibraryKind<MindMapDocument, MindMapViewModel>
{
    internal override EditorDocumentKind Document => EditorDocumentKind.MindMap;
    internal override DashboardMotionScope Scope => DashboardMotionScope.MindMaps;
    internal override string FileName => "mind-maps.json";

    internal override string UntitledKey => "MindMapUntitled";
    internal override string CountFormatKey => "MindMapCountFormat";
    internal override string DeleteKey => "DeleteMindMap";
    internal override string EmptyPromptKey => "MindMapsEmptyDashboardPrompt";
    internal override string EmptyPromptWithoutAiKey => "MindMapsEmptyDashboardPromptNoAi";
    internal override (string Key, string Name) MostFirst => ("mindmap-nodes-desc", "SortByMindMapNodesDesc");
    internal override (string Key, string Name) FewestFirst => ("mindmap-nodes-asc", "SortByMindMapNodesAsc");

    internal override LibrarySections ReadSections(AppSettings settings) => new()
    {
        Visible = settings.IsMindMapGroupsSectionVisible, Expanded = settings.IsMindMapGroupsSectionExpanded,
        GroupsVisible = settings.IsMindMapDashboardGroupsSectionVisible, GroupsExpanded = settings.IsMindMapDashboardGroupsSectionExpanded,
        UngroupedVisible = settings.IsMindMapDashboardUngroupedSectionVisible, UngroupedExpanded = settings.IsMindMapDashboardUngroupedSectionExpanded,
        GroupsFirst = settings.IsMindMapDashboardGroupsFirst, Sort = settings.MindMapSortOptionKey
    };

    internal override void WriteSections(AppSettings settings, in LibrarySections sections)
    {
        settings.IsMindMapGroupsSectionVisible = sections.Visible; settings.IsMindMapGroupsSectionExpanded = sections.Expanded;
        settings.IsMindMapDashboardGroupsSectionVisible = sections.GroupsVisible; settings.IsMindMapDashboardGroupsSectionExpanded = sections.GroupsExpanded;
        settings.IsMindMapDashboardUngroupedSectionVisible = sections.UngroupedVisible; settings.IsMindMapDashboardUngroupedSectionExpanded = sections.UngroupedExpanded;
        settings.IsMindMapDashboardGroupsFirst = sections.GroupsFirst; settings.MindMapSortOptionKey = sections.Sort;
    }

    internal override LibraryFile<MindMapDocument>? ReadStore(Stream stream)
        => JsonSerializer.Deserialize<MindMapStoreData>(stream) is { Maps: not null } store
            ? new(store.Maps, store.TrashedMindMaps ?? [], store.Groups ?? [], store.ManualOrder) : null;

    /// <summary>Icons and shapes by the names they had before.</summary>
    internal override void Migrate(MindMapDocument document)
    {
        if (document.Root is null) return;
        MindMapNodeIconCatalog.NormalizeTreeIcons(document.Root);
        MindMapFileService.SoftMigrateLegacyRectangleDefault(document.Root);
    }

    internal override object MakeStore(LibraryFile<MindMapDocument> file)
        => new MindMapStoreData { ManualOrder = file.Order!, Maps = file.Items, TrashedMindMaps = file.Trash, Groups = file.Groups! };

    internal override IEnumerable<Guid> Parts(MindMapDocument document) => Nodes(document.Root).Select(node => node.Id);
    internal override string Describe(MindMapDocument document) => Line(CreateItem(document).NodeCountText, Nodes(document.Root).Select(node => node.Text));
    private static IEnumerable<MindMapNode> Nodes(MindMapNode node) => node.Children.SelectMany(Nodes).Prepend(node);

    internal override MindMapDocument New() => NewDocumentDefaults.MindMap();
    internal override MindMapViewModel CreateItem(MindMapDocument document) => new(document);

    internal override bool ContainsText(MindMapDocument document, string query) => ContainsText(document.Root, query);
    private static bool ContainsText(MindMapNode? node, string query)
        => node is not null && (Holds(node.Text, query) || node.Children.Any(child => ContainsText(child, query)));

    // Its reminders are not copied.
    internal override MindMapDocument Copy(MindMapDocument source) => AsCopy(new()
    {
        Root = CopyTree(source.Root), LayoutMode = source.LayoutMode, UseManualPositions = source.UseManualPositions
    }, source);

    protected override void PutContent(MindMapDocument target, MindMapDocument source)
    {
        target.Root = source.Root;
        target.LayoutMode = source.LayoutMode;
        target.UseManualPositions = source.UseManualPositions;
    }

    protected override void TidyContent(MindMapDocument document)
    {
        document.Root ??= new MindMapNode();
        TidyNode(document.Root);
        if (string.IsNullOrWhiteSpace(document.Root.Text))
            document.Root.Text = document.Title;
        document.LayoutMode = document.LayoutMode?.Trim() is "Radial" or "RightTree" or "LeftTree" or "TopDown" ? document.LayoutMode.Trim() : "BalancedTree";
        document.UseManualPositions = document.UseManualPositions && HasManualPosition(document.Root);
    }

    private static void TidyNode(MindMapNode node)
    {
        node.Text = node.Text?.Trim() ?? string.Empty;
        if (node.ManualX is not { } x || node.ManualY is not { } y || !double.IsFinite(x) || !double.IsFinite(y))
        {
            node.ManualX = null;
            node.ManualY = null;
        }

        node.Children = node.Children?
            .Where(child => child != null)
            .ToList() ?? new List<MindMapNode>();

        foreach (var child in node.Children)
            TidyNode(child);
    }

    private static bool HasManualPosition(MindMapNode node)
    {
        if (node.ManualX.HasValue && node.ManualY.HasValue)
            return true;

        return node.Children.Any(HasManualPosition);
    }

    private static MindMapNode CopyTree(MindMapNode source)
    {
        // Two passes: clone the tree (every node gets a fresh Id), then rewrite cross-link
        // targets using the old-Id -> new-Id map built along the way. Cross-links only ever
        // point at other nodes within the same map, so without this remap every cross-link would
        // dangle - pointing at the ORIGINAL map's node Ids instead of this duplicate's - the
        // instant you duplicate a map that has any.
        var idMap = new Dictionary<Guid, Guid>();
        var clone = CopyNode(source, idMap);
        RemapCrossLinkTargets(clone, idMap);
        return clone;
    }

    private static MindMapNode CopyNode(MindMapNode source, Dictionary<Guid, Guid> idMap)
    {
        var newNode = new MindMapNode
        {
            Text = source.Text,
            IsExpanded = source.IsExpanded,
            BackgroundColor = source.BackgroundColor,
            BorderColor = source.BorderColor,
            BorderThickness = source.BorderThickness,
            NodeShape = source.NodeShape,
            Icons = new List<string>(source.Icons),
            IconBadgeColor = source.IconBadgeColor,
            IsBold = source.IsBold,
            IsItalic = source.IsItalic,
            TextColor = source.TextColor,
            FontFamily = source.FontFamily,
            FontSize = source.FontSize,
            Note = source.Note,
            LinkedNoteId = source.LinkedNoteId,
            CrossLinkTargetIds = new List<Guid>(source.CrossLinkTargetIds),
            ManualX = source.ManualX,
            ManualY = source.ManualY,
            Children = new List<MindMapNode>()
        };

        idMap[source.Id] = newNode.Id;

        // Recursively clone children
        foreach (var child in source.Children)
        {
            newNode.Children.Add(CopyNode(child, idMap));
        }

        return newNode;
    }

    private static void RemapCrossLinkTargets(MindMapNode node, Dictionary<Guid, Guid> idMap)
    {
        if (node.CrossLinkTargetIds.Count > 0)
        {
            node.CrossLinkTargetIds = node.CrossLinkTargetIds
                .Select(oldId => idMap.TryGetValue(oldId, out var newId) ? newId : oldId)
                .ToList();
        }

        foreach (var child in node.Children)
            RemapCrossLinkTargets(child, idMap);
    }
}
