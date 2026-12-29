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

/// <summary>A line on the sheet above a set: what AI does or did there at the left, what can be done about it at the right.</summary>
internal abstract class SetLine : Border
{
    private readonly AppIcon _icon = new() { Width = 16, Height = 16, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _what = new() { Margin = new Thickness(10, 0, 0, 0), FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly TextBlock _more = new() { Margin = new Thickness(10, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis };
    private readonly StackPanel _right = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
    private bool _breathing;

    protected SetLine()
    {
        Height = 44;
        // As wide as the cards under it.
        Margin = new Thickness(48, 10, 48, 8);
        Padding = new Thickness(16, 0, 6, 0);
        SetResourceReference(CornerRadiusProperty, "Radius.Control");
        SetResourceReference(BackgroundProperty, "AccentRowSurface");
        _icon.SetResourceReference(AppIcon.ForegroundProperty, "AccentPrimarySubtleForeground");
        _what.SetResourceReference(TextBlock.ForegroundProperty, "TextColor");
        _more.SetResourceReference(TextBlock.ForegroundProperty, "TextColorSecondary");
        foreach (var text in new[] { _what, _more }) text.SetResourceReference(TextBlock.FontSizeProperty, "Type.Body");
        AutomationProperties.SetLiveSetting(_what, AutomationLiveSetting.Polite);
        var row = new DockPanel();
        DockPanel.SetDock(_right, Dock.Right);
        DockPanel.SetDock(_icon, Dock.Left);
        DockPanel.SetDock(_what, Dock.Left);
        foreach (var part in new UIElement[] { _right, _icon, _what, _more }) row.Children.Add(part);
        Child = row;
        Visibility = Visibility.Collapsed;
        Loaded += (_, _) => { StudyRun.CurrentChanged += Tell; LocalizationService.CultureChanged += OnCulture; MotionPolicy.Changed += Tell; Tell(); };
        Unloaded += (_, _) => { StudyRun.CurrentChanged -= Tell; LocalizationService.CultureChanged -= OnCulture; MotionPolicy.Changed -= Tell; Breathe(false); };
    }

    internal IStudySetEditor? Editor { get; set; }
    /// <summary>The set's own number in the library.</summary>
    internal Guid Set { get; set; }
    internal bool IsOpen { get; private set; }

    private void OnCulture(object? sender, EventArgs e) => Tell();
    protected static string Text(string key) => LocalizationService.GetString(key);
    protected static Visibility Shown(bool shown) => shown ? Visibility.Visible : Visibility.Collapsed;

    /// <summary>A button at the right, after those there are.</summary>
    protected Button Word(Action click, object? content = null)
    {
        var button = new Button { Content = content };
        button.SetResourceReference(StyleProperty, "QuietWordButtonStyle");
        button.Click += (_, _) => click();
        _right.Children.Add(button);
        return button;
    }

    protected Button Cross(Action click)
    {
        var button = Word(click, new AppIcon { Kind = AppIconKind.Close, Width = 12, Height = 12 });
        button.SetResourceReference(StyleProperty, "QuietIconButtonStyle");
        return button;
    }

    protected static void Hint(Button button, string hint)
    {
        button.ToolTip = hint;
        AutomationProperties.SetName(button, hint);
    }

    protected virtual void Opened(bool open) { }

    internal void Show(bool open, bool animate)
    {
        if (IsOpen == open) return;
        IsOpen = open;
        Opened(open);
        Tell();
        UiMotion.AnimateLayoutReveal(this, open, animate: animate);
    }

    protected void Tell()
    {
        if (!IsOpen || Editor is null) { Breathe(false); return; }
        var had = _what.Text;
        (_icon.Kind, _what.Text, _more.Text, var works) = Say();
        _what.ToolTip = _what.Text; _more.ToolTip = _more.Text == "" ? null : _more.Text;
        Breathe(works && IsLoaded && MotionPolicy.Enabled);
        if (had != _what.Text && !works && AutomationPeer.ListenerExists(AutomationEvents.LiveRegionChanged))
            UIElementAutomationPeer.CreatePeerForElement(_what)?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    /// <summary>Sets its buttons, and says what the line says.</summary>
    protected abstract (AppIconKind Icon, string What, string More, bool Works) Say();

    private void Breathe(bool on)
    {
        if (_breathing == on) return;
        _breathing = on;
        if (on) Breath.Start(_icon); else Breath.Stop(_icon);
    }

    /// <summary>What a run is at before it reads; null once it does.</summary>
    protected static string? Before(StudyRun run) => run.State switch
    {
        StudyState.Preparing => Text("AiPreparing"),
        StudyState.Downloading => string.Format(Text("AiDownloadingFormat"), run.Percent),
        _ => null
    };

    /// <summary>What to know about a run at work.</summary>
    protected static string Beside(StudyRun run) => run.IsSlower ? Text("AiSlower")
        : run.OtherCard is { } other ? string.Format(Text("AiOtherCardFormat"), other.Wanted, other.Found)
        : run.State == StudyState.Downloading ? Text("AiDownloadingNote") : "";
}
