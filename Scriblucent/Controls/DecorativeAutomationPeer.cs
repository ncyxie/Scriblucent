using System.Windows;
using System.Windows.Automation.Peers;

namespace Scriblucent.Controls;

/// <summary>
/// Automation peer for purely visual layers (baked shadows, elevation slices). It exposes no
/// children and is neither a control nor content element, so assistive tools skip it and WPF does
/// not walk or track its slice images on every layout pass while a UI Automation client listens.
/// </summary>
internal sealed class DecorativeAutomationPeer(FrameworkElement owner) : FrameworkElementAutomationPeer(owner)
{
    protected override List<AutomationPeer>? GetChildrenCore() => null;
    protected override bool IsControlElementCore() => false;
    protected override bool IsContentElementCore() => false;
}
