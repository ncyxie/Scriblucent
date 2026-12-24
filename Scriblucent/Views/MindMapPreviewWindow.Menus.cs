using System.Windows;
using System.Windows.Threading;
using Scriblucent.Controls;
using Scriblucent.Icons;

namespace Scriblucent.Views;

public partial class MindMapPreviewWindow
{
    public Action? OpenHistory { get; set; }

    private void MoreMenuButton_Click(object sender, RoutedEventArgs e)
    {
        var menu = new MoreMenu()
            .Add(AppIconKind.ExpandAll, "MindMapExpandAll", ExpandAll)
            .Add(AppIconKind.CollapseAll, "MindMapCollapseAll", CollapseAll)
            .Line();
        Bar.AddTo(menu, () => OpenHistory?.Invoke())
            .Line()
            .Add(AppIconKind.Download, "MindMapExportAll", () => ExportMindMap(exportSelectedBranchOnly: false))
            .Add(AppIconKind.None, "MindMapExportSelectedBranch", () => ExportMindMap(exportSelectedBranchOnly: true), enabled: HasSelectedNodes())
            .Line()
            .Zoom(() => Zoom, by => Zoom += by * .1, ResetZoom)
            .Open(MoreMenuButton);
    }

    private void ArrangeMenuButton_Click(object sender, RoutedEventArgs e)
    {
        var menu = new MoreMenu();
        foreach (var mode in Enum.GetValues<MindMapLayoutMode>())
            menu.Choice(MoreMenu.Text("MindMapLayout" + mode), mode == _selectedLayoutMode, () => ArrangeAs(mode));
        menu.Line()
            .Add(AppIconKind.Refresh, "MindMapAutoLayout", () => ArrangeAs(_selectedLayoutMode, forgetPlaces: true))
            .Switch(AppIconKind.Move, "MindMapManualPositioning", _isManualPositioningMode, PlaceByHand)
            .Open(ArrangeMenuButton);
    }

    /// <summary>Without a chosen node the new branch starts from the middle.</summary>
    private void AddNodeMenuButton_Click(object sender, RoutedEventArgs e)
    {
        var from = _selectedNode ?? _root;
        new MoreMenu()
            .Add(AppIconKind.None, "MindMapAddChild", () => AddChildNode(from), note: "Tab")
            .Add(AppIconKind.None, "MindMapAddSibling", () => AddSiblingNode(from), note: "Enter", enabled: !ReferenceEquals(from, _root))
            .Open(AddNodeMenuButton);
    }

    private void ArrangeAs(MindMapLayoutMode mode, bool forgetPlaces = false)
    {
        _selectedLayoutMode = mode;
        if (forgetPlaces) ForgetPlaces();
        _hasCenteredOnRootInitially = false;
        RebuildMap(moveNodes: true);
        Dispatcher.BeginInvoke(CenterViewOnRoot, DispatcherPriority.Loaded);
    }

    private void PlaceByHand(bool on)
    {
        if (on)
        {
            _isManualPositioningMode = true;
            CaptureVisibleLayoutAsManualPositions();
        }
        else ForgetPlaces();
        RebuildMap(animate: false);
    }

    private void ForgetPlaces()
    {
        _isManualPositioningMode = false;
        _manualPositions.Clear();
        ClearManualPositions(_root);
    }
}
