using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Scriblucent.Animations;
using Scriblucent.Localization;
using Scriblucent.Services.WebEditor;

namespace Scriblucent.Controls;

/// <summary>
/// Find and replace for a note: the bar, the query and options it remembers while closed, and
/// the searches it asks the editor page for. The page finds, highlights and replaces; the bar
/// shows the count and position. The latest search wins.
/// </summary>
public partial class NoteFindBar : UserControl
{
    protected override System.Windows.Automation.Peers.AutomationPeer OnCreateAutomationPeer() => new GroupAutomationPeer(this, System.Windows.Automation.Peers.AutomationControlType.ToolBar);

    private sealed record Result(bool Found, int MatchCount, int ActiveIndex, bool Wrapped, int ReplacedCount);

    private const int RefreshDelayMs = 150;
    private DispatcherTimer? _refreshTimer;
    private int _generation;
    // Shown with the count until the query or options change.
    private int _replaced;
    // Kept while the bar is closed, for F3 and the next opening.
    private string? _query;
    private string _replacement = string.Empty;
    private bool _matchCase;
    private bool _wholeWord;
    private bool _wrapAround = true;

    public NoteFindBar()
    {
        InitializeComponent();
        Visibility = Visibility.Collapsed;
    }

    /// <summary>The editor to search, or null while it cannot take commands.</summary>
    internal Func<WebEditorSurface?> Editor { get; set; } = () => null;

    /// <summary>The selected text, offered as the query when the bar opens.</summary>
    internal Func<string?> SelectionText { get; set; } = () => null;

    /// <summary>The grid row the bar opens and closes in.</summary>
    internal RowDefinition? RevealRow { get; set; }

    internal bool IsOpen { get; private set; }

    internal event Action? OpenChanged;

    internal void Toggle()
    {
        if (IsOpen) Close();
        else Open(focusReplace: false);
    }

    internal void Open(bool focusReplace)
    {
        if (!IsOpen)
        {
            FindMatchCaseToggle.IsChecked = _matchCase;
            FindWholeWordToggle.IsChecked = _wholeWord;
            FindWrapAroundToggle.IsChecked = _wrapAround;
            FindReplacementBox.Text = _replacement;
            FindQueryBox.Text = SelectionText() ?? _query ?? string.Empty;
            SetReplaceRowVisible(focusReplace);
        }
        else if (focusReplace)
        {
            SetReplaceRowVisible(true);
        }

        IsOpen = true;
        Visibility = Visibility.Visible;
        UpdateButtons();
        OpenChanged?.Invoke();
        Refresh();
        Reveal(expand: true);

        var field = focusReplace ? FindReplacementBox : FindQueryBox;
        field.SelectAll();
        field.Focus();
    }

    internal void Close()
    {
        if (!IsOpen && Visibility != Visibility.Visible) return;
        Remember();
        IsOpen = false;
        _refreshTimer?.Stop();
        OpenChanged?.Invoke();
        ClearHighlights();
        FindStatusText.Text = LocalizationService.GetString("FindReplaceEnterSearch");
        Reveal(expand: false, () => { if (!IsOpen) Visibility = Visibility.Collapsed; });
        Editor()?.Focus();
    }

    /// <summary>Ctrl+F, Ctrl+H, F3 and Escape, from the app or forwarded by the page.</summary>
    internal bool HandleShortcut(string key)
    {
        switch (key)
        {
            case "ctrl+f": Open(focusReplace: false); return true;
            case "ctrl+h": Open(focusReplace: true); return true;
            case "f3" or "shift+f3" when !string.IsNullOrWhiteSpace(_query):
                _ = StepAsync(_query, _matchCase, _wholeWord, _wrapAround, key == "shift+f3" ? -1 : 1);
                return true;
            case "escape" when IsOpen: Close(); return true;
            default: return false;
        }
    }

