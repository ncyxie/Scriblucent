using System.Text.Json.Nodes;
using Scriblucent.Models;
using Scriblucent.Services;
using Scriblucent.Services.WebEditor;

namespace Scriblucent.Tests;

public class NoteStructureTests
{
    private const string Id = "753756a8-2196-4e4d-9b27-a1ccab333c14";
    private static JsonObject Document(string file = "original.pdf") => ScribDoc.Parse($$$"""
        {"type":"doc","content":[{"type":"columns","attrs":{"weights":[1,2]},"content":[
        {"type":"column","content":[{"type":"toggle","attrs":{"blockId":"{{{Id}}}","level":2},"content":[
        {"type":"toggleTitle","content":[{"type":"text","text":"Summary"}]},
        {"type":"toggleBody","content":[{"type":"paragraph","content":[{"type":"text","text":"Hidden body"}]}]}]}]},
        {"type":"column","content":[{"type":"attachment","attrs":{"mediaId":"{{{Id}}}","src":"{{{file}}}","name":"Original.pdf","size":4,"mime":"application/pdf"}}]}]}]}
        """);

    [Fact]
    public void Native_schema_accepts_structure_and_reads_all_text_including_folded_content()
    {
        var doc = Document(); Assert.True(ScribDoc.TryParse(ScribDoc.Serialize(doc), out _));
        var plain = ScribDocText.Plain(doc); Assert.Contains("Summary", plain); Assert.Contains("Hidden body", plain); Assert.Contains("Original.pdf", plain);
        Assert.Contains("Hidden body", ScribDocText.Ai(doc)); Assert.Contains("Original.pdf", ScribDocText.Export(doc));
    }

    [Theory]
    [InlineData("[0,1]")]
    [InlineData("[1]")]
    [InlineData("[-1,2]")]
    public void Native_schema_rejects_malformed_column_weights(string weights)
    {
        var doc = Document(); doc["content"]![0]!["attrs"]!["weights"] = JsonNode.Parse(weights);
        Assert.False(ScribDoc.TryParse(ScribDoc.Serialize(doc), out _));
    }

    [Theory]
    [InlineData("1800", true)]
    [InlineData("0", false)]
    [InlineData("-1", false)]
    [InlineData("100001", false)]
    [InlineData("\"1800\"", false)]
    public void Native_schema_validates_authored_column_layout_width(string width, bool accepted)
    {
        var doc = Document(); doc["content"]![0]!["attrs"]!["width"] = JsonNode.Parse(width);
        var stored = ScribDoc.Serialize(doc);
        Assert.Equal(accepted, ScribDoc.TryParse(stored, out var restored));
        if (accepted) Assert.Equal(1800, ScribDoc.Number(restored!["content"]![0]!["attrs"]!["width"]));
    }

    [Fact]
    public void Native_schema_rejects_duplicate_block_identities()
    {
        var doc = Document(); doc["content"]!.AsArray().Add(new JsonObject { ["type"] = "paragraph", ["attrs"] = new JsonObject { ["blockId"] = Id } });
        Assert.False(ScribDoc.TryParse(ScribDoc.Serialize(doc), out _));
    }

