using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Media;

namespace Scriblucent.Controls;

/// <summary>The scrolling part of a text box. WPF's own cuts the words to its edges even when all of them fit,
/// and words under a cut lose ClearType in a card kept as a picture. This one cuts only what does not fit.</summary>
public sealed class FieldScroller : ScrollViewer
{
    protected override void OnContentChanged(object oldContent, object newContent)
    {
        base.OnContentChanged(oldContent, newContent);
        if (oldContent is IScrollInfo old && old.ScrollOwner == this) old.ScrollOwner = null;
        ScrollInfo = newContent as IScrollInfo;
        if (ScrollInfo is { } words) words.ScrollOwner = this;
    }

    // Words that no longer fit need not change the size of anything around them.
    protected override void OnScrollChanged(ScrollChangedEventArgs e)
    {
        base.OnScrollChanged(e);
        if (e.ExtentHeightChange != 0 || e.ExtentWidthChange != 0 || e.ViewportHeightChange != 0 || e.ViewportWidthChange != 0)
            (GetTemplateChild("Words") as UIElement)?.InvalidateArrange();
    }

    internal bool Overflows => ExtentHeight > ViewportHeight + .5 || ExtentWidth > ViewportWidth + .5;
}

/// <summary>Holds a field's words and its caret (see FieldScroller).</summary>
public sealed class FieldWords : AdornerDecorator
{
    protected override Geometry? GetLayoutClip(Size layoutSlotSize)
        => TemplatedParent is FieldScroller { Overflows: false } ? null : new RectangleGeometry(new Rect(RenderSize));
}
