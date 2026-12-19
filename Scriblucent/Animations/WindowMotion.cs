using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;
using Scriblucent.Controls;

namespace Scriblucent.Animations;

public enum WindowMotionRole { None, Chrome, Footer }

/// <summary>Content WPF cannot fade, clip or scale with its window: a native child window, such as
/// the note editor's browser view. The window's zoom resizes it, which re-lays out its page, and it
/// stays an opaque rectangle while the window around it fades.</summary>
internal interface IWindowMotionParticipant
{
    /// <summary>The window is about to appear: a picture of the live content may take its place
    /// while the window enters, so the content moves and fades with it.</summary>
    Task BeforeRevealAsync();

    /// <summary>The window starts entering: keep the content's layout as it will end, so the zoom
    /// only resizes it rather than reflowing it on every frame.</summary>
    void MotionStarting();

    /// <summary>The entrance has ended or was interrupted.</summary>
    void MotionFinished();

    /// <summary>Before the window leaves, or while a dialog covers it: a picture of the live content
    /// takes its place, which fades and blurs with the window.</summary>
    Task FreezeAsync();

    /// <summary>The window stays, or the dialog has gone: the live content returns.</summary>
    void Thaw();
}

/// <summary>A visible stage and its real chrome share one interruptible entrance.</summary>
public static class WindowMotion
{
    public static readonly DependencyProperty RoleProperty = DependencyProperty.RegisterAttached(
        "Role", typeof(WindowMotionRole), typeof(WindowMotion), new PropertyMetadata(WindowMotionRole.None));
    public static void SetRole(DependencyObject target, WindowMotionRole value) => target.SetValue(RoleProperty, value);
    public static WindowMotionRole GetRole(DependencyObject target) => (WindowMotionRole)target.GetValue(RoleProperty);
    private sealed record Parts(FrameworkElement Stage, FrameworkElement[] Chrome, FrameworkElement[] Footer);
    private static readonly ConditionalWeakTable<FrameworkElement, Parts> Active = new();
    // Stages waiting at the entrance's starting zoom and offset.
    private static readonly ConditionalWeakTable<FrameworkElement, object> Prepared = new();

