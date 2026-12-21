using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using Scriblucent.Controls;

namespace Scriblucent.Tests;

public class CardShadowLayerTests
{
    [Fact]
    public void Cards_of_one_size_share_one_picture_and_a_lone_size_keeps_its_slices() => Sta(() =>
    {
        var shared = Enumerable.Range(0, 4).Select(_ => Card(244, 164)).ToList();
        var lone = Enumerable.Range(0, 6).Select(i => Card(120 + i * 9, 40)).ToList();
        Show(shared.Concat(lone), window =>
        {
            Assert.All(shared, shadow => Assert.Equal(1, Images(shadow)));
            Assert.All(lone, shadow => Assert.Equal(8, Images(shadow)));
            AssertSettled(shared.Concat(lone).ToList());
        });
    });

    [Fact]
    public void More_shared_sizes_than_the_store_holds_settle_without_redrawing() => Sta(() =>
    {
        var cards = Enumerable.Range(0, 10).SelectMany(i => new[] { Card(150 + i * 11, 90), Card(150 + i * 11, 90) }).ToList();
        Show(cards, window =>
        {
            Assert.All(cards, shadow => Assert.Contains(Images(shadow), new[] { 1, 8 }));
            AssertSettled(cards);
        });
    });

    [Fact]
    public void A_full_store_makes_room_with_the_picture_drawn_longest_ago() => Sta(() =>
    {
        var sizes = Enumerable.Range(0, 8).Select(i => new[] { Card(150 + i * 11, 90), Card(150 + i * 11, 90) }).ToList();
        Show(sizes.SelectMany(pair => pair), window =>
        {
            // Every size but the second is drawn again (their pages came back), the first last.
            foreach (var pair in sizes.Skip(2).Append(sizes[0]))
            {
                foreach (var shadow in pair) shadow.InvalidateVisual();
                window.UpdateLayout();
            }
            var added = new[] { Card(300, 90), Card(300, 90) };
            foreach (var shadow in added) ((Panel)window.Content).Children.Add((UIElement)shadow.Parent);
            Pump(700);
            foreach (var shadow in sizes.SelectMany(pair => pair).Concat(added)) shadow.InvalidateVisual();
            window.UpdateLayout();
            Assert.All(sizes[0], shadow => Assert.Equal(1, Images(shadow)));
            Assert.All(sizes[1], shadow => Assert.Equal(8, Images(shadow)));
            Assert.All(added, shadow => Assert.Equal(1, Images(shadow)));
        });
    });

    private static CardShadowLayer Card(double width, double height)
    {
        var shadow = new CardShadowLayer();
        var face = new Grid { Width = width, Height = height, Margin = new Thickness(20) };
        face.Children.Add(shadow);
        face.Children.Add(new Border { Background = Brushes.White, CornerRadius = new CornerRadius(14) });
        return shadow;
    }

    private static void Show(IEnumerable<CardShadowLayer> shadows, Action<Window> check)
    {
        var panel = new WrapPanel();
        foreach (var shadow in shadows) panel.Children.Add((UIElement)shadow.Parent);
        var window = new Window
        {
            Content = panel, Width = 1400, Height = 900, ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.Manual, Left = -20000, Top = -20000
        };
        try
        {
            window.Show();
            Pump(700);
            check(window);
        }
        finally { window.Close(); }
    }

    // Nothing is made again once the pictures are made: each shadow still shows the same images a
    // while later (WPF hands out a new copy of a drawing on each request, so compare what it holds).
    private static void AssertSettled(IReadOnlyList<CardShadowLayer> shadows)
    {
        var shown = shadows.Select(Sources).ToList();
        Pump(700);
        for (var i = 0; i < shadows.Count; i++)
        {
            var now = Sources(shadows[i]);
            Assert.Equal(shown[i].Count, now.Count);
            Assert.All(shown[i].Zip(now), pair => Assert.Same(pair.First, pair.Second));
        }
    }

    private static List<ImageSource> Sources(Visual visual)
    {
        var found = new List<ImageSource>();
        void Walk(Drawing? drawing)
        {
            if (drawing is ImageDrawing image) found.Add(image.ImageSource);
            else if (drawing is DrawingGroup group) foreach (var child in group.Children) Walk(child);
        }
        Walk(VisualTreeHelper.GetDrawing(visual));
        return found;
    }

    private static int Images(Visual visual) => Sources(visual).Count;

    private static void Pump(int milliseconds)
    {
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(milliseconds) };
        timer.Tick += (_, _) => { timer.Stop(); frame.Continue = false; };
        timer.Start();
        Dispatcher.PushFrame(frame);
    }

    private static void Sta(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() => { try { action(); } catch (Exception ex) { failure = ex; } });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(30)));
        if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }
}
