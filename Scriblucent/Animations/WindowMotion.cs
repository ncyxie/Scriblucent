using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;
using Scriblucent.Controls;

namespace Scriblucent.Animations;

/// <summary>Content WPF cannot blur or draw over: a native child window, such as the note editor's
/// browser view, stays an opaque rectangle on top of everything in its window.</summary>
internal interface IWindowMotionParticipant
{
    /// <summary>A dialog or panel covers the window: a picture of the live content takes its place,
    /// which dims and blurs with the rest.</summary>
    Task FreezeAsync();

    /// <summary>The cover has gone: the live content returns.</summary>
    void Thaw();
}

/// <summary>Keeps native content in step with what happens over its window. Windows itself opens and closes the windows.</summary>
internal static class WindowMotion
{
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

    // Windows covered by dialogs, and how many cover each.
    private static readonly ConditionalWeakTable<Window, StrongBox<int>> Covered = new();

    internal static bool IsCovered(Window window) => Covered.TryGetValue(window, out var count) && count.Value > 0;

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
