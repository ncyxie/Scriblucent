using SkiaSharp;
using SkiaSharp.HarfBuzz;
using Scriblucent.ViewModels;

namespace Scriblucent.Rendering;

/// <summary>
/// Renders a dashboard card into an SKBitmap off the UI thread. Matches the
/// minimal NoteCardControl look: rounded card, title (1 line + ellipsis), wrapped preview
/// (3 lines, or 2 with tags), and tags. Image chips share their layout with the live preview.
/// </summary>
internal static class SkiaCardRenderer
{
    public const float CardWidthDip = 220f;
    public const float CardMarginDip = 12f;
    public const float CardPaddingDip = 14f;
    public const float MinCardHeightDip = 140f;
    public const float CellHeightDip = 164f;
    public const float CardCornerRadiusDip = 14f;

    private static readonly ThreadLocal<Dictionary<SKTypeface, SKShaper>> Shapers = new(() => new());
    private static readonly object TypefaceGate = new();
    private static readonly Dictionary<string, SKTypeface> Typefaces = new();

    public static SKTypeface GetTypeface(string familyName, int weight = 400, bool italic = false)
    {
        var key = $"{familyName}|{weight}|{italic}";
        lock (TypefaceGate)
        {
            if (Typefaces.TryGetValue(key, out var cached))
                return cached;

            // MatchFamily instantiates the variable font at the requested weight (the WPF side
            // renders "Segoe UI Variable Text" SemiBold); FromFamilyName(name, style) silently
            // returns the default (Regular) instance, which made the tile titles thinner than
            // the live text they mirror.
            var style = new SKFontStyle((SKFontStyleWeight)weight, SKFontStyleWidth.Normal,
                italic ? SKFontStyleSlant.Italic : SKFontStyleSlant.Upright);
            var typeface =
                SKFontManager.Default.MatchFamily(familyName, style)
                ?? SKFontManager.Default.MatchFamily("Segoe UI", style)
                ?? SKTypeface.FromFamilyName(familyName)
                ?? SKTypeface.FromFamilyName("Segoe UI")
                ?? SKTypeface.Default;
            Typefaces[key] = typeface;
            return typeface;
        }
    }

    internal static SKShaper GetShaper(SKTypeface typeface)
    {
        var shapers = Shapers.Value!;
        if (!shapers.TryGetValue(typeface, out var shaper))
        {
            shaper = new SKShaper(typeface);
            shapers[typeface] = shaper;
        }

        return shaper;
    }

    /// <summary>
    /// Renders the card at the given device-pixel scale factor (WPF's PixelsPerDip - 1.0 at
    /// 96 DPI, 1.5 at 144 DPI, etc. - NOT a raw DPI value). Thread-safe; every render uses its
    /// own bitmap/canvas and the shared typefaces/shaper are only read (the shaper is
    /// thread-local).
    /// </summary>
    public static SKBitmap Render(NoteCardViewModel vm, double dpiScale, CardRenderColors colors, out double heightDip)
    {
        var scale = (float)dpiScale;
        var textWidth = (CardWidthDip - CardPaddingDip * 2 - 2) * scale;
        // Titles are SemiBold in the live UI (NoteCardControl / recent strip); the tile text
        // must match or the cards read thinner than the strip.
        var titleTypeface = GetTypeface(ResolveFontFamily(), 600);
        var bodyTypeface = GetTypeface(ResolveFontFamily());
        var fontManager = SKFontManager.Default;

        var title = vm.Title ?? string.Empty;
        // The caller only enqueues a render after the preview is cached. Reading Content here
        // would build a FlowDocument on this background thread.
        var preview = vm.TryGetCachedContentPreview(out var cachedPreview) ? cachedPreview : string.Empty;
        var tags = vm.TagsDisplay;

        Func<SKTypeface, SKShaper> shaperFactory = GetShaper;

        // The menu slot becomes the selection slot while picking, matching the live header.
        var favorite = vm.Document.IsPinned;
        var scheduled = vm.HasSchedule;
        var icon = PageIconData(vm.Document.Icon);
        var markersWidth = (TitleMarkersWidth(favorite, scheduled, false) + (icon is null ? 0 : 20.8f)) * scale;
        var titleLayout = SkiaTextLayout.Layout(title, textWidth - 36 * scale - markersWidth, titleTypeface, 14.5f * scale, 1, fontManager, shaperFactory);

        var tagsLayout = tags.Length > 0
            ? SkiaTextLayout.Layout(tags, textWidth, bodyTypeface, 12f * scale, 1, fontManager, shaperFactory)
            : null;
        var subpages = vm.SubpageCount;
        var previewMaxLines = Math.Max(1,(tags.Length > 0 || subpages > 0 ? 2 : 3) - (vm.ParentPath.Length > 0 ? 1 : 0));

        var previewLayout = NotePreviewRaster.Layout(vm.Document.CardPreview ?? new Models.NotePreviewSnapshot { Text = preview }, textWidth, previewMaxLines, scale);

        var innerHeight = MinCardHeightDip * scale;
        heightDip = innerHeight / scale + CardMarginDip * 2;

        var bitmap = new SKBitmap(
            (int)Math.Ceiling((CardWidthDip + CardMarginDip * 2) * scale),
            (int)Math.Ceiling(heightDip * scale),
            SKColorType.Bgra8888,
            SKAlphaType.Premul);

        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.Transparent);

