using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Threading;
using Scriblucent.Animations;

namespace Scriblucent.Controls;

/// <summary>
/// Keeps dashboard motion smooth by translating its content between offset commits.
/// A list that makes its own rows commits its real offset each frame instead, unless its panel keeps rows ready.
/// </summary>
internal static class SmoothScrollCompositor
{
    private const double MinCommitIntervalMs = 56;
    private const double MaxCommitIntervalMs = 120;
    private const double MinCommitThresholdPixels = 96;
    private const double MaxCommitThresholdPixels = 200;
    private const double MinCommitDriftPixels = 12;

    /// <summary>
    /// How long stripped shadows and card bitmap caches outlive the scroll animation.
    /// Reading pauses between wheel bursts routinely exceed a second; tearing the surface
    /// state down inside that window re-rasterizes every card on the next burst, which is
    /// pure render-thread cost with no UI-thread signature.
    /// </summary>
    private const double SurfaceHoldReleaseDelayMs = 2600;

    private static ScrollViewer? _surfaceHoldScrollViewer;
    private static DispatcherTimer? _surfaceHoldTimer;

    private static readonly DependencyProperty SessionProperty = DependencyProperty.RegisterAttached(
        "SmoothScrollCompositorSession",
        typeof(Session),
        typeof(SmoothScrollCompositor),
        new PropertyMetadata(null));

    private sealed class Session
    {
        public bool Active;
        public bool DirectOffsetSession;
        /// <summary>Rows made on the way can turn out taller or shorter than guessed, and move the list.</summary>
        public bool MakesRows;
        public Action? SessionBegan;
        public Action? SessionEnded;
        public Action? OffsetChanged;
        public double CommittedX;
        public double CommittedY;
        public double VisualX;
        public double VisualY;
        public DateTime LastCommitUtc = DateTime.MinValue;
        public FrameworkElement? ContentElement;
        /// <summary>Lies over the content and not in it: the keyboard's border of a button is drawn there.</summary>
        public AdornerLayer? Over;
        public TranslateTransform? Translate;
        public double BaselineTranslateX;
        public double BaselineTranslateY;
        public Transform? OriginalTransform;
        public Point OriginalTransformOrigin;
        public bool AddedSmoothTranslateChild;
        public bool WrappedExistingTransform;
        public bool HitTestSuppressed;
        public bool OriginalContentHitTestVisible = true;
        public double DpiScale = 1.0;
        public IReadOnlyList<DashboardVirtualizationHost>? Hosts;
        /// <summary>Static section shells whose content was baked to a BitmapCache for the
        /// session (restored at the surface-hold release).</summary>
        public List<FrameworkElement>? CachedShells;
        /// <summary>Thumbs (the viewer's own scrollbars) that are translated by the drift each frame so the
        /// thumb tracks the gliding content instead of lagging behind the throttled commits.</summary>
        public List<ThumbCompensation> ThumbCompensations { get; } = new();
    }

    private sealed class ThumbCompensation
    {
        public required ScrollViewer Owner;
        public required ScrollBar Bar;
        public required Thumb Thumb;
        public bool IsVertical;
        public TranslateTransform? Translate;
        public Transform? OriginalTransform;
        public double BaselineX;
        public double BaselineY;
        public bool AddedSmoothTranslateChild;
    }

