namespace Scriblucent.Models;


/// <summary>Numbering style for image captions (LibreOffice's Insert Caption numbering list).</summary>
public enum CaptionNumbering
{
    Arabic,
    RomanUpper,
    RomanLower,
    LettersUpper,
    LettersLower,
    None
}

/// <summary>Caption placement relative to the photo (Above/Below).</summary>
public enum CaptionPosition
{
    Below,
    Above
}

/// <summary>
/// How body text flows around a floating note image. Mirrors word-processor wrap modes
/// (LibreOffice "Parallel"/"Square", ONLYOFFICE "Square"): text lines whose vertical range
/// overlaps the image's rectangular wrap box are shortened on the side with more room.
/// </summary>
public enum NoteImageWrapMode
{
    /// <summary>No wrap - text flows under/over the image (image floats above text).</summary>
    None = 0,
    /// <summary>Square wrap - text flows around the image's rectangular bounding box plus a gap.</summary>
    Square = 1,
    /// <summary>
    /// Top and bottom wrap (Word/LibreOffice "None") - the image's vertical band is reserved
    /// across the full text width: nothing flows beside it, text continues below.
    /// </summary>
    TopAndBottom = 2,
    /// <summary>
    /// In line with text (LibreOffice "As character", ONLYOFFICE "In line") - the image is
    /// anchored to a character position and flows as part of the paragraph's text, moving
    /// with edits. The anchor is stored inline character offset.
    /// </summary>
    Inline = 3
}

