using System.Collections.ObjectModel;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Scriblucent.Controls;
using Xunit;

namespace Scriblucent.Tests;

public sealed class LongListTests
{
    [Fact]
    public void Scrolling_up_brings_each_row_in_once() => InList((list, viewer, entered) =>
    {
        Scroll(viewer, 9000); entered.Clear();
        for (var y = viewer.VerticalOffset; y > 3000; y -= 40) Scroll(viewer, y);
        Assert.True(entered.Count > 10);
        Assert.True(entered.Count <= entered.Distinct().Count() * 1.3, $"{entered.Distinct().Count()} rows came in {entered.Count} times");
    });

    [Fact]
    public void After_a_far_jump_the_rows_stand_one_under_another_and_the_old_ones_are_gone() => InList((list, viewer, _) =>
    {
        foreach (var y in new double[] { 20000, 500, 12000, 0, viewer.ScrollableHeight, 7000, 6400, 7600 })
        {
            Scroll(viewer, y);
            var rows = Rows(list).Select(row => (Top: row.TranslatePoint(default, viewer).Y, row.ActualHeight)).OrderBy(row => row.Top).ToList();
            Assert.InRange(rows.Count, 1, 24);
            var seen = rows.Where(row => row.Top + row.ActualHeight > .5 && row.Top < viewer.ViewportHeight - .5).ToList();
            Assert.True(seen[0].Top <= .5 && seen[^1].Top + seen[^1].ActualHeight >= viewer.ViewportHeight - .5, $"a gap at {y}");
            for (var i = 1; i < seen.Count; i++) Assert.Equal(seen[i - 1].Top + seen[i - 1].ActualHeight, seen[i].Top, 1);
        }
    });

    [Fact]
    public void Rows_stay_as_wide_as_a_list_that_grows_narrower() => InList((list, viewer, _) =>
    {
        list.ItemTemplate = (DataTemplate)XamlReader.Parse("<DataTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'><TextBlock Text='{Binding}' TextWrapping='Wrap' FontSize='20'/></DataTemplate>");
        list.ItemsSource = Enumerable.Range(0, 60).Select(i => (object)(i + string.Concat(Enumerable.Repeat(" several words", 6 + i % 7)))).ToList(); Settle();
        // Rows grow higher and leave the window at its foot, kept ready but not looked at again.
        foreach (var y in new double[] { 0, 900 })
            for (var width = 560d; width > 200; width -= 45)
            {
                list.Width = width; Settle(); if (width == 560) Scroll(viewer, y);
                Assert.All(Rows(list), row => Assert.Equal(viewer.ViewportWidth, row.ActualWidth, 1));
            }
    });

    [Fact]
    public void Low_rows_stand_ready_further_than_a_glide_goes_and_the_first_is_never_made_again() => InList((list, viewer, entered) =>
    {
        list.ItemsSource = Enumerable.Range(0, 400).Select(i => (object)(i == 0 ? 700d : 40 + i * .001)).ToList(); Settle(); entered.Clear();
        foreach (var y in new double[] { 1000, 1400, 9000, 8700, viewer.ScrollableHeight / 2 })
        {
            Scroll(viewer, y);
            var rows = Rows(list).Select(row => (Top: row.TranslatePoint(default, viewer).Y, row.ActualHeight)).OrderBy(row => row.Top).ToList();
            // The unbroken run of rows the window looks into; the first row may lie far above it.
            var from = rows.FindLastIndex(row => row.Top <= .5); var to = from; Assert.True(from >= 0, $"nothing at the top at {y}");
            while (from > 0 && Math.Abs(rows[from - 1].Top + rows[from - 1].ActualHeight - rows[from].Top) < 1) from--;
            while (to + 1 < rows.Count && Math.Abs(rows[to].Top + rows[to].ActualHeight - rows[to + 1].Top) < 1) to++;
            Assert.True(rows[from].Top <= -240 && (rows[to].Top + 40 >= viewer.ViewportHeight + 240 || viewer.VerticalOffset > viewer.ScrollableHeight - 300),
                $"at {y}: ready from {rows[from].Top:F0} to {rows[to].Top + 40:F0} of {viewer.ViewportHeight:F0}");
            Assert.InRange(rows.Count, 1, 90);
        }
        Scroll(viewer, 0);
        Assert.DoesNotContain(700d, entered);
        Assert.Equal(0, Rows(list).Single(row => row.ActualHeight > 600).TranslatePoint(default, viewer).Y, 1);
    });

