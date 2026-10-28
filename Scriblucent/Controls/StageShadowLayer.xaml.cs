namespace Scriblucent.Controls;

public partial class StageShadowLayer
{
    public StageShadowLayer()
    {
        InitializeComponent();
    }

    // Purely visual: keep the slice images out of the UI Automation tree.
    protected override System.Windows.Automation.Peers.AutomationPeer OnCreateAutomationPeer() => new DecorativeAutomationPeer(this);
}