        var cardRect = SKRect.Create(
            CardMarginDip * scale,
            CardMarginDip * scale,
            CardWidthDip * scale,
            innerHeight);

        using (var background = new SKPaint { Color = colors.Background, IsAntialias = true })
        {
            var radius = CardCornerRadiusDip * scale;
            SurfaceMaterialRaster.Draw(canvas, cardRect, radius, radius, background, colors.Dark, scale,
                Scriblucent.Controls.SurfaceMaterialKind.Raised, frameInset: scale);
        }

        if (colors.Border.Alpha > 0)
        {
            using var borderPaint = new SKPaint
            {
                Color = colors.Border,
                IsAntialias = true,
                Style = SKPaintStyle.Stroke,
                StrokeWidth = scale
            };
            var radius = (CardCornerRadiusDip + .5f) * scale;
            var rim = cardRect;
            rim.Inflate(-borderPaint.StrokeWidth / 2, -borderPaint.StrokeWidth / 2);
            canvas.DrawRoundRect(rim, Math.Max(0, radius - borderPaint.StrokeWidth / 2), Math.Max(0, radius - borderPaint.StrokeWidth / 2), borderPaint);
        }
        SurfaceMaterialRaster.LightRaisedFrame(canvas, cardRect, CardCornerRadiusDip, colors.Border, colors.Dark, scale);


        var contentX = (CardMarginDip + CardPaddingDip + 1) * scale;
        var contentY = (CardMarginDip + CardPaddingDip + 1) * scale;

        var titleX = PaintTitleMarkers(canvas, contentX, contentY + titleLayout.Height / 2, favorite, scheduled, false, colors.Title, scale, icon);
        PaintLayout(canvas, titleLayout, titleX, contentY, colors.Title, scale);
        contentY += 32 * scale;
        if (vm.ParentPath.Length > 0)
        {
            var pathLayout = SkiaTextLayout.Layout(vm.ParentPath,textWidth,bodyTypeface,11f*scale,1,fontManager,shaperFactory);
            PaintLayout(canvas,pathLayout,contentX,contentY,colors.Text.WithAlpha(155),scale); contentY += 18*scale;
        }

        PaintLayout(canvas, previewLayout, contentX, contentY, colors.Text, scale, colors.TagBackground, colors.TagText, colors.Dark);
        contentY += previewLayout.Height;

        // The footer, as the live card lays it out (NoteCardControl): the tags chip, and on the
        // right the count of subpages, a 24-high chip of the Files glyph and the number, inset 7
        // with its padding hanging past the content edge so its glyphs end on that edge.
        var footerBottom = cardRect.Bottom - (CardPaddingDip + 1) * scale;
        var tagsWidth = textWidth;
        if (subpages > 0)
        {
            var countLayout = SkiaTextLayout.Layout(subpages.ToString(System.Globalization.CultureInfo.CurrentCulture), textWidth, bodyTypeface, 12f * scale, 1, fontManager, shaperFactory);
            var countWidth = countLayout.Lines.Count > 0 ? countLayout.Lines[0].Width : 0;
            var chipWidth = (7 + 13 + 5 + 7) * scale + countWidth;
            var chipRight = contentX + textWidth + 7 * scale;
            var chipTop = footerBottom - 24 * scale;
            var glyphX = chipRight - chipWidth + 7 * scale;
            PaintGlyph(canvas, SubpageGlyphData, SKRect.Create(glyphX, chipTop + 5.5f * scale, 13 * scale, 13 * scale), colors.Secondary);
            PaintLayout(canvas, countLayout, glyphX + 18 * scale, chipTop + (24 * scale - countLayout.Height) / 2, colors.Secondary, scale);
            tagsWidth = textWidth - chipWidth - scale;
        }