    public static void Begin(ScrollViewer scrollViewer, IReadOnlyList<DashboardVirtualizationHost> hosts)
    {
        if (!ShouldUseCompositor(scrollViewer, hosts))
            return;

        var session = GetOrCreateSession(scrollViewer);
        if (session.Active)
            return;

        // A list that makes its own rows does so as the offset moves: moved between commits, it would show
        // empty strips, unless a screen of rows stands ready on both sides. A dashboard's sections are laid
        // out by their hosts, and finished content is all there already.
        session.MakesRows = hosts.Count == 0 && scrollViewer.CanContentScroll;
        session.DirectOffsetSession = session.MakesRows && !KeepsRowsReady(scrollViewer);

        if (Scriblucent.Services.ScrollPerfDiag.Enabled)
            Scriblucent.Services.ScrollPerfDiag.Log("sessionBegin");

        // Before the offset is captured, so the editor can park a large selection
        // without that change becoming the glide's start position.
        session.SessionBegan?.Invoke();

        session.Active = true;
        session.CommittedX = scrollViewer.HorizontalOffset;
        session.CommittedY = scrollViewer.VerticalOffset;
        session.VisualX = session.CommittedX;
        session.VisualY = session.CommittedY;
        session.LastCommitUtc = DateTime.UtcNow;
        session.ContentElement = session.DirectOffsetSession ? null : ResolveContentElement(scrollViewer);
        session.Translate = null;
        session.DpiScale = System.Windows.Media.VisualTreeHelper.GetDpi(scrollViewer).PixelsPerDip;
        session.Hosts = session.DirectOffsetSession ? null : hosts;

        if (session.DirectOffsetSession)
            return;

        if (session.ContentElement is { } content)
        {
            session.OriginalTransform = content.RenderTransform;
            session.OriginalTransformOrigin = content.RenderTransformOrigin;
            session.Translate = AcquireSmoothTranslate(content, session);
            session.Over = AdornerLayer.GetAdornerLayer(content);

            // While content glides under the cursor, WPF re-hit-tests the moved tree after
            // every frame and fires MouseEnter/Leave storms across the cards. Suspend
            // content hit-testing for the duration of the motion; the ScrollViewer chrome
            // (template root, scrollbars) stays interactive so wheel input keeps flowing.
            // Begun before the last glide gave it back, this one finds it off: what is to be returned
            // is what the first one found, or the content would never take a click again.
            if (!session.HitTestSuppressed) session.OriginalContentHitTestVisible = content.IsHitTestVisible;
            session.HitTestSuppressed = true;
            content.IsHitTestVisible = false;
            DashboardScrollRenderGate.ResetHoveredCards(content);
        }

        if (hosts.Count == 0)
        {
            // Finished content (recent strip, settings, dialogs) glides as a picture and no more. The
            // dashboard's surface hold is not its own, and a nested
            // scroller must not cancel them.
            session.CachedShells = CacheScrollShells(session.ContentElement);
            AddViewerThumbCompensations(session, scrollViewer);
            return;
        }

        var reclaimedHold = TryReclaimSurfaceHold(scrollViewer);
        if (Scriblucent.Services.ScrollPerfDiag.Enabled)
            Scriblucent.Services.ScrollPerfDiag.Log($"reclaimed\t{reclaimedHold}");

        session.CachedShells = CacheScrollShells(session.ContentElement);
        if (Scriblucent.Services.ScrollPerfDiag.Enabled)
            Scriblucent.Services.ScrollPerfDiag.Log($"shellCache\t{session.CachedShells?.Count ?? 0}");

        AddViewerThumbCompensations(session, scrollViewer);
    }

    public static void End(ScrollViewer scrollViewer, double finalX, double finalY)
    {
        if (scrollViewer.GetValue(SessionProperty) is not Session session || !session.Active)
            return;

        if (Scriblucent.Services.ScrollPerfDiag.Enabled)
            Scriblucent.Services.ScrollPerfDiag.Log("sessionEnd");

        Commit(scrollViewer, session, finalX, finalY);

        if (session.DirectOffsetSession)
        {
            session.Active = false;
            session.DirectOffsetSession = false;
            session.SessionEnded?.Invoke();
            return;
        }

        // Trust Commit's clamped target — re-reading VerticalOffset here can still be
        // behind the visual position when commits were throttled during the glide.
        if (session.Translate is { } translate)
        {
            translate.X = session.BaselineTranslateX;
            translate.Y = session.BaselineTranslateY;
        }

        session.Active = false;
        session.SessionEnded?.Invoke();

        var contentRoot = session.ContentElement;
        var restoreHitTest = session.HitTestSuppressed;
        var hitTestVisible = session.OriginalContentHitTestVisible;
        var endedHosts = session.Hosts;
        var endedShells = session.CachedShells;
        session.Hosts = null;
        session.CachedShells = null;
        var teardown = session;

        // Unwrap the translate wrapper only after layout applies the final commit so
        // removing drift compensation does not flash a sub-pixel gap for one frame.
        scrollViewer.Dispatcher.BeginInvoke(() =>
        {
            scrollViewer.UpdateLayout();

            if (restoreHitTest && contentRoot is { } content && !teardown.Active)
                content.IsHitTestVisible = hitTestVisible;

            if (!teardown.Active)
            {
                teardown.HitTestSuppressed = false;
                RestoreContentTransform(teardown);
                teardown.Translate = null;
                teardown.ContentElement = null;
                teardown.Over = null;
            }

            // A dashboard's cards stay pictures between two bursts, and are let go once it has settled.
            // Finished content holds fields and buttons and is live again at once, but for what a
            // newer glide on this same viewer already pictures.
            if (endedHosts is { Count: > 0 })
                BeginSurfaceHold(scrollViewer, endedShells);
            else
                RestoreCachedShells(teardown is { Active: true, CachedShells: { } current } ? endedShells?.Except(current).ToList() : endedShells);
            RestoreThumbCompensations(teardown);
        }, DispatcherPriority.Loaded);
    }

