using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using Scriblucent.ViewModels;

namespace Scriblucent.Controls;

/// <summary>What an important reminder says when its time comes. It never goes by itself, only for as long
/// as the bell's list, which has it too, is open.</summary>
public partial class ReminderCard : Notice
{
    private ReminderBell? _bell;
    private BellRow? _row;

    public ReminderCard()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => Follow();
        Loaded += (_, _) => Follow();
        Unloaded += (_, _) => Follow();
    }

    private void Follow()
    {
        var bell = IsLoaded ? (DataContext as MainViewModel)?.Bell : null;
        if (ReferenceEquals(bell, _bell)) return;
        if (_bell is not null) _bell.PropertyChanged -= Changed;
        _bell = bell;
        if (_bell is not null) _bell.PropertyChanged += Changed;
        Tell();
    }

    private void Changed(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ReminderBell.Asking)) Tell();
    }

    private void Tell()
    {
        var row = _bell is { IsLooking: false } bell ? bell.Asking : null;
        var another = row is not null && !ReferenceEquals(row.Arrived, _row?.Arrived);
        _row = row;
        SetShown(row is not null);
        // Its words stay while it fades out.
        if (row is null) return;
        Words.Text = row.Words;
        Under.Text = row.UnderOnCard;
        ToolTip = row.Details;
        if (another && AutomationPeer.ListenerExists(AutomationEvents.LiveRegionChanged))
            UIElementAutomationPeer.CreatePeerForElement(this)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    private void Done_Click(object sender, RoutedEventArgs e) { if (_row is { } row) _bell!.Answer(row); }
    private void Later_Click(object sender, RoutedEventArgs e) { if (_row is { } row) _bell!.Later(row); }
    private void Open_Click(object sender, RoutedEventArgs e) { if (_row is { } row) _bell!.Open(row); }
}
