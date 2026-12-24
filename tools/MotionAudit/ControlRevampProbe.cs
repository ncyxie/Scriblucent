using System.Globalization;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Xml.Linq;
using Scriblucent.Animations;
using Scriblucent.Behaviors;
using Scriblucent.Controls;
using Scriblucent.Views;

internal static partial class Program
{
    private static void ProbeAboutLayout()
    {
        var report = new List<string>();
        var valid = true;
        foreach (var theme in new[] { "Light", "Dark" })
        foreach (var language in new[] { "en", "lt" })
        {
            LoadNativeControlResources(theme);
            Scriblucent.Localization.LocalizationService.SetCulture(language);
            MotionPolicy.Configure(MotionPreference.Off, false);
            var about = new AboutPanel();
            var window = new Window { Width = 900, Height = 900, Content = about, ShowInTaskbar = false, UseLayoutRounding = true };
            try
            {
                window.Show(); about.ShowAnimated(); Pump(80);
                foreach (var height in new[] { 900d, 780d, 560d })
                {
                    window.Height = height; window.UpdateLayout(); Pump(40);
                    var card = (FrameworkElement)about.FindName("PanelCard");
                    var footer = (FrameworkElement)about.FindName("AboutFooter");
                    var bounds = footer.TransformToVisual(card).TransformBounds(new Rect(footer.RenderSize));
                    var cardBounds = card.TransformToVisual(about).TransformBounds(new Rect(card.RenderSize));
                    report.Add($"{theme}/{language}/{height}: card={cardBounds}; footer={bounds}");
                    valid &= bounds.Bottom <= card.ActualHeight && cardBounds.Top >= 19 && cardBounds.Bottom <= about.ActualHeight - 19;
                    var words = ControlTree(footer).OfType<TextBlock>().ToList();
                    Require(words.All(text => text.ActualWidth >= text.DesiredSize.Width - text.Margin.Left - text.Margin.Right - .5), "The About footer cuts its words.");
                    SaveControlCapture((FrameworkElement)window.Content, $"about-{theme}-{language}-{height}");
                    var scroll = (ScrollViewer)about.FindName("AboutContentScroll");
                    if (height == 560) Require(scroll.ScrollableHeight > 0, "Short About owners must keep all body content reachable.");
                    scroll.ScrollToBottom(); window.UpdateLayout(); Pump(30);
                    Require(Math.Abs(footer.TransformToVisual(card).Transform(new Point()).Y - bounds.Top) < 1,
                        "Scrolling About content moved its footer.");
                    Require(Math.Abs(scroll.VerticalOffset - scroll.ScrollableHeight) < 1, "About content cannot scroll to the bottom.");
                    scroll.ScrollToTop(); window.UpdateLayout();
                }
                InvokeOrderingButton((Button)about.FindName("AboutCloseButton")); Pump(80);
                Require(about.Visibility == Visibility.Collapsed, "The About X no longer closes the panel.");
            }
            finally { window.Close(); Pump(30); }
        }
        File.WriteAllLines(Path.Combine(_output, "about-layout-checks.txt"), report);
        foreach (var line in report) Console.WriteLine(line);
        Require(valid, "The About footer was cut or the dialog exceeded its owner.");
    }