    /// <summary>
    /// Cancels a pending surface release. Returns true when the hold belonged to the same
    /// viewer, so its card caches can be reused as-is.
    /// </summary>
    private static bool TryReclaimSurfaceHold(ScrollViewer scrollViewer)
    {
        var holder = _surfaceHoldScrollViewer;
        if (holder is null)
            return false;

        _surfaceHoldTimer?.Stop();
        _surfaceHoldScrollViewer = null;

        if (ReferenceEquals(holder, scrollViewer))
            return true;

        RestoreCachedShells(_surfaceHoldShells);
        _surfaceHoldShells = null;
        return false;
    }

    private static List<FrameworkElement>? _surfaceHoldShells;

    private static void BeginSurfaceHold(ScrollViewer scrollViewer, List<FrameworkElement>? shells)
    {
        _surfaceHoldScrollViewer = scrollViewer;
        _surfaceHoldShells = shells;

        if (_surfaceHoldTimer is null)
        {
            _surfaceHoldTimer = new DispatcherTimer(DispatcherPriority.Background)
            {
                Interval = TimeSpan.FromMilliseconds(SurfaceHoldReleaseDelayMs)
            };
            _surfaceHoldTimer.Tick += (_, _) => ReleaseSurfaceHold();
        }

        _surfaceHoldTimer.Stop();
        _surfaceHoldTimer.Start();
    }

    private static void ReleaseSurfaceHold()
    {
        _surfaceHoldTimer?.Stop();
        if (_surfaceHoldScrollViewer is null)
            return;

        _surfaceHoldScrollViewer = null;
        if (Scriblucent.Services.ScrollPerfDiag.Enabled)
            Scriblucent.Services.ScrollPerfDiag.Log("holdRelease");
        RestoreCachedShells(_surfaceHoldShells);
        _surfaceHoldShells = null;
    }

    public static bool TryApply(
        ScrollViewer scrollViewer,
        double visualX,
        double visualY,
        bool forceCommit,
        out double committedX,
        out double committedY)
    {
        committedX = visualX;
        committedY = visualY;

        if (scrollViewer.GetValue(SessionProperty) is not Session session || !session.Active)
            return false;

        if (session.DirectOffsetSession)
        {
            var scale = session.DpiScale > 0 ? session.DpiScale : 1.0;
            var snappedX = SnapOffset(visualX, scrollViewer.ScrollableWidth, scale);
            var snappedY = SnapOffset(visualY, scrollViewer.ScrollableHeight, scale);
            if (forceCommit || snappedX != session.CommittedX || snappedY != session.CommittedY)
                Commit(scrollViewer, session, visualX, visualY);

            committedX = session.CommittedX;
            committedY = session.CommittedY;
            return true;
        }

        session.VisualX = visualX;
        session.VisualY = visualY;
        UpdateTransform(session);

        if (forceCommit || ShouldCommit(session, scrollViewer))
            Commit(scrollViewer, session, visualX, visualY);
        else
            session.OffsetChanged?.Invoke();

        committedX = session.CommittedX;
        committedY = session.CommittedY;
        return true;
    }

    public static bool TryGetVerticalDrift(ScrollViewer scrollViewer, out double drift)
    {
        drift = 0;
        if (scrollViewer.GetValue(SessionProperty) is not Session { Active: true } session)
            return false;

        drift = session.VisualY - session.CommittedY;
        return Math.Abs(drift) > 0.01;
    }

