using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using Scriblucent.Controls;
using Scriblucent.Animations;
using Scriblucent.Models;
using Scriblucent.ViewModels;
using System.Windows.Media;

namespace Scriblucent.Tests;

[Collection("Layout reveal")]
public class DashboardViewportTests
{
    [Fact]
    public void Parked_group_paint_does_not_rebuild_during_resize_and_returns_when_scrolled_back() => Sta(() =>
    {
        var viewer = new ScrollViewer(); var stack = new StackPanel(); viewer.Content = stack;
        var grid = new CountingGrid { ItemCellSize = new Size(244, 164), ItemsSource = Enumerable.Range(0, 9).ToArray() };
        var host = new DashboardVirtualizationHost { Child = grid, HostMode = DashboardVirtualizationHostMode.Static, ScrollViewerElement = viewer };
        var panel = new DashboardGroupLayoutPanel(); panel.Children.Add(new Border { Height = 36 });
        panel.Children.Add(new DashboardGroupRevealHost { Child = host });
        var card = new DashboardGroupCard { Child = panel };
        var paint = new CountingPaint(); Assert.True(paint.Attach(card, 0));
        stack.Children.Add(card); stack.Children.Add(new Border { Height = 2000 });
        var window = new Window { Content = viewer, Width = 900, Height = 500, ShowInTaskbar = false };
        void Settle() { for (int i = 0; i < 4; i++) { Pump(); window.UpdateLayout(); } }
        try
        {
            window.Show(); Settle();
            Assert.True(card.IsVisible); Assert.True(paint.Draws > 0);
            viewer.ScrollToBottom(); Settle(); Assert.False(card.IsVisible);
            var before = paint.Draws;
            for (int i = 0; i < 8; i++) { window.Width -= 2; window.UpdateLayout(); Pump(); }
            Assert.Equal(before, paint.Draws);
            viewer.ScrollToTop(); Settle();
            Assert.True(card.IsVisible); Assert.True(paint.Draws > before);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void Distant_groups_never_realize_cards_at_startup_or_reflow_their_headers_during_resize() => Sta(() =>
    {
        MotionPolicy.Configure(MotionPreference.Off, false);
        var face = new FrameworkElementFactory(typeof(Border));
        face.SetValue(FrameworkElement.WidthProperty, 220d); face.SetValue(FrameworkElement.HeightProperty, 140d);
        var template = new DataTemplate { VisualTree = face };
        var viewer = new ScrollViewer(); var stack = new StackPanel(); viewer.Content = stack;
        var groups = Enumerable.Range(0, 100).Select(_ =>
        {
            var header = new CountingHeader { Height = 36 };
            var grid = new CountingGrid { ItemCellSize = new Size(244, 164), ItemTemplate = template,
                ItemsSource = Enumerable.Range(0, 200).ToArray() };
            var host = new DashboardVirtualizationHost { Child = grid, HostMode = DashboardVirtualizationHostMode.Static, ScrollViewerElement = viewer };
            var body = new DashboardGroupRevealHost { Child = host, IsRevealed = true };
            var panel = new DashboardGroupLayoutPanel(); panel.Children.Add(header); panel.Children.Add(body);
            // Production material/light layers insert a Grid between the frame and its layout.
            var card = new DashboardGroupCard { Child = new Grid { Children = { panel } }, Margin = new Thickness(0, 0, 0, 14) };
            stack.Children.Add(card);
            return (header, grid, host, body, card);
        }).ToArray();
        var window = new Window { Width = 900, Height = 500, Content = viewer, ShowInTaskbar = false };
        void Settle() { for (int i = 0; i < 4; i++) { Pump(); window.UpdateLayout(); } }
        try
        {
            window.Show(); Settle();
            Assert.InRange(groups.Sum(g => g.grid.Prepared), 1, 80);
            Assert.InRange(groups.Count(g => g.card.IsVisible), 1, 3);
            Assert.All(groups.Skip(3), g => Assert.Equal(0, g.grid.Prepared));
            var before = groups.Skip(3).Sum(g => g.header.Measures);
            for (int i = 0; i < 12; i++) { window.Width = 900 - i * 3; window.UpdateLayout(); Pump(); }
            Assert.InRange(groups.Skip(3).Sum(g => g.header.Measures) - before, 0, 5);
            Assert.All(groups.Skip(3), g => Assert.Equal(0, g.grid.Prepared));
            for (int i = 1; i <= 8; i++)
            {
                viewer.ScrollToVerticalOffset(viewer.ScrollableHeight * i / 8); Settle();
                // What is in view, and the cards held by the groups just left (at most 160).
                Assert.InRange(groups.Sum(g => g.grid.ResolveItemsPanel()?.Children.Count ?? 0), 1, 240);
            }
            viewer.ScrollToBottom(); Settle();
            Assert.True(groups[^1].card.IsVisible);
            Assert.True(groups[^1].grid.HasRealizedContainers());
            Assert.False(groups[0].card.IsVisible);
            viewer.ScrollToTop(); Settle();
            Assert.True(groups[0].card.IsVisible);
            Assert.True(groups[0].grid.HasRealizedContainers());
            var expanded = viewer.ExtentHeight;
            groups[0].body.IsRevealed = false; Settle();
            Assert.True(viewer.ExtentHeight < expanded - 1000);
            groups[0].body.IsRevealed = true; Settle();
            Assert.InRange(viewer.ExtentHeight, expanded - 1, expanded + 1);
        }
        finally { window.Close(); MotionPolicy.Configure(MotionPreference.Full, false); }
    });

    [Theory]
    [InlineData(DashboardVirtualizationHostMode.PageVirtualized)]
    [InlineData(DashboardVirtualizationHostMode.Static)]
    public void Resizing_an_offscreen_section_does_not_recreate_its_cards_every_pass(DashboardVirtualizationHostMode mode) => Sta(() =>
    {
        var face = new FrameworkElementFactory(typeof(Border));
        face.SetValue(FrameworkElement.WidthProperty, 220d);
        face.SetValue(FrameworkElement.HeightProperty, 140d);
        var grid = new CountingGrid
        {
            ItemCellSize = new Size(244, 164),
            ItemTemplate = new DataTemplate { VisualTree = face },
            ItemsSource = Enumerable.Range(0, 9).ToArray()
        };
        var viewer = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var host = new DashboardVirtualizationHost { Child = grid, HostMode = mode, ScrollViewerElement = viewer };
        var stack = new StackPanel();
        stack.Children.Add(new Border { Height = 1200 }); stack.Children.Add(host);
        viewer.Content = stack;
        var window = new Window { Width = 900, Height = 500, Content = viewer, ShowInTaskbar = false };
        try
        {
            window.Show(); Pump();
            host.RequestViewportRefresh(); window.UpdateLayout();
            Assert.False(grid.IsVisible, "Off-screen cards must also leave render/cache/motion sweeps.");
            var before = grid.Prepared;
            for (int i = 0; i < 12; i++)
            {
                window.Width = 900 - i * 3;
                window.UpdateLayout();
                host.RequestViewportRefresh(); window.UpdateLayout();
            }
            Assert.True(grid.Prepared - before <= 9, $"Off-screen resize prepared {grid.Prepared - before} cards; it repeatedly rebuilt an invisible section.");
            Assert.True(viewer.ExtentHeight >= 1500, "The invisible section must retain its scroll extent.");
            viewer.ScrollToBottom(); Pump(); window.UpdateLayout(); Pump();
            Assert.True(grid.HasRealizedContainers(), "Scrolling to the section must still realize its cards.");
            Assert.True(grid.IsVisible);
            Assert.True(grid.ActualHeight > 100);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void A_large_grouped_page_only_activates_visible_sections_and_can_jump_to_the_last_group() => Sta(() =>
    {
        var face = new FrameworkElementFactory(typeof(Border));
        face.SetValue(FrameworkElement.WidthProperty, 220d); face.SetValue(FrameworkElement.HeightProperty, 140d);
        var template = new DataTemplate { VisualTree = face };
        var viewer = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        var stack = new StackPanel(); viewer.Content = stack;
        var grids = Enumerable.Range(0, 12).Select(_ => new CountingGrid
        {
            ItemCellSize = new Size(244, 164), ItemTemplate = template,
            ItemsSource = Enumerable.Range(0, 1700).ToArray()
        }).ToArray();
        foreach (var grid in grids) stack.Children.Add(new DashboardVirtualizationHost
            { Child = grid, HostMode = DashboardVirtualizationHostMode.Static, ScrollViewerElement = viewer });
        var window = new Window { Width = 900, Height = 500, Content = viewer, ShowInTaskbar = false };
        try
        {
            window.Show(); Pump(); window.UpdateLayout(); Pump();
            Assert.InRange(grids.Count(g => g.IsVisible), 1, 2);
            Assert.InRange(grids.Sum(g => g.Prepared), 1, 80);
            viewer.ScrollToBottom(); Pump(); window.UpdateLayout(); Pump();
            Assert.True(grids[^1].IsVisible);
            Assert.True(grids[^1].HasRealizedContainers());
            Assert.False(grids[0].IsVisible);
            Assert.InRange(grids.Count(g => g.IsVisible), 1, 2);
            viewer.ScrollToTop(); Pump(); window.UpdateLayout(); Pump();
            Assert.True(grids[0].IsVisible);
            Assert.True(grids[0].HasRealizedContainers());
        }
        finally { window.Close(); }
    });

    [Fact]
    public void Parking_a_grid_without_an_extent_estimate_retains_its_measured_scroll_extent() => Sta(() =>
    {
        var face = new FrameworkElementFactory(typeof(Border));
        face.SetValue(FrameworkElement.WidthProperty, 220d); face.SetValue(FrameworkElement.HeightProperty, 300d);
        var grid = new DashboardVirtualizedCardGrid { ItemTemplate = new DataTemplate { VisualTree = face },
            ItemsSource = Enumerable.Range(0, 9).ToArray() };
        var viewer = new ScrollViewer(); var stack = new StackPanel(); viewer.Content = stack;
        var host = new DashboardVirtualizationHost { Child = grid, HostMode = DashboardVirtualizationHostMode.Static, ScrollViewerElement = viewer };
        stack.Children.Add(host); stack.Children.Add(new Border { Height = 2000 });
        var window = new Window { Width = 900, Height = 500, Content = viewer, ShowInTaskbar = false };
        try
        {
            window.Show(); Pump(); window.UpdateLayout(); Pump();
            var measured = host.DesiredSize.Height;
            Assert.True(measured > 600);
            viewer.ScrollToBottom(); Pump(); host.RequestViewportRefresh(); window.UpdateLayout(); Pump();
            Assert.False(grid.IsVisible);
            Assert.InRange(host.DesiredSize.Height, measured - .5, measured + .5);
        }
        finally { window.Close(); }
    });

    [Fact]
    public void A_nearby_section_warms_before_it_crosses_the_visible_viewport_edge() => Sta(() =>
    {
        var face = new FrameworkElementFactory(typeof(Border));
        face.SetValue(FrameworkElement.WidthProperty, 220d); face.SetValue(FrameworkElement.HeightProperty, 140d);
        var grid = new CountingGrid { ItemCellSize = new Size(244, 164),
            ItemTemplate = new DataTemplate { VisualTree = face }, ItemsSource = Enumerable.Range(0, 300).ToArray() };
        var viewer = new ScrollViewer(); var stack = new StackPanel(); viewer.Content = stack;
        stack.Children.Add(new Border { Height = 600 });
        var host = new DashboardVirtualizationHost { Child = grid, HostMode = DashboardVirtualizationHostMode.Static, ScrollViewerElement = viewer };
        stack.Children.Add(host);
        var window = new Window { Width = 900, Height = 500, Content = viewer, ShowInTaskbar = false };
        try
        {
            window.Show(); Pump(); host.RequestViewportRefresh(); window.UpdateLayout(); Pump();
            Assert.True(host.TranslatePoint(new Point(), viewer).Y > viewer.ViewportHeight);
            Assert.True(grid.IsVisible);
            Assert.True(grid.HasRealizedContainers());
            Assert.InRange(grid.Prepared, 1, 40);
        }
        finally { window.Close(); }
    });

    /// <summary>A short section reaching past the view was measured to one height and scrolled to another,
    /// and each undid the other: the page was laid out every frame for as long as it was open.</summary>
    [Fact]
    public void A_section_reaching_past_the_view_comes_to_rest() => Sta(() =>
    {
        MotionPolicy.Configure(MotionPreference.Off, false);
        var face = new FrameworkElementFactory(typeof(Border));
        face.SetValue(FrameworkElement.WidthProperty, 350d); face.SetValue(FrameworkElement.HeightProperty, 204d);
        var viewer = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto }; var stack = new StackPanel(); viewer.Content = stack;
        var above = new Border(); stack.Children.Add(above);
        var grid = new CountingGrid { ItemCellSize = new Size(360, 224), ItemTemplate = new DataTemplate { VisualTree = face } };
        stack.Children.Add(new DashboardVirtualizationHost { Child = grid, ScrollViewerElement = viewer });
        var window = new Window { Content = viewer, Width = 1150, Height = 820, ShowInTaskbar = false };
        var restless = new List<string>();
        try
        {
            window.Show();
            foreach (var count in new[] { 5, 9, 12 })
                foreach (var height in new[] { 300, 520, 700 })
                {
                    grid.ItemsSource = Enumerable.Range(0, count).ToArray(); above.Height = height;
                    for (var i = 0; i < 4; i++) Pump();
                    // A pixel's scroll shows nothing new, so nothing is to be measured for it.
                    var before = grid.Measures; viewer.ScrollToVerticalOffset(1); Pump(); Pump();
                    if (grid.Measures > before) restless.Add($"{count} cards under {height}: {grid.Measures - before}");
                    viewer.ScrollToTop(); Pump();
                }
            Assert.Empty(restless);
        }
        finally { window.Close(); }
    });

    private static (Window Window, ScrollViewer Viewer, List<DashboardVirtualizedCardGrid> Grids) Sections(int sections, int cards, double lead)
    {
        // Cards lower than their cell, so that a section guessing its cell from a card stands out.
        var face = new FrameworkElementFactory(typeof(Border));
        face.SetValue(FrameworkElement.WidthProperty, 220d); face.SetValue(FrameworkElement.HeightProperty, 140d);
        var template = new DataTemplate { VisualTree = face };
        var viewer = new ScrollViewer(); var stack = new StackPanel(); viewer.Content = stack; stack.Children.Add(new Border { Height = lead });
        var grids = new List<DashboardVirtualizedCardGrid>();
        for (var i = 0; i < sections; i++)
        {
            var grid = new DashboardVirtualizedCardGrid { ItemCellSize = new Size(244, 164), ItemTemplate = template,
                ItemsSource = Enumerable.Range(i * 1000, cards).ToArray() };
            grids.Add(grid); stack.Children.Add(new DashboardVirtualizationHost { Child = grid, ScrollViewerElement = viewer });
        }
        return (new Window { Width = 800, Height = 500, Content = viewer, ShowInTaskbar = false }, viewer, grids);
    }
    private static Panel? Cards(DashboardVirtualizedCardGrid grid) => grid.ResolveItemsPanel();
    private static double Misplaced(DashboardVirtualizedCardGrid grid, int columns) => Cards(grid)!.Children.OfType<FrameworkElement>()
        .Where(card => card.IsVisible && card.ActualHeight > 1).Select(card => Math.Abs(card.TranslatePoint(new Point(), (UIElement)VisualTreeHelper.GetParent(grid)).Y
            - grid.ItemContainerGenerator.IndexFromContainer(card) / columns * 164d)).DefaultIfEmpty(double.NaN).Max();

    /// <summary>A section's panel is made when it scrolls into view. It missed the card size, guessed one
    /// from its first card and stood hundreds of pixels from where the page counted on it.</summary>
    [Fact]
    public void A_section_first_shown_by_scrolling_lays_out_the_cells_its_page_counts_with() => Sta(() =>
    {
        MotionPolicy.Configure(MotionPreference.Off, false);
        var (window, viewer, grids) = Sections(1, 70, 4000);
        try
        {
            window.Show(); Pump(); viewer.ScrollToBottom(); for (var i = 0; i < 4; i++) { window.UpdateLayout(); Pump(); }
            Assert.InRange(Misplaced(grids[0], Math.Max(1, (int)(viewer.ViewportWidth / 244))), 0, 1);
        }
        finally { window.Close(); }
    });

    /// <summary>The cards of a row fill it, at the size they were measured at. While the width moves
    /// they are laid out once, and their picture reaches the edge.</summary>
    [Fact]
    public void Cards_fill_their_row_and_are_laid_out_once_while_its_width_moves() => Sta(() =>
    {
        MotionPolicy.Configure(MotionPreference.Off, false);
        var template = new DataTemplate { VisualTree = new FrameworkElementFactory(typeof(Border)) };
        var grid = new DashboardVirtualizedCardGrid { ItemCellSize = new Size(244, 164), ItemTemplate = template, ItemsSource = Enumerable.Range(0, 9).ToArray(),
            Width = 800, HorizontalAlignment = HorizontalAlignment.Left };
        var window = new Window { Content = grid, Width = 1100, Height = 700, ShowInTaskbar = false };
        double Right() => Cards(grid)!.Children.OfType<FrameworkElement>().Max(card => card.TranslatePoint(new Point(card.ActualWidth, 0), window).X)
            - grid.TranslatePoint(new Point(), window).X;
        double CardWidth() => ((FrameworkElement)Cards(grid)!.Children[0]).ActualWidth;
        try
        {
            window.Show(); Pump(); window.UpdateLayout();
            Assert.Equal(3, grid.ColumnsIn(800)); Assert.InRange(Right(), 799, 801); Assert.InRange(CardWidth(), 266, 267.1);

            grid.Width = 820; window.UpdateLayout();
            Assert.InRange(CardWidth(), 266, 267.1); Assert.InRange(Right(), 819, 821);
            Thread.Sleep(150); for (var i = 0; i < 4; i++) { Pump(); window.UpdateLayout(); }
            Assert.InRange(CardWidth(), 273, 274); Assert.InRange(Right(), 819, 821);

            grid.HoldWidth(1000); window.UpdateLayout();
            Assert.Equal(4, grid.ColumnsIn(820)); Assert.InRange(CardWidth(), 249.5, 250.5); Assert.InRange(Right(), 819, 821);
            grid.Width = 1000; grid.HoldWidth(null); window.UpdateLayout();
            Assert.InRange(CardWidth(), 249.5, 250.5); Assert.InRange(Right(), 999, 1001);

            // The sidebar opens: the row keeps its cards, narrower, down to 7/8 of the least; then it has one fewer.
            grid.SidebarRoom = 120; grid.Width = 880; grid.HoldWidth(880); grid.HoldWidth(null); window.UpdateLayout();
            Assert.Equal(4, grid.ColumnsIn(880)); Assert.InRange(CardWidth(), 219.5, 220.5); Assert.InRange(Right(), 879, 881);
            Assert.Equal(3, grid.ColumnsIn(850)); Assert.Equal(3, grid.ColumnsIn(880, 0));
        }
        finally { window.Close(); }
    });

    /// <summary>Near a section's end a step changes its height by little. Passed over in a glide, that
    /// left the cards off by as much for a moment.</summary>
    [Fact]
    public void Cards_keep_their_place_at_every_step_of_a_glide_near_the_end() => Sta(() =>
    {
        MotionPolicy.Configure(MotionPreference.Full, false);
        var (window, viewer, grids) = Sections(1, 70, 400);
        try
        {
            window.Show(); Pump(); viewer.ScrollToBottom(); for (var i = 0; i < 4; i++) { window.UpdateLayout(); Pump(); }
            var columns = Math.Max(1, (int)(viewer.ViewportWidth / 244)); var end = viewer.ScrollableHeight; var off = new List<string>();
            for (var from = end - 1000; from < end - 110; from += 20)
            {
                viewer.ScrollToVerticalOffset(from); Pump(); window.UpdateLayout(); DashboardScrollViewportHelper.BeginAnimatedScroll(viewer);
                foreach (var at in new[] { from + 1, from + 111 })
                {
                    SmoothScrollCompositor.TryApply(viewer, 0, at, true, out _, out _);
                    DashboardScrollViewportHelper.NotifyVisualScrollOffsetChanged(viewer, .4); Thread.Sleep(30); Pump(); window.UpdateLayout(); Pump();
                }
                if (Misplaced(grids[0], columns) is > 1 and var by) off.Add($"{end - from:0}: {by:0}");
                DashboardScrollViewportHelper.EndAnimatedScroll(viewer, 0, from + 111); Pump();
            }
            Assert.Empty(off);
        }
        finally { window.Close(); MotionPolicy.Configure(MotionPreference.Off, false); }
    });

    /// <summary>Cards thrown away whenever a section left the view were built again on the way back.</summary>
    [Fact]
    public void Sections_left_behind_keep_their_cards_up_to_a_limit() => Sta(() =>
    {
        MotionPolicy.Configure(MotionPreference.Off, false);
        var (window, viewer, grids) = Sections(24, 18, 0);
        try
        {
            window.Show(); for (var y = 0d; y < viewer.ScrollableHeight; y += 300) { viewer.ScrollToVerticalOffset(y); window.UpdateLayout(); Pump(); Pump(); }
            var held = grids.Where(grid => !grid.IsVisible).Select(grid => Cards(grid)?.Children.Count ?? 0).ToList();
            Assert.InRange(held.Sum(), 60, 160);
            Assert.Equal(0, held[0]); Assert.True(held[^1] > 0, "The section just left gave its cards up.");
            viewer.ScrollToTop(); for (var i = 0; i < 4; i++) { window.UpdateLayout(); Pump(); }
            Assert.True(grids[0].IsVisible && grids[0].HasRealizedContainers());
        }
        finally { window.Close(); }
    });

    [Fact]
    public void Parking_a_viewport_preserves_the_external_visibility_binding() => Sta(() =>
    {
        var source = new Border { Visibility = Visibility.Visible };
        var grid = new DashboardVirtualizedCardGrid();
        grid.SetBinding(UIElement.VisibilityProperty, new System.Windows.Data.Binding(nameof(UIElement.Visibility)) { Source = source });
        grid.SetPageViewportActive(false); Assert.Equal(Visibility.Hidden, grid.Visibility);
        source.Visibility = Visibility.Collapsed; Assert.Equal(Visibility.Collapsed, grid.Visibility);
        grid.SetPageViewportActive(true); Assert.Equal(Visibility.Collapsed, grid.Visibility);
        source.Visibility = Visibility.Visible; Assert.Equal(Visibility.Visible, grid.Visibility);
        Assert.True(System.Windows.Data.BindingOperations.IsDataBound(grid, UIElement.VisibilityProperty));
    });

    private sealed class CountingGrid : DashboardVirtualizedCardGrid
    {
        internal int Prepared, Measures;
        protected override Size MeasureOverride(Size constraint) { Measures++; return base.MeasureOverride(constraint); }
        protected override void PrepareContainerForItemOverride(DependencyObject element, object item)
        { Prepared++; base.PrepareContainerForItemOverride(element, item); }
    }
    private sealed class CountingHeader : Border
    {
        internal int Measures;
        protected override Size MeasureOverride(Size constraint) { Measures++; return base.MeasureOverride(constraint); }
    }
    private sealed class CountingPaint : SurfacePaint
    {
        internal int Draws;
        protected override void DrawSurface(DrawingContext drawing)
        { Draws++; drawing.DrawRectangle(Brushes.Blue, null, new Rect(RenderSize)); }
    }
    private static void Pump()
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(35) };
        timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
        timer.Start(); Dispatcher.PushFrame(frame);
    }
    private static void Sta(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() => { try { action(); } catch (Exception ex) { failure = ex; } });
        thread.SetApartmentState(ApartmentState.STA); thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(30)));
        if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }
}
