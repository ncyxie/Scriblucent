namespace Scriblucent.Services;

/// <summary>
/// Pure wrap-geometry math, kept free of WPF layout so it can be unit-tested.
/// Modeled on word-processor "square wrap" semantics (LibreOffice "Parallel", ONLYOFFICE
/// "Square"): a wrap box = image bounds expanded by a gap on all sides. Text lines whose
/// vertical extent overlaps the box are shortened to flow around it; lines fully above or
/// below keep full width. Where neither side has room, the affected text continues below
/// the image instead of entering its exclusion area.
/// </summary>
public static class NoteWrapMath
{
    /// <summary>Default gap between a wrapped image and the text (DIPs). A generous gap keeps
    /// the photo visually apart from the surrounding words - like the breathing room office
    /// suites leave around an image.</summary>
    public const double DefaultWrapGap = 24;

    /// <summary>
    /// Minimum lane width before a lane is considered usable, mirroring ONLYOFFICE's
    /// 6.35mm (~18px) minimum and Scribus's ~1-glyph rule - a sliver between the image and
    /// the margin is not worth flowing text into.
    /// </summary>
    public const double MinimumLaneWidth = 24;

    public static (double Left, double Top, double Right, double Bottom) GetWrapRect(
        double imageLeft,
        double imageTop,
        double imageRight,
        double imageBottom,
        double gap)
        => (imageLeft - gap, imageTop - gap, imageRight + gap, imageBottom + gap);

    /// <summary>True when the paragraph's vertical extent [pTop, pBottom] overlaps the wrap box.</summary>
    public static bool IntersectsVertical(double pTop, double pBottom, double wrapTop, double wrapBottom)
        => pBottom > wrapTop && pTop < wrapBottom;

    /// <summary>
    /// Vertical push that moves a paragraph's top to the bottom of a "top and bottom" wrap band
    /// (Word/LibreOffice "None", ONLYOFFICE TOP_AND_BOTTOM): the band reserves the full text
    /// width, so the first paragraph overlapping it is pushed below <paramref name="wrapBottom"/>.
    /// </summary>
    public static double ComputeTopPush(double pTop, double wrapBottom)
        => Math.Max(0, wrapBottom - pTop);

    /// <summary>
    /// Height of the inline spacer that reserves the wrap band "between lines" of a straddling
    /// paragraph (Word-style split inside a paragraph): the spacer sits at <paramref name="spacerTop"/>
    /// and must reach the band bottom so the text after it continues below the image.
    /// </summary>
    public static double ComputeSpacerHeight(double spacerTop, double wrapBottom)
        => Math.Max(0, wrapBottom - spacerTop);

    /// <summary>
    /// Chooses the lane for one image and returns the paragraph insets to apply.
    /// Text runs on the side with more room; a left inset starts text after <paramref name="wrapRight"/>,
    /// a right inset ends text before <paramref name="wrapLeft"/>. Returns Applies=false when neither
    /// lane is wide enough.
    /// </summary>
    public static (double LeftInset, double RightInset, bool Applies) ComputeInsets(
        double wrapLeft,
        double wrapRight,
        double contentWidth,
        double minLaneWidth)
    {
        var leftLane = wrapLeft;
        var rightLane = contentWidth - wrapRight;

        if (leftLane < minLaneWidth && rightLane < minLaneWidth)
            return (0, 0, false);

        if (rightLane >= leftLane)
            return (wrapRight, 0, true);

        return (0, contentWidth - wrapLeft, true);
    }
}