    public static bool TryGetHorizontalDrift(ScrollViewer scrollViewer, out double drift)
    {
        drift = 0;
        if (scrollViewer.GetValue(SessionProperty) is not Session { Active: true } session)
            return false;

        drift = session.VisualX - session.CommittedX;
        return Math.Abs(drift) > 0.01;
    }

    /// <summary>How far the list itself moved from where a glide last put it, as rows above turned out
    /// taller or shorter than guessed. Told once: the glide goes on from there.</summary>
    internal static double TakeOwnMove(ScrollViewer scrollViewer)
    {
        if (scrollViewer.GetValue(SessionProperty) is not Session { Active: true, MakesRows: true } session
            || !scrollViewer.IsMeasureValid || !scrollViewer.IsArrangeValid)
            return 0;

        var by = scrollViewer.VerticalOffset - session.CommittedY;
        if (Math.Abs(by) <= 0.5)
            return 0;

        session.CommittedY += by;
        session.VisualY += by;
        return by;
    }

    public static bool IsActive(ScrollViewer scrollViewer)
        => scrollViewer.GetValue(SessionProperty) is Session { Active: true };

    // Viewport chrome can follow the visible glide without polling every rendering frame
    // or waiting for the throttled native offset commits. Observers belong to this viewer.
    internal static void ObserveOffset(ScrollViewer viewer, Action observer)
        => GetOrCreateSession(viewer).OffsetChanged += observer;

    internal static void UnobserveOffset(ScrollViewer viewer, Action observer)
    {
        if (viewer.GetValue(SessionProperty) is Session session)
            session.OffsetChanged -= observer;
    }

    internal static double GetVisualOffset(ScrollViewer viewer, Orientation along)
    {
        var session = viewer.GetValue(SessionProperty) is Session { Active: true } active ? active : null;
        return along == Orientation.Vertical ? session?.VisualY ?? viewer.VerticalOffset : session?.VisualX ?? viewer.HorizontalOffset;
    }

    private static bool ShouldUseCompositor(ScrollViewer scrollViewer, IReadOnlyList<DashboardVirtualizationHost> hosts)
    {
        if (ReducedMotionPreferences.ShouldDisableMotion)
            return false;

        return hosts.Count > 0 || scrollViewer.ScrollableHeight > 1 || scrollViewer.ScrollableWidth > 1;
    }

    private static bool ShouldCommit(Session session, ScrollViewer scrollViewer)
    {
        var driftY = Math.Abs(session.VisualY - session.CommittedY);
        var driftX = Math.Abs(session.VisualX - session.CommittedX);
        var threshold = ResolveCommitThresholdPixels(scrollViewer);

        if (driftY >= threshold || driftX >= threshold)
            return true;

        // Interval commits keep the scrollbar tracking, but skip them while drift is
        // negligible (easing tail) — the final commit is forced when the impulse ends.
        if (driftY < MinCommitDriftPixels && driftX < MinCommitDriftPixels)
            return false;

        var elapsedMs = (DateTime.UtcNow - session.LastCommitUtc).TotalMilliseconds;
        return elapsedMs >= ResolveCommitIntervalMs(scrollViewer);
    }

    private static double ResolveCommitIntervalMs(ScrollViewer scrollViewer)
    {
        var viewport = Math.Max(scrollViewer.ViewportHeight, scrollViewer.ViewportWidth);
        if (viewport <= 0)
            viewport = 720;

        return Math.Clamp(40 + viewport * 0.045, MinCommitIntervalMs, MaxCommitIntervalMs);
    }

    private static double ResolveCommitThresholdPixels(ScrollViewer scrollViewer)
    {
        var viewport = Math.Max(scrollViewer.ViewportHeight, scrollViewer.ViewportWidth);
        if (viewport <= 0)
            viewport = 720;

        return Math.Clamp(viewport * 0.10, MinCommitThresholdPixels, MaxCommitThresholdPixels);
    }

