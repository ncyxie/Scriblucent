using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Media;
using Scriblucent.Controls;
using Scriblucent.Localization;
using Scriblucent.Models;

namespace Scriblucent.Services.WebEditor;

/// <summary>How the note page looks wherever it is shown: the app's colours and the names of its menus.</summary>
internal static class WebEditorLook
{
    internal const double Inset = 5;
    /// <summary>From the edge of the page to its text.</summary>
    internal const double TextInset = 17.8;

    internal static Color Background(FrameworkElement at) => ResourceColor(at, "NoteSurfaceBackground", Colors.White);

    internal static JsonObject HeadingStyles()
    {
        var styles = new JsonObject();
        foreach (var (level, style) in AppSettingsService.Load().HeadingStyles)
            styles[level.ToString()] = new JsonObject
            {
                ["scale"] = style.SizePercent / 100.0, ["fontFamily"] = style.FontFamily,
                ["bold"] = style.Bold, ["italic"] = style.Italic, ["underline"] = style.Underline, ["color"] = style.Color
            };
        return styles;
    }

    internal static IEnumerable<string> HeadingFontFamilies() =>
        AppSettingsService.Load().HeadingStyles.Values.Select(style => style.FontFamily).OfType<string>();

    internal static string Css(Color color) => color.A == 255
        ? $"#{color.R:X2}{color.G:X2}{color.B:X2}"
        : $"rgba({color.R}, {color.G}, {color.B}, {(color.A / 255.0).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)})";

    internal static Color ResourceColor(FrameworkElement at, string key, Color fallback) => at.TryFindResource(key) switch
    {
        SolidColorBrush brush => brush.Color,
        GradientBrush { GradientStops.Count: > 0 } gradient => gradient.GradientStops[gradient.GradientStops.Count / 2].Color,
        Color color => color,
        _ => fallback
    };

