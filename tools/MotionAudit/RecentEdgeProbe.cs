using System.Collections;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Xml.Linq;
using Scriblucent.Animations;
using Scriblucent.Behaviors;
using Scriblucent.Controls;

internal static partial class Program
{
    private static void ProbeRecentEdges()
    {
        foreach (var theme in new[] { "Light", "Dark" })
        {
            LoadNativeControlResources(theme); MotionPolicy.Configure(MotionPreference.Off, false);
            ProbeRecentEdgePixels(theme);
            {
                var cards = new StackPanel { Orientation = Orientation.Horizontal };
                void Fill(int count) { cards.Children.Clear(); for (var i = 0; i < count; i++) cards.Children.Add(new Border { Width = 142, Height = 58, Margin = new Thickness(0, 0, 10, 0), Background = Brushes.SteelBlue }); }
                Fill(8);
                var root = new ScrollViewer { Style = (Style)_app.FindResource("RecentItemsStripScrollViewerStyle"), Content = cards, Margin = new Thickness(20), VerticalAlignment = VerticalAlignment.Top };
                var surface = new SurfaceMaterialBorder { Style = (Style)_app.FindResource("WorkspaceFrameStyle"), Child = root };
                var window = new Window { Content = surface, Width = 720, Height = 240, ShowInTaskbar = false, ShowActivated = false, UseLayoutRounding = true };
                try
                {
                    window.Show(); Pump(180);
                    var viewer = root;
                    var fade = ControlTree(viewer).OfType<ScrollEdgeFade>().Single();
                    var presenter = (ScrollContentPresenter)viewer.Template.FindName("PART_ScrollContentPresenter", viewer);
                    Require(!fade.IsHitTestVisible && viewer.OpacityMask is null && presenter.OpacityMask is null,
                        "Recent edge treatment intercepted input or masked the live content tree.");
                    Require(fade.ActualWidth == presenter.ActualWidth && fade.ActualHeight == presenter.ActualHeight,
                        "Recent fades did not follow the content viewport.");
                    Require(fade.StartFade == 0 && fade.EndFade == 12, "Initial Recents faded the wrong edge.");
                    viewer.ScrollToHorizontalOffset(viewer.ScrollableWidth / 2); Pump(80);
                    Require(fade.StartFade == 12 && fade.EndFade == 12, "Middle of Recents lost an overflowing edge.");
                    SaveControlCapture(surface, $"recent-edges-{theme}");
                    viewer.ScrollToRightEnd(); Pump(80);
                    Require(fade.StartFade == 12 && fade.EndFade == 0, "Final recent card retained its trailing fade.");
                    viewer.ScrollToHorizontalOffset(4); Pump(60);
                    Require(Math.Abs(fade.StartFade - 4) < .1, "Leading fade snapped on at full width.");
                    viewer.ScrollToLeftEnd(); Pump(60);
                    MotionPolicy.Configure(MotionPreference.Full, false);
                    SmoothScrollCompositor.Begin(viewer, Array.Empty<DashboardVirtualizationHost>());
                    Require(SmoothScrollCompositor.TryApply(viewer, 4, 0, false, out _, out _), "Recent glide did not start.");
                    Require(viewer.HorizontalOffset == 0 && Math.Abs(fade.StartFade - 4) < .1,
                        "Recent fade waited for a native offset commit instead of following the visible glide.");
                    SmoothScrollCompositor.TryApply(viewer, 8, 0, true, out _, out _);
                    Require(Math.Abs(fade.StartFade - 8) < .1, "Fade jumped back during a pending native commit.");
                    Pump(40);
                    Require(Math.Abs(fade.StartFade - 8) < .1, "Fade lost its position after a native commit.");
                    SmoothScrollCompositor.End(viewer, 8, 0); Pump(40);
                    Require(Math.Abs(fade.StartFade - 8) < .1, "Fade jumped when the glide finished.");
                    MotionPolicy.Configure(MotionPreference.Off, false);
                    Fill(1);
                    Pump(100);
                    Require(viewer.ScrollableWidth == 0 && fade.StartFade == 0 && fade.EndFade == 0, "Fades remained when all recent cards fit.");
                    window.Width = 420; Pump(80); Fill(8); Pump(100);
                    Require(fade.EndFade > 0 && fade.ActualWidth <= viewer.ActualWidth, "Resized recent viewport did not update overflow.");
                    foreach (var mode in new[] { MotionPreference.Full, MotionPreference.Reduced, MotionPreference.Off })
                    {
                        MotionPolicy.Configure(mode, false); viewer.ScrollToRightEnd(); Pump(60);
                        Require(fade.EndFade == 0 && fade.StartFade > 0, "Motion setting changed functional edge cues.");
                        viewer.ScrollToLeftEnd(); Pump(60);
                    }
                    MotionPolicy.Configure(MotionPreference.Off, false);
                    Console.WriteLine($"{theme}: all overflow states, shrink-to-fit, resize and motion settings passed.");
                }
                finally { window.Close(); Pump(40); }
            }
        }
    }
    /// <summary>The Recent row of a dashboard: whatever moved it, every card rests whole or out of sight, and nothing is veiled.</summary>
    private static void CheckRecentRow(PostedInput input, Window main, FrameworkElement page, Action<string> shot)
    {
        var strip = (ScrollViewer)page.FindName("RecentStrip"); var older = (Button)page.FindName("RecentOlder"); var newer = (Button)page.FindName("RecentNewer");
        var fade = ControlTree(strip).OfType<ScrollEdgeFade>().Single();
        void Whole(string after, double drawn = 1)
        {
            Pump(900);
            var cards = ControlTree(strip).OfType<Button>().Select(card => card.TransformToAncestor(strip).TransformBounds(new Rect(card.RenderSize))).Select(at => (at.Left, ActualWidth: at.Width)).ToArray();
            var cut = cards.Where(card => card.Left < strip.ActualWidth - 1 && card.Left + card.ActualWidth > 1 && (card.Left < 6 || card.Left + card.ActualWidth > strip.ActualWidth - 6)).ToArray();
            Require(cards.Length > 0 && cut.Length == 0, $"{after}: a recent card rests cut off, at {string.Join(", ", cut)} in {strip.ActualWidth:F1}.");
            Require(fade.StartFade == 0 && fade.EndFade == 0, $"{after}: the resting row is veiled ({fade.StartFade:F1}, {fade.EndFade:F1}).");
            var last = cards.Where(card => card.Left + card.ActualWidth <= strip.ActualWidth).Max(card => card.Left + card.ActualWidth);
            Require(strip.ScrollableWidth < 1 || Math.Abs(strip.ActualWidth - 8 * drawn - last) < 1.5, $"{after}: the row does not reach its end ({last:F1} of {strip.ActualWidth:F1}).");
        }
        void Wheel(int delta) => strip.RaiseEvent(new System.Windows.Input.MouseWheelEventArgs(System.Windows.Input.Mouse.PrimaryDevice, Environment.TickCount, delta) { RoutedEvent = UIElement.PreviewMouseWheelEvent, Source = strip });
        // Every card on screen takes a real click, and only the card under the pointer does.
        void Clicks(string after)
        {
            object? opened = null; var cards = ControlTree(strip).OfType<Button>().ToArray();
            RoutedEventHandler caught = (sender, e) => { opened = sender; e.Handled = true; };
            // Without its item a card opens nothing, so the page stays in front.
            foreach (var card in cards) { card.AddHandler(ButtonBase.ClickEvent, caught); card.SetCurrentValue(FrameworkElement.TagProperty, null); }
            var dead = new List<string>();
            foreach (var card in cards)
            {
                var left = card.TranslatePoint(new Point(), strip).X; if (left < 0 || left + card.ActualWidth > strip.ActualWidth) continue;
                opened = null; input.Click(card, new Point(card.ActualWidth / 2, 29), 60);
                if (opened != card) dead.Add($"{left:F0}: {(Mouse.DirectlyOver as FrameworkElement)?.GetType().Name}");
            }
            foreach (var card in cards) { card.RemoveHandler(ButtonBase.ClickEvent, caught); card.GetBindingExpression(FrameworkElement.TagProperty)!.UpdateTarget(); }
            Require(dead.Count == 0, $"{after}: recent cards take no click, at {string.Join(", ", dead)}.");
        }
        Whole("at first"); Clicks("at first");
        Require(older.IsVisible == strip.ScrollableWidth > 1 && newer.IsVisible == older.IsVisible, "The arrows are not there exactly when there is more than fits.");
        if (!older.IsVisible) return;
        Require(older.IsEnabled && !newer.IsEnabled, "At the newest card the wrong arrow is offered.");
        older.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)); Pump(60); shot("-recent-turning"); Whole("after an arrow"); Clicks("after an arrow"); shot("-recent-turned");
        Require(strip.HorizontalOffset > 1 && newer.IsEnabled, "The arrow turned nothing.");
        newer.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent)); Whole("after the way back"); Clicks("after the way back"); Require(strip.HorizontalOffset == 0, "The way back stopped short.");
        // One turn begun while another is still gliding.
        foreach (var arrow in new[] { older, newer, older, newer }) input.Click(arrow, new Point(arrow.ActualWidth / 2, arrow.ActualHeight / 2), 50);
        Whole("after quick turns"); Clicks("after quick turns");
        Wheel(-120); Whole("after a notch of the wheel"); Clicks("after a notch"); Require(strip.HorizontalOffset > 1, "A notch of the wheel moved nothing.");
        for (var i = 0; i < 6; i++) { Wheel(12); Pump(16); } Whole("after small steps of a touchpad");
        strip.ScrollToHorizontalOffset(SmoothScrollBehavior.GetStep(strip) * .4); Whole("left in between"); Clicks("left in between");
        strip.ScrollToRightEnd(); Whole("at the oldest"); var width = main.Width;
        foreach (var by in new[] { -40d, -130, 60, 0 }) { main.Width = width + by; Whole($"in a window {by} wider"); }
        foreach (var place in new[] { "oldest", "newest" })
        {
            if (place == "newest") { strip.ScrollToLeftEnd(); Whole("back at the newest"); }
            foreach (var way in new[] { "opened", "closed" })
            {
                var first = Math.Round(strip.HorizontalOffset / SmoothScrollBehavior.GetStep(strip));
                ((Scriblucent.ViewModels.MainViewModel)main.DataContext).ToggleSidebarCommand.Execute(null); Whole($"at the {place}, the sidebar {way}"); Clicks($"at the {place}, the sidebar {way}");
                Require(place == "oldest" || Math.Round(strip.HorizontalOffset / SmoothScrollBehavior.GetStep(strip)) == first, $"The sidebar {way} moved the row on.");
            }
        }
        // The first moment of a slide, held still: laid out for the width it ends at, drawn at the one it has.
        foreach (var by in new[] { -168d, 168 }) { RecentRow.In(strip)!.Hold(by); Whole($"held for a slide by {by}", strip.ActualWidth / (strip.ActualWidth + by)); shot(by < 0 ? "-recent-held-narrower" : "-recent-held-wider"); RecentRow.In(strip)!.Hold(null); Whole("let go"); }
        Console.WriteLine($"recent row: {ControlTree(strip).OfType<Button>().Count()} cards, {SmoothScrollBehavior.GetStep(strip) - 16:F1} wide, whole after every move");
    }

    private static void ProbeRecentEdgePixels(string theme)
    {
        var viewer = new ScrollViewer { Style = (Style)_app.FindResource("RecentItemsStripScrollViewerStyle"),
            Height = 100, Margin = new Thickness(20), VerticalAlignment = VerticalAlignment.Center,
            Content = new Border { Width = 1200, Height = 80, Background = Brushes.SteelBlue } };
        var surface = new SurfaceMaterialBorder { Style = (Style)_app.FindResource("WorkspaceFrameStyle"), Child = viewer };
        var window = new Window { Width = 600, Height = 340, Content = surface, ShowActivated = false, ShowInTaskbar = false };
        try
        {
            window.Show(); Pump(100); viewer.ScrollToHorizontalOffset(100); Pump(80);
            var fade = ControlTree(viewer).OfType<ScrollEdgeFade>().Single();
            foreach (var height in new[] { 340d, 480d })
            {
                window.Height = height; Pump(80);
                fade.Visibility = Visibility.Hidden; Pump(30); var original = Snapshot(surface, 2);
                fade.Visibility = Visibility.Visible; Pump(30); var softened = Snapshot(surface, 2);
                viewer.Visibility = Visibility.Hidden; Pump(30); var background = Snapshot(surface, 2); viewer.Visibility = Visibility.Visible; Pump(30);
                SaveControlCapture(surface, $"recent-edges-material-{theme}-{height}");
                static byte[] Pixel(BitmapSource bitmap, Point point)
                {
                    var value = new byte[4]; bitmap.CopyPixels(new Int32Rect((int)Math.Floor(point.X * 2), (int)Math.Floor(point.Y * 2), 1, 1), value, 4, 0); return value;
                }
                static int Difference(byte[] first, byte[] second) => Enumerable.Range(0, 3).Max(index => Math.Abs(first[index] - second[index]));
                foreach (var y in new[] { 8d, fade.ActualHeight / 2, fade.ActualHeight - 8 })
                foreach (var edge in new[] { .5, fade.ActualWidth - .5 })
                {
                    var point = fade.TranslatePoint(new Point(edge, y), surface);
                    Require(Difference(Pixel(softened, point), Pixel(background, point)) <= 4,
                        $"Fade did not match the shaded workspace background at {point}: actual={string.Join(',', Pixel(softened, point))}, background={string.Join(',', Pixel(background, point))}, original={string.Join(',', Pixel(original, point))}.");
                }
                var center = fade.TranslatePoint(new Point(fade.ActualWidth / 2, fade.ActualHeight / 2), surface);
                Require(Difference(Pixel(original, center), Pixel(softened, center)) == 0, "Fade softened text/content in the center of the viewport.");
            }
            Console.WriteLine($"{theme}: pixel checks passed for background continuity after resizing and unchanged central content.");
        }
        finally { window.Close(); Pump(40); }
    }
}
