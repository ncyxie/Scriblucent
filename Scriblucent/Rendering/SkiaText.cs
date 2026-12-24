using SkiaSharp;
using SkiaSharp.HarfBuzz;
using Scriblucent.ViewModels;

namespace Scriblucent.Rendering;

/// <summary>Text drawn by Skia: its typefaces, its shaping, and a laid-out text painted as WPF paints it.</summary>
internal static class SkiaText
{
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

    internal static void PaintLayout(SKCanvas canvas, SkiaTextLayout layout, float x, float y, SKColor color, float scale,
        SKColor? chipBackground = null, SKColor? chipForeground = null, bool dark = false, bool moves = false)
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
                    Hinting = moves ? SKFontHinting.None : SKFontHinting.Full,
                    // Text in a picture that moves or grows stands where it belongs, not on whole pixels:
                    // rounded, it would hop whenever a picture of another size takes over.
                    Subpixel = moves, LinearMetrics = moves, BaselineSnap = !moves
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
