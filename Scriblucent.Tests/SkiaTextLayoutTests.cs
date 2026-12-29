using Scriblucent.Rendering;
using SkiaSharp;
using Xunit;

namespace Scriblucent.Tests;

public sealed class SkiaTextLayoutTests
{
    /// <summary>An emoji is two chars or more: looked up char by char, it broke the whole preview it stood in.</summary>
    [Theory]
    [InlineData("plain")]
    [InlineData("🧪")]
    [InlineData("Lab 🧪 notes")]
    [InlineData("Lab🧪notes")]
    [InlineData("❤️ ok")]
    [InlineData("1️⃣ first")]
    [InlineData("👩‍🔬 science")]
    [InlineData("🇱🇹 Lietuva")]
    [InlineData("𝑥² + 𝑦²")]
    [InlineData("a\u0328\u0301 ą́")]
    [InlineData("日本語 عربى")]
    [InlineData("half \uD83E pair")]
    public void Every_word_is_drawn_in_fonts_that_have_its_characters(string text)
    {
        var layout = SkiaTextLayout.Layout(text, 400, SkiaText.GetTypeface("Segoe UI"), 14, 3, SKFontManager.Default, SkiaText.GetShaper);
        var runs = Assert.Single(layout.Lines).Runs;
        Assert.NotEmpty(runs);
        Assert.DoesNotContain(runs, run => run.Glyphs.Contains((ushort)0));
        var x = 0f;
        foreach (var run in runs) { Assert.Equal(x, run.Positions[0].X, 1.5f); x += run.Width; }
        if (Environment.GetEnvironmentVariable("SCRIB_LAYOUT_PICTURE") is { } folder)
        {
            using var picture = new SKBitmap(200, 30); using var canvas = new SKCanvas(picture); canvas.Clear(SKColors.White);
            SkiaText.PaintLayout(canvas, layout, 4, 4, SKColors.Black, 1);
            using var file = File.Create(Path.Combine(folder, $"{(uint)string.GetHashCode(text, StringComparison.Ordinal)}.png")); picture.Encode(file, SKEncodedImageFormat.Png, 100);
        }
    }

    [Fact]
    public void A_word_with_an_emoji_inside_keeps_its_letters_in_their_own_font()
    {
        var layout = SkiaTextLayout.Layout("Lab🧪notes", 400, SkiaText.GetTypeface("Segoe UI"), 14, 3, SKFontManager.Default, SkiaText.GetShaper);
        Assert.Equal(["Segoe UI", "Segoe UI Emoji", "Segoe UI"], Assert.Single(layout.Lines).Runs.Select(run => run.Typeface.FamilyName));
    }
}
