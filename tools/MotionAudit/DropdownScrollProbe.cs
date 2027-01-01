using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;

internal static partial class Program
{
    // --everyday --part=heading-scroll, editor-scroll, choices-scroll, dialog-scroll or library-scroll.
    // Add --viewport-only to compare with no offscreen row cache. Measure a row on screen,
    // since a compositor can translate the list between updates of ScrollViewer.VerticalOffset.
    private static void MeasureDropdownScroll(ComboBox box, PostedInput input)
    {
        var popup = (Popup)box.Template.FindName("PART_Popup", box);
        var viewer = ControlTree(popup.Child).OfType<ScrollViewer>().First();
        var panel = ControlTree(viewer).OfType<Panel>().First(p => p.IsItemsHost);
        var point = new Point(viewer.ActualWidth / 2, viewer.ActualHeight / 2);
        input.Move(viewer, point);
        Pump(200);
        // Include previously visited rows above the viewport as well as rows below it.
        if (viewer.ScrollableHeight > viewer.ViewportHeight * 4)
        {
            viewer.ScrollToVerticalOffset(viewer.ScrollableHeight / 2);
            Pump(400);
        }
        else if (viewer.ScrollableHeight - viewer.VerticalOffset < viewer.ViewportHeight)
        {
            viewer.ScrollToTop();
            Pump(200);
        }
        var burst = Math.Clamp((int)((viewer.ScrollableHeight - viewer.VerticalOffset) / (viewer.ViewportHeight * .23)) - 1, 1, 7);
        // The timer sends the burst without entering another dispatcher frame per notch.
        var wheel = new PostedInput(_ => { });
        Console.WriteLine($"{box.Name} {panel.GetType().Name} {panel.Children.Count}/{box.Items.Count} rows, viewport={viewer.ViewportHeight:F0} offset={viewer.VerticalOffset:F0}/{viewer.ScrollableHeight:F0}");
        if (viewer.ScrollableHeight - viewer.VerticalOffset >= viewer.ViewportHeight * .46) Run(1, -120);
        Run(burst, -120);
        Run(burst, 120);

        void Run(int steps, int delta)
        {
            var start = viewer.VerticalOffset;
            var changes = new List<double>();
            double travel = 0, reversal = 0;
            var clock = new Stopwatch();
            var drawn = TimeSpan.MinValue;
            var row = Anchor();
            var y = Top(row);
            double Top(UIElement item) => item.TranslatePoint(default, viewer).Y;
            UIElement Anchor() => panel.Children.Cast<UIElement>().MinBy(item => Math.Abs(Top(item) - point.Y))!;
            void Frame(object? sender, EventArgs args)
            {
                if (args is not RenderingEventArgs frame || drawn == frame.RenderingTime) return;
                drawn = frame.RenderingTime;
                var now = clock.Elapsed.TotalMilliseconds;
                var next = Top(row);
                travel += y - next;
                reversal = Math.Max(reversal, Math.Sign(delta) * (y - next));
                if (Math.Abs(next - y) > 0.01) changes.Add(now);
                if (next < point.Y / 2 || next >= point.Y * 1.5) row = Anchor();
                y = Top(row);
            }
            CompositionTarget.Rendering += Frame;
            double lastWheel = 0;
            var timer = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromMilliseconds(65) };
            int sent = 0;
            void Send(object? sender, EventArgs e)
            {
                lastWheel = clock.Elapsed.TotalMilliseconds;
                wheel.Wheel(viewer, point, delta);
                if (++sent == steps) timer.Stop();
            }
            timer.Tick += Send;
            clock.Start();
            try
            {
                timer.Start();
                Send(null, EventArgs.Empty);
                Until(() => sent == steps, "Wheel events stalled.");
                Pump(600);
            }
            finally { timer.Stop(); CompositionTarget.Rendering -= Frame; }
            var gaps = changes.Zip(changes.Skip(1), (a, b) => b - a).Order().ToArray();
            if (gaps.Length == 0 || Math.Sign(viewer.VerticalOffset - start) != -Math.Sign(delta))
                throw new InvalidOperationException("No continuous movement in the expected direction in " + box.Name);
            Console.WriteLine($"  {steps}x{delta}: travel={travel:F1} reversal={reversal:F1} first={changes[0]:F1}ms lastWheel={lastWheel:F1}ms tail={changes[^1]-lastWheel:F1}ms moves={changes.Count} gaps p50={gaps[gaps.Length/2]:F1} p95={gaps[(int)(gaps.Length*.95)]:F1} max={gaps[^1]:F1}ms >16ms={gaps.Count(g => g > 16)}");
        }
    }
}