    internal bool HandleKey(KeyEventArgs e)
    {
        if (e.Handled) return false;
        var key = e.Key switch
        {
            Key.Escape when Keyboard.Modifiers == ModifierKeys.None => "escape",
            Key.F or Key.H when Keyboard.Modifiers == ModifierKeys.Control => e.Key == Key.F ? "ctrl+f" : "ctrl+h",
            Key.F3 => Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? "shift+f3" : "f3",
            _ => null
        };
        return e.Handled = key is not null && HandleShortcut(key);
    }

    /// <summary>The note changed: the count follows once typing pauses.</summary>
    internal void DocumentChanged()
    {
        if (IsOpen) ScheduleRefresh();
    }

    internal void ClearHighlights() => Editor()?.Command(EditorCommand.FindClear);

    internal void Stop() => _refreshTimer?.Stop();

    private void SetReplaceRowVisible(bool visible)
    {
        FindReplaceToggle.IsChecked = visible;
        ReplaceRow.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Reveal(bool expand, Action? onCollapsed = null)
        => UiMotion.AnimateLayoutReveal(this, expand, () => { if (!expand) onCollapsed?.Invoke(); }, row: RevealRow);

    private void Remember()
    {
        _query = FindQueryBox.Text;
        _replacement = FindReplacementBox.Text;
        _matchCase = FindMatchCaseToggle.IsChecked == true;
        _wholeWord = FindWholeWordToggle.IsChecked == true;
        _wrapAround = FindWrapAroundToggle.IsChecked == true;
    }

    private void UpdateButtons()
    {
        var hasSearch = !string.IsNullOrEmpty(FindQueryBox.Text);
        FindPreviousButton.IsEnabled = FindNextButton.IsEnabled = ReplaceButton.IsEnabled = ReplaceAllButton.IsEnabled = hasSearch;
    }

    private void ScheduleRefresh()
    {
        if (_refreshTimer is null)
        {
            _refreshTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(RefreshDelayMs) };
            _refreshTimer.Tick += (_, _) => { _refreshTimer.Stop(); if (IsOpen) Refresh(); };
        }
        _refreshTimer.Stop();
        _refreshTimer.Start();
    }

    private void Refresh()
    {
        _refreshTimer?.Stop();
        _ = RefreshAsync();
    }

    private static JsonObject Query(string query, bool matchCase, bool wholeWord)
        => new() { ["query"] = query, ["matchCase"] = matchCase, ["wholeWord"] = wholeWord };

    private JsonObject CurrentQuery() => Query(FindQueryBox.Text, FindMatchCaseToggle.IsChecked == true, FindWholeWordToggle.IsChecked == true);

    /// <summary>The live count: the page searches and highlights.</summary>
    private async Task RefreshAsync()
    {
        if (Editor() is not { } editor) return;
        var generation = ++_generation;
        if (FindQueryBox.Text.Length == 0)
        {
            editor.Command(EditorCommand.FindClear);
            FindStatusText.Text = LocalizationService.GetString("FindReplaceEnterSearch");
            return;
        }
        var reply = await editor.RequestAsync(HostMessage.Find, CurrentQuery());
        if (generation != _generation || !IsOpen) return;
        ShowStatus(new Result(false, ScribDoc.Integer(reply["count"]) ?? 0, -1, false, _replaced));
    }

    /// <summary>Next or previous match (the buttons, Enter, F3). With the bar closed nothing is
    /// highlighted and the status stays as it is.</summary>
    private async Task StepAsync(string query, bool matchCase, bool wholeWord, bool wrap, int direction)
    {
        if (Editor() is not { } editor || string.IsNullOrEmpty(query)) return;
        ++_generation;
        _replaced = 0;
        var payload = Query(query, matchCase, wholeWord);
        payload["direction"] = direction;
        payload["wrap"] = wrap;
        payload["highlight"] = IsOpen;
        var reply = await editor.RequestAsync(HostMessage.FindStep, payload);
        if (!IsOpen) return;
        ShowStatus(new Result(ScribDoc.Flag(reply["found"]) == true, ScribDoc.Integer(reply["count"]) ?? 0,
            ScribDoc.Integer(reply["index"]) ?? -1, ScribDoc.Flag(reply["wrapped"]) == true, 0));
    }