        if (tagsLayout is not null)
        {
            contentY = footerBottom - tagsLayout.Height - 8 * scale;
            var chipRect = SKRect.Create(contentX, contentY, tagsWidth, tagsLayout.Height + 8 * scale);
            using var chip = new SKPaint { Color = colors.TagBackground, IsAntialias = true };
            SurfaceMaterialRaster.Draw(canvas, chipRect, 7 * scale, 7 * scale, chip, colors.Dark, scale);
            PaintLayout(canvas, tagsLayout, contentX + 8 * scale, contentY + 4 * scale, colors.TagText, scale);
        }

        return bitmap;
    }

    /// <summary>The Files glyph's path data, read on the UI thread with the card's colours.</summary>
    internal static string? SubpageGlyphData;
    /// <summary>A favourite's star, the tree's own (read on the UI thread, where the theme is).</summary>
    internal static string? StarGlyphData;
    /// <summary>A scheduled item's calendar, the live card's own.</summary>
    internal static string? CalendarGlyphData;

    /// <summary>
    /// The favourite star and schedule calendar that lead a card's title, placed as the live
    /// card's AppIcons render them, measured: a 14 icon lays out 14.4 wide and its outline's ink
    /// reaches 16.56; a 13 one 12.8 and 14.72. Each sits 6.4 before the next, its ink centred
    /// on its box and on the title's line, so swapping the card for its tile doesn't move them.
    /// Returns where the title starts.
    /// </summary>
    internal static float PaintTitleMarkers(SKCanvas canvas, float x, float lineMiddle, bool favorite, bool scheduled, bool smallCalendar, SKColor color, float scale, string? pageIcon = null)
    {
        void Mark(string? data, float box, float ink)
        {
            var middle = x + box / 2 * scale;
            PaintGlyph(canvas, data, SKRect.Create(middle - ink / 2 * scale, lineMiddle - ink / 2 * scale, ink * scale, ink * scale), color, growSmall: false);
            x += (box + 6.4f) * scale;
        }
        if (favorite) Mark(StarGlyphData, 14.4f, 16.56f);
        if (scheduled) Mark(CalendarGlyphData, smallCalendar ? 12.8f : 14.4f, smallCalendar ? 14.72f : 16.56f);
        if (pageIcon is not null) Mark(pageIcon, 14.4f, 16.56f);
        return x;
    }

    /// <summary>A page's own icon's glyph (an <see cref="Icons.AppIconKind"/> name), from the icon
    /// pack's data, readable from the render threads; null for none.</summary>
    internal static string? PageIconData(string? name)
        => Enum.TryParse<Icons.AppIconKind>(name, out var kind) && kind != Icons.AppIconKind.None
           && MahApps.Metro.IconPacks.PackIconDataFactory<MahApps.Metro.IconPacks.PackIconLucideKind>.DataIndex.Value.TryGetValue(Icons.AppIconKindMap.ToLucide(kind), out var data)
            ? data : null;

    internal static float TitleMarkersWidth(bool favorite, bool scheduled, bool smallCalendar)
        => (favorite ? 20.8f : 0) + (scheduled ? (smallCalendar ? 19.2f : 20.8f) : 0);

    /// <summary>A Lucide glyph in a frame, drawn as AppIcon draws it (optical growth below 18,
    /// centred, the Y-up data mirrored).</summary>
    internal static void PaintGlyph(SKCanvas canvas, string? data, SKRect frame, SKColor color, bool growSmall = true)
    {
        if (SkiaMindMapRenderer.GetIconPath(data ?? string.Empty) is not { } path) return;
        var bounds = path.Bounds;
        if (bounds.Width <= 0 || bounds.Height <= 0) return;
        var minSize = Math.Min(frame.Width, frame.Height);
        var growth = growSmall && minSize < 18 ? Math.Min(1.15f, 18 / minSize) : 1;
        var glyphScale = minSize / Math.Max(bounds.Width, bounds.Height) * growth;
        canvas.Save();
        canvas.Translate(frame.MidX - bounds.MidX * glyphScale, frame.MidY + bounds.MidY * glyphScale);
        canvas.Scale(glyphScale, -glyphScale);
        using var paint = new SKPaint { Color = color, IsAntialias = true };
        canvas.DrawPath(path, paint);
        canvas.Restore();
    }

    internal static void PaintLayout(SKCanvas canvas, SkiaTextLayout layout, float x, float y, SKColor color, float scale,
        SKColor? chipBackground = null, SKColor? chipForeground = null, bool dark = false)
    {
        var lineY = y;
        foreach (var line in layout.Lines)
        {
            foreach (var run in line.Runs)
            {
                if (run.Glyphs.Length == 0)
                {
                    if (run.ImageLabel is not null)
                    {
                        NotePreviewRaster.PaintChip(canvas, run, run.Positions[0].X + x, lineY, line.Height,
                            chipBackground ?? color.WithAlpha(20), chipForeground ?? color, dark);
                        continue;
                    }
                    PaintImageToken(canvas, run.Positions[0].X + x, lineY, run.FontSize, color);
                    continue;
                }

                using var font = new SKFont(run.Typeface, run.FontSize)
                {
                    // LCD subpixel antialiasing + full hinting - the ClearType analog the cards'
                    // live text uses. Without it the tile text renders aliased/rough.
                    Edging = SKFontEdging.SubpixelAntialias,
                    Hinting = SKFontHinting.Full
                };
                using var builder = new SKTextBlobBuilder();
                builder.AddPositionedRun(run.Glyphs, font, run.Positions);
                using var blob = builder.Build();
                using var paint = new SKPaint { Color = color };
                canvas.DrawText(blob, x, lineY + run.Baseline, paint);
            }

            lineY += line.Height;
        }
    }

    private static void PaintImageToken(SKCanvas canvas, float x, float lineY, float fontSize, SKColor color)
    {
        var size = fontSize * 1.4f;
        var top = lineY + (fontSize - size) / 2;
        var rect = SKRect.Create(x, top, size, size);
        using var paint = new SKPaint { Color = color.WithAlpha((byte)(color.Alpha * 0.65f)), IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = Math.Max(1, fontSize * 0.08f) };
        canvas.DrawRoundRect(rect, size * 0.2f, size * 0.2f, paint);

        // A tiny "mountain + sun" glyph inside the frame.
        using var inner = new SKPaint { Color = paint.Color, IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = paint.StrokeWidth };
        using var mountain = new SKPathBuilder();
        mountain.MoveTo(rect.Left + size * 0.2f, rect.Bottom - size * 0.25f);
        mountain.LineTo(rect.Left + size * 0.45f, rect.Top + size * 0.45f);
        mountain.LineTo(rect.Left + size * 0.68f, rect.Bottom - size * 0.25f);
        canvas.DrawPath(mountain.Detach(), inner);

        using var sun = new SKPaint { Color = paint.Color, IsAntialias = true, Style = SKPaintStyle.Stroke, StrokeWidth = paint.StrokeWidth };
        canvas.DrawCircle(rect.Right - size * 0.28f, rect.Top + size * 0.3f, size * 0.09f, sun);
    }

    internal static string ResolveFontFamily()
    {
        try
        {
            var app = System.Windows.Application.Current;
            var family = app?.Resources["FontFamily.UI"] as System.Windows.Media.FontFamily;
            var source = family?.Source ?? "Segoe UI Variable Text";
            return source.Split(',')[0].Trim();
        }
        catch
        {
            return "Segoe UI";
        }
    }
}

/// <summary>Theme-resolved card colors, resolved once per theme change and shared by all renders.</summary>
internal readonly record struct CardRenderColors(
    SKColor Background,
    SKColor Border,
    SKColor Title,
    SKColor Text,
    SKColor TagBackground,
    SKColor TagText,
    bool Dark = false,
    SKColor Secondary = default);