    private static void Commit(ScrollViewer scrollViewer, Session session, double visualX, double visualY)
    {
        // Snap the committed offset to whole device pixels: the ScrollViewer content is what the
        // glyphs anchor to once the drift translate clears; committing to fractional offsets
        // re-rasterizes the glyph cache at each commit.
        var scale = session.DpiScale > 0 ? session.DpiScale : 1.0;
        var clampedX = SnapOffset(visualX, scrollViewer.ScrollableWidth, scale);
        var clampedY = SnapOffset(visualY, scrollViewer.ScrollableHeight, scale);
        var xChanged = clampedX != session.CommittedX;
        var yChanged = clampedY != session.CommittedY;

        session.CommittedX = clampedX;
        session.CommittedY = clampedY;
        session.VisualX = clampedX;
        session.VisualY = clampedY;
        session.LastCommitUtc = DateTime.UtcNow;
        if (Scriblucent.Services.ScrollPerfDiag.Enabled)
        {
            if (session.DirectOffsetSession)
                Scriblucent.Services.ScrollPerfDiag.LogCommit(clampedY);
            else
                Scriblucent.Services.ScrollPerfDiag.Log($"commit\ty={clampedY:F0}");
        }

        if (scrollViewer.ScrollableWidth > 0
            && (!session.DirectOffsetSession || xChanged || Math.Abs(scrollViewer.HorizontalOffset - clampedX) > 0.5 / scale))
            scrollViewer.ScrollToHorizontalOffset(clampedX);
        if (scrollViewer.ScrollableHeight > 0
            && (!session.DirectOffsetSession || yChanged || Math.Abs(scrollViewer.VerticalOffset - clampedY) > 0.5 / scale))
            scrollViewer.ScrollToVerticalOffset(clampedY);

        UpdateTransform(session);
        session.OffsetChanged?.Invoke();
    }

    private static void UpdateTransform(Session session)
    {
        var scale = session.DpiScale > 0 ? session.DpiScale : 1.0;
        if (session.Translate is { } translate)
        {
            // Snap the translate to whole device pixels: under a fractional translate, Display-mode
            // text whose glyph origins snap to whole pixels re-rasterizes every frame - a major
            // scroll frame-spike source.
            translate.X = Snap(session.BaselineTranslateX - (session.VisualX - session.CommittedX), scale);
            translate.Y = Snap(session.BaselineTranslateY - (session.VisualY - session.CommittedY), scale);
            // Told of layout only, it would stay behind until the next commit.
            if (session.Over is { } over && VisualTreeHelper.GetChildrenCount(over) > 0) over.Update();
        }

        UpdateThumbCompensations(session);
    }

    internal static void RegisterSessionLifecycle(ScrollViewer scrollViewer, Action began, Action ended)
    {
        var session = GetOrCreateSession(scrollViewer);
        session.SessionBegan = began;
        session.SessionEnded = ended;
    }

    internal static void UnregisterSessionLifecycle(ScrollViewer scrollViewer, Action began, Action ended)
    {
        if (scrollViewer.GetValue(SessionProperty) is not Session session)
            return;

        if (session.SessionBegan == began)
            session.SessionBegan = null;
        if (session.SessionEnded == ended)
            session.SessionEnded = null;
    }

    /// <summary>
    /// The thumb reflects the ScrollViewer's committed offset, which only advances at the
    /// throttled commits - so during the glide the thumb visibly lags the drifting content.
    /// Translating the thumb by the drift (scaled by the thumb's travel range over the
    /// scrollable extent, opposite of the content's translate) pins it to the visual
    /// position every frame, with no extra commits. Because the compensation is
    /// r * drift with r = thumbRange / scrollable, the thumb's visual position maps to
    /// r * committed + r * drift = r * visual - monotonic during the glide, no sawtooth at
    /// commits, and always inside the track.
    /// </summary>
    private static void UpdateThumbCompensations(Session session)
    {
        if (session.ThumbCompensations.Count == 0)
            return;

        var scale = session.DpiScale > 0 ? session.DpiScale : 1.0;
        var driftX = session.VisualX - session.CommittedX;
        var driftY = session.VisualY - session.CommittedY;
        foreach (var compensation in session.ThumbCompensations)
        {
            if (compensation.Translate is not { } translate)
                continue;

            var thumbRange = compensation.IsVertical
                ? compensation.Bar.ActualHeight - compensation.Thumb.ActualHeight
                : compensation.Bar.ActualWidth - compensation.Thumb.ActualWidth;
            var scrollable = compensation.IsVertical
                ? compensation.Owner.ScrollableHeight
                : compensation.Owner.ScrollableWidth;
            var ratio = scrollable > 0 ? Math.Max(0, thumbRange) / scrollable : 0;

            if (compensation.IsVertical)
                translate.Y = Snap(compensation.BaselineY + driftY * ratio, scale);
            else
                translate.X = Snap(compensation.BaselineX + driftX * ratio, scale);
        }
    }

