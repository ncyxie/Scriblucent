using System.Windows.Automation.Peers;
using System.Windows.Controls;

namespace Scriblucent.Controls.PageTree;

/// <summary>
/// The tree's list. To assistive technology each row is one item named by its title (the row's
/// AutomationProperties.Name); what the row is drawn with (its icon, title and count) is not
/// listed beneath it. Listed, every one of those parts would carry an automation peer, and each
/// row shown, scrolled, folded or unfolded would update them all whenever any assistive or
/// system tool is watching the window.
/// </summary>
public sealed class PageTreeList : ListBox
{
    // The app's own list look, as a plain ListBox would have it.
    public PageTreeList() => SetResourceReference(StyleProperty, typeof(ListBox));

    protected override AutomationPeer OnCreateAutomationPeer() => new ListPeer(this);

    private sealed class ListPeer(PageTreeList owner) : ListBoxAutomationPeer(owner)
    {
        protected override ItemAutomationPeer CreateItemAutomationPeer(object item) => new RowPeer(item, this);
    }

    private sealed class RowPeer(object item, SelectorAutomationPeer list) : ListBoxItemAutomationPeer(item, list)
    {
        protected override List<AutomationPeer>? GetChildrenCore() => null;
    }
}
