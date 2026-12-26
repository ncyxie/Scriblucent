using System.IO;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using Scriblucent;
using Scriblucent.Animations;
using Scriblucent.Behaviors;
using Scriblucent.Controls;
using Scriblucent.Services;
using Scriblucent.Views;

internal static partial class Program
{
    private static void InvokeOrderingButton(Button button)
        => ((IInvokeProvider)new ButtonAutomationPeer(button).GetPattern(PatternInterface.Invoke)!).Invoke();

    /// <summary>Opens an item's grip as a click does and takes one of its two moves; false when that move is not offered.</summary>
    private static bool StepByGrip(ItemReorderGrip grip, bool later)
    {
        InvokeOrderingButton(grip); Pump(100);
        Require(grip.ContextMenu.IsOpen && grip.ContextMenu.Items.Count == 2, "A click on the grip did not open its move menu.");
        var move = (MenuItem)grip.ContextMenu.Items[later ? 1 : 0]; bool offered = move.IsEnabled;
        if (offered) move.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        grip.ContextMenu.IsOpen = false; Pump(350); return offered;
    }

    private static ItemReorderGrip GripOf(ItemsControl list, object item)
        => ControlTree((FrameworkElement)list.ItemContainerGenerator.ContainerFromItem(item)).OfType<ItemReorderGrip>().First(grip => ReferenceEquals(ItemReorderBehavior.FindReorderList(grip), list));

    private static void ProbeDirectItemSteps(ItemsControl list)
    {
        var original = list.Items.Cast<object>().ToArray();
        var moving = original[1];
        Require(StepByGrip(GripOf(list, moving), later: false) && ReferenceEquals(list.Items[0], moving), "The grip's menu did not move the item earlier.");
        Require(!StepByGrip(GripOf(list, moving), later: false), "The grip's menu offers a move before the first item.");
        Require(StepByGrip(GripOf(list, moving), later: true) && original.SequenceEqual(list.Items.Cast<object>()), "The grip's menu could not restore the order.");
    }
}
