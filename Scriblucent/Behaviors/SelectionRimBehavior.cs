using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Scriblucent.Animations;

namespace Scriblucent.Behaviors;

/// <summary>Editor and quiz selection is marked as everything chosen is (<see cref="SelectionLight"/>).</summary>
public static class SelectionRimBehavior
{
    public static readonly DependencyProperty IsSelectedProperty = DependencyProperty.RegisterAttached(
        "IsSelected", typeof(bool), typeof(SelectionRimBehavior), new PropertyMetadata(false, Changed));
    public static bool GetIsSelected(DependencyObject element) => (bool)element.GetValue(IsSelectedProperty);
    public static void SetIsSelected(DependencyObject element, bool value) => element.SetValue(IsSelectedProperty, value);
    private static void Changed(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        // A button face cuts what it holds: its template shows the mark beside the face.
        if (d is not FrameworkElement element || element is System.Windows.Controls.Primitives.ButtonBase) return;
        element.Loaded -= Loaded; element.Loaded += Loaded;
        if (element.IsLoaded) Sync(element, true);
    }
    private static void Loaded(object sender, RoutedEventArgs e) => Sync((FrameworkElement)sender, false);
    private static void Sync(FrameworkElement element, bool animate)
        => AccentMotion.Set(element, GetIsSelected(element), element.TryFindResource("AccentRimBrush") as Brush, animate: animate);
}
