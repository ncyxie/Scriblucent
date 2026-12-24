using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using Scriblucent.Animations;
using Scriblucent.Icons;
using Scriblucent.Localization;

namespace Scriblucent.Controls;

/// <summary>The "..." menu of a bar or a heading, made as it opens so it always tells how things
/// stand. Every menu keeps one order: what belongs to this kind, its tags, linked note and history,
/// files, the view, and last what removes something.</summary>
internal sealed class MoreMenu
{
    private readonly ContextMenu _menu = new();

    internal static string Text(string key) => LocalizationService.GetString(key).TrimEnd(':');

    internal MoreMenu Line()
    {
        if (_menu.Items.Count > 0 && _menu.Items[^1] is not Separator) _menu.Items.Add(new Separator());
        return this;
    }

    internal MoreMenu Add(AppIconKind icon, string key, Action run, string? note = null, bool enabled = true, bool danger = false)
    {
        var item = Item(icon, Text(key), note);
        item.IsEnabled = enabled;
        if (danger) item.SetResourceReference(Control.ForegroundProperty, "AccentDangerSubtleForeground");
        // After the menu has closed and given the keyboard back.
        item.Click += (_, _) => item.Dispatcher.BeginInvoke(run, DispatcherPriority.Input);
        _menu.Items.Add(item);
        return this;
    }

    /// <summary>A setting that is on or off; the menu stays open to show it change.</summary>
    internal MoreMenu Switch(AppIconKind icon, string key, bool on, Action<bool> set)
    {
        var knob = new CheckBox { IsChecked = on, Focusable = false, IsHitTestVisible = false, MinHeight = 0 };
        knob.SetResourceReference(FrameworkElement.StyleProperty, "SettingsSwitchStyle");
        var item = Item(icon, Text(key), knob);
        item.StaysOpenOnClick = true;
        AutomationProperties.SetItemStatus(item, Text(on ? "SwitchOn" : "SwitchOff"));
        item.Click += (_, _) =>
        {
            knob.IsChecked = on = !on;
            AutomationProperties.SetItemStatus(item, Text(on ? "SwitchOn" : "SwitchOff"));
            set(on);
        };
        _menu.Items.Add(item);
        return this;
    }

