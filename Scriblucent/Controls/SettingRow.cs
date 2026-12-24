using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;

namespace Scriblucent.Controls;

/// <summary>One line of a page of choices: what it is, a note under it, and what sets it at the right
/// (the row's content). More of it (<see cref="Details"/>) opens underneath, by a button of the row's own.</summary>
[TemplatePart(Name = "PART_Line", Type = typeof(FrameworkElement))]
public sealed class SettingRow : ContentControl
{
    static SettingRow()
    {
        DefaultStyleKeyProperty.OverrideMetadata(typeof(SettingRow), new FrameworkPropertyMetadata(typeof(SettingRow)));
        FocusableProperty.OverrideMetadata(typeof(SettingRow), new FrameworkPropertyMetadata(false));
    }

    private static DependencyProperty Register<T>(string name, T value, PropertyChangedCallback? changed = null)
        => DependencyProperty.Register(name, typeof(T), typeof(SettingRow), new PropertyMetadata(value, changed));

    public static readonly DependencyProperty TitleProperty = Register(nameof(Title), string.Empty);
    public static readonly DependencyProperty NoteProperty = Register(nameof(Note), string.Empty);
    public static readonly DependencyProperty IsSubProperty = Register(nameof(IsSub), false);
    public static readonly DependencyProperty DetailsProperty = Register<object?>(nameof(Details), null, DetailsChanged);
    public static readonly DependencyProperty DetailsWordProperty = Register(nameof(DetailsWord), string.Empty);
    public static readonly DependencyProperty IsOpenProperty = Register(nameof(IsOpen), false);

    public string Title { get => (string)GetValue(TitleProperty); set => SetValue(TitleProperty, value); }
    public string Note { get => (string)GetValue(NoteProperty); set => SetValue(NoteProperty, value); }
    /// <summary>Belongs to the row above it.</summary>
    public bool IsSub { get => (bool)GetValue(IsSubProperty); set => SetValue(IsSubProperty, value); }
    public object? Details { get => GetValue(DetailsProperty); set => SetValue(DetailsProperty, value); }
    /// <summary>What the button that opens the details says.</summary>
    public string DetailsWord { get => (string)GetValue(DetailsWordProperty); set => SetValue(DetailsWordProperty, value); }
    public bool IsOpen { get => (bool)GetValue(IsOpenProperty); set => SetValue(IsOpenProperty, value); }

    private static void DetailsChanged(DependencyObject target, DependencyPropertyChangedEventArgs e)
    {
        var row = (SettingRow)target;
        row.RemoveLogicalChild(e.OldValue);
        row.AddLogicalChild(e.NewValue);
    }

    /// <summary>What opens underneath is part of the row too: it gets its data and look from it.</summary>
    protected override System.Collections.IEnumerator LogicalChildren
    {
        get
        {
            for (var own = base.LogicalChildren; own?.MoveNext() == true;) yield return own.Current;
            if (Details is not null) yield return Details;
        }
    }

    /// <summary>What sets the row is called what the row is called.</summary>
    protected override void OnContentChanged(object oldContent, object newContent)
    {
        base.OnContentChanged(oldContent, newContent);
        if (newContent is Control control && control.ReadLocalValue(AutomationProperties.NameProperty) == DependencyProperty.UnsetValue && control is not Button)
            control.SetBinding(AutomationProperties.NameProperty, new Binding(nameof(Title)) { Source = this });
    }

    /// <summary>A switch is also turned, and more of the row opened, by the words beside it.</summary>
    public override void OnApplyTemplate()
    {
        base.OnApplyTemplate();
        if (GetTemplateChild("PART_Line") is not UIElement line) return;
        line.MouseLeftButtonUp += (_, e) =>
        {
            if (Content is CheckBox { IsEnabled: true } box)
                box.SetCurrentValue(System.Windows.Controls.Primitives.ToggleButton.IsCheckedProperty, box.IsChecked != true);
            else if (Content is null && Details is not null) SetCurrentValue(IsOpenProperty, !IsOpen);
            else return;
            e.Handled = true;
        };
    }
}
