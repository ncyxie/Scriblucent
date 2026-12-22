using System.Windows;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using Scriblucent.Services;

namespace Scriblucent.Controls;

/// <summary>A see-through popup for something large that scrolls or moves (<see cref="WindowBlending"/>).
/// Menus and short lists draw little enough to keep up as WPF's own see-through popups.</summary>
internal sealed class BlendedPopup : Popup
{
    internal BlendedPopup(FrameworkElement content)
    {
        // Its window is made anew when it opens; this comes before that window is shown.
        PresentationSource.AddSourceChangedHandler(content, (_, e) => { if (e.NewSource is HwndSource source) WindowBlending.Blend(source, content); });
        Child = content;
    }
}