    /// <summary>How large the page is drawn: smaller, larger, and back to 100% on the figure.</summary>
    internal MoreMenu Zoom(Func<double> zoom, Action<int> step, Action reset)
    {
        var figure = Small(string.Empty, reset, "ZoomReset"); figure.Width = 46;
        void Show() => figure.Content = zoom().ToString("P0", System.Globalization.CultureInfo.CurrentCulture);
        Button Step(AppIconKind kind, string key, int by) => Small(new AppIcon { Kind = kind, Width = 13, Height = 13 }, () => { step(by); Show(); }, key);
        figure.Click += (_, _) => Show();
        Show();
        var steps = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, -4, -6, -4) };
        steps.Children.Add(Step(AppIconKind.Minus, "ZoomOut", -1));
        steps.Children.Add(figure);
        steps.Children.Add(Step(AppIconKind.Plus, "ZoomIn", 1));
        var item = Item(AppIconKind.ZoomIn, Text("Zoom"), steps);
        item.StaysOpenOnClick = true;
        // The arrows reach what the buttons do without a pointer.
        item.PreviewKeyDown += (_, e) =>
        {
            var by = e.Key switch { System.Windows.Input.Key.Left => -1, System.Windows.Input.Key.Right => 1, _ => 0 };
            if (by == 0) return;
            e.Handled = true; step(by); Show();
        };
        _menu.Items.Add(item);
        return this;
    }

    /// <summary>A value to slide; the arrows move it too.</summary>
    internal MoreMenu Slide(AppIconKind icon, string key, double from, double to, double value, Action<double> set)
    {
        var slider = new Slider { Minimum = from, Maximum = to, Value = value, Width = 96, Focusable = false, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, -6, 0, -6) };
        slider.ValueChanged += (_, e) => set(e.NewValue);
        var item = Item(icon, Text(key), slider);
        item.StaysOpenOnClick = true;
        item.PreviewKeyDown += (_, e) =>
        {
            var by = e.Key switch { System.Windows.Input.Key.Left => -1, System.Windows.Input.Key.Right => 1, _ => 0 };
            if (by == 0) return;
            e.Handled = true; slider.Value += by * (to - from) / 10;
        };
        _menu.Items.Add(item);
        return this;
    }

    /// <summary>More choices beside the menu; the note tells the one that holds.</summary>
    internal MoreMenu Sub(AppIconKind icon, string key, string? note, Action<MoreMenu> fill)
    {
        var item = Item(icon, Text(key), note);
        var inner = new MoreMenu(); fill(inner);
        foreach (var child in inner._menu.Items.OfType<Control>().ToList()) { inner._menu.Items.Remove(child); item.Items.Add(child); }
        _menu.Items.Add(item);
        return this;
    }

    /// <summary>The tags to show documents of: any number of them, so the menu stays open.</summary>
    internal static void OpenTags(Button button, IReadOnlyCollection<ViewModels.TagFilterItemViewModel> tags, string none, Action clear)
    {
        var menu = new MoreMenu();
        foreach (var tag in tags) menu.Choice(tag.Tag, tag.IsSelected, () => tag.IsSelected = !tag.IsSelected, stays: true);
        if (menu._menu.Items.Count == 0) menu._menu.Items.Add(new MenuItem { Header = Text(none), IsEnabled = false });
        else if (tags.Any(tag => tag.IsSelected)) menu.Line().Add(AppIconKind.Clear, "ClearFilters", clear);
        menu.Open(button);
    }

    /// <summary>One of several choices, ticked when it holds; a colour shows itself before its name.</summary>
    internal MoreMenu Choice(string text, bool chosen, Action choose, System.Windows.Media.Brush? color = null, bool stays = false)
    {
        var item = new MenuItem { Header = text, IsCheckable = true, IsChecked = chosen, StaysOpenOnClick = stays };
        if (color is not null)
        {
            var row = new StackPanel { Orientation = Orientation.Horizontal };
            row.Children.Add(new Border { Width = 12, Height = 12, CornerRadius = new CornerRadius(4), Background = color, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center });
            row.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center });
            item.Header = row;
            AutomationProperties.SetName(item, text);
        }
        item.Click += (_, _) => item.Dispatcher.BeginInvoke(choose, DispatcherPriority.Input);
        _menu.Items.Add(item);
        return this;
    }

    internal void Open(Button button)
    {
        if (_menu.Items.Count > 0 && _menu.Items[^1] is Separator last) _menu.Items.Remove(last);
        button.ContextMenu = _menu;
        _menu.Closed += (_, _) => { if (ReferenceEquals(button.ContextMenu, _menu)) button.ContextMenu = null; };
        UiMotion.OpenContextMenu(_menu, button);
    }

    private static MenuItem Item(AppIconKind icon, string text, object? end)
    {
        var item = new MenuItem { Icon = new AppIcon { Kind = icon, Width = 14, Height = 14 } };
        AutomationProperties.SetName(item, text);
        if (end is null) { item.Header = text; return item; }
        var row = new DockPanel { LastChildFill = true };
        var tail = end as FrameworkElement ?? new TextBlock { Text = (string)end, MaxWidth = 130, TextTrimming = TextTrimming.CharacterEllipsis };
        if (tail is TextBlock note)
        {
            note.SetResourceReference(TextBlock.ForegroundProperty, "TextColorSecondary");
            note.SetResourceReference(TextBlock.FontSizeProperty, "Type.Caption");
        }
        tail.VerticalAlignment = VerticalAlignment.Center;
        DockPanel.SetDock(tail, Dock.Right);
        row.Children.Add(tail);
        row.Children.Add(new TextBlock { Text = text, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 24, 0) });
        item.Header = row;
        item.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        return item;
    }

    private static Button Small(object content, Action run, string key)
    {
        var button = new Button { Content = content, Width = 28, Height = 26, Focusable = false, ToolTip = Text(key) };
        button.SetResourceReference(FrameworkElement.StyleProperty, "QuietIconButtonStyle");
        button.SetResourceReference(Control.FontSizeProperty, "Type.Caption");
        AutomationProperties.SetName(button, Text(key));
        button.Click += (_, _) => run();
        return button;
    }
}