    private static void RestoreThumbCompensations(Session session)
    {
        foreach (var compensation in session.ThumbCompensations)
        {
            if (compensation.Translate is { } translate)
            {
                translate.X = compensation.BaselineX;
                translate.Y = compensation.BaselineY;

                if (compensation.AddedSmoothTranslateChild
                    && compensation.OriginalTransform is TransformGroup group)
                    group.Children.Remove(translate);
            }

            compensation.Thumb.RenderTransform = compensation.OriginalTransform;
        }

        session.ThumbCompensations.Clear();
    }

    private static void AddViewerThumbCompensations(Session session, ScrollViewer scrollViewer)
    {
        if (scrollViewer.Template?.FindName("PART_VerticalScrollBar", scrollViewer) is ScrollBar verticalBar)
            AddThumbCompensation(session, scrollViewer, verticalBar, isVertical: true);

        if (scrollViewer.Template?.FindName("PART_HorizontalScrollBar", scrollViewer) is ScrollBar horizontalBar)
            AddThumbCompensation(session, scrollViewer, horizontalBar, isVertical: false);
    }

    private static void AddThumbCompensation(Session session, ScrollViewer owner, ScrollBar bar, bool isVertical)
    {
        bar.ApplyTemplate();
        if (bar.Template?.FindName("PART_Thumb", bar) is not Thumb thumb)
            return;

        var compensation = new ThumbCompensation
        {
            Owner = owner,
            Bar = bar,
            Thumb = thumb,
            IsVertical = isVertical,
            OriginalTransform = thumb.RenderTransform
        };
        compensation.Translate = PrepareThumbTranslate(thumb, compensation);
        session.ThumbCompensations.Add(compensation);
    }

    private static TranslateTransform? PrepareThumbTranslate(Thumb thumb, ThumbCompensation compensation)
    {
        if (thumb.RenderTransform is TranslateTransform translate && !translate.IsFrozen)
        {
            compensation.BaselineX = translate.X;
            compensation.BaselineY = translate.Y;
            return translate;
        }

        if (thumb.RenderTransform is TransformGroup group && !group.IsFrozen)
        {
            var existing = group.Children.OfType<TranslateTransform>().FirstOrDefault();
            if (existing is not null && !existing.IsFrozen)
            {
                compensation.BaselineX = existing.X;
                compensation.BaselineY = existing.Y;
                return existing;
            }

            translate = new TranslateTransform();
            group.Children.Add(translate);
            compensation.AddedSmoothTranslateChild = true;
            return translate;
        }

        translate = new TranslateTransform();
        thumb.RenderTransform = translate;
        return translate;
    }

    private static double Snap(double value, double scale)
        => Math.Round(value * scale) / scale;

    private static double SnapOffset(double value, double scrollableExtent, double scale)
        => scrollableExtent > 0 ? Snap(Math.Clamp(value, 0, scrollableExtent), scale) : 0;

    private static TranslateTransform AcquireSmoothTranslate(FrameworkElement content, Session session)
    {
        if (content.RenderTransform is TranslateTransform translate && !translate.IsFrozen)
        {
            session.BaselineTranslateX = translate.X;
            session.BaselineTranslateY = translate.Y;
            return translate;
        }

        if (content.RenderTransform is TransformGroup group && !group.IsFrozen)
        {
            var existing = group.Children.OfType<TranslateTransform>().FirstOrDefault();
            if (existing is not null && !existing.IsFrozen)
            {
                session.BaselineTranslateX = existing.X;
                session.BaselineTranslateY = existing.Y;
                return existing;
            }

            translate = new TranslateTransform();
            group.Children.Add(translate);
            session.AddedSmoothTranslateChild = true;
            return translate;
        }

        if (content.RenderTransform is { IsFrozen: false } existingTransform)
        {
            var wrapper = new TransformGroup();
            wrapper.Children.Add(existingTransform);
            translate = new TranslateTransform();
            wrapper.Children.Add(translate);
            content.RenderTransform = wrapper;
            session.WrappedExistingTransform = true;
            return translate;
        }

        session.BaselineTranslateX = 0;
        session.BaselineTranslateY = 0;
        translate = new TranslateTransform();
        content.RenderTransform = translate;
        return translate;
    }

