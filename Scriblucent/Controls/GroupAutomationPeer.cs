using System.Windows;
using System.Windows.Automation.Peers;

namespace Scriblucent.Controls;

/// <summary>
/// Automation peer for a user control that groups others (a page, a card, a panel). A user
/// control's own peer reports the Custom control type, and while any UI Automation client
/// listens, WPF walks a Custom peer's whole subtree after every layout pass, changed or not;
/// a typed peer is walked only where layout changed. It also tells assistive tools what it is.
/// </summary>
internal sealed class GroupAutomationPeer(FrameworkElement owner, AutomationControlType type = AutomationControlType.Group)
    : FrameworkElementAutomationPeer(owner)
{
    protected override string GetClassNameCore() => Owner.GetType().Name;
    protected override AutomationControlType GetAutomationControlTypeCore() => type;
}
