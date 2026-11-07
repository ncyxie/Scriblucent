using Scriblucent.Models;
using Scriblucent.Services.Import;
using Scriblucent.Views;

namespace Scriblucent.Tests;

public class NoteImportAndTableSizeTests
{
    [Theory]
    [InlineData("12", "9", true)]
    [InlineData("100", "20", true)]
    [InlineData(" 1 ", "1", true)]
    [InlineData("0", "2", false)]
    [InlineData("101", "2", false)]
    [InlineData("1", "21", false)]
    [InlineData("1.5", "2", false)]
    [InlineData("1,5", "2", false)]
    [InlineData("", "2", false)]
    public void Custom_sizes_are_validated_without_clamping(string rows, string columns, bool valid)
        => Assert.Equal(valid, InsertTableDialog.TrySize(rows, columns, out _, out _));

    [Fact]
    public void File_batch_preserves_sources_and_reports_partial_success()
    {
        var root = Path.Combine(Path.GetTempPath(), "Scriblucent-import-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var paths = new[] { "one.txt", "two.md", "empty.txt", "broken.scribnote" }.Select(n => Path.Combine(root, n)).ToArray();
            File.WriteAllText(paths[0], "Original text"); File.WriteAllText(paths[1], "# Heading\nBody");
            File.WriteAllText(paths[2], ""); File.WriteAllText(paths[3], "broken");
            var result = NoteFileImport.Prepare(paths, new AppSettings { PreferredFontSize = 18 });
            Assert.Equal(2, result.Notes.Count); Assert.Single(result.Errors); Assert.Equal(1, result.Skipped);
            Assert.All(result.Notes, note => Assert.Equal(18, note.FontSize));
            Assert.Equal("Original text", File.ReadAllText(paths[0]));
            Assert.Equal("# Heading\nBody", File.ReadAllText(paths[1]));
            using var cancellation = new CancellationTokenSource(); cancellation.Cancel();
            Assert.Throws<OperationCanceledException>(() => NoteFileImport.Prepare(paths, new AppSettings(), cancellation: cancellation.Token));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void Markdown_media_is_self_contained_before_staging_is_removed()
    {
        var root = Path.Combine(Path.GetTempPath(), "Scriblucent-import-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var bytes = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "TestData", "Images", "pixel.png"));
            File.WriteAllBytes(Path.Combine(root, "image.png"), bytes);
            var path = Path.Combine(root, "note.md"); File.WriteAllText(path, "![photo](image.png)");
            var result = NoteFileImport.Prepare([path], new AppSettings());
            Assert.Empty(result.Errors);
            var image = Assert.Single(Assert.Single(result.Notes).Images);
            Assert.Equal(bytes, Convert.FromBase64String(image.Data));
            Assert.Empty(image.DataFilePath);
            using var cancellation = new CancellationTokenSource();
            Assert.Throws<OperationCanceledException>(() => NoteFileImport.Prepare([path, path], new AppSettings(),
                new CancelAfterProgress(cancellation), cancellation.Token));
        }
        finally { Directory.Delete(root, true); }
    }

    private sealed class CancelAfterProgress(CancellationTokenSource source) : IProgress<double>
    { public void Report(double value) => source.Cancel(); }
}