    [Fact]
    public void Rows_of_a_card_go_on_to_the_next_card_but_not_one_taken_out() => InWindow(() => new KeptItemsControl { ItemsSource = new ObservableCollection<string>(["a", "b", "c"]) }, control =>
    {
        var list = (KeptItemsControl)control; var before = Containers();
        list.ItemsSource = new ObservableCollection<string>(["d", "e"]); Settle();
        Assert.All(Containers(), row => Assert.Contains(row, before));
        Assert.Equal(["d", "e"], Containers().Select(row => ((ContentPresenter)row).Content));
        var last = Containers()[1]; var items = (ObservableCollection<string>)list.ItemsSource; items.RemoveAt(1); items.Add("f"); Settle();
        Assert.NotSame(last, Containers()[1]);
        List<DependencyObject> Containers() => [.. list.Items.Cast<object>().Select(list.ItemContainerGenerator.ContainerFromItem)];
    });

    [Fact]
    public void Only_the_mode_in_use_is_made_and_a_card_held_aside_keeps_its_own() => InWindow(() => new Border { Child = new ByMode { Viewing = Text("read"), Editing = Text("write") } }, root =>
    {
        var holder = (Border)root; var both = (ByMode)holder.Child; var editor = new Editor();
        EditorChromeContext.SetController(holder, editor); Settle();
        string Shown() => ((TextBlock)both.Child).Text;
        Assert.Equal("read", Shown());
        editor.IsEditMode = true; Settle(); Assert.Equal("write", Shown());
        var made = both.Child; holder.Child = null; Settle(); Assert.Same(made, both.Child);
        holder.Child = both; Settle(); Assert.Same(made, both.Child);
        both.Visibility = Visibility.Collapsed; editor.IsEditMode = false; Settle(); Assert.Null(both.Child);
        both.Visibility = Visibility.Visible; Settle(); Assert.Equal("read", Shown());
    });

    [Fact]
    public void A_box_laid_aside_is_not_emptied_and_shows_the_item_its_card_has_next() => InWindow(() => new ByMode { DataContext = "one", Viewing = Text("read"),
        Editing = (DataTemplate)XamlReader.Parse("<DataTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'><TextBox Text='{Binding Mode=OneWay}'/></DataTemplate>") }, root =>
    {
        var editor = new Editor { IsEditMode = true }; EditorChromeContext.SetController(root, editor); Settle();
        var box = (TextBox)((ByMode)root).Child; var changes = 0; Assert.Equal("one", box.Text); box.TextChanged += (_, _) => changes++;
        editor.IsEditMode = false; Settle(); editor.IsEditMode = true; Settle();
        Assert.Same(box, ((ByMode)root).Child); Assert.Equal(0, changes);
        editor.IsEditMode = false; Settle(); root.DataContext = "two"; editor.IsEditMode = true; Settle();
        Assert.Equal("two", box.Text); Assert.Equal(1, changes);
    });

    private sealed class Editor : DependencyObject
    {
        public static readonly DependencyProperty IsEditModeProperty = DependencyProperty.Register(nameof(IsEditMode), typeof(bool), typeof(Editor));
        public bool IsEditMode { get => (bool)GetValue(IsEditModeProperty); set => SetValue(IsEditModeProperty, value); }
    }

    [Fact]
    public void A_field_cuts_its_words_only_when_they_do_not_fit() => InWindow(() => new Border { Width = 300, VerticalAlignment = VerticalAlignment.Top, MaxHeight = 60, Child = Field() }, root =>
    {
        var box = (TextBox)((Border)root).Child; var words = Find<FieldWords>(box)!; var scroller = Find<FieldScroller>(box)!;
        Assert.Null(VisualTreeHelper.GetClip(words));
        box.Text = string.Join("\n", Enumerable.Range(0, 20)); Settle();
        Assert.NotNull(VisualTreeHelper.GetClip(words));
        box.ScrollToEnd(); Settle();
        Assert.True(scroller.VerticalOffset > 0 && scroller.VerticalOffset == box.VerticalOffset);
        Assert.InRange(box.GetRectFromCharacterIndex(box.Text.Length).Bottom, 1, 60.5);
        // Its caret belongs to the words, and is cut with them.
        Assert.True(words.IsAncestorOf(System.Windows.Documents.AdornerLayer.GetAdornerLayer(Words(box))));
        box.Text = "short"; Settle();
        Assert.Null(VisualTreeHelper.GetClip(words));
        Assert.Equal(0, box.VerticalOffset);
        // One long line, as a name is.
        box.TextWrapping = TextWrapping.NoWrap; box.Text = new string('w', 200); Settle();
        Assert.NotNull(VisualTreeHelper.GetClip(words));
        box.CaretIndex = 200; box.ScrollToHorizontalOffset(double.MaxValue); Settle();
        Assert.True(box.HorizontalOffset > 100);
    });

