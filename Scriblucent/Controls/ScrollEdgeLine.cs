using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace Scriblucent.Controls;

/// <summary>
/// Where a list that scrolls down goes under something, a thin line ends it, coming with the first of what has gone past
/// and going with the last. Where the list reaches its sheet's own edge, that ends it and there is no line.
/// </summary>
public sealed class ScrollEdgeLine : FrameworkElement
{
    /// <summary>The line is whole once this much has gone past.</summary>
    private const double WholeAfter = 12;

    public static readonly DependencyProperty ViewerProperty = DependencyProperty.Register(nameof(Viewer), typeof(ScrollViewer),
        typeof(ScrollEdgeLine), new PropertyMetadata(null, (target, _) => { if (target is ScrollEdgeLine { IsLoaded: true } line) line.Attach(); }));
    public ScrollViewer? Viewer { get => (ScrollViewer?)GetValue(ViewerProperty); set => SetValue(ViewerProperty, value); }
    /// <summary>What stands under the list begins with a line of its own.</summary>
    public bool HasLineBelow { get; set; }
    /// <summary>The lines lie right outside the list: on a page, over those its bars end in.</summary>
    public bool LiesOutside { get; set; }
    /// <summary>How far inside the list's sides the lines begin: where its rows' own do.</summary>
    public static readonly DependencyProperty InsetProperty = DependencyProperty.RegisterAttached("Inset", typeof(double),
        typeof(ScrollEdgeLine), new PropertyMetadata(0d));
    public static double GetInset(DependencyObject viewer) => (double)viewer.GetValue(InsetProperty);
    public static void SetInset(DependencyObject viewer, double value) => viewer.SetValue(InsetProperty, value);
    /// <summary>Set on a list by the <see cref="PinnedEdge"/> it goes under: its shadow ends the list there.</summary>
    public static readonly DependencyProperty IsTopCoveredProperty = DependencyProperty.RegisterAttached("IsTopCovered", typeof(bool),
        typeof(ScrollEdgeLine), new PropertyMetadata(false, (target, _) => (target as ScrollEdgeLine)?.UpdateEdges()));
    public static bool GetIsTopCovered(DependencyObject viewer) => (bool)viewer.GetValue(IsTopCoveredProperty);
    public static void SetIsTopCovered(DependencyObject viewer, bool value) => viewer.SetValue(IsTopCoveredProperty, value);
    private static readonly DependencyProperty BrushProperty = DependencyProperty.Register("Brush", typeof(Brush),
        typeof(ScrollEdgeLine), new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    private ScrollViewer? _observed;
    private FrameworkElement? _sheet;
    /// <summary>How much of each line shows, 0 to 1.</summary>
    internal double Upper { get; private set; }
    internal double Lower { get; private set; }

    public ScrollEdgeLine()
    {
        IsHitTestVisible = false; SetResourceReference(BrushProperty, "SidebarSeparator");
        Loaded += (_, _) => Attach(); Unloaded += (_, _) => Detach();
        SizeChanged += (_, _) => UpdateEdges();
    }

    private void Attach()
    {
        // What also scrolls sideways is a canvas, and a field has an edge of its own.
        Detach(); _observed = Viewer is { HorizontalScrollBarVisibility: not ScrollBarVisibility.Disabled } or { TemplatedParent: TextBoxBase } ? null : Viewer;
        if (_observed is null) return;
        _sheet = SheetUnder(this);
        _observed.ScrollChanged += Scrolled; SmoothScrollCompositor.ObserveOffset(_observed, UpdateEdges);
        UpdateEdges();
    }
    private void Detach()
    {
        if (_observed is null) return;
        _observed.ScrollChanged -= Scrolled; SmoothScrollCompositor.UnobserveOffset(_observed, UpdateEdges);
        _observed = null; _sheet = null;
    }
    private void Scrolled(object sender, ScrollChangedEventArgs e)
    { if (ReferenceEquals(e.OriginalSource, _observed)) UpdateEdges(); }

    private void UpdateEdges()
    {
        if (_observed is null) return;
        var offset = SmoothScrollCompositor.GetVisualOffset(_observed, Orientation.Vertical); var (begins, ends) = SheetEdges();
        var upper = begins || GetIsTopCovered(this) ? 0 : Math.Clamp(offset / WholeAfter, 0, 1);
        var lower = ends || HasLineBelow ? 0 : Math.Clamp((_observed.ScrollableHeight - offset) / WholeAfter, 0, 1);
        if (upper == Upper && lower == Lower) return;
        Upper = upper; Lower = lower; InvalidateVisual();
    }
    /// <summary>Whether the list begins and ends with its sheet, or so near its edge that nothing stands between.</summary>
    private (bool Begins, bool Ends) SheetEdges()
    {
        if (_sheet is null || VisualTreeHelper.GetParent(_sheet) is not { } around) return default;
        var top = PlaceIn(this, around).Y - VisualTreeHelper.GetOffset(_sheet).Y;
        return (top <= WholeAfter, top + ActualHeight >= _sheet.ActualHeight - WholeAfter);
    }

    protected override void OnRender(DrawingContext drawing)
    {
        if (_observed is null) return;
        var scale = VisualTreeHelper.GetDpi(this).DpiScaleY; var thick = Math.Max(1, Math.Round(scale)) / scale; var inset = GetInset(_observed);
        Line(Upper, LiesOutside ? -thick : 0); Line(Lower, LiesOutside ? ActualHeight : ActualHeight - thick);
        void Line(double shown, double top)
        {
            if (shown == 0) return;
            drawing.PushOpacity(shown);
            drawing.DrawRectangle((Brush?)GetValue(BrushProperty), null, new Rect(inset, top, Math.Max(0, ActualWidth - 2 * inset), thick));
            drawing.Pop();
        }
    }

    /// <summary>What a part lies on: the nearest face around it, or a sheet put behind it in the same place.</summary>
    internal static FrameworkElement? SheetUnder(FrameworkElement part)
    {
        static bool Shows(Brush? brush) => brush is not (null or SolidColorBrush { Color.A: 0 });
        DependencyObject at = part;
        while (VisualTreeHelper.GetParent(at) is { } parent)
        {
            if (parent is Panel panel)
                for (var i = panel.Children.IndexOf((UIElement)at) - 1; i >= 0; i--)
                    if (panel.Children[i] is Border { IsVisible: true } sheet && Shows(sheet.Background)
                        // Rows in a card reach past its foot by the last one's hairline.
                        && Rect.Inflate(new Rect(sheet.RenderSize), 2, 2).Contains(new Rect((Point)(PlaceIn(part, panel) - VisualTreeHelper.GetOffset(sheet)), part.RenderSize))) return sheet;
            if (parent is FrameworkElement face && Shows(parent switch { Border border => border.Background, Panel area => area.Background, Control control => control.Background, _ => null })) return face;
            at = parent;
        }
        return null;
    }
    /// <summary>By the layout: a page still sliding in is where it will stand.</summary>
    private static Vector PlaceIn(DependencyObject part, DependencyObject ancestor)
    {
        var place = new Vector();
        for (var at = part; at is Visual visual && at != ancestor; at = VisualTreeHelper.GetParent(at)) place += VisualTreeHelper.GetOffset(visual);
        return place;
    }
}
