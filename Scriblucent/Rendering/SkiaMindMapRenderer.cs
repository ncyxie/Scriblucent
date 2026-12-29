using SkiaSharp;
using SkiaSharp.HarfBuzz;

namespace Scriblucent.Rendering;

/// <summary>
/// Rasters a mind map (see <see cref="MindMapTileSnapshot"/>) off the UI thread: the whole canvas,
/// coarser when it is large, or one part of it at full detail.
/// </summary>
internal static class SkiaMindMapRenderer
{
    /// <summary>Long-side cap keeps the transient snapshot bitmap bounded on big maps.</summary>
    public const float MaxSnapshotDimensionPx = 3072f;

    private static readonly Dictionary<string, SKPath> IconPathCache = new();
    private static readonly object IconPathGate = new();

    public static SKBitmap RenderFull(MindMapTileSnapshot snapshot, float zoom, float dpi, out float renderScale)
    {
        var scale = zoom * dpi;
        var widthDip = (float)snapshot.CanvasWidthDip;
        var heightDip = (float)snapshot.CanvasHeightDip;
        var longSidePx = Math.Max(widthDip, heightDip) * scale;
        renderScale = longSidePx > MaxSnapshotDimensionPx ? scale * MaxSnapshotDimensionPx / longSidePx : scale;

        var pixelWidth = Math.Max(1, (int)Math.Ceiling(widthDip * renderScale));
        var pixelHeight = Math.Max(1, (int)Math.Ceiling(heightDip * renderScale));
        var bitmap = new SKBitmap(pixelWidth, pixelHeight, SKColorType.Bgra8888, SKAlphaType.Premul);

        using var canvas = new SKCanvas(bitmap);
        canvas.Clear(SKColors.Transparent);
        Draw(canvas, snapshot, renderScale);
        return bitmap;
    }

    public static SKBitmap RenderPart(MindMapTileSnapshot snapshot, MindMapPart part)
    {
        var bitmap = new SKBitmap(Math.Max(1, part.PixelWidth), Math.Max(1, part.PixelHeight), SKColorType.Bgra8888, SKAlphaType.Premul);
        // Text smoothed as the live map's (ClearType); it stands on filled cards.
        using var smoothing = new SKSurfaceProperties(SKPixelGeometry.RgbHorizontal);
        using var surface = SKSurface.Create(bitmap.Info, bitmap.GetPixels(), bitmap.RowBytes, smoothing);
        var canvas = surface.Canvas;
        canvas.Clear(SKColors.Transparent);
        canvas.Translate((float)(-part.X * part.Scale), (float)(-part.Y * part.Scale));
        Draw(canvas, snapshot, (float)part.Scale);
        return bitmap;
    }

    private static void Draw(SKCanvas canvas, MindMapTileSnapshot snapshot, float renderScale)
    {
        foreach (var edge in snapshot.Edges)
        {
            using var path = new SKPathBuilder();
            path.MoveTo((float)edge.SX * renderScale, (float)edge.SY * renderScale);
            path.CubicTo(
                (float)edge.C1X * renderScale, (float)edge.C1Y * renderScale,
                (float)edge.C2X * renderScale, (float)edge.C2Y * renderScale,
                (float)edge.EX * renderScale, (float)edge.EY * renderScale);
            using var paint = new SKPaint
            {
                Color = FromArgb(edge.Color).WithAlpha((byte)(0.78 * 255)),
                IsAntialias = true,
                Style = SKPaintStyle.Stroke,
                StrokeWidth = 2f * renderScale,
                StrokeCap = SKStrokeCap.Round,
            };
            using var edgePath = path.Detach();
            canvas.DrawPath(edgePath, paint);
        }

        foreach (var node in snapshot.Nodes)
        {
            var bounds = SKRect.Create((float)node.X, (float)node.Y, (float)node.Width, (float)node.Height);
            bounds.Inflate((float)Animations.SelectionLight.Reach, (float)Animations.SelectionLight.Reach);
            if (!canvas.QuickReject(new SKRect(bounds.Left * renderScale, bounds.Top * renderScale,
                    bounds.Right * renderScale, bounds.Bottom * renderScale)))
                DrawNode(canvas, node, renderScale, snapshot.Dark);
        }
    }

