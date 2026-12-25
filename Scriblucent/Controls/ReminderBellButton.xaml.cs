using System.ComponentModel;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using Scriblucent.Animations;
using Scriblucent.Localization;
using Scriblucent.ViewModels;

namespace Scriblucent.Controls;

/// <summary>The bell in the top bar: how many reminders came, and a click opens the list of them.</summary>
public partial class ReminderBellButton : UserControl
{
    protected override AutomationPeer OnCreateAutomationPeer() => new GroupAutomationPeer(this, AutomationControlType.Group);

    private ReminderBell? _bell;
    private bool _updateWaits;
    private DateTimeOffset? _published;

    /// <summary>The update's row was chosen.</summary>
    public event RoutedEventHandler? UpdateAsked;

    public ReminderBellButton()
    {
        InitializeComponent();
        UiMotion.AttachPopupOpenAnimation(ListPopup);
        DataContextChanged += (_, _) => Follow();
        Loaded += (_, _) => Follow();
        Unloaded += (_, _) => { ListPopup.IsOpen = false; Follow(); };
    }

    private void Follow()
    {
        var bell = IsLoaded ? (DataContext as MainViewModel)?.Bell : null;
        if (ReferenceEquals(bell, _bell)) return;
        if (_bell is not null) _bell.PropertyChanged -= Changed;
        _bell = bell;
        if (_bell is not null) _bell.PropertyChanged += Changed;
        Refresh();
    }

    private void Changed(object? sender, PropertyChangedEventArgs e)
    {
        // The last of what it tells at once.
        if (e.PropertyName == nameof(ReminderBell.DoNotDisturb)) Refresh();
    }

    /// <summary>An update waits to be made: it has a row too, but the chip beside tells of it, not the number.</summary>
    internal void ShowUpdate(string? name, DateTimeOffset? published)
    {
        (_updateWaits, _published) = (name is not null, published);
        UpdateName.Text = name;
        Refresh();
    }

    private void Refresh()
    {
        static Visibility If(bool shown) => shown ? Visibility.Visible : Visibility.Collapsed;
        bool isNew = _updateWaits || _bell?.HasNew == true, earlier = _bell?.HasEarlier == true;
        UpdateRow.Visibility = If(_updateWaits);
        UpdateWhen.Text = _published is { } at ? ReminderBell.WhenShort(at.LocalDateTime) : string.Empty;
        NewHeading.Visibility = If(isNew);
        EarlierHeading.Visibility = If(earlier);
        Between.Visibility = If(isNew && earlier);
        Empty.Visibility = If(!isNew && !earlier);
        var name = LocalizationService.GetString("BellTitle");
        Opener.ToolTip = _bell?.DoNotDisturb == true ? $"{name} \u00b7 {LocalizationService.GetString("BellQuiet")}"
            : _bell?.Count > 0 ? $"{name} \u00b7 {string.Format(LocalizationService.GetString("BellCountFormat"), _bell.Count)}" : name;
    }

    private void Opener_Click(object sender, RoutedEventArgs e) => ListPopup.IsOpen = true;

    private void ListPopup_Opened(object? sender, EventArgs e)
    {
        Opener.IsHitTestVisible = false;
        // It comes as every popup of the app does; WPF fades it as it goes, for its window is gone by then.
        ListPopup.PopupAnimation = MotionPolicy.Enabled ? PopupAnimation.Fade : PopupAnimation.None;
        if (_bell is not null) _bell.IsLooking = true;
        Card.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
    }

    private void ListPopup_Closed(object? sender, EventArgs e)
    {
        ListPopup.PopupAnimation = PopupAnimation.None;
        if (_bell is not null) _bell.IsLooking = false;
        // Once the click that closed it is over.
        Dispatcher.BeginInvoke(() => Opener.IsHitTestVisible = true, System.Windows.Threading.DispatcherPriority.Input);
    }

    private void Card_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        e.Handled = true;
        ListPopup.IsOpen = false;
        Opener.Focus();
    }

    private void Row_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { Tag: BellRow row }) return;
        ListPopup.IsOpen = false;
        _bell?.Open(row);
    }

    private void Update_Click(object sender, RoutedEventArgs e)
    {
        ListPopup.IsOpen = false;
        UpdateAsked?.Invoke(this, e);
    }

    private void Clear_Click(object sender, RoutedEventArgs e)
    {
        _bell?.Clear();
        QuietToggle.Focus();
    }
}