    [Fact]
    public void Packages_preserve_original_file_bytes_and_history_media()
    {
        var directory = Path.Combine(Path.GetTempPath(), "scriblucent-files-" + Guid.NewGuid().ToString("N"));
        var imported = Path.Combine(directory, "imported"); Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllBytes(Path.Combine(directory, "original.pdf"), [1, 2, 3, 4]);
            var note = new NoteDocument { Content = ScribDoc.Serialize(Document()), ContentFormat = ScribDoc.Format, Attachments = ScribDocFiles.Attachments(Document()) };
            NoteContentSave.Apply(note, ScribDoc.Serialize(ScribDoc.FromPlainText("replaced")), ScribDoc.Format);
            note.Attachments = [];
            var package = NotePackageMedia.Capture(note, directory);
            Assert.Equal(Convert.ToBase64String([1, 2, 3, 4]), package.Media!["original.pdf"]);
            NotePackageMedia.Restore(package); Assert.Equal(0, NotePackageMedia.Materialize(package.Document, imported));
            Assert.Equal(new byte[] { 1, 2, 3, 4 }, File.ReadAllBytes(Path.Combine(imported, "original.pdf")));
            Assert.Single(package.Document.EditHistory.Single().Attachments!);
        }
        finally { Directory.Delete(directory, true); }
    }

    [Fact]
    public void Clipboard_preserves_non_image_media_and_rejects_path_traversal()
    {
        var directory = Path.Combine(Path.GetTempPath(), "scriblucent-clipboard-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllBytes(Path.Combine(directory, "original.pdf"), [1, 2, 3, 4]);
            var slice = new JsonObject { ["content"] = Document()["content"]!.DeepClone(), ["openStart"] = 0, ["openEnd"] = 0 };
            var captured = DocumentFragment.Capture(slice, directory);
            Assert.NotNull(DocumentFragment.Read(captured.ToJsonString())["media"]?["original.pdf"]);
            Assert.False(ScribDoc.TryParse(ScribDoc.Serialize(Document("../original.pdf")), out _));
        }
        finally { Directory.Delete(directory, true); }
    }

    [Fact]
    public void Empty_attachments_survive_package_materialization()
    {
        var directory = Path.Combine(Path.GetTempPath(), "scriblucent-empty-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        try
        {
            File.WriteAllBytes(Path.Combine(directory, "original.pdf"), []);
            var doc = Document(); doc["content"]![0]!["content"]![1]!["content"]![0]!["attrs"]!.AsObject().Remove("size");
            Assert.True(ScribDoc.TryParse(ScribDoc.Serialize(doc), out _));
            var note = new NoteDocument { Content = ScribDoc.Serialize(doc), ContentFormat = ScribDoc.Format };
            var package = NotePackageMedia.Capture(note, directory); NotePackageMedia.Restore(package);
            var imported = Path.Combine(directory, "imported"); Assert.Equal(0, NotePackageMedia.Materialize(package.Document, imported));
            Assert.Empty(File.ReadAllBytes(Path.Combine(imported, "original.pdf")));
        }
        finally { Directory.Delete(directory, true); }
    }

    [Fact]
    public void Duplicating_a_note_freshens_targets_and_internal_links()
    {
        var source = Guid.NewGuid(); var target = Guid.NewGuid(); var doc = Document();
        doc["content"]!.AsArray().Add(new JsonObject { ["type"] = "paragraph", ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = "Link",
            ["marks"] = new JsonArray(new JsonObject { ["type"] = "link", ["attrs"] = new JsonObject { ["href"] = $"scriblucent-note://{source}#{Id}" } }) }) });
        var copy = ScribDoc.Parse(ScribDocBlocks.Duplicate(ScribDoc.Serialize(doc), source, target));
        var fresh = ScribDoc.Descendants(copy).Select(n => ScribDoc.Text(n["attrs"]?["blockId"])).First(id => id is not null);
        Assert.NotEqual(Id, fresh); Assert.Contains($"scriblucent-note://{target}#{fresh}", copy.ToJsonString());
    }

    [Fact]
    public void Editor_snapshots_isolate_current_and_history_file_metadata()
    {
        var file = new NoteFileAttachment { Name = "Original", DataFilePath = "original.pdf", Data = "AQ==" };
        var source = new NoteDocument { Attachments = [file], EditHistory = [new NoteEditHistoryEntry { Attachments = [file] }] };
        var copy = EditorHosting.Clone(source); copy.Attachments[0].Name = "Changed"; copy.EditHistory[0].Attachments![0].Data = null;
        Assert.Equal("Original", source.Attachments[0].Name); Assert.Equal("AQ==", source.EditHistory[0].Attachments![0].Data);
    }

    [Theory]
    [InlineData("#7788ee", true)]
    [InlineData("url(https://example.com)", false)]
    [InlineData("#12", false)]
    public void Callout_custom_colors_are_validated(string tint, bool accepted)
    {
        var doc = ScribDoc.Doc([new JsonObject { ["type"] = "callout", ["attrs"] = new JsonObject { ["tint"] = tint, ["icon"] = "★" }, ["content"] = new JsonArray(ScribDoc.Paragraph("Body")) }]);
        Assert.Equal(accepted, ScribDoc.TryParse(ScribDoc.Serialize(doc), out _));
    }

    [Theory]
    [InlineData(null, 200, "000102030405")]
    [InlineData("bytes=2-4", 206, "020304")]
    [InlineData("bytes=3-", 206, "030405")]
    [InlineData("bytes=-2", 206, "0405")]
    [InlineData("bytes=20-", 416, "")]
    [InlineData("bytes=1-0", 416, "")]
    [InlineData("bytes=0-1,4-5", 416, "")]
    public void File_preview_streams_bounded_ranges(string? range, int status, string expected)
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllBytes(path, [0, 1, 2, 3, 4, 5]);
            var response = AttachmentResponse.Open(path, "video/mp4", range);
            using var stream = response.Body; using var result = new MemoryStream(); stream?.CopyTo(result);
            Assert.Equal(status, response.Status); Assert.Equal(expected, Convert.ToHexString(result.ToArray()));
        }
        finally { File.Delete(path); }
    }
}