    private static void LoadNativeControlResources(string theme)
    {
        LoadResources(theme);
        // App.xaml's native styles, without App startup or dashboard commands/data.
        var source = XDocument.Load("Scriblucent/App.xaml");
        XNamespace wpf = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var dictionary = new XElement(source.Descendants(wpf + "ResourceDictionary").First());
        dictionary.Element(wpf + "ResourceDictionary.MergedDictionaries")?.Remove();
        var wrapper = new XElement(wpf + "Grid", new XElement(wpf + "Grid.Resources", dictionary));
        var parsed = Fragment(wrapper, source.Root!);
        _app.Resources.MergedDictionaries.Add(parsed.Resources);
    }
    private static IEnumerable<DependencyObject> ControlTree(DependencyObject root)
    {
        yield return root;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            foreach (var child in ControlTree(VisualTreeHelper.GetChild(root, i))) yield return child;
    }
    private static void Require(bool condition, string message)
    { if (!condition) throw new InvalidOperationException(message); }
    private static void SaveControlCapture(FrameworkElement root, string name)
    {
        foreach (var scale in new[] { 1d, 1.25, 1.5, 2d })
        {
            var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(Snapshot(root, scale)));
            using var file = File.Create(Path.Combine(_output, $"{name}-{(int)(scale * 100)}.png")); encoder.Save(file);
        }
    }
    private static void ProbeControlRevamp()
    {
        var checks = new List<string>();
        foreach (var theme in new[] { "Light", "Dark" })
        {
            LoadNativeControlResources(theme);
            MotionPolicy.Configure(MotionPreference.Off, false);
            ProbeNativeControls(theme, checks);
            ProbeMenusAndUtilities(theme, checks);
        }
        MotionPolicy.Configure(MotionPreference.Full, false);
        Require(!RenderTransitionClock.IsAnyRunning, "A control left idle motion work behind.");
        checks.Add("Closed/unloaded controls leave no active motion tracks or frame observers.");
        File.WriteAllLines(Path.Combine(_output, "checks.txt"), checks);
        File.WriteAllText(Path.Combine(_output, "README.md"), "# Control revamp validation\n\n" +
            "Production compiled Settings and print-preview controls; native styles read from App.xaml. All content is synthetic. Settings population/save handlers were suppressed; no saved preferences or documents were changed.\n\n" +
            "PNG files are WPF RenderTargetBitmap captures at 100/125/150/200% raster scale, not live desktop captures or measurements of presented FPS. The Settings layout widths are actual DIP layouts. Forced software runs use the same controls.\n\n" +
            string.Join("\n", checks.Select(c => "- " + c)));
        foreach (var check in checks) Console.WriteLine(check);
    }
    private static void ProbeNativeControls(string theme, List<string> checks)
    {
        var stack = new StackPanel { Margin = new Thickness(24), Width = 420 };
        var toggle = new CheckBox { Content = "Stay in flow", Style = (Style)_app.FindResource("SettingsSwitchStyle") };
        var model = new SwitchModel();
        BindingOperations.SetBinding(toggle, ToggleButton.IsCheckedProperty, new Binding(nameof(SwitchModel.Enabled)) { Source = model, Mode = BindingMode.TwoWay });
        var changed = 0; toggle.Checked += (_, _) => changed++; toggle.Unchecked += (_, _) => changed++;
        stack.Children.Add(toggle);
        var slider = new Slider { Minimum = 0, Maximum = 100, Value = 25, TickFrequency = 10, IsSnapToTickEnabled = true, SmallChange = 10 };
        stack.Children.Add(slider);
        var hue = new Slider { Minimum = 0, Maximum = 360, Value = 180, Style = (Style)_app.FindResource("HueSliderStyle") };
        stack.Children.Add(hue);
        var combo = new ComboBox { Padding = new Thickness(17, 2, 9, 2), ItemsSource = new[] { "A precise detail", "Another idea" }, SelectedIndex = 0 };
        stack.Children.Add(combo);
        var list = new ListBox { Height = 140, ItemContainerStyle = (Style)_app.FindResource("StateListBoxItemStyle"), ItemsSource = Enumerable.Range(0, 500).Select(i => "Synthetic result " + i).ToArray() };
        VirtualizingPanel.SetIsVirtualizing(list, true); VirtualizingPanel.SetVirtualizationMode(list, VirtualizationMode.Recycling); stack.Children.Add(list);
        var stage = new Border { Background = (Brush)_app.FindResource("WindowBackground"), Child = stack };
        var window = new Window { Width = 620, Height = 650, Content = stage, ShowInTaskbar = false };
        window.Show(); Pump(80); window.UpdateLayout();
        var peer = new CheckBoxAutomationPeer(toggle); var automation = (IToggleProvider)peer.GetPattern(PatternInterface.Toggle)!;
        automation.Toggle(); Require(model.Enabled && toggle.IsChecked == true && changed == 1, "Switch automation/event/binding contract failed.");
        automation.Toggle(); Require(!model.Enabled && changed == 2, "Switch unchecked contract failed.");
        var sliderPeer = new SliderAutomationPeer(slider); var range = (IRangeValueProvider)sliderPeer.GetPattern(PatternInterface.RangeValue)!;
        range.SetValue(55); Pump(15); Require(slider.Value == 55, "Slider values must update immediately.");
        var fill = (Border)slider.Template.FindName("ValueFill", slider); var track = (Track)slider.Template.FindName("PART_Track", slider);
        Require(Math.Abs(fill.Width - (track.Thumb.ActualWidth / 2 + .55 * (track.ActualWidth - track.Thumb.ActualWidth))) < .5, "Slider fill did not match native value/track geometry.");
        Require(hue.Template.FindName("ValueFill", hue) == null, "Hue spectrum is obscured by a value overlay.");
        foreach (var key in new[] { "", "EditableComboBoxStyle", "ChromeComboBoxStyle", "SetSelectorComboBoxStyle" })
        {
            combo.Style = key == "" ? (Style)_app.FindResource(typeof(ComboBox)) : (Style)_app.FindResource(key);
            window.UpdateLayout(); Pump(20);
            var editable = combo.Template.FindName("PART_EditableTextBox", combo) as TextBox;
            var content = editable as FrameworkElement ?? ControlTree(combo).OfType<ContentPresenter>().FirstOrDefault(p => p.TemplatedParent == combo)
                ?? (FrameworkElement)ControlTree(combo).OfType<TextBlock>().First(t => t.TemplatedParent == combo);
            // Beside the padding a style may keep room for its arrow.
            Require(content.Margin.Left >= combo.Padding.Left && content.Margin.Right >= combo.Padding.Right && content.Margin.Top >= combo.Padding.Top, $"Dropdown content did not respect its declared padding: {key} {content.Margin} for {combo.Padding}");
            combo.IsDropDownOpen = true; Pump(35);
            var item = (ComboBoxItem)combo.ItemContainerGenerator.ContainerFromIndex(0);
            Require(Math.Abs(item.FontSize - combo.FontSize) < .01, "Closed/open dropdown density mismatch: " + key);
            Require(item.FontFamily.Source == combo.FontFamily.Source, "Dropdown font family mismatch.");
            combo.IsDropDownOpen = false; Pump(15);
        }
        combo.Style = (Style)_app.FindResource("FeatureToolbarComboBoxStyle");
        Require(combo.FontSize == 14 && combo.MinHeight == 32, "Toolbar density family was overridden.");
        foreach (var preference in new[] { MotionPreference.Full, MotionPreference.Reduced, MotionPreference.Off })
        {
            MotionPolicy.Configure(preference, false);
            toggle.IsChecked = true; toggle.IsChecked = false;
            combo.IsDropDownOpen = true; Pump(25); combo.IsDropDownOpen = false;
            list.SelectedIndex = 2; list.ScrollIntoView(list.Items[499]); Pump(220);
            Require(ControlTree(list).OfType<ListBoxItem>().Count() < 100, "Result list virtualization was lost.");
        }
        MotionPolicy.Configure(MotionPreference.Off, false); SaveControlCapture(stage, $"controls-{theme}");
        window.Close(); Pump(60);
        checks.Add($"{theme}: native switch automation/routed events/two-way binding, immediate slider values and fill geometry, hue spectrum, five dropdown templates and popup densities, recycled results; Full/Reduced/Off.");
    }
    private sealed class SwitchModel { public bool Enabled { get; set; } }
    private static void ProbeSwitchSurface(Window window, CheckBox toggle)
    {
        toggle.BringIntoView(); window.UpdateLayout(); Pump(80);
        var track = (Border)toggle.Template.FindName("SwitchTrack", toggle);
        var point = track.TranslatePoint(new Point(20, 11), window);
        var hit = window.InputHitTest(point) as DependencyObject;
        Require(hit != null && ControlTree(toggle).Contains(hit), $"Switch pointer target blocked: {hit?.GetType().Name}");
        var automation = (IToggleProvider)new CheckBoxAutomationPeer(toggle).GetPattern(PatternInterface.Toggle)!;
        var initial = toggle.IsChecked;
        automation.Toggle(); Pump(220);
        var thumb = ControlTree(toggle).OfType<Border>().Single(b => BindingOperations.IsDataBound(b, ControlDetailMotionBehavior.IsOnProperty));
        var fill = ControlTree(toggle).OfType<Border>().Single(b => BindingOperations.IsDataBound(b, ControlDetailMotionBehavior.IsLitProperty));
        Require(toggle.IsChecked != initial && thumb.RenderTransform.Transform(new Point()).X == (initial == true ? 0 : 18) && fill.Opacity == (initial == true ? 0 : 1), "Production switch visual state did not follow toggle: " + toggle.Name);
        automation.Toggle(); Pump(220);
        Require(toggle.IsChecked == initial && thumb.RenderTransform.Transform(new Point()).X == (initial == true ? 18 : 0) && fill.Opacity == (initial == true ? 1 : 0), "Production switch visual state did not reset: " + toggle.Name);
        if (_pointerControls) ProbePointerToggle(window, toggle, point);
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool GetCursorPos(out CursorPoint point);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool SetCursorPos(int x, int y);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hwnd);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern IntPtr WindowFromPoint(CursorPoint point);
    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern void mouse_event(uint flags, uint dx, uint dy, uint data, UIntPtr extra);
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct CursorPoint { public int X, Y; }
    private static void ProbePointerToggle(Window window, CheckBox toggle, Point point)
    {
        var previousWindow = GetForegroundWindow(); GetCursorPos(out var previous);
        var handle = new System.Windows.Interop.WindowInteropHelper(window).Handle;
        try
        {
            SetForegroundWindow(handle); window.Activate(); Pump(80);
            Require(GetForegroundWindow() == handle, "Pointer fixture needs an interactive desktop; foreground activation was unavailable.");
            var screen = window.PointToScreen(point);
            var location = new CursorPoint { X = (int)screen.X, Y = (int)screen.Y };
            Require(WindowFromPoint(location) == handle, "Pointer fixture target is covered by another window.");
            Require(SetCursorPos(location.X, location.Y), "Pointer positioning failed."); Pump(30);
            Require(toggle.IsMouseOver, "Pointer does not hit the Settings switch.");
            var initial = toggle.IsChecked;
            for (var i = 0; i < 2; i++)
            {
                Require(WindowFromPoint(location) == handle, "Pointer target became covered.");
                mouse_event(2, 0, 0, 0, UIntPtr.Zero); Pump(20);
                mouse_event(4, 0, 0, 0, UIntPtr.Zero); Pump(220);
                Require(toggle.IsChecked == (i == 0 ? initial != true : initial), "Native pointer click failed: " + toggle.Name);
                var thumb = (Border)toggle.Template.FindName("SwitchThumb", toggle);
                var fill = (Border)toggle.Template.FindName("SwitchOnTrack", toggle);
                Require(thumb.RenderTransform.Transform(new Point()).X == (toggle.IsChecked == true ? 18 : 0) && fill.Opacity == (toggle.IsChecked == true ? 1 : 0), "Pointer click changed value without moving the switch: " + toggle.Name);
            }
        }
        finally
        {
            mouse_event(4, 0, 0, 0, UIntPtr.Zero);
            SetCursorPos(previous.X, previous.Y);
            SetForegroundWindow(previousWindow);
        }
    }

    private static void ProbeMenusAndUtilities(string theme, List<string> checks)
    {
        MotionPolicy.Configure(MotionPreference.Off, false);
        var anchor = new Button { Content = "Menu anchor" };
        var owner = new Window { Width = 600, Height = 500, Content = anchor, ShowInTaskbar = false };
        owner.Show(); Pump(30);
        var menu = new ContextMenu { PlacementTarget = anchor };
        var parent = new MenuItem { Header = "Arrange" };
        var check = new MenuItem { Header = "Keep this detail", IsCheckable = true };
        var invocations = 0; check.Click += (_, _) => invocations++;
        parent.Items.Add(check); menu.Items.Add(parent); menu.IsOpen = true; Pump(50);
        var expand = (IExpandCollapseProvider)new MenuItemAutomationPeer(parent).GetPattern(PatternInterface.ExpandCollapse)!;
        expand.Expand(); Pump(50);
        Require(parent.IsSubmenuOpen && check.IsLoaded, "Submenu navigation was lost.");
        var leaf = (Border)check.Template.FindName("ItemBorder", check);
        Require(StateSurfaceMotionBehavior.GetIsEnabled(leaf), "Menu leaf does not use shared feedback.");
        Require(check.FontSize == 14 && check.MinHeight == 36, "Menu density mismatch.");
        var invoke = (IInvokeProvider)new MenuItemAutomationPeer(check).GetPattern(PatternInterface.Invoke)!;
        invoke.Invoke(); Pump(40);
        Require(check.IsChecked && invocations == 1, "Menu check/click contract changed.");
        menu.IsOpen = false; owner.Close(); Pump(30);

        var notes = Enumerable.Range(0, 12000).Select(i => new Scriblucent.ViewModels.NoteCardViewModel(
            new Scriblucent.Models.NoteDocument { Title = "Synthetic note " + i }, _ => { })).ToArray();
        var link = new InsertHyperlinkDialog("", notes);
        link.Show(); Pump(80);
        ((RadioButton)link.FindName("NoteModeRadioButton")).IsChecked = true;
        var search = (TextBox)link.FindName("NoteSearchTextBox");
        var results = (ListBox)link.FindName("NoteResultsListBox");
        search.Text = "no such synthetic title";
        search.Text = "Synthetic note 11999"; Pump(250);
        Require(results.Items.Count == 1 && ReferenceEquals(results.Items[0], notes[11999]), "Stale note-search generation replaced the latest results.");
        search.Text = "no such synthetic title"; Pump(180);
        Require(((FrameworkElement)link.FindName("NoteNoResults")).Visibility == Visibility.Visible, "Localized note-search empty state was not shown.");
        SaveControlCapture((FrameworkElement)link.Content, $"note-search-empty-{theme}");
        search.Text = ""; Pump(40);
        Require(results.Items.Count == notes.Length && results.Visibility == Visibility.Visible, "Clearing note search did not restore results.");
        Require(ControlTree(results).OfType<ListBoxItem>().Count() < 100, "Note-search virtualization was lost.");
        link.Close(); Pump(40);

        var style = new StyleNodeDialog();
        style.Show(); Pump(80);
        var picker = (WrapPanel)style.FindName("IconGrid");
        var first = (Button)picker.Children[0]; var second = (Button)picker.Children[1];
        var geometry = first.RenderSize; var frame = first.BorderThickness;
        first.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); second.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Require(style.Icons.Count == 2, "Icon multiselect was lost.");
        Require(first.BorderThickness == frame && first.RenderSize == geometry, "Icon selection moved the resting contour.");
        Require(StateSurfaceMotionBehavior.GetIsSelected(first), "Icon selection state is missing.");
        SaveControlCapture((FrameworkElement)style.Content, $"node-style-{theme}");
        first.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Require(style.Icons.Count == 1, "Icon deselection failed.");
        style.Close(); Pump(40);
        checks.Add($"{theme}: native submenu/check/click contracts; latest-generation note search, localized empty results and 12,000-result virtualization; stable icon multiselect.");
    }
}
