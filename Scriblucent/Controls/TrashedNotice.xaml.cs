using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Input;
using System.Windows.Threading;
using Scriblucent.Library;
using Scriblucent.ViewModels;

namespace Scriblucent.Controls;

/// <summary>What just went to the trash, with Undo. It goes after a while, but not from under the
/// pointer or the keyboard, and at once when Undo would no longer bring back just that.</summary>
public partial class TrashedNotice : Notice
{
    internal static readonly TimeSpan Stays = TimeSpan.FromSeconds(8);
    private readonly DispatcherTimer _leave = new() { Interval = Stays };
    private MainViewModel? _vm;
    private TrashedStep? _step;

    public TrashedNotice()
    {
        InitializeComponent();
        _leave.Tick += (_, _) => { if (!IsMouseOver && !IsKeyboardFocusWithin) Tell(null); };
        DataContextChanged += (_, _) => Follow();
        Loaded += (_, _) => Follow();
        Unloaded += (_, _) => Follow();
    }

    private void Follow()
    {
        var vm = IsLoaded ? DataContext as MainViewModel : null;
        if (ReferenceEquals(vm, _vm)) return;
        if (_vm is not null) _vm.MovedToTrash -= Tell;
        Tell(null);
        _vm = vm;
        if (_vm is not null) _vm.MovedToTrash += Tell;
    }

    private void Tell(TrashedStep? step)
    {
        if (_step is not null) _step.History.Changed -= CheckStep;
        _leave.Stop();
        _step = step;
        SetShown(step is not null);
        if (step is null) return;
        step.History.Changed += CheckStep;
        What.Text = step.What;
        _leave.Start();
        if (AutomationPeer.ListenerExists(AutomationEvents.LiveRegionChanged))
            UIElementAutomationPeer.CreatePeerForElement(this)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    private void CheckStep() { if (_step is { CanUndo: false }) Tell(null); }

    private void Undo_Click(object sender, RoutedEventArgs e)
    {
        if (_step is { CanUndo: true } step) step.History.Undo();
    }
}