    /// <summary>Replace (only a selected match, not moving on) or Replace all (one undo step).</summary>
    private async Task ReplaceAsync(bool all)
    {
        if (Editor() is not { } editor) return;
        ++_generation;
        var payload = CurrentQuery();
        payload["text"] = FindReplacementBox.Text;
        var replaced = ScribDoc.Integer((await editor.RequestAsync(all ? HostMessage.ReplaceAll : HostMessage.ReplaceMatch, payload))["replaced"]) ?? 0;
        if (!all && replaced == 0) return;
        _replaced = replaced;
        var remaining = ScribDoc.Integer((await editor.RequestAsync(HostMessage.Find, CurrentQuery()))["count"]) ?? 0;
        if (IsOpen) ShowStatus(new Result(false, all ? 0 : remaining, -1, false, replaced));
        if (all) editor.Focus();
        UpdateButtons();
    }

    private void ShowStatus(Result result)
    {
        static string Text(string key, params object[] values) => string.Format(LocalizationService.GetString(key), values);
        if (result.ReplacedCount > 0 && result.MatchCount == 0)
        {
            FindStatusText.Text = Text("FindReplaceReplacedCountFormat", result.ReplacedCount);
            return;
        }
        var prefix = result.ReplacedCount > 0 ? Text("FindReplaceReplacedCountFormat", result.ReplacedCount) + " - " : string.Empty;
        FindStatusText.Text = string.IsNullOrEmpty(FindQueryBox.Text) ? LocalizationService.GetString("FindReplaceEnterSearch")
            : result.MatchCount == 0 ? prefix + LocalizationService.GetString("FindReplaceNoMatches")
            : !result.Found ? prefix + Text("FindReplaceMatchesFormat", result.MatchCount)
            : prefix + Text(result.Wrapped ? "FindReplaceWrappedResultFormat" : "FindReplaceResultFormat", result.ActiveIndex + 1, result.MatchCount);
    }

    private void FindQueryBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!IsOpen) return;
        _replaced = 0;
        Remember();
        UpdateButtons();
        ClearHighlights();
        if (string.IsNullOrEmpty(FindQueryBox.Text)) Refresh();
        else ScheduleRefresh();
    }

    private void FindReplacementBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (IsOpen) Remember();
    }

    private void FindOptions_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsOpen) return;
        _replaced = 0;
        Remember();
        Refresh();
    }

    private void FindReplaceToggle_Changed(object sender, RoutedEventArgs e)
    {
        if (!IsOpen) return;
        ReplaceRow.Visibility = FindReplaceToggle.IsChecked == true ? Visibility.Visible : Visibility.Collapsed;
        Reveal(expand: true);
    }

    private void FindQueryBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || Keyboard.Modifiers is not (ModifierKeys.None or ModifierKeys.Shift)) return;
        Step(Keyboard.Modifiers == ModifierKeys.Shift ? -1 : 1);
        e.Handled = true;
    }

    private void FindReplacementBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || Keyboard.Modifiers != ModifierKeys.None) return;
        Replace(all: false);
        e.Handled = true;
    }

    private void Step(int direction)
    {
        if (string.IsNullOrEmpty(FindQueryBox.Text)) return;
        Remember();
        _ = StepAsync(FindQueryBox.Text, _matchCase, _wholeWord, _wrapAround, direction);
    }

    private void Replace(bool all)
    {
        if (string.IsNullOrEmpty(FindQueryBox.Text)) return;
        Remember();
        _ = ReplaceAsync(all);
    }

    private void FindPreviousButton_Click(object sender, RoutedEventArgs e) => Step(-1);
    private void FindNextButton_Click(object sender, RoutedEventArgs e) => Step(1);
    private void ReplaceButton_Click(object sender, RoutedEventArgs e) => Replace(all: false);
    private void ReplaceAllButton_Click(object sender, RoutedEventArgs e) => Replace(all: true);
    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();
}
