using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using Scriblucent.Animations;
using Scriblucent.Icons;
using Scriblucent.Localization;
using Scriblucent.Services;
using Scriblucent.Services.AI;

namespace Scriblucent.Controls;

/// <summary>The editor of a set that AI fills. What it is given is finished: nothing is corrected later.</summary>
internal interface IStudySetEditor
{
    StudyKind Makes { get; }
    /// <summary>What it is made with is kept in the set.</summary>
    void MadeWith(AiModel model);
    /// <summary>"16 cards".</summary>
    string CountText { get; }
    bool IsEmpty { get; }
    void AddMade(IReadOnlyList<StudyItem> items);
    void AddMade(MapBranch branch);
    /// <summary>Takes everything out of the set. What it returns brings it back, in place of what came since.</summary>
    Action PutAway();
    /// <summary>More is coming: where the next one goes is shown.</summary>
    void ShowComing(bool coming);
    /// <summary>The answers are open while the set is being checked.</summary>
    void ShowAnswers(bool shown);
    UndoNotice Undone { get; }
    AiLine Line { get; }
    void Fill(StudyRun run) => Line.Fill(run);
}

/// <summary>The line above a set that AI makes: how far it is, with Stop; then to check it, with Make again.
/// It stays until it is closed.</summary>
internal sealed class AiLine : Border
{
    private readonly AppIcon _sparkle = new() { Kind = AppIconKind.AiGenerated, Width = 16, Height = 16, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _what = new() { FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _more = new() { Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly Button _stop, _use, _again, _close;
    private readonly IconLabel _againLabel = new() { Kind = AppIconKind.Refresh, KeepsWord = true };
    private StudyRun? _run;
    private Action? _bringBack;
    private bool _open, _breathing, _tip;

    private readonly Func<Guid?> _note;
    private readonly Func<Guid, string?> _noteText;

    internal IStudySetEditor? Editor { get; set; }
    /// <summary>The set's own number in the library.</summary>
    internal Guid Set { get; set; }
    /// <summary>The person closed it.</summary>
    internal event Action? Dismissed;

    /// <param name="note">The note the set is linked to; null when there is none.</param>
    internal AiLine(Func<Guid?> note, Func<Guid, string?> noteText)
    {
        (_note, _noteText) = (note, noteText);
        Height = 44;
        // On the sheet, as wide as the cards under it.
        Margin = new Thickness(48, 10, 48, 8);
        Padding = new Thickness(16, 0, 6, 0);
        SetResourceReference(CornerRadiusProperty, "Radius.Control");
        SetResourceReference(BackgroundProperty, "AiLineSurface");
        _sparkle.SetResourceReference(AppIcon.ForegroundProperty, "AccentPrimarySubtleForeground");
        _what.SetResourceReference(TextBlock.ForegroundProperty, "TextColor");
        _more.SetResourceReference(TextBlock.ForegroundProperty, "TextColorSecondary");
        foreach (var text in new[] { _what, _more }) text.SetResourceReference(TextBlock.FontSizeProperty, "Type.Body");
        AutomationProperties.SetLiveSetting(_what, AutomationLiveSetting.Polite);
        _stop = Word("AiStop", () => _run?.Stop());
        _use = Word("AiModelTipUse", UseBest);
        _again = Word("AiMakeAgain", MakeAgain);
        _again.Content = _againLabel;
        ToolTipService.SetShowOnDisabled(_again, true);
        _close = Word("Close", Close);
        _close.SetResourceReference(StyleProperty, "QuietIconButtonStyle");
        _close.Content = new AppIcon { Kind = AppIconKind.Close, Width = 12, Height = 12 };

        var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
        foreach (var button in new[] { _stop, _use, _again, _close }) right.Children.Add(button);
        var row = new DockPanel();
        DockPanel.SetDock(right, Dock.Right);
        DockPanel.SetDock(_sparkle, Dock.Left);
        DockPanel.SetDock(_what, Dock.Left);
        _what.Margin = new Thickness(10, 0, 0, 0);
        foreach (var part in new UIElement[] { right, _sparkle, _what, _more }) row.Children.Add(part);
        Child = row;
        Visibility = Visibility.Collapsed;

        Loaded += (_, _) => { StudyRun.CurrentChanged += Tell; LocalizationService.CultureChanged += OnCulture; MotionPolicy.Changed += Tell; Tell(); };
        Unloaded += (_, _) => { StudyRun.CurrentChanged -= Tell; LocalizationService.CultureChanged -= OnCulture; MotionPolicy.Changed -= Tell; Breathe(false); };
    }

    private Button Word(string key, Action click)
    {
        var button = new Button();
        button.SetResourceReference(StyleProperty, "QuietWordButtonStyle");
        button.Click += (_, _) => click();
        button.Tag = key;
        return button;
    }

    private static string Text(string key) => LocalizationService.GetString(key);
    private void OnCulture(object? sender, EventArgs e) => Tell();

    internal bool IsOpen => _open;
    private bool IsRunning => _run is { IsRunning: true };

    internal void Show(bool open, bool animate)
    {
        if (_open == open) return;
        _open = open;
        Editor?.ShowAnswers(open);
        Tell();
        UiMotion.AnimateLayoutReveal(this, open, animate: animate);
    }

    /// <summary>Fills the set with what the run makes.</summary>
    internal async void Fill(StudyRun run, Action? bringBack = null)
    {
        (_run, _bringBack, _tip) = (run, bringBack, false);
        run.Changed += OnRunChanged;
        // Kept in the set only once there is something in it: a set nothing came for is not saved.
        var named = false;
        void Came(Action<IStudySetEditor> add)
        {
            if (Editor is not { } editor) return;
            add(editor);
            if (!named) editor.MadeWith(run.Model);
            named = true;
            Tell();
        }
        run.ItemsCame += items => Came(editor => editor.AddMade(items));
        run.BranchCame += branch => Came(editor => editor.AddMade(branch));
        Editor?.ShowComing(true);
        Show(true, animate: IsLoaded);
        Tell();
        await run.RunAsync(StudyRun.NextSeed());
    }

    private void OnRunChanged()
    {
        if (_run is { IsRunning: false } run)
        {
            run.Changed -= OnRunChanged;
            Editor?.ShowComing(false);
            // Nothing new came: what was there before is worth more than an empty set.
            if (_bringBack is { } back)
            {
                if (Editor?.IsEmpty == true) { Editor.Undone.Hide(); back(); }
                else Editor?.Undone.LeaveSoon();
                _bringBack = null;
            }
            var settings = AppSettingsService.Load();
            if (run.State == StudyState.Done && run.Model == AiModel.Faster && run.Language is not (null or "English") && !settings.AiModelTipShown && AiModel.Best.RunsWell(AiComputer.Here))
            {
                _tip = settings.AiModelTipShown = true;
                AppSettingsService.Save(settings);
            }
        }
        Tell();
    }

    private void Tell()
    {
        if (!_open || Editor is null) { Breathe(false); return; }
        var count = Editor.CountText;
        var state = _run?.State ?? StudyState.Done;
        var running = IsRunning;
        var had = _what.Text;
        _what.Text = state switch
        {
            StudyState.Preparing => Text("AiPreparing"),
            StudyState.Downloading => string.Format(Text("AiDownloadingFormat"), _run!.Percent),
            StudyState.Reading => Text(_run!.Kind == StudyKind.Quiz ? "AiReadingQuiz" : "AiReading"),
            StudyState.Writing => string.Format(Text("AiSoFarFormat"), count),
            StudyState.Stopped => Editor.IsEmpty ? Text("AiStopped") : string.Format(Text("AiStoppedFormat"), count),
            StudyState.Nothing => Text("AiNothing"),
            StudyState.Failed => _run!.Problem,
            _ => count
        };
        _more.Text = running ? _run!.IsSlower ? Text("AiSlower") : _run.OtherCard is { } other ? string.Format(Text("AiOtherCardFormat"), other.Wanted, other.Found) : state == StudyState.Downloading ? Text("AiDownloadingNote") : ""
            : state == StudyState.Nothing ? Text("AiNothingNote")
            : Editor.IsEmpty ? ""
            : state == StudyState.Failed ? string.Format(Text("AiKeptFormat"), count)
            : Text(_tip ? "AiModelTip" : "AiCheck");
        _what.ToolTip = _what.Text; _more.ToolTip = _more.Text == "" ? null : _more.Text;
        _stop.Content = Text("AiStop");
        _use.Content = Text("AiModelTipUse");
        _againLabel.Text = Text(state == StudyState.Failed ? "TryAgain" : "AiMakeAgain");
        _close.ToolTip = Text(Editor.Makes == StudyKind.Map ? "Close" : "AiCloseLine");
        AutomationProperties.SetName(_close, (string)_close.ToolTip);
        _stop.Visibility = Shown(running);
        _use.Visibility = Shown(!running && _tip);
        _again.Visibility = Shown(!running && AiFeatureGate.IsEnabled && _note() is not null);
        _again.IsEnabled = StudyRun.Current is null;
        _again.ToolTip = Text(_again.IsEnabled ? "AiMakeAgainNote" : "AiBusy");
        _close.Visibility = Shown(!running);
        Breathe(running && IsLoaded && MotionPolicy.Enabled);
        if (IsLoaded && _run is { IsRunning: false }) _run.See();
        if (had != _what.Text && !running && AutomationPeer.ListenerExists(AutomationEvents.LiveRegionChanged))
            UIElementAutomationPeer.CreatePeerForElement(_what)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    private static Visibility Shown(bool shown) => shown ? Visibility.Visible : Visibility.Collapsed;

    private void Breathe(bool on)
    {
        if (_breathing == on) return;
        _breathing = on;
        if (on) Breath.Start(_sparkle); else Breath.Stop(_sparkle);
    }

    private void UseBest()
    {
        var settings = AppSettingsService.Load();
        settings.AiModelKey = AiModel.Best.Key;
        AppSettingsService.Save(settings);
        _tip = false;
        Tell();
    }

    private void MakeAgain()
    {
        if (Editor is not { } editor || StudyRun.Current is not null || _note() is not { } note) return;
        if (_noteText(note) is not { } text || !StudyRun.HasEnough(text)) { ModernDialog.ShowInfo(Window.GetWindow(this), Text("AiTooLittleTitle"), Text("AiTooLittle")); return; }
        if (Views.AiModelDialog.Choose(Window.GetWindow(this)) is not { } model) { Tell(); return; }
        Action? back = null;
        if (!editor.IsEmpty)
        {
            back = editor.PutAway();
            editor.Undone.Show(Text("AiOldPutAway"), "", () => { _bringBack = null; _run?.Stop(); back(); Tell(); }, Text("AiBringBack"), stays: true);
        }
        Fill(new StudyRun(editor.Makes, model, note, Set, text), back);
    }

    private void Close()
    {
        Show(false, animate: true);
        Dismissed?.Invoke();
    }

    /// <summary>The set is closed: what came stays, nothing more comes.</summary>
    internal void Leave()
    {
        if (_run is { } run) { run.Changed -= OnRunChanged; run.Stop(); }
        Editor = null;
    }
}
