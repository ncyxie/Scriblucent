using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Threading;
using Scriblucent.Localization;

namespace Scriblucent.Controls;

/// <summary>What was just done, with the way back instead of a question before. It goes after a while, but
/// not from under the pointer or the keyboard.</summary>
public partial class UndoNotice : Notice
{
    internal static readonly TimeSpan Stays = TimeSpan.FromSeconds(8);
    private readonly DispatcherTimer _leave = new() { Interval = Stays };
    private Action? _undo;

    public UndoNotice()
    {
        InitializeComponent();
        _leave.Tick += (_, _) => { if (!IsMouseOver && !IsKeyboardFocusWithin) Hide(); };
    }

    /// <param name="done">What was done.</param>
    /// <param name="what">To what; left out when it is clear.</param>
    /// <param name="undo">Brings it back.</param>
    /// <param name="word">What the button says; "Undo" when not given.</param>
    /// <param name="stays">Until it is hidden or <see cref="LeaveSoon"/>.</param>
    internal void Show(string done, string what, Action undo, string? word = null, bool stays = false)
    {
        (Done.Text, What.Text, _undo) = (done, what, undo);
        What.Visibility = what == "" ? Visibility.Collapsed : Visibility.Visible;
        UndoLabel.Text = word ?? LocalizationService.GetString("Undo");
        SetShown(true);
        _leave.Stop();
        if (!stays) _leave.Start();
        if (AutomationPeer.ListenerExists(AutomationEvents.LiveRegionChanged))
            UIElementAutomationPeer.CreatePeerForElement(this)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    internal void LeaveSoon() { if (_undo is not null) _leave.Start(); }

    internal void Hide()
    {
        _leave.Stop();
        _undo = null;
        SetShown(false);
        OnHidden();
    }

    protected virtual void OnHidden() { }

    private void Undo_Click(object sender, RoutedEventArgs e)
    {
        var undo = _undo;
        Hide();
        undo?.Invoke();
    }
}
