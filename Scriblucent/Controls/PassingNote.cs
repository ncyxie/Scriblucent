using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Threading;

namespace Scriblucent.Controls;

/// <summary>A word that something was done ("Link copied"), shown under what it was done from
/// for a moment, in the app's tooltip look.</summary>
internal static class PassingNote
{
    internal static void Show(FrameworkElement target, string text, int milliseconds = 1400)
    {
        if (!target.IsVisible) return;
        // Asked from a button (⋯), under it; from a whole list or card (a right click), where the
        // pointer is, beside what was clicked.
        var note = new ToolTip { Content = text, PlacementTarget = target, Placement = target.ActualHeight > 64 ? PlacementMode.Mouse : PlacementMode.Bottom };
        note.IsOpen = true;
        var timer = new DispatcherTimer(DispatcherPriority.Normal, target.Dispatcher) { Interval = TimeSpan.FromMilliseconds(milliseconds) };
        timer.Tick += (_, _) => { timer.Stop(); note.IsOpen = false; };
        timer.Start();
    }
}