    private static void DrawNode(SKCanvas canvas, MindMapTileNode node, float scale, bool dark)
    {
        canvas.Save();
        canvas.Translate((float)node.X * scale, (float)node.Y * scale);
        canvas.Scale(scale);
        using var outer = ParsePath(node.OuterContour);
        using var border = ParsePath(node.BorderContour);
        if (outer is not null)
        {
            using var fill = new SKPaint { Color = FromArgb(node.Background), IsAntialias = true };
            canvas.DrawPath(outer, fill);
        }
        var bounds = new SKRect(0, 0, (float)node.Width, (float)node.Height);
        DrawRim(canvas, border, bounds, node.BorderTop, node.Border, node.BorderBottom);
        if (node.Title is { } title) DrawText(canvas, title, scale);
        foreach (var text in node.Metadata) DrawText(canvas, text, scale);
        foreach (var glyph in node.Glyphs)
        {
            var path = GetIconPath(glyph.Path);
            if (path is null) continue;
            var b = path.Bounds;
            if (b.Width <= 0 || b.Height <= 0) continue;
            var minSize = (float)Math.Min(glyph.Width, glyph.Height);
            var growth = minSize < 18 ? Math.Min(1.15f, 18 / minSize) : 1;
            var iconScale = minSize / Math.Max(b.Width, b.Height) * growth;
            canvas.Save();
            canvas.Translate((float)(glyph.X + glyph.Width / 2) - b.MidX * iconScale,
                (float)(glyph.Y + glyph.Height / 2) + b.MidY * iconScale);
            canvas.Scale(iconScale, -iconScale);
            using var paint = new SKPaint { Color = FromArgb(glyph.Color), IsAntialias = true };
            canvas.DrawPath(path, paint); canvas.Restore();
        }
        using var rim = ParsePath(node.RimContour);
        if (outer is not null && rim is not null) DrawLight(canvas, outer, rim, FromArgb(node.RimBody), dark);
        canvas.Restore();
    }
    /// <summary>The live map's mark (SelectionLight), so that a chosen topic looks the same while it is zoomed.</summary>
    private static void DrawLight(SKCanvas canvas, SKPath outer, SKPath rim, SKColor colour, bool dark)
    {
        const double reach = Animations.SelectionLight.Reach, step = .8;
        canvas.Save();
        canvas.ClipPath(outer, SKClipOperation.Difference, antialias: true);
        // Strokes of growing width around the contour: what each adds is chosen so that all of them
        // together are as strong at every distance as the light is there.
        for (var at = Math.Floor(reach / step) * step; at >= 0; at -= step)
        {
            var (farther, here) = (Animations.SelectionLight.StrengthAt(at + step, reach, dark), Animations.SelectionLight.StrengthAt(at, reach, dark));
            using var stroke = new SKPaint { Color = colour.WithAlpha((byte)Math.Round((1 - (1 - here) / (1 - farther)) * 255)), IsAntialias = true,
                Style = SKPaintStyle.Stroke, StrokeWidth = (float)(2 * (at + step)), StrokeJoin = SKStrokeJoin.Round };
            canvas.DrawPath(outer, stroke);
        }
        canvas.Restore();
        using var edge = new SKPaint { Color = colour.WithAlpha((byte)(Animations.SelectionLight.EdgeStrength * 255)), IsAntialias = true };
        canvas.DrawPath(rim, edge);
    }
    private static void DrawRim(SKCanvas canvas, SKPath? path, SKRect bounds, uint top, uint body, uint bottom)
    {
        if (path is null || (body >> 24) == 0) return;
        using var shader = DashboardSelectionPaint.Shader(bounds, FromArgb(top), FromArgb(body), FromArgb(bottom));
        using var paint = new SKPaint { Shader = shader, IsAntialias = true };
        canvas.DrawPath(path, paint);
    }
    private static void DrawText(SKCanvas canvas, MindMapTileText text, float scale)
    {
        var typeface = SkiaText.GetTypeface(text.FontFamily, text.FontWeight, text.Italic);
        // Shape at the raster scale for the same crispness as other tiles; the canvas is in DIPs.
        var layout = SkiaTextLayout.Layout(text.Text, (float)text.Width * scale, typeface,
            text.FontSizeDip * scale, text.MaxLines, SKFontManager.Default, SkiaText.GetShaper);
        canvas.Save();
        canvas.ClipRect(new SKRect((float)text.X, (float)text.Y,
            (float)(text.X + text.Width), (float)(text.Y + text.Height)));
        canvas.Scale(1 / scale);
        SkiaText.PaintLayout(canvas, layout, (float)text.X * scale, (float)text.Y * scale,
            FromArgb(text.Color), scale, moves: true);
        canvas.Restore();
    }
    internal static SKPath? GetIconPath(string data)
    {
        lock (IconPathGate)
        {
            if (IconPathCache.TryGetValue(data, out var cached)) return cached;
            var parsed = ParsePath(data);
            if (parsed is not null) IconPathCache[data] = parsed;
            return parsed;
        }
    }
    private static SKPath? ParsePath(string? data)
    {
        if (string.IsNullOrWhiteSpace(data)) return null;
        var rule = SKPathFillType.EvenOdd;
        data = data.Trim();
        if (data.StartsWith("F1")) { rule = SKPathFillType.Winding; data = data[2..]; }
        else if (data.StartsWith("F0")) data = data[2..];
        var path = SKPath.ParseSvgPathData(data);
        if (path is not null) path.FillType = rule;
        return path;
    }
    private static SKColor FromArgb(uint argb)
        => new((byte)(argb >> 16), (byte)(argb >> 8), (byte)argb, (byte)(argb >> 24));
}
