using System.Windows;

namespace Scriblucent.Controls;

/// <summary>What an empty field says about itself, drawn by the field's own template.</summary>
public static class FieldHint
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.RegisterAttached(
        "Text", typeof(string), typeof(FieldHint), new PropertyMetadata(null));
    public static string? GetText(DependencyObject element) => (string?)element.GetValue(TextProperty);
    public static void SetText(DependencyObject element, string? value) => element.SetValue(TextProperty, value);
}
