using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Threading;

namespace Scriblucent.Animations;

/// <summary>
/// Enter motion for vertical <see cref="ItemsControl"/> lists (quiz editor, etc.).
/// </summary>
public static class VerticalListMotion
{
    public static void AnimateItemEnter(
        FrameworkElement host,
        ItemsControl itemsControl,
        object item,
        int durationMs = UiMotion.QuickMs,
        double offsetY = UiMotion.SubtleLiftY)
    {
        if (UiMotion.IsMotionDisabled || host is null || itemsControl is null)
            return;

        void TryAnimate()
        {
            if (itemsControl.ItemContainerGenerator.ContainerFromItem(item) is not FrameworkElement container)
                return;

            UiMotion.AnimateContentEnter(container, durationMs, offsetY);
        }

        host.Dispatcher.BeginInvoke(() =>
        {
            itemsControl.UpdateLayout();
            if (itemsControl.ItemContainerGenerator.ContainerFromItem(item) is FrameworkElement)
            {
                TryAnimate();
                return;
            }

            void OnStatusChanged(object? sender, EventArgs args)
            {
                if (itemsControl.ItemContainerGenerator.Status != GeneratorStatus.ContainersGenerated)
                    return;

                itemsControl.ItemContainerGenerator.StatusChanged -= OnStatusChanged;
                host.Unloaded -= OnUnloaded;
                TryAnimate();
            }

            void OnUnloaded(object sender, RoutedEventArgs args)
            {
                itemsControl.ItemContainerGenerator.StatusChanged -= OnStatusChanged;
                host.Unloaded -= OnUnloaded;
            }

            itemsControl.ItemContainerGenerator.StatusChanged += OnStatusChanged;
            host.Unloaded += OnUnloaded;
        }, DispatcherPriority.Loaded);
    }

    public static ItemsControl? FindNestedItemsControl(DependencyObject root)
    {
        if (root is null)
            return null;

        var queue = new Queue<DependencyObject>();
        queue.Enqueue(root);

        while (queue.Count > 0)
        {
            var current = queue.Dequeue();
            var childCount = VisualTreeHelper.GetChildrenCount(current);
            for (var i = 0; i < childCount; i++)
            {
                var child = VisualTreeHelper.GetChild(current, i);
                if (child is ItemsControl itemsControl)
                    return itemsControl;

                queue.Enqueue(child);
            }
        }

        return null;
    }
}
