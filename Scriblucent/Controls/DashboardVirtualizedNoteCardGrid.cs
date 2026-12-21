using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using WpfToolkit.Controls;

namespace Scriblucent.Controls;

/// <summary>
/// Virtualized notes grid or list: grid cards all have one size, list rows an estimated height.
/// </summary>
public sealed class DashboardVirtualizedNoteCardGrid : DashboardVirtualizedCardGrid
{
    internal const double GridCellWidth = 244;
    internal const double GridCellHeight = 164;

    public static readonly DependencyProperty IsListLayoutProperty = DependencyProperty.Register(
        nameof(IsListLayout),
        typeof(bool),
        typeof(DashboardVirtualizedNoteCardGrid),
        new PropertyMetadata(false, OnIsListLayoutChanged));

    private int _cachedExtentColumns = -1;
    private int _cachedExtentItemCount = -1;
    private double _cachedExtentHeight;
    private bool _wrapPanelConfigured;
    private bool _wrapPanelConfigScheduled;

    public bool IsListLayout
    {
        get => (bool)GetValue(IsListLayoutProperty);
        set => SetValue(IsListLayoutProperty, value);
    }

    public DashboardVirtualizedNoteCardGrid()
    {
        ApplyNoteLayout(isListLayout: false);
        Loaded += (_, _) => EnsureWrapPanelConfigured();
        ItemContainerGenerator.StatusChanged += (_, _) => ScheduleWrapPanelConfiguration();
    }

    private static void OnIsListLayoutChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is DashboardVirtualizedNoteCardGrid grid)
            grid.ApplyNoteLayout((bool)e.NewValue);
    }

    private void ApplyNoteLayout(bool isListLayout)
    {
        Layout = isListLayout ? DashboardCardGridLayout.VerticalList : DashboardCardGridLayout.WrapGrid;
        _wrapPanelConfigured = false;

        if (!isListLayout)
            EnsureWrapPanelConfigured();
    }

    private void ScheduleWrapPanelConfiguration()
    {
        if (_wrapPanelConfigScheduled)
            return;

        _wrapPanelConfigScheduled = true;
        Dispatcher.BeginInvoke(() =>
        {
            _wrapPanelConfigScheduled = false;
            EnsureWrapPanelConfigured();
        }, DispatcherPriority.Background);
    }

    private void EnsureWrapPanelConfigured()
    {
        if (IsListLayout || ResolveItemsPanel() is not VirtualizingWrapPanel wrapPanel)
            return;

        if (_wrapPanelConfigured)
            return;

        // Every note card has the one size: the grid lays them out as such, whatever their count.
        wrapPanel.SpacingMode = SpacingMode.None;
        wrapPanel.FallbackItemSize = new Size(GridCellWidth, GridCellHeight);
        wrapPanel.AllowDifferentSizedItems = false;
        wrapPanel.ItemSizeProvider = null;
        wrapPanel.ItemSize = new Size(GridCellWidth, GridCellHeight);
        _wrapPanelConfigured = true;
    }

    internal override bool UsesUniformPanelLayout()
        => !IsListLayout || base.UsesUniformPanelLayout();

    internal double EstimateLayoutExtent(double width)
    {
        if (Items.Count == 0 || width <= 0)
            return 0;

        var columns = IsListLayout ? 0 : Math.Max(1, (int)Math.Floor(width / GridCellWidth));
        if (_cachedExtentColumns == columns
            && _cachedExtentItemCount == Items.Count)
            return _cachedExtentHeight;

        const double listRowHeight = 96;

        double extent;
        if (IsListLayout)
        {
            extent = Items.Count * listRowHeight;
        }
        else
        {
            var perRow = Math.Max(1, (int)Math.Floor(width / GridCellWidth));
            var rows = (int)Math.Ceiling(Items.Count / (double)perRow);
            extent = rows * GridCellHeight;
        }

        _cachedExtentColumns = columns;
        _cachedExtentItemCount = Items.Count;
        _cachedExtentHeight = extent;
        return extent;
    }

    protected override void OnItemsChanged(System.Collections.Specialized.NotifyCollectionChangedEventArgs e)
    {
        _cachedExtentItemCount = -1;
        base.OnItemsChanged(e);
        ScheduleWrapPanelConfiguration();
    }

    internal override void ResetVirtualizationLayoutCache()
    {
        _cachedExtentItemCount = -1;
        base.ResetVirtualizationLayoutCache();
    }
}
