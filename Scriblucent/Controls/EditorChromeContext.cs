using System.Windows;

namespace Scriblucent.Controls;

/// <summary>Lets hosted editors join the document-tab chrome without changing document ownership.</summary>
public static class EditorChromeContext
{
    public static readonly DependencyProperty IsTabDraggingProperty = DependencyProperty.RegisterAttached(
        "IsTabDragging", typeof(bool), typeof(EditorChromeContext),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.Inherits | FrameworkPropertyMetadataOptions.AffectsRender));
    public static void SetIsTabDragging(DependencyObject element, bool value) => element.SetValue(IsTabDraggingProperty, value);
    public static bool GetIsTabDragging(DependencyObject element) => (bool)element.GetValue(IsTabDraggingProperty);
    /// <summary>A bar's tool that is switched on: the button's style tints it.</summary>
    public static readonly DependencyProperty IsActiveProperty = DependencyProperty.RegisterAttached(
        "IsActive", typeof(bool), typeof(EditorChromeContext), new PropertyMetadata(false));
    public static void SetIsActive(DependencyObject element, bool value) => element.SetValue(IsActiveProperty, value);
    public static bool GetIsActive(DependencyObject element) => (bool)element.GetValue(IsActiveProperty);
    /// <summary>A narrow bar: the words beside its icons are left out.</summary>
    public static readonly DependencyProperty IsCompactProperty = DependencyProperty.RegisterAttached(
        "IsCompact", typeof(bool), typeof(EditorChromeContext),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.Inherits, (target, e) => (target as IconLabel)?.ShowWord(!(bool)e.NewValue)));
    public static void SetIsCompact(DependencyObject element, bool value) => element.SetValue(IsCompactProperty, value);
    public static bool GetIsCompact(DependencyObject element) => (bool)element.GetValue(IsCompactProperty);
    public static readonly DependencyProperty ControllerProperty = DependencyProperty.RegisterAttached(
        "Controller", typeof(object), typeof(EditorChromeContext),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.Inherits));
    public static void SetController(DependencyObject element, object value) => element.SetValue(ControllerProperty, value);
    public static object GetController(DependencyObject element) => element.GetValue(ControllerProperty);
    public static readonly DependencyProperty IsTabbedProperty = DependencyProperty.RegisterAttached(
        "IsTabbed", typeof(bool), typeof(EditorChromeContext),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.Inherits));

    public static void SetIsTabbed(DependencyObject element, bool value) => element.SetValue(IsTabbedProperty, value);
    public static bool GetIsTabbed(DependencyObject element) => (bool)element.GetValue(IsTabbedProperty);
}