    [Theory]
    [InlineData(165, 1.25)] [InlineData(60, 1)] [InlineData(144, 1.5)]
    public void A_glide_moves_a_whole_pixel_in_every_frame_until_it_is_there(int framesASecond, double scale)
    {
        foreach (var target in new[] { 300d, -120.4 })
        {
            double at = 0; var shown = 0d; var frames = 0;
            for (var moving = true; moving; frames++)
            {
                at = Scriblucent.Behaviors.SmoothScrollBehavior.ApproachTarget(at, target, 1 - Math.Exp(-15d / framesASecond), double.PositiveInfinity, 1 / scale, out moving);
                var now = Math.Round(at * scale);
                Assert.True(now != shown || at == target, $"stood still at {at}");
                shown = now;
            }
            Assert.Equal(target, at);
            Assert.InRange(frames, 2, framesASecond / 2);
        }
    }

    [Theory]
    [InlineData("RoundedContentScrollViewerStyle", false, true)] [InlineData("PopupListScrollViewerStyle", false, true)]
    [InlineData("DialogScrollViewerStyle", false, true)] [InlineData("RoundedContentScrollViewerStyle", true, false)]
    public void A_list_ends_softly_where_more_of_it_follows_but_a_canvas_does_not(string style, bool sideways, bool soft) => InWindow(() =>
    {
        var chrome = new ResourceDictionary { Source = new Uri("/Scriblucent;component/Themes/Controls/Chrome.xaml", UriKind.Relative) };
        var viewer = new ScrollViewer { Style = (Style)chrome[style], Margin = default, Content = new Border { Height = 4000, Width = 60 }, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        if (sideways) viewer.HorizontalScrollBarVisibility = ScrollBarVisibility.Auto;
        // Its buttons stand below it.
        return new Border { Background = Brushes.White, Padding = new Thickness(0, 0, 0, 60), Child = viewer };
    }, root =>
    {
        var viewer = (ScrollViewer)((Border)root).Child; var fade = Find<ScrollEdgeFade>(viewer)!; var full = soft ? 48d : 0;
        Assert.Equal((0, full), (fade.StartFade, fade.EndFade));
        Scroll(viewer, 1000);
        Assert.Equal((full, full), (fade.StartFade, fade.EndFade));
        // Under a pinned edge its shadow ends the list.
        ScrollEdgeFade.SetIsTopCovered(viewer, true); Settle();
        Assert.Equal((0, full), (fade.StartFade, fade.EndFade));
        ScrollEdgeFade.SetIsTopCovered(viewer, false); Scroll(viewer, viewer.ScrollableHeight);
        Assert.Equal((full, 0), (fade.StartFade, fade.EndFade));
        // Less in a small list, where so much would cover a whole row.
        viewer.Height = 200; Settle(); Scroll(viewer, 1000);
        Assert.Equal(soft ? fade.ActualHeight / 10 : 0, fade.StartFade, 3);
    });

    [Theory]
    [InlineData(0, true)] [InlineData(14, false)]
    public void A_list_that_reaches_the_foot_of_its_sheet_runs_off_there(double below, bool runsOff) => InWindow(() =>
    {
        var chrome = new ResourceDictionary { Source = new Uri("/Scriblucent;component/Themes/Controls/Chrome.xaml", UriKind.Relative) };
        var viewer = new ScrollViewer { Style = (Style)chrome["RoundedContentScrollViewerStyle"], Padding = default, Margin = new Thickness(0, 40, 0, 30 + below), Content = new Border { Height = 4000 }, VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            // Sliding in, with its sheet or over it, it already knows where it will stand and what it lies on.
            RenderTransform = new TranslateTransform(0, 4) };
        return new Grid { Children = { new Border { Background = Brushes.White, Margin = new Thickness(0, 0, 0, 30) }, viewer }, RenderTransform = new TranslateTransform(0, 30) };
    }, root =>
    {
        var viewer = (ScrollViewer)((Grid)root).Children[1]; var fade = Find<ScrollEdgeFade>(viewer)!;
        Scroll(viewer, 1000);
        Assert.Equal(48, fade.StartFade);
        Assert.Equal(runsOff ? 0 : 48, fade.EndFade);
    });

    [Fact]
    public void Rows_in_a_card_stay_inside_its_line_and_the_fade_covers_the_first_of_them() => InWindow(() =>
    {
        var look = new ResourceDictionary { MergedDictionaries = { new() { Source = new Uri("/Scriblucent;component/Themes/Controls/Chrome.xaml", UriKind.Relative) }, new() { Source = new Uri("/Scriblucent;component/Themes/Controls/Lists.xaml", UriKind.Relative) } } };
        look["CardBackground"] = Brushes.White; look["NoteCardBorder"] = Brushes.White;
        // As the app gives every list.
        look[typeof(ScrollViewer)] = new Style(typeof(ScrollViewer)) { Setters = { new Setter(Control.TemplateProperty, look["ScrollerTemplate"]) } };
        var rows = new ListBox { Style = (Style)look["RowListStyle"], Foreground = Brushes.Black, ItemsSource = Enumerable.Range(0, 100).Select(_ => new Border { Height = 40, Background = Brushes.Black }).ToArray() };
        return new Grid { Resources = look, Background = Brushes.White, Children = { new RowCard { Content = rows, Height = 300, Margin = new Thickness(20) } } };
    }, root =>
    {
        Scroll(Find<ScrollViewer>(root)!, 1000);
        var picture = new RenderTargetBitmap((int)root.RenderSize.Width, (int)root.RenderSize.Height, 96, 96, PixelFormats.Pbgra32); picture.Render(root);
        var card = Find<RowCard>(root)!; var top = (int)card.TranslatePoint(default, root).Y; var foot = top + (int)card.ActualHeight;
        byte At(int y) { var pixel = new byte[4]; picture.CopyPixels(new Int32Rect((int)root.RenderSize.Width / 2, y, 1, 1), pixel, 4, 0); return pixel[0]; }
        Assert.All(new[] { top, top + 1, top + 2, foot - 3, foot - 2, foot - 1 }, y => Assert.True(At(y) >= 245, $"{y - top} of {foot - top}: {At(y)}"));
        Assert.InRange(At(top + 150), 0, 40);
    });

    [Fact]
    public void What_the_keyboard_goes_to_stands_clear_of_the_fade_and_what_is_clicked_does_not_move() => InWindow(() =>
    {
        var chrome = new ResourceDictionary { Source = new Uri("/Scriblucent;component/Themes/Controls/Chrome.xaml", UriKind.Relative) };
        var rows = new StackPanel();
        for (var i = 0; i < 100; i++) rows.Children.Add(new Border { Height = 40 });
        return new Border { Background = Brushes.White, Padding = new Thickness(0, 0, 0, 60), Child = new ScrollViewer { Style = (Style)chrome["RoundedContentScrollViewerStyle"], Content = rows, VerticalScrollBarVisibility = ScrollBarVisibility.Auto } };
    }, root =>
    {
        var viewer = (ScrollViewer)((Border)root).Child; var fade = Find<ScrollEdgeFade>(viewer)!; var rows = ((StackPanel)viewer.Content).Children;
        double Top(int row) => rows[row].TranslatePoint(default, fade).Y;
        void Go(int row) { ((FrameworkElement)rows[row]).BringIntoView(); Settle(); }
        Scroll(viewer, 1010); var at = viewer.VerticalOffset; var first = Enumerable.Range(0, 100).First(row => Top(row) >= 0);
        Go(first); Assert.Equal(at, viewer.VerticalOffset);
        // As after a key really pressed.
        typeof(InputManager).GetProperty(nameof(InputManager.MostRecentInputDevice))!.SetValue(InputManager.Current, Keyboard.PrimaryDevice);
        Go(first); Assert.InRange(Top(first), 47.5, 60);
        Go(first + 20); Assert.InRange(Top(first + 20) + 40, fade.ActualHeight - 60, fade.ActualHeight - 47.5);
        Go(0); Assert.Equal(0, viewer.VerticalOffset);
        Go(99); Assert.Equal(viewer.ScrollableHeight, viewer.VerticalOffset);
    });

    private static TextBox Field()
    {
        var chrome = new ResourceDictionary { Source = new Uri("/Scriblucent;component/Themes/Controls/Chrome.xaml", UriKind.Relative) };
        return new TextBox { Style = (Style)chrome["EmbeddedFieldTextBoxStyle"], AcceptsReturn = true, TextWrapping = TextWrapping.Wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Text = "short" };
    }

    private static UIElement Words(TextBox box) => (UIElement)Find<FieldScroller>(box)!.Content;

    private static T? Find<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            if (VisualTreeHelper.GetChild(root, i) is var child && (child as T ?? Find<T>(child)) is { } found) return found;
        return null;
    }