    /// <summary>Each font's own line height as a multiple of its size, as WPF lays it out, so
    /// the page's line spacing matches the old editor's.</summary>
    internal static JsonObject FontLines(IEnumerable<string> families)
    {
        var map = new JsonObject();
        foreach (var family in families.Where(name => !string.IsNullOrWhiteSpace(name)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try { map[family] = new FontFamily(family).LineSpacing; }
            catch (ArgumentException) { }
        }
        return map;
    }

    /// <summary>A note shown beside something else, to be read: on that place's own background, in the
    /// note's fonts.</summary>
    internal static JsonObject ForReading(FrameworkElement at, Color background, NoteDocument note)
    {
        var settings = AppSettingsService.Load();
        var font = NoteEditorWindow.CreateEditorFontFamily(string.IsNullOrWhiteSpace(note.FontFamily) ? settings.PreferredFontFamily : note.FontFamily);
        var name = NoteEditorWindow.GetPrimaryFontFamily(font.Source);
        var theme = Theme(at);
        theme["background"] = Css(background);
        return new JsonObject
        {
            ["noteId"] = note.Id.ToString(),
            ["readOnly"] = true,
            ["fullWidth"] = true,
            ["fontFamily"] = name,
            ["headingStyles"] = HeadingStyles(),
            ["fontSize"] = NoteEditorWindow.NormalizeEditorFontSize(note.FontSize > 0 ? note.FontSize : settings.PreferredFontSize),
            ["fontLines"] = FontLines(HeadingFontFamilies().Prepend(name)),
            ["lineSpacing"] = font.LineSpacing,
            ["lineSpacingMultiplier"] = NoteEditorWindow.NormalizeLineSpacingMultiplier(note.LineSpacing ?? settings.PreferredLineSpacing),
            ["indentSize"] = NoteEditorWindow.NormalizeIndentSize(note.IndentSize ?? settings.PreferredIndentSize),
            ["audioVolume"] = settings.FlashcardAudioVolumePercent,
            ["spellCheck"] = false,
            ["reducedMotion"] = Animations.UiMotion.IsMotionDisabled,
            ["pointerLight"] = false,
            ["menuStrings"] = MenuStrings(),
            ["theme"] = theme
        };
    }

    internal static JsonObject Theme(FrameworkElement at)
    {
        var foreground = ResourceColor(at, "NoteSurfaceForeground", Colors.Black);
        var selection = ResourceColor(at, "EditorSelectionBrush", Color.FromRgb(67, 92, 236));
        var actionForeground = ResourceColor(at, "IconButtonForeground", foreground);
        var actionMaterial = Rendering.SurfaceMaterialPalette.Get(ResourceColor(at, "ActionStripBackground", Color.FromRgb(228,232,242)),
            SurfaceMaterialKind.Neutral, at.TryFindResource("SurfaceMaterialIsDark") is true, actionForeground).Colors;
        var activeActionMaterial = Rendering.SurfaceMaterialPalette.Get(ResourceColor(at, "AccentPrimarySubtleHover", Color.FromRgb(0xDE, 0xE2, 0xFC)),
            SurfaceMaterialKind.Tinted, at.TryFindResource("SurfaceMaterialIsDark") is true, ResourceColor(at, "EditorToolActiveForeground", selection)).Colors;
        var menuMaterial = Rendering.SurfaceMaterialPalette.Get(ResourceColor(at, "CardBackground", Colors.White),
            SurfaceMaterialKind.Raised, at.TryFindResource("SurfaceMaterialIsDark") is true, foreground).Colors;
        var sliderFill = Rendering.SurfaceMaterialPalette.Get(ResourceColor(at, "AccentPrimary", Color.FromRgb(0x43, 0x5C, 0xEC)),
            SurfaceMaterialKind.Data, at.TryFindResource("SurfaceMaterialIsDark") is true, Colors.White).Colors.Body;
        static Color GradientStart(FrameworkElement host, string key, Color fallback) => host.TryFindResource(key) switch
        {
            GradientBrush { GradientStops.Count: > 0 } gradient => gradient.GradientStops[0].Color,
            SolidColorBrush brush => brush.Color,
            Color color => color,
            _ => fallback
        };
        static Color ScaleAlpha(Color color, double factor) => Color.FromArgb((byte)Math.Clamp(Math.Round(color.A * factor), 0, 255), color.R, color.G, color.B);
        var commandLight = at.TryFindResource("CommandSurfaceLightColor") is Color cl ? cl : Color.FromArgb(28, 67, 92, 236);
        var hoverWash = ScaleAlpha(GradientStart(at, "ControlHoverSurfaceWash", Color.FromArgb(0x20, 67, 92, 236)), 0.60);
        var hoverEdge = ScaleAlpha(GradientStart(at, "ControlHoverSurfaceEdge", Color.FromArgb(0x75, 67, 92, 236)), 0.50);
        // As strong next to the edge as the app's own (SelectionLight).
        var rim = ResourceColor(at, "AccentRimBody", Color.FromRgb(87,116,244)); var light = Color.FromArgb(at.TryFindResource("SurfaceMaterialIsDark") is true ? (byte)190 : (byte)140, rim.R, rim.G, rim.B);
        return new JsonObject
        {
            ["background"] = Css(Background(at)),
            ["foreground"] = Css(foreground),
            // The old selection layer's opacity (0.40).
            ["selection"] = Css(Color.FromArgb(102, selection.R, selection.G, selection.B)),
            ["scroll-thumb"] = Css(ResourceColor(at, "ScrollBarThumbBackground", Color.FromRgb(0x8F, 0x8F, 0x97))),
            ["scroll-thumb-hover"] = Css(ResourceColor(at, "ScrollBarThumbHoverBackground", Color.FromRgb(0x73, 0x73, 0x7C))),
            ["scroll-thumb-pressed"] = Css(ResourceColor(at, "ScrollBarThumbPressedBackground", Color.FromRgb(0x5E, 0x5E, 0x68))),
            // The brand blue, lighter in the dark, where the deep one is hard to read.
            ["link"] = Css(ResourceColor(at, "IllustrationInk", Color.FromRgb(67, 92, 236))),
            ["rim-top"] = Css(ResourceColor(at, "AccentRimTop", Color.FromRgb(133,151,255))),
            ["rim-body"] = Css(rim),
            ["rim-light"] = Css(light),
            ["rim-bottom"] = Css(ResourceColor(at, "AccentRimBottom", Color.FromRgb(67,91,218))),
            ["handle-contrast"] = Css(ResourceColor(at, "EditHandleContrast", Colors.White)),
            ["action-top"] = Css(actionMaterial.Top),
            ["action-body"] = Css(actionMaterial.Body),
            ["action-bottom"] = Css(actionMaterial.Bottom),
            ["action-edge"] = Css(actionMaterial.EdgeTop),
            ["action-edge-bottom"] = Css(actionMaterial.EdgeBottom),
            ["action-foreground"] = Css(actionForeground),
            ["action-divider"] = Css(ResourceColor(at, "ActionDividerBrush", Color.FromRgb(154,166,188))),
            ["action-pressed"] = Css(ResourceColor(at, "IconButtonPressedBackground", Color.FromRgb(201,211,232))),
            ["action-active"] = Css(ResourceColor(at, "EditorToolActiveForeground", selection)),
            ["action-active-top"] = Css(activeActionMaterial.Top),
            ["action-active-body"] = Css(activeActionMaterial.Body),
            ["action-active-bottom"] = Css(activeActionMaterial.Bottom),
            ["action-active-edge"] = Css(ResourceColor(at, "EditorToolActiveBorder", Color.FromRgb(90,106,184))),
            ["action-active-edge-top"] = Css(activeActionMaterial.EdgeTop),
            ["action-active-edge-bottom"] = Css(activeActionMaterial.EdgeBottom),
            ["action-light"] = Css(commandLight),
            ["item-hover-wash"] = Css(hoverWash),
            ["item-hover-edge"] = Css(hoverEdge),
            ["item-hover-fallback"] = Css(ResourceColor(at, "HoverBackground", Color.FromRgb(0xFA, 0xFB, 0xFC))),
            ["item-light-mid"] = Css(ScaleAlpha(commandLight, 0.35)),
            ["item-light-edge"] = Css(ScaleAlpha(commandLight, 2.4)),
            ["item-light-edge-mid"] = Css(ScaleAlpha(commandLight, 2.4 * 0.35)),
            ["danger"] = Css(ResourceColor(at, "AccentDangerSubtleForeground", Color.FromRgb(159,45,45))),
            ["danger-surface"] = Css(ResourceColor(at, "AccentDangerSubtle", Color.FromRgb(246,222,222))),
            ["danger-surface-hover"] = Css(ResourceColor(at, "AccentDangerSubtleHover", Color.FromRgb(239,202,202))),
            ["slider-track"] = Css(ResourceColor(at, "SliderTrackBackground", Color.FromRgb(0xC5, 0xC5, 0xCE))),
            ["slider-fill"] = Css(sliderFill),
            ["slider-thumb-bg"] = Css(ResourceColor(at, "SliderThumbBackground", Colors.White)),
            ["slider-thumb-border"] = Css(ResourceColor(at, "SliderThumbBorder", Color.FromRgb(0x43, 0x5C, 0xEC))),
            ["table-border"] = Css(ResourceColor(at, "IconButtonBorder", Color.FromRgb(0x88, 0x88, 0x98))),
            ["table-header"] = Css(Color.FromArgb(32, selection.R, selection.G, selection.B)),
            ["scrollbar"] = Css(Color.FromArgb(72, foreground.R, foreground.G, foreground.B)),
            // Quotes, code and the divider; the / menu like the app's menus.
            ["text-secondary"] = Css(ResourceColor(at, "TextColorSecondary", Color.FromRgb(0x5C, 0x5C, 0x5C))),
            ["code-background"] = Css(Color.FromArgb(0x1A, foreground.R, foreground.G, foreground.B)),
            ["rule"] = Css(Color.FromArgb(0x55, foreground.R, foreground.G, foreground.B)),
            ["menu-background"] = Css(ResourceColor(at, "CardBackground", Colors.White)),
            ["menu-top"] = Css(menuMaterial.Top),
            ["menu-body"] = Css(menuMaterial.Body),
            ["menu-bottom"] = Css(menuMaterial.Bottom),
            ["menu-edge"] = Css(menuMaterial.EdgeTop),
            ["menu-foreground"] = Css(ResourceColor(at, "TextColor", foreground)),
            ["separator"] = Css(ResourceColor(at, "SidebarSeparator", Color.FromRgb(0xD3, 0xD4, 0xDE))),
            ["menu-border"] = Css(ResourceColor(at, "PopupBorder", Color.FromRgb(0xD0, 0xD0, 0xDC))),
            ["menu-hover"] = Css(ResourceColor(at, "IconButtonHoverBackground", Color.FromRgb(0xD7, 0xDE, 0xF0))),
            ["find-match"] = Css(ResourceColor(at, "EditorFindMatchBackground", Color.FromRgb(0xFE, 0xF3, 0xC7))),
            ["place"] = Css(ResourceColor(at, "AccentPrimarySubtleHover", Color.FromRgb(0xDE, 0xE2, 0xFC))),
            ["find-active"] = Css(ResourceColor(at, "EditorFindActiveMatchBackground", Color.FromRgb(0xFB, 0xBF, 0x24))),
            // Where the RichTextBox put the first glyph (measured on screen at 100% zoom).
            ["padding-x"] = FormattableString.Invariant($"{TextInset}px"),
            ["padding-y"] = FormattableString.Invariant($"{8.2}px")
        };
    }

    internal static JsonObject MenuStrings() => new()
    {
        ["imageMissing"] = LocalizationService.GetString("PictureUnavailable"),
        ["pictureActions"] = LocalizationService.GetString("PictureActions"),
        ["LockAspectRatio"] = LocalizationService.GetString("LockAspectRatio"),
        ["DeleteImage"] = LocalizationService.GetString("DeleteImage"),
        ["text"] = LocalizationService.GetString("SlashText"),
        ["heading1"] = LocalizationService.GetString("BlockStyleHeading1"),
        ["heading2"] = LocalizationService.GetString("BlockStyleHeading2"),
        ["heading3"] = LocalizationService.GetString("BlockStyleHeading3"),
        ["heading4"] = LocalizationService.GetString("BlockStyleHeading4"),
        ["heading5"] = LocalizationService.GetString("BlockStyleHeading5"),
        ["heading6"] = LocalizationService.GetString("BlockStyleHeading6"),
        ["bullet"] = LocalizationService.GetString("SlashBulletedList"),
        ["number"] = LocalizationService.GetString("SlashNumberedList"),
        ["check"] = LocalizationService.GetString("Checklist"),
        ["quote"] = LocalizationService.GetString("BlockStyleQuote"),
        ["code"] = LocalizationService.GetString("BlockStyleCode"),
        ["callout"] = LocalizationService.GetString("SlashCallout"),
        ["formula"] = LocalizationService.GetString("SlashFormula"),
        ["inlineFormula"] = LocalizationService.GetString("SlashInlineFormula"),
        ["embed"] = LocalizationService.GetString("SlashNote"),
        ["embedUntitled"] = LocalizationService.GetString("Untitled"),
        ["embedOpen"] = LocalizationService.GetString("EmbedOpen"),
        ["embedWhole"] = LocalizationService.GetString("EmbedWhole"),
        ["embedRest"] = LocalizationService.GetString("EmbedRest"),
        ["embedMissing"] = LocalizationService.GetString("EmbedMissing"),
        ["embedPart"] = LocalizationService.GetString("EmbedPart"),
        ["embedSelf"] = LocalizationService.GetString("EmbedSelf"),
        ["embedUnreadable"] = LocalizationService.GetString("EmbedUnreadable"),
        ["embedEmpty"] = LocalizationService.GetString("FootnoteEmpty"),
        ["footnote"] = LocalizationService.GetString("SlashFootnote"),
        ["footnoteEmpty"] = LocalizationService.GetString("FootnoteEmpty"),
        ["footnoteEdit"] = LocalizationService.GetString("FootnoteEdit"),
        ["footnoteBack"] = LocalizationService.GetString("FootnoteBack"),
        ["calloutKind"] = LocalizationService.GetString("CalloutKindTip"),
        ["formulaEmpty"] = LocalizationService.GetString("FormulaEmpty"),
        ["formulaPlaceholder"] = LocalizationService.GetString("FormulaPlaceholder"),
        ["callout_note"] = LocalizationService.GetString("Callout_note"),
        ["callout_abstract"] = LocalizationService.GetString("Callout_abstract"),
        ["callout_info"] = LocalizationService.GetString("Callout_info"),
        ["callout_todo"] = LocalizationService.GetString("Callout_todo"),
        ["callout_tip"] = LocalizationService.GetString("Callout_tip"),
        ["callout_success"] = LocalizationService.GetString("Callout_success"),
        ["callout_question"] = LocalizationService.GetString("Callout_question"),
        ["callout_warning"] = LocalizationService.GetString("Callout_warning"),
        ["callout_failure"] = LocalizationService.GetString("Callout_failure"),
        ["callout_danger"] = LocalizationService.GetString("Callout_danger"),
        ["callout_bug"] = LocalizationService.GetString("Callout_bug"),
        ["callout_example"] = LocalizationService.GetString("Callout_example"),
        ["callout_quote"] = LocalizationService.GetString("Callout_quote"),
        ["divider"] = LocalizationService.GetString("SlashDivider"),
        ["link"] = LocalizationService.GetString("SlashLink"),
        ["toggle"] = LocalizationService.GetString("NoteToggleSection"),
        ["toggleHeading1"] = LocalizationService.GetString("NoteToggleHeading1"),
        ["toggleHeading2"] = LocalizationService.GetString("NoteToggleHeading2"),
        ["toggleHeading3"] = LocalizationService.GetString("NoteToggleHeading3"),
        ["columns"] = LocalizationService.GetString("NoteColumns"),
        ["blockOptions"] = LocalizationService.GetString("NoteBlockOptions"),
        ["attachment"] = LocalizationService.GetString("NoteAttachFile"),
        ["expandSection"] = LocalizationService.GetString("NoteExpandSection"),
        ["collapseSection"] = LocalizationService.GetString("NoteCollapseSection"),
        ["unwrapSection"] = LocalizationService.GetString("NoteRemoveSection"),
        ["deleteSection"] = LocalizationService.GetString("NoteDeleteSection"),
        ["sectionStyle"] = LocalizationService.GetString("NoteSectionStyle"),
        ["addColumn"] = LocalizationService.GetString("NoteAddColumn"),
        ["flattenColumns"] = LocalizationService.GetString("NoteStackColumns"),
        ["resizeColumns"] = LocalizationService.GetString("NoteResizeColumns"),
        ["resizeColumnLayout"] = LocalizationService.GetString("NoteResizeColumnLayout"),
        ["fitColumns"] = LocalizationService.GetString("NoteFitColumns"),
        ["equalizeColumns"] = LocalizationService.GetString("TableDistributeColumns"),
        ["deleteColumns"] = LocalizationService.GetString("NoteDeleteColumns"),
        ["moveColumnLeft"] = LocalizationService.GetString("NoteMoveColumnLeft"),
        ["moveColumnRight"] = LocalizationService.GetString("NoteMoveColumnRight"),
        ["removeColumn"] = LocalizationService.GetString("NoteRemoveColumn"),
        ["delete"] = LocalizationService.GetString("Delete"),
        ["preview"] = LocalizationService.GetString("NotePreview"),
        ["saveCopy"] = LocalizationService.GetString("NoteSaveCopy"),
        ["openExternal"] = LocalizationService.GetString("NoteOpenExternal"),
        ["play"] = LocalizationService.GetString("NotePlay"),
        ["pause"] = LocalizationService.GetString("NotePause"),
        ["restart"] = LocalizationService.GetString("NoteRestart"),
        ["volume"] = LocalizationService.GetString("NoteVolume"),
        ["emoji"] = LocalizationService.GetString("NoteEmoji"),
        ["calloutImage"] = LocalizationService.GetString("NoteCalloutImage"),
        ["calloutTint"] = LocalizationService.GetString("NoteCalloutTint"),
        ["calloutTitleColor"] = LocalizationService.GetString("NoteCalloutTitleColor"),
        ["resetStyle"] = LocalizationService.GetString("NoteResetStyle"),
        ["removeCallout"] = LocalizationService.GetString("NoteRemoveCallout"),
        ["deleteCallout"] = LocalizationService.GetString("NoteDeleteCallout"),
        ["previousPage"] = LocalizationService.GetString("NotePreviousPage"),
        ["nextPage"] = LocalizationService.GetString("NoteNextPage"),
        ["zoomOut"] = LocalizationService.GetString("NoteZoomOut"),
        ["zoomIn"] = LocalizationService.GetString("NoteZoomIn"),
        ["attachmentUnavailable"] = LocalizationService.GetString("NoteAttachmentUnavailable"),
        ["attachmentCannotPlay"] = LocalizationService.GetString("NoteAttachmentCannotPlay"),
    };
}
