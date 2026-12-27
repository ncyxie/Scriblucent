using System.Security.Cryptography;
using Scriblucent.Services.AI;

namespace Scriblucent.Tests;

public sealed class AiModelFilesTests
{
    [Fact]
    public async Task A_whole_model_is_used_and_a_changed_one_is_not()
    {
        var folder = Directory.CreateTempSubdirectory("scriblucent-model-");
        try
        {
            var path = Path.Combine(folder.FullName, "model.gguf");
            var bytes = RandomNumberGenerator.GetBytes(4096);
            var model = AiModel.Faster with { Size = bytes.Length, Sha256 = Convert.ToHexString(SHA256.HashData(bytes)) };
            await File.WriteAllBytesAsync(path, bytes);

            await AiModelFiles.EnsureAsync(model, path, null, CancellationToken.None);
            Assert.Equal([path], Directory.GetFiles(folder.FullName));

            bytes[^1]++;
            await File.WriteAllBytesAsync(path, bytes);
            Assert.False(await AiModelFiles.IsWholeAsync(path, model, CancellationToken.None));
            await File.WriteAllBytesAsync(path, bytes[..100]);
            Assert.False(await AiModelFiles.IsWholeAsync(path, model, CancellationToken.None));
        }
        finally { folder.Delete(recursive: true); }
    }

    [Fact]
    public async Task What_there_is_no_room_for_is_said_before_the_download()
    {
        var folder = Directory.CreateTempSubdirectory("scriblucent-model-");
        try
        {
            var full = await Assert.ThrowsAsync<AiNoSpaceException>(() => AiModelFiles.EnsureAsync(
                AiModel.Best with { Size = 1L << 60 }, Path.Combine(folder.FullName, "model.gguf"), null, CancellationToken.None));
            Assert.True(full.Missing > 0);
        }
        finally { folder.Delete(recursive: true); }
    }

    [Theory]
    [InlineData("https://huggingface.co/a/b.gguf", false, true)]
    [InlineData("https://hf-mirror.com/a/b.gguf", false, true)]
    [InlineData("https://us.aws.cdn.hf.co/a/b.gguf", false, false)]
    [InlineData("https://us.aws.cdn.hf.co/a/b.gguf", true, true)]
    [InlineData("https://evil-huggingface.co/a/b.gguf", true, false)]
    [InlineData("https://hf.co.attacker.example/a/b.gguf", true, false)]
    [InlineData("http://us.aws.cdn.hf.co/a/b.gguf", true, false)]
    public void Models_come_only_from_where_they_should(string url, bool redirected, bool allowed)
        => Assert.Equal(allowed, AiModelFiles.IsAllowed(url, redirected));

    [Fact]
    public void Every_model_is_complete_and_comes_from_an_allowed_place()
    {
        foreach (var model in AiModel.All)
        {
            Assert.Same(model, AiModel.Find(model.Key));
            Assert.Equal(64, model.Sha256.Length);
            Assert.All(model.Urls, url => Assert.True(AiModelFiles.IsAllowed(url, redirected: false)));
            Assert.DoesNotContain(model.FileName, AiModel.OldFiles);
        }
    }

    [Theory]
    // Grades: 2 runs well, 1 slowly, 0 too weak.
    [InlineData(32, 7.98, 2, 2)]
    [InlineData(16, 6, 1, 2)]
    [InlineData(16, 0, 1, 1)]
    [InlineData(8, 0.5, 0, 1)]
    [InlineData(8, 0, 0, 1)]
    [InlineData(6, 1, 0, 0)]
    [InlineData(4, 0, 0, 0)]
    public void A_model_is_offered_by_the_memory_of_the_computer(double memory, double graphics, int best, int faster)
    {
        var computer = new AiModel.Computer((long)(memory * (1L << 30)), (long)(graphics * (1L << 30)));
        int Grade(AiModel model) => model.RunsWell(computer) ? 2 : model.Runs(computer) ? 1 : 0;
        Assert.Equal((best, faster), (Grade(AiModel.Best), Grade(AiModel.Faster)));
        Assert.Same(best == 2 ? AiModel.Best : AiModel.Faster, AiModel.Suggested(computer));
    }

    [Fact]
    public void AI_runs_where_it_was_told_or_on_the_best_card()
    {
        var (cards, memory) = (AiComputer.Cards, AiComputer.Memory);
        try
        {
            (AiComputer.Cards, AiComputer.Memory) = ([new("Large", 8), new("Small", 1)], 32);
            foreach (var (choice, card, graphics) in new[] { ("", "Large", 8), ("Small", "Small", 1), (AiComputer.Processor, null, 0), ("Taken out", "Large", 8) })
                Assert.Equal((card, new AiModel.Computer(32, graphics)), (AiComputer.CardFor(choice)?.Name, AiComputer.With(choice)));
            AiComputer.Cards = [];
            Assert.Equal(0, AiComputer.With("").Graphics);
        }
        finally { (AiComputer.Cards, AiComputer.Memory) = (cards, memory); }
    }
}
