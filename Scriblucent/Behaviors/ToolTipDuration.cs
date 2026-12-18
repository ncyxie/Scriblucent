using System.Windows;
using System.Windows.Controls;

namespace Scriblucent.Behaviors;

/// <summary>
/// How long a tooltip stays up, unless a control says otherwise: an hour (it stays while it is
/// read, and goes when the pointer leaves, as before).
/// WPF's own default is int.MaxValue ms, and its dispatcher picks the next due timer by
/// subtracting due times: with a tooltip's timer that far ahead, any timer already overdue
/// overflows the sum, the tooltip's 24.8 days are taken for the nearest, and every timer of
/// the window (animations, delays, hiding scroll bars) stops until the tooltip goes.
/// </summary>
internal static class ToolTipDuration
{
    internal const int Milliseconds = 60 * 60 * 1000;
    private static bool _applied;

    /// <summary>Before any control is made: WPF keeps each type's metadata once it is read.</summary>
    internal static void Apply()
    {
        if (_applied) return;
        _applied = true;
        ToolTipService.ShowDurationProperty.OverrideMetadata(typeof(FrameworkElement), new FrameworkPropertyMetadata(Milliseconds));
        ToolTipService.ShowDurationProperty.OverrideMetadata(typeof(FrameworkContentElement), new FrameworkPropertyMetadata(Milliseconds));
    }
}
