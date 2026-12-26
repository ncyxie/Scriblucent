using SkiaSharp;
using Scriblucent.Controls;
using Scriblucent.Localization;
using Scriblucent.ViewModels;
using Scriblucent.Views;

namespace Scriblucent.Rendering;

/// <summary>
/// Rasterizes one dashboard card kind into an SKBitmap off the UI thread (see
/// SkiaCardTileCache). Every dashboard card kind has one renderer so the scroll-tile
/// architecture is uniform across dashboards.
/// </summary>
internal abstract class SkiaTileRenderer
{
    /// <param name="widthDip">Host width for fluid-width rows (window lists); fixed-size
    /// renderers ignore it and compute their own footprint.</param>
    public abstract SKBitmap Render(object viewModel, double dpiScale, float widthDip, out double heightDip);
    public abstract SKBitmap RenderPlaceholder(double dpiScale);
    public abstract string BuildSignature(object viewModel);
}

/// <summary>Registry of per-kind tile renderers, keyed by the DashboardTileHost.RendererKey.</summary>
internal static class SkiaTileRenderers
{
    public const string KeyFlashcardGridCard = "FlashcardGridCard";

    public static readonly SkiaTileRenderer FlashcardGridCard = new FlashcardGridCardRenderer();

    public static SkiaTileRenderer? ForKey(string key) => key == KeyFlashcardGridCard ? FlashcardGridCard : null;
}

/// <summary>Replays the browse-grid card's frozen native paint, including its buttons,
/// question/answer face, selection and current typography.</summary>
internal sealed class FlashcardGridCardRenderer : SkiaTileRenderer
{
    // The live card supplies its immutable paint instructions. Keeping a separate
    // hand-written skin here previously omitted buttons and diverged from typography.
    public override SKBitmap Render(object input, double dpiScale, float widthDip, out double heightDip)
        => ((FrozenCardDrawing)input).Render(dpiScale, out heightDip);

    public override SKBitmap RenderPlaceholder(double dpiScale)
    {
        var bitmap = new SKBitmap((int)Math.Ceiling(316 * dpiScale), (int)Math.Ceiling(176 * dpiScale), SKColorType.Bgra8888, SKAlphaType.Premul);
        bitmap.Erase(SKColors.Transparent); return bitmap;
    }

    public override string BuildSignature(object viewModel)
    {
        var item = (Views.FlashcardsPreviewWindow.FlashcardPreviewItem)viewModel;
        return $"{ThemeManager.CurrentTheme}|{System.Globalization.CultureInfo.CurrentUICulture.Name}|native-paint-v1|{item.IsFlipped}|{item.IsAnswerOpen}|{item.Question.Length}:{item.Question}|{item.Answer.Length}:{item.Answer}|{item.Category.Length}:{item.Category}|" +
               $"{item.IsStarred}|{item.IsSelected}|{item.IsMaturityNew}|{item.IsMaturityLearning}|{item.IsMaturityMature}|{item.IsDueToday}|" +
               $"{item.QuestionImageFileName}|{item.AnswerImageFileName}|{item.HasQuestionAudio}|{item.HasAnswerAudio}|{item.IsQuestionAudioPlaying}|{item.IsAnswerAudioPlaying}";
    }
}