    private static Parts Resolve(FrameworkElement root)
    {
        var stage = root;
        if (root is FeatureWindowShell shell)
        {
            shell.ApplyTemplate();
            stage = shell.Template.FindName("MotionStage", shell) as FrameworkElement ?? root;
        }
        var chrome = new List<FrameworkElement>(); var footer = new List<FrameworkElement>();
        void Visit(DependencyObject current)
        {
            if (current is UIElement { Visibility: not Visibility.Visible }) return;
            if (current is FrameworkElement element && GetRole(element) is { } role && role != WindowMotionRole.None)
            {
                if (element.Visibility == Visibility.Visible && element.ActualWidth > 0 && element.ActualHeight > 0)
                    (role == WindowMotionRole.Chrome ? chrome : footer).Add(element);
                return;
            }
            if (current is System.Windows.Controls.RichTextBox or System.Windows.Controls.ItemsPresenter
                or System.Windows.Controls.ScrollViewer) return;
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(current); i++) Visit(VisualTreeHelper.GetChild(current, i));
        }
        Visit(stage);
        return new(stage, chrome.ToArray(), footer.ToArray());
    }

    private static List<IWindowMotionParticipant> Participants(DependencyObject root)
    {
        var found = new List<IWindowMotionParticipant>();
        void Visit(DependencyObject current)
        {
            if (current is IWindowMotionParticipant participant) { found.Add(participant); return; }
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(current); i++) Visit(VisualTreeHelper.GetChild(current, i));
        }
        Visit(root);
        return found;
    }

    /// <summary>Native content stands still as a picture before the window leaves. A slow capture
    /// does not hold the close back for long.</summary>
    internal static Task FreezeParticipantsAsync(FrameworkElement root)
    {
        var participants = Participants(root);
        if (participants.Count == 0) return Task.CompletedTask;
        return Task.WhenAny(Task.WhenAll(participants.Select(p => p.FreezeAsync())), Task.Delay(150));
    }

    /// <summary>Native content prepares to enter as a picture. A slow page does not hold the
    /// window back for long; it then enters live.</summary>
    internal static async Task BeforeRevealAsync(FrameworkElement root)
    {
        var participants = Participants(root);
        if (participants.Count == 0) return;
        // A native view takes the size the zoom gives it, so the picture is taken with the stage at
        // its final size and place, then the entrance's starting zoom and offset return.
        var starts = new List<(ScaleTransform Scale, TranslateTransform Move, double Zoom, double Offset)>();
        void Visit(DependencyObject current)
        {
            if (current is FrameworkElement element && Prepared.TryGetValue(element, out _))
            {
                var (scale, move) = UiMotion.EnsureScaleTranslateGroup(element);
                starts.Add((scale, move, scale.ScaleX, move.Y));
                scale.ScaleX = scale.ScaleY = 1;
                move.Y = 0;
            }
            for (var i = 0; i < VisualTreeHelper.GetChildrenCount(current); i++) Visit(VisualTreeHelper.GetChild(current, i));
        }
        Visit(root);
        root.UpdateLayout();
        try
        {
            await Task.WhenAny(Task.WhenAll(participants.Select(p => p.BeforeRevealAsync())), Task.Delay(500));
        }
        finally
        {
            foreach (var (scale, move, zoom, offset) in starts)
            {
                scale.ScaleX = scale.ScaleY = zoom;
                move.Y = offset;
            }
        }
    }

    // Windows covered by dialogs, and how many cover each.
    private static readonly ConditionalWeakTable<Window, StrongBox<int>> Covered = new();

    /// <summary>A dialog covers the window: native content stands still as a picture, which the
    /// dialog's dim layer can draw over and its blurred backdrop can show.</summary>
    internal static void Cover(Window window)
    {
        var count = Covered.GetValue(window, _ => new());
        if (count.Value++ > 0) return;
        (window as IFloatsOverWindow)?.Covered();
        if (window.Content is DependencyObject root)
            foreach (var participant in Participants(root)) participant.FreezeAsync();
    }

    /// <summary>The dialog has gone: once no other covers the window, its live content returns.</summary>
    internal static void Uncover(Window window)
    {
        if (!Covered.TryGetValue(window, out var count) || count.Value == 0 || --count.Value > 0) return;
        void Thaw()
        {
            if (window.Content is DependencyObject root)
                foreach (var participant in Participants(root)) participant.Thaw();
        }
        if (window is IFloatsOverWindow floats) floats.Uncovered(Thaw); else Thaw();
    }

    internal static void Prepare(FrameworkElement root)
    {
        root.SetCurrentValue(UIElement.OpacityProperty, 1d);
        var parts = Resolve(root);
        var (scale, move) = UiMotion.EnsureScaleTranslateGroup(parts.Stage);
        scale.ScaleX = scale.ScaleY = MotionPolicy.Spatial ? .985 : 1;
        move.Y = MotionPolicy.Spatial ? 18 : 0;
        Prepared.AddOrUpdate(parts.Stage, parts);
    }

    internal static void Stop(FrameworkElement root)
    {
        if (!Active.TryGetValue(root, out var parts)) return;
        Active.Remove(root);
        foreach (var participant in Participants(parts.Stage)) participant.MotionFinished();
        SurfaceMotion.Stop(parts.Stage);
        ArrivalGroups.Stop(parts.Stage, settle: !MotionPolicy.ExpressiveExtras);
        foreach (var element in parts.Chrome.Concat(parts.Footer)) SurfaceMotion.Stop(element, MotionChannel.Presence);
    }

    internal static void Enter(FrameworkElement root, Action? completed)
    {
        Stop(root);
        // A window that comes back after an interrupted close shows its live content again.
        foreach (var participant in Participants(root)) participant.Thaw();
        var parts = Resolve(root); Active.Add(root, parts);
        root.SetCurrentValue(UIElement.OpacityProperty, 1d);
        var (scale, move) = UiMotion.EnsureScaleTranslateGroup(parts.Stage);
        if (MotionPolicy.Spatial && move.Y == 0) { move.Y = 18; scale.ScaleX = scale.ScaleY = .985; }
        Prepared.Remove(parts.Stage);
        var participants = Participants(parts.Stage);
        foreach (var participant in participants) participant.MotionStarting();
        ArrivalGroups.Start(parts.Stage, fresh: true);
        SurfaceMotion.AnimateTracks(parts.Stage, MotionChannel.Presence,
            [new(move, TranslateTransform.YProperty, 0, true, Profile: MotionProfiles.Arrival),
             new(scale, ScaleTransform.ScaleXProperty, 1, true, 1.004, 1, MotionProfiles.Arrival),
             new(scale, ScaleTransform.ScaleYProperty, 1, true, 1.004, 1, MotionProfiles.Arrival)], 300, UiMotion.InOutSine,
            () =>
            {
                Active.Remove(root);
                foreach (var participant in participants) participant.MotionFinished();
                completed?.Invoke();
            });
    }

    internal static void Exit(FrameworkElement root, Action? completed)
    {
        Stop(root);
        var parts = Resolve(root); Active.Add(root, parts);
        foreach (var element in parts.Chrome.Concat(parts.Footer))
            SurfaceMotion.Animate(element, 0, 120, UiMotion.InQuad, false, cache: true);
        var (scale, move) = UiMotion.EnsureScaleTranslateGroup(parts.Stage);
        SurfaceMotion.AnimateTracks(parts.Stage, MotionChannel.Presence,
            [new(move, TranslateTransform.YProperty, 6, true),
             new(scale, ScaleTransform.ScaleXProperty, .99, true),
             new(scale, ScaleTransform.ScaleYProperty, .99, true)], 140, UiMotion.InQuad,
            () => { Active.Remove(root); completed?.Invoke(); });
    }
}

/// <summary>A window with a popup of its own floating over it, which is not among its contents.</summary>
internal interface IFloatsOverWindow
{
    /// <summary>A dialog or panel covers the window: what floats is pictured inside it.</summary>
    void Covered();
    /// <summary>The cover is inside the window itself, under what floats: that makes way for it.</summary>
    void Veil(bool instant);
    /// <summary>Nothing covers it any more. Its native content, which draws above the picture, comes
    /// back by <paramref name="thaw"/> once what floats is drawn again.</summary>
    void Uncovered(Action thaw);
}
