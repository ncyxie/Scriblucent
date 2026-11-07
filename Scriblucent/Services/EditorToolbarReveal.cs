using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Scriblucent.Animations;

namespace Scriblucent.Services;

/// <summary>
/// Reveals a toolbar group of contextual tools. The group arrives and leaves as one piece; while it
/// shows, its space glides to fit the tools the selection offers as they cross-fade.
/// </summary>
internal static class EditorToolbarReveal
{
    private sealed class State
    {
        internal bool Initialized;
        internal bool Visible;
        internal double FullWidth;
    }

    private sealed class GroupState
    {
        internal bool Visible;
        internal readonly TranslateTransform Translate = new();
    }

    private static readonly ConditionalWeakTable<Border, State> States = new();
    private static readonly ConditionalWeakTable<FrameworkElement, GroupState> Groups = new();

    // Growing and closing slots share one curve, so a swap of tools never overshoots the final width.
    // Leaving tools fade as their space folds; arriving tools wait until the space has nearly
    // settled, so they appear where they stay rather than sliding across the ones they replace.
    private const int GlideMs = 200;
    private const int FadeInMs = 150, FadeInDelayMs = 110, FadeOutMs = 80;
    private const int GroupEnterMs = 180, GroupExitMs = 120;
    private const double GroupSlide = 8;

    /// <summary>Shows or hides one slot of tools; a slot holds content of a fixed width.</summary>
    internal static void SetVisible(Border host, bool visible, bool animate = true)
    {
        if (host.Child is not FrameworkElement content) return;
        var state = States.GetValue(host, _ =>
        {
            var value = new State();
            host.Unloaded += (_, _) => Settle(host);
            return value;
        });
        if (state.Initialized && state.Visible == visible && animate) return;
        bool firstUpdate = !state.Initialized;
        state.Initialized = true;
        state.Visible = visible;
        state.FullWidth = content.Width + content.Margin.Left + content.Margin.Right;
        if (!double.IsFinite(state.FullWidth)) throw new InvalidOperationException("Toolbar reveal content requires a fixed width.");
        UiMotion.Stop(host);
        host.IsEnabled = visible;
        host.IsHitTestVisible = visible;
        // A hidden group takes its tools as they are; its own entrance shows them.
        if (firstUpdate || !animate || (host.Parent as UIElement)?.IsVisible != true || UiMotion.IsMotionDisabled)
        {
            Finish(host, state);
            return;
        }
        double widthFrom = host.Visibility == Visibility.Collapsed ? 0 : host.Width;
        host.Width = widthFrom;
        host.Visibility = Visibility.Visible;
        host.ClipToBounds = true;
        UiMotion.Run(host,
            [
                UiMotion.Track(GlideMs, UiMotion.OutCubic, widthFrom, visible ? state.FullWidth : 0, width => host.Width = width),
                visible
                    ? UiMotion.Track(FadeInMs, UiMotion.OutSine, content.Opacity, 1, opacity => content.Opacity = opacity, startDelayMs: FadeInDelayMs)
                    : UiMotion.Track(FadeOutMs, UiMotion.InQuad, content.Opacity, 0, opacity => content.Opacity = opacity)
            ], () => Finish(host, state));
    }

    /// <summary>
    /// Shows the group while any of its slots has tools. It fades in as one piece with its tools in
    /// place, and fades out as it stood, its tools settling once it has gone.
    /// </summary>
    internal static void SetGroupVisible(FrameworkElement group, IEnumerable<Border> slots)
    {
        var visible = slots.Any(slot => slot.IsEnabled);
        var state = Groups.GetValue(group, _ =>
        {
            var value = new GroupState { Visible = group.Visibility == Visibility.Visible };
            group.RenderTransform = value.Translate;
            group.Unloaded += (_, _) => { UiMotion.Stop(group); FinishGroup(group, value, slots); };
            return value;
        });
        if (state.Visible == visible) return;
        state.Visible = visible;
        UiMotion.Stop(group);
        if ((group.Parent as UIElement)?.IsVisible != true || UiMotion.IsMotionDisabled)
        {
            FinishGroup(group, state, slots);
            return;
        }
        if (visible)
        {
            // Tools left half-way by an interrupted exit take their places before the group returns.
            foreach (var slot in slots) Settle(slot);
            // Its first frame already starts the fade, wherever the motion clock first ticks.
            if (group.Visibility == Visibility.Collapsed)
            {
                group.Opacity = 0;
                state.Translate.X = GroupSlide;
                group.Visibility = Visibility.Visible;
            }
            UiMotion.Run(group,
                [
                    UiMotion.Track(GroupEnterMs, UiMotion.OutSine, group.Opacity, 1, opacity => group.Opacity = opacity),
                    UiMotion.Track(GroupEnterMs, UiMotion.OutCubic, state.Translate.X, 0, x => state.Translate.X = x)
                ], () => FinishGroup(group, state, slots));
        }
        else
        {
            // The group leaves with the tools it showed; they do not close inside it as it fades.
            foreach (var slot in slots) UiMotion.Stop(slot);
            UiMotion.Run(group,
                [
                    UiMotion.Track(GroupExitMs, UiMotion.InQuad, group.Opacity, 0, opacity => group.Opacity = opacity),
                    UiMotion.Track(GroupExitMs, UiMotion.InQuad, state.Translate.X, GroupSlide / 2, x => state.Translate.X = x)
                ], () => FinishGroup(group, state, slots));
        }
    }

    private static void Settle(Border host)
    {
        UiMotion.Stop(host);
        if (States.TryGetValue(host, out var state) && state.Initialized) Finish(host, state);
    }

    private static void Finish(Border host, State state)
    {
        host.Width = state.Visible ? state.FullWidth : 0;
        host.Visibility = state.Visible ? Visibility.Visible : Visibility.Collapsed;
        if (host.Child is UIElement content) content.Opacity = state.Visible ? 1 : 0;
        host.IsEnabled = host.IsHitTestVisible = state.Visible;
    }

    private static void FinishGroup(FrameworkElement group, GroupState state, IEnumerable<Border> slots)
    {
        group.Visibility = state.Visible ? Visibility.Visible : Visibility.Collapsed;
        group.Opacity = 1;
        state.Translate.X = 0;
        if (!state.Visible) foreach (var slot in slots) Settle(slot);
    }
}