    private static void RestoreContentTransform(Session session)
    {
        if (session.ContentElement is not { } content)
            return;

        if (session.Translate is { } translate)
        {
            translate.X = session.BaselineTranslateX;
            translate.Y = session.BaselineTranslateY;

            if (session.AddedSmoothTranslateChild && session.OriginalTransform is TransformGroup group)
                group.Children.Remove(translate);
        }

        if (session.WrappedExistingTransform)
            content.RenderTransform = session.OriginalTransform;

        content.RenderTransformOrigin = session.OriginalTransformOrigin;
    }

    private static bool KeepsRowsReady(ScrollViewer scrollViewer)
        => scrollViewer.Content is ItemsPresenter rows && VisualTreeHelper.GetChildrenCount(rows) > 0
            && VisualTreeHelper.GetChild(rows, 0) is SteadyStackPanel;

    private static FrameworkElement? ResolveContentElement(ScrollViewer scrollViewer)
        => scrollViewer.Content as FrameworkElement;

    /// <summary>
    /// Bakes the scroll content's static section shells (solid rounded Borders) to a
    /// BitmapCache for the session so the per-frame translate repaint skips their fills,
    /// headers and chrome. Shells that contain a virtualization host are excluded: they hold
    /// the realized cards, which change every commit - baking them would re-rasterize worse
    /// than not caching. Parts that are pictures already (card faces) are left as they are.
    /// Only descends into un-baked subtrees.
    /// </summary>
    internal static List<FrameworkElement>? CacheScrollShells(FrameworkElement? root)
    {
        if (root is null)
            return null;

        var cached = new List<FrameworkElement>();
        CacheScrollShellsWalk(root, cached);
        return cached.Count > 0 ? cached : null;
    }

    private static void CacheScrollShellsWalk(DependencyObject node, List<FrameworkElement> cached)
    {
        if (node is DashboardGroupCard { IsViewportActive: false } or UIElement { CacheMode: not null }) return;
        // WPF's virtualizing item panels recycle their children while scrolling. Caching a
        // realized row as a static shell makes WPF repaint that bitmap whenever the container
        // takes the next item, which is especially costly in very large ListBoxes (Trash).
        if (node is VirtualizingPanel)
            return;

        if (node is Border { Background: System.Windows.Media.SolidColorBrush { Color.A: > 0 } } border
            && border.CornerRadius.TopLeft > 0
            && !HasVirtualizationHostDescendant(border))
        {
            border.CacheMode = new BitmapCache { EnableClearType = true, SnapsToDevicePixels = true };
            cached.Add(border);
            return;
        }

        var count = VisualTreeHelper.GetChildrenCount(node);
        for (var i = 0; i < count; i++)
            CacheScrollShellsWalk(VisualTreeHelper.GetChild(node, i), cached);
    }

    private static bool HasVirtualizationHostDescendant(DependencyObject root)
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            // A list with a scroller of its own (the calendar's agenda) stands still while the page
            // moves. Counting it broke the calendar into dozens of small pictures among live parts, and
            // the page ran at half the frame rate with the calendar in view.
            if (child is ScrollViewer)
                continue;
            if (child is DashboardVirtualizationHost or VirtualizingPanel)
                return true;

            if (HasVirtualizationHostDescendant(child))
                return true;
        }

        return false;
    }

    internal static void RestoreCachedShells(List<FrameworkElement>? shells)
    {
        if (shells is null)
            return;

        foreach (var shell in shells)
        {
            if (shell.CacheMode is not null)
                shell.CacheMode = null;
        }
    }

    private static Session GetOrCreateSession(ScrollViewer scrollViewer)
    {
        if (scrollViewer.GetValue(SessionProperty) is Session session)
            return session;

        session = new Session();
        scrollViewer.SetValue(SessionProperty, session);
        return session;
    }
}
