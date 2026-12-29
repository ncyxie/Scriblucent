using Scriblucent.Models;
using Scriblucent.Services;
using Scriblucent.Services.AI;
using Scriblucent.ViewModels;

namespace Scriblucent.Tests;

public sealed class AiFeatureGateTests
{
    [Fact]
    public void EnableAiFeatures_DefaultsOn()
    {
        Assert.True(new AppSettings().EnableAiFeatures);
    }

    [Fact]
    public void ShowAiGeneratedChrome_HidesWhenGateOff()
    {
        using (AiFeatureGate.PushEnabled(false))
        {
            var flashcards = new FlashcardSetViewModel(new FlashcardSetDocument { AiModelDisplayName = "Qwen3.5-2B" });
            var quiz = new QuizViewModel(new QuizDocument { AiModelDisplayName = "Qwen3.5-2B" });
            var mindMap = new MindMapViewModel(new MindMapDocument { AiModelDisplayName = "Qwen3.5-2B" });

            Assert.True(flashcards.IsAiGenerated);
            Assert.False(flashcards.ShowAiGeneratedChrome);
            Assert.True(quiz.IsAiGenerated);
            Assert.False(quiz.ShowAiGeneratedChrome);
            Assert.True(mindMap.IsAiGenerated);
            Assert.False(mindMap.ShowAiGeneratedChrome);
        }
    }

    [Fact]
    public void ShowAiGeneratedChrome_ShowsWhenGateOn()
    {
        using (AiFeatureGate.PushEnabled(true))
        {
            var flashcards = new FlashcardSetViewModel(new FlashcardSetDocument { AiModelDisplayName = "Qwen3.5-2B" });
            Assert.True(flashcards.ShowAiGeneratedChrome);
        }
    }

    [Fact]
    public void ShowAiGeneratedChrome_StaysOffWhenNotGenerated()
    {
        using (AiFeatureGate.PushEnabled(true))
        {
            var flashcards = new FlashcardSetViewModel(new FlashcardSetDocument());
            Assert.False(flashcards.IsAiGenerated);
            Assert.False(flashcards.ShowAiGeneratedChrome);
        }
    }

    [Fact]
    public void What_a_model_made_says_so_in_one_way_whichever_version_made_it()
    {
        // Earlier versions kept the model's key, "Qwen3.5-9B".
        string[] told = [.. new[] { AiModel.Best.Key, AiModel.Best.FullName }.SelectMany(kept => new[]
        {
            new FlashcardSetViewModel(new FlashcardSetDocument { AiModelDisplayName = kept }).AiGeneratedTooltip,
            new QuizViewModel(new QuizDocument { AiModelDisplayName = kept }).AiGeneratedTooltip,
            new MindMapViewModel(new MindMapDocument { AiModelDisplayName = kept }).AiGeneratedTooltip,
            AiModel.MadeWith(kept)
        })];
        Assert.EndsWith("Qwen3.5 9B", Assert.Single(told.Distinct()));
    }

    [Fact]
    public async Task No_model_is_fetched_while_AI_is_off()
    {
        using (AiFeatureGate.PushEnabled(false))
            await Assert.ThrowsAsync<InvalidOperationException>(() => AiModelFiles.EnsureAsync(AiModel.Faster, null, CancellationToken.None));
    }
}