    private static DataTemplate Text(string text) =>
        (DataTemplate)XamlReader.Parse($"<DataTemplate xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation'><TextBlock Text='{text}'/></DataTemplate>");

    private static void InList(Action<ItemsControl, ScrollViewer, List<object>> check) => InWindow(() =>
    {
        var list = (ItemsControl)XamlReader.Parse("""
            <ItemsControl xmlns='http://schemas.microsoft.com/winfx/2006/xaml/presentation' xmlns:c='clr-namespace:Scriblucent.Controls;assembly=Scriblucent'
                          VirtualizingPanel.IsVirtualizing='True' VirtualizingPanel.VirtualizationMode='Recycling' VirtualizingPanel.ScrollUnit='Pixel'>
                <ItemsControl.Template><ControlTemplate TargetType='ItemsControl'><ScrollViewer CanContentScroll='True'><ItemsPresenter/></ScrollViewer></ControlTemplate></ItemsControl.Template>
                <ItemsControl.ItemsPanel><ItemsPanelTemplate><c:SteadyStackPanel IsItemsHost='True'/></ItemsPanelTemplate></ItemsControl.ItemsPanel>
                <ItemsControl.ItemTemplate><DataTemplate><Border Height='{Binding}'/></DataTemplate></ItemsControl.ItemTemplate>
            </ItemsControl>
            """);
        // As questions are: some short, some three times as high, few on a screen.
        list.ItemsSource = Enumerable.Range(0, 120).Select(i => 180d + i * 37 % 5 * 85 + i * .001).ToList();
        return list;
    }, root =>
    {
        var list = (ItemsControl)root; var viewer = (ScrollViewer)VisualTreeHelper.GetChild(list, 0); var entered = new List<object>();
        void Watch() { foreach (var row in Rows(list)) { row.Loaded -= Came; row.Loaded += Came; } }
        void Came(object sender, RoutedEventArgs e) => entered.Add(((FrameworkElement)sender).DataContext);
        list.LayoutUpdated += (_, _) => Watch(); Watch();
        check(list, viewer, entered);
    });

    private static IEnumerable<FrameworkElement> Rows(ItemsControl list) =>
        list.Items.Cast<object>().Select(list.ItemContainerGenerator.ContainerFromItem).OfType<FrameworkElement>();

    private static void Scroll(ScrollViewer viewer, double y) { viewer.ScrollToVerticalOffset(y); Settle(); }

    private static void Settle() => Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);

    private static void InWindow(Func<FrameworkElement> make, Action<FrameworkElement> check)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                // The app's styles are read through it, whichever test is first.
                System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(typeof(Application).TypeHandle);
                var root = make();
                var window = new Window { Content = root, Width = 700, Height = 640, Left = -4000, WindowStartupLocation = WindowStartupLocation.Manual, ShowInTaskbar = false, ShowActivated = false };
                window.Show(); Settle();
                // What it showed is taken out of the app's shared lists only once the window is gone; left there, it breaks a later test.
                try { check(root); } finally { window.Close(); Settle(); }
            }
            catch (Exception ex) { failure = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA); thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(30)), "The list stood still.");
        if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
    }
}
