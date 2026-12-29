using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Scriblucent.Animations;
using Scriblucent.Rendering;
using Scriblucent.Icons;
using Scriblucent.Localization;
using Scriblucent.Views.Dashboards;
using WpfToolkit.Controls;

namespace Scriblucent.Controls;

/// <summary>A single retained drawing and animation for the visible dashboard skeleton.</summary>
public sealed class DashboardLoadingOverlay : FrameworkElement
{
    public const int WaveDurationMs = 1600;

    public readonly record struct Layout
    {
        public bool ShowRecent { get; init; }
        public bool ExpandRecent { get; init; }
        public bool ShowCalendar { get; init; }
        public bool ExpandCalendar { get; init; }
        public bool CalendarFirst { get; init; }
        public bool CalendarAtSide { get; init; }
        public double SidebarRoom { get; init; }
        public bool MonthOpen { get; init; }
        public bool ShowGroups { get; init; }
        public bool ShowUngrouped { get; init; }
        public bool ExpandUngrouped { get; init; }
        public bool GroupsFirst { get; init; }
    }

    public static readonly DependencyProperty BackgroundProperty = DependencyProperty.Register(
        nameof(Background), typeof(Brush), typeof(DashboardLoadingOverlay),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, PaintChanged));

    public static readonly DependencyProperty SurfaceBrushProperty = DependencyProperty.Register(
        nameof(SurfaceBrush), typeof(Brush), typeof(DashboardLoadingOverlay),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, PaintChanged));

    public static readonly DependencyProperty DetailBrushProperty = DependencyProperty.Register(
        nameof(DetailBrush), typeof(Brush), typeof(DashboardLoadingOverlay),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, PaintChanged));

    public static readonly DependencyProperty AccentBrushProperty = DependencyProperty.Register(
        nameof(AccentBrush), typeof(Brush), typeof(DashboardLoadingOverlay),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, PaintChanged));
    public static readonly DependencyProperty ControlBrushProperty = DependencyProperty.Register(
        nameof(ControlBrush), typeof(Brush), typeof(DashboardLoadingOverlay),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender, PaintChanged));
    private DrawingGroup? _drawing;
    private static void PaintChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) => ((DashboardLoadingOverlay)d).InvalidateDrawing();
    private void InvalidateDrawing() { _drawing = null; InvalidateVisual(); }
    protected override void OnPropertyChanged(DependencyPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);
        if (e.Property == SurfaceMaterial.DarkProperty) InvalidateDrawing();
    }
    protected override void OnRenderSizeChanged(SizeChangedInfo info) { base.OnRenderSizeChanged(info); InvalidateDrawing(); }
    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi) { base.OnDpiChanged(oldDpi, newDpi); InvalidateDrawing(); }
    public Brush? AccentBrush { get => (Brush?)GetValue(AccentBrushProperty); set => SetValue(AccentBrushProperty, value); }
    public Brush? ControlBrush { get => (Brush?)GetValue(ControlBrushProperty); set => SetValue(ControlBrushProperty, value); }
    internal bool IsWaveRunning => _waveRunning;
    internal int DrawingBuildCount { get; private set; }
    private readonly Dictionary<string, Rect> _chromeBounds = new();
    internal IReadOnlyDictionary<string, Rect> ChromeBounds => _chromeBounds;

    private readonly TranslateTransform _wavePosition = new();
    private readonly LinearGradientBrush _waveBrush;
    private bool _waveRequested, _waveRunning;
    private Window? _owner;
    private Layout _layout = new() { ShowRecent = true, ExpandRecent = true, ShowCalendar = true, ExpandCalendar = true, CalendarFirst = true, ShowUngrouped = true, ExpandUngrouped = true, GroupsFirst = true };

    public Brush? Background
    {
        get => (Brush?)GetValue(BackgroundProperty);
        set => SetValue(BackgroundProperty, value);
    }

    public Brush? SurfaceBrush
    {
        get => (Brush?)GetValue(SurfaceBrushProperty);
        set => SetValue(SurfaceBrushProperty, value);
    }

    public Brush? DetailBrush
    {
        get => (Brush?)GetValue(DetailBrushProperty);
        set => SetValue(DetailBrushProperty, value);
    }

    public DashboardLoadingOverlay()
    {
        _waveBrush = new LinearGradientBrush
        {
            StartPoint = new Point(0, 0),
            EndPoint = new Point(1, 0),
            MappingMode = BrushMappingMode.RelativeToBoundingBox,
            RelativeTransform = _wavePosition
        };
        _waveBrush.GradientStops.Add(new GradientStop(Colors.Transparent, 0));
        _waveBrush.GradientStops.Add(new GradientStop(Colors.Transparent, 0.30));
        _waveBrush.GradientStops.Add(new GradientStop(Colors.Transparent, 0.5));
        _waveBrush.GradientStops.Add(new GradientStop(Colors.Transparent, 0.70));
        _waveBrush.GradientStops.Add(new GradientStop(Colors.Transparent, 1));
        SetResourceReference(SurfaceMaterial.DarkProperty, "SurfaceMaterialIsDark");
        Loaded += (_, _) =>
        {
            _owner = Window.GetWindow(this);
            if (_owner is not null)
            {
                _owner.Activated += OwnerActivityChanged;
                _owner.Deactivated += OwnerActivityChanged;
                _owner.StateChanged += OwnerActivityChanged;
            }
            MotionPolicy.Changed += RefreshWave;
            LocalizationService.CultureChanged += CultureChanged;
            RefreshWave();
        };
        Unloaded += (_, _) =>
        {
            if (_owner is not null)
            {
                _owner.Activated -= OwnerActivityChanged;
                _owner.Deactivated -= OwnerActivityChanged;
                _owner.StateChanged -= OwnerActivityChanged;
            }
            _owner = null;
            MotionPolicy.Changed -= RefreshWave;
            LocalizationService.CultureChanged -= CultureChanged;
            PauseWave();
        };
        IsVisibleChanged += (_, _) => RefreshWave();
    }

    public void SetLayout(Layout layout)
    {
        if (_layout == layout)
            return;

        _layout = layout;
        InvalidateDrawing();
    }

    public void StartWave()
    {
        _waveRequested = true;
        RefreshWave();
    }

    private void OwnerActivityChanged(object? sender, EventArgs e) => RefreshWave();
    private void CultureChanged(object? sender, EventArgs e) => InvalidateDrawing();

    private void RefreshWave()
    {
        var run = _waveRequested && IsVisible && IsLoaded && MotionPolicy.Spatial
            && _owner is { IsActive: true } && _owner.WindowState != WindowState.Minimized;
        if (run == _waveRunning) return;
        PauseWave();
        if (!run) return;
        _waveRunning = true;
        RenderTransitionClock.NativeStarted();

        _wavePosition.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(-1, 1,
            TimeSpan.FromMilliseconds(WaveDurationMs))
        {
            RepeatBehavior = RepeatBehavior.Forever
        });
    }

    private void PauseWave()
    {
        _wavePosition.BeginAnimation(TranslateTransform.XProperty, null);
        _wavePosition.X = -1;
        if (_waveRunning) RenderTransitionClock.NativeStopped();
        _waveRunning = false;
    }

    public void StopWave() { _waveRequested = false; PauseWave(); }

    protected override Size MeasureOverride(Size availableSize)
        => new(double.IsFinite(availableSize.Width) ? availableSize.Width : 0,
            double.IsFinite(availableSize.Height) ? availableSize.Height : 0);

    protected override void OnRender(DrawingContext drawingContext)
    {
        base.OnRender(drawingContext);
        if (ActualWidth <= 0 || ActualHeight <= 0) return;
        _drawing ??= BuildDrawing();
        drawingContext.DrawDrawing(_drawing);
    }

    private DrawingGroup BuildDrawing()
    {
        DrawingBuildCount++;
        _chromeBounds.Clear();
        var width = ActualWidth; var height = ActualHeight;
        var viewport = new Rect(0, 0, width, height);
        var drawing = new DrawingGroup();
        using var dc = drawing.Open();
        dc.PushClip(new RectangleGeometry(viewport));
        dc.DrawRectangle(Background, null, viewport);
        var dark = SurfaceMaterial.IsDark(this);
        var accent = (AccentBrush as SolidColorBrush)?.Color ?? Color.FromRgb(67, 92, 236);
        _waveBrush.GradientStops[2].Color = Color.FromArgb((byte)Math.Round(255 * (dark ? .20 : .14)), accent.R, accent.G, accent.B);
        var cards = new GeometryGroup(); var controls = new GeometryGroup();
        var titles = new GeometryGroup(); var details = new GeometryGroup();
        var shimmer = new GeometryGroup(); var bars = new GeometryGroup();
        var glyphs = new List<(AppIconKind Kind, Rect Frame)>();
        double Metric(string key, double fallback) => TryFindResource(key) is double value ? value : fallback;
        Thickness Edges(string key, Thickness fallback) => TryFindResource(key) is Thickness value ? value : fallback;
        var cardRadius = TryFindResource("Radius.Card") is CornerRadius cr ? cr.TopLeft : 14;
        Rect Track(string key, double x, double y, double w, double h)
        {
            var frame = new Rect(x, y, Math.Max(0, w), Math.Max(0, h));
            if (frame.IntersectsWith(viewport)) _chromeBounds.TryAdd(key, frame);
            return frame;
        }
        void Add(GeometryGroup group, double x, double y, double w, double h, double radius = 4)
        {
            if (w <= 0 || h <= 0 || !new Rect(x, y, w, h).IntersectsWith(viewport)) return;
            var shape = new RectangleGeometry(new Rect(x, y, w, h), radius, radius);
            shape.Freeze(); group.Children.Add(shape);
            if (ReferenceEquals(group, details) || ReferenceEquals(group, titles)) shimmer.Children.Add(shape);
        }
        void Glyph(AppIconKind kind, Rect button, double size = 14)
            => glyphs.Add((kind, new Rect(button.X + (button.Width - size) / 2, button.Y + (button.Height - size) / 2, size, size)));

        const double row = SectionHeadingPanel.RowHeight;
        var fold = Metric("Control.Size.Section", 28);
        void Heading(string key, double x, double y, double titleWidth, bool expanded, bool colour = false)
        {
            Glyph(expanded ? AppIconKind.ChevronDown : AppIconKind.ChevronRight, Track(key, x, y + (row - fold) / 2, fold, fold));
            if (colour) Add(bars, x + fold + 3, y + 9, 4, 18, 2);
            Add(titles, x + fold + (colour ? 14 : 4), y + (row - 11) / 2, titleWidth, 11, 5);
        }

        var side = _layout.ShowCalendar && _layout.CalendarAtSide;
        var (frame, room) = (Edges("Shell.DashboardScrollFrame", new Thickness(8, 0, 6, 20)), Edges("Shell.DashboardScrollClearance", new Thickness(8, 0, 6, 112)));
        var (left, lane) = (frame.Left + room.Left, Edges("Shell.DashboardScrollLane", new Thickness(0, 0, 8, 0)).Right + room.Right);
        // The calendar's column: its card with room for the shadow, the scroll bar's lane and the edge.
        var main = side ? width - DashboardPage.CalendarColumnWidth - lane - 2 : width;
        var headingX = left + 4;
        var cardMargin = Edges("Dashboard.CardMargin", new Thickness(8)).Left;
        var right = main - frame.Right - lane;
        double top = 0;
        if (_layout.ShowRecent)
        {
            Heading("Recent.Heading", headingX, top, 58, _layout.ExpandRecent);
            top += row;
            if (_layout.ExpandRecent)
            {
                var strip = Edges("Shell.RecentFrame", new Thickness(16, -4, 20, 0));
                var insets = Edges("Shell.RecentStripInsets", new Thickness(0, 14, 0, 24));
                top += strip.Top;
                var (across, w) = RecentRow.Fit(main - strip.Left - strip.Right);
                for (var i = 0; i < across; i++)
                {
                    var x = strip.Left + RecentRow.Room + i * RecentRow.Step(w);
                    Track("Recent.Card", x, top + insets.Top, w, 58);
                    Add(cards, x, top + insets.Top, w, 58, cardRadius);
                    Add(titles, x + 13, top + insets.Top + 14, Math.Min(74, w - 26), 9, 4.5);
                    Add(details, x + 13, top + insets.Top + 36, Math.Min(90, w - 26), 7, 3.5);
                }
                top += insets.Top + 58 + insets.Bottom;
            }
        }

        void Month(double x, double y)
        {
            Glyph(AppIconKind.ChevronLeft, new Rect(x, y + 3, 36, 36), 16); Glyph(AppIconKind.ChevronRight, new Rect(x + 216, y + 3, 36, 36), 16);
            Add(titles, x + 66, y + 16, 120, 10, 5);
            for (var c = 0; c < 7; c++)
            {
                var cx = x + 36 * (c + .5);
                Add(details, cx - 5, y + 56, 10, 5, 2.5);
                for (var r = 0; r < 6; r++) { var w = (c + r) % 3 == 0 ? 8 : 11; Add(details, cx - w / 2d, y + 71 + r * 36 + 14, w, 8); }
            }
        }
        void Agenda(double x, double y, double w, int rows)
        {
            Add(titles, x, y + 5, Math.Min(86, w), 9, 4.5);
            for (var r = 0; r < rows; r++) { Add(details, x, y + 33 + r * 30, Math.Min(150, w * .6), 8); Add(details, x + w - 34, y + 33 + r * 30, 34, 8); }
        }
        double Calendar(double x, double y, double w)
        {
            Heading("Calendar.Heading", x - 4, y, 68, _layout.ExpandCalendar);
            y += row;
            if (!_layout.ExpandCalendar) return y;
            var monthHeight = Metric("Dashboard.CalendarHeight", 288);
            var h = side ? monthHeight + 170 : _layout.MonthOpen ? monthHeight + 28 : 72;
            var card = Track("Calendar.Card", x, y + 4, w, h);
            Add(cards, card.X, card.Y, card.Width, card.Height, cardRadius);
            if (side) { Month(x + 19, card.Y + 13); Agenda(x + 19, card.Y + monthHeight + 38, w - 38, 1); Agenda(x + 19, card.Y + monthHeight + 105, w - 38, 1); }
            else if (_layout.MonthOpen) { Month(x + 19, card.Y + 13); Agenda(x + 305, card.Y + 21, w - 324, 1); Agenda(x + 305, card.Y + 110, w - 324, 4); }
            else
            {
                var step = CalendarWeekStrip.StepIn(w); var end = x + 43 + step * 7;
                Glyph(AppIconKind.ChevronLeft, new Rect(x + 11, card.Y + 22, 28, 28), 16); Glyph(AppIconKind.ChevronRight, new Rect(end, card.Y + 22, 28, 28), 16);
                for (var d = 0; d < 7; d++) { var cx = x + 41 + (d + .5) * step; Add(details, cx - 11, card.Y + 14, 22, 6, 3); Add(titles, cx - 6, card.Y + 40, 12, 9); }
                Add(titles, end + 59, card.Y + 20, Math.Min(60, x + w - 18 - end - 59), 9, 4.5); Add(details, end + 59, card.Y + 42, Math.Min(150, x + w - 18 - end - 59), 8);
            }
            return card.Bottom + 14;
        }
        void Cards(string key, double y, bool groups)
        {
            Heading(key, headingX, y, groups ? 74 : 92, groups || _layout.ExpandUngrouped, colour: groups);
            y += row;
            if (!groups && !_layout.ExpandUngrouped) return;
            var cell = TryFindResource("Dashboard.CardCell") is Size size ? size : new Size(256, 144);
            var columns = VirtualizingWrapPanel.ItemsAcross(right - left, cell.Width, _layout.SidebarRoom);
            var step = columns == 1 ? Math.Max(cell.Width, right - left) : (right - left) / columns;
            for (; y < height; y += cell.Height)
                for (var i = 0; i < columns; i++)
                {
                    var card = Track("Card", left + i * step + cardMargin, y + cardMargin, step - 2 * cardMargin, cell.Height - 2 * cardMargin);
                    Add(cards, card.X, card.Y, card.Width, card.Height, cardRadius);
                    Add(titles, card.X + 16, card.Y + 19, 110, 10, 5);
                    Add(details, card.X + 16, card.Y + 47, 188, 8);
                    Add(details, card.X + 16, card.Y + 67, 140, 8);
                    Add(details, card.X + 16, card.Bottom - 26, 72, 12, 6);
                }
        }
        var cardsX = left + cardMargin;
        if (side) Calendar(main + 12, 0, DashboardPage.CalendarColumnWidth - 24);
        else if (_layout is { ShowCalendar: true, CalendarFirst: true }) top = Calendar(cardsX, top, right - cardMargin - cardsX);
        // What is not known yet fills the rest: the first section, as many cards as fit.
        var groupsLead = _layout.ShowGroups && (_layout.GroupsFirst || !_layout.ShowUngrouped);
        if (groupsLead || _layout.ShowUngrouped) Cards("Content.Heading", top, groupsLead);
        else if (_layout is { ShowCalendar: true, CalendarFirst: false } && !side) Calendar(cardsX, top, right - cardMargin - cardsX);

        var creationSize = Metric("Control.Size.Creation", 52);
        var creation = Track("Creation", width - 40 - creationSize, height - 36 - creationSize, creationSize, creationSize);
        Add(controls, creation.X, creation.Y, creation.Width, creation.Height, cardRadius);
        Glyph(AppIconKind.Plus, creation, 22);

        void Faces(GeometryGroup shapes, Brush? brush, SurfaceMaterialKind kind = SurfaceMaterialKind.Raised)
        {
            var paint = SurfaceMaterial.Paint(brush, kind, dark);
            foreach (RectangleGeometry shape in shapes.Children)
            {
                dc.DrawGeometry(paint?.Fill ?? brush, null, shape);
                if (paint is null) continue;
                var innerBounds = shape.Rect; innerBounds.Inflate(-1, -1);
                if (innerBounds.Width <= 0 || innerBounds.Height <= 0) continue;
                var inner = new RectangleGeometry(innerBounds, Math.Max(0, shape.RadiusX - 1), Math.Max(0, shape.RadiusY - 1));
                var edge = new CombinedGeometry(GeometryCombineMode.Exclude, shape, inner); edge.Freeze();
                dc.DrawGeometry(paint.Edge, null, edge);
            }
        }
        Faces(cards, SurfaceBrush);
        Faces(controls, ControlBrush, SurfaceMaterialKind.Neutral);
        var surface = (SurfaceBrush as SolidColorBrush)?.Color ?? (dark ? Colors.Black : Colors.White);
        var foreground = (DetailBrush as SolidColorBrush)?.Color ?? (dark ? Colors.White : Colors.Black);
        Brush Ink(double amount) { var brush = new SolidColorBrush(SurfaceMaterialPalette.Mix(surface, foreground, amount)); brush.Freeze(); return brush; }
        titles.Freeze(); details.Freeze(); shimmer.Freeze(); bars.Freeze();
        dc.DrawGeometry(Ink(dark ? .32 : .27), null, titles);
        dc.DrawGeometry(Ink(dark ? .21 : .16), null, details);
        dc.DrawGeometry(AccentBrush, null, bars);
        dc.PushOpacity(.42);
        var glyphInk = TryFindResource("IconButtonForeground") as Brush ?? DetailBrush;
        foreach (var glyph in glyphs) AppIcon.DrawGlyph(dc, glyph.Kind, glyph.Frame, glyphInk);
        dc.Pop();
        dc.DrawGeometry(_waveBrush, null, shimmer);
        dc.Pop();
        return drawing;
    }
}
