using System.Text.Json;
using System.Text.Json.Nodes;
using System.IO.Compression;
using Scriblucent.Models;
using Scriblucent.Services;
using Scriblucent.Services.WebEditor;

namespace Scriblucent.Tests;

public class WebOutputPackageTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "Scriblucent-output-" + Guid.NewGuid().ToString("N"));
    public WebOutputPackageTests() => Directory.CreateDirectory(_directory);
    public void Dispose() => Directory.Delete(_directory, true);
    private (NoteDocument Note, byte[] Bytes) Fixture()
    {
        var bytes = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+aF3sAAAAASUVORK5CYII=");
        var image = new NoteImageAttachment { Id = Guid.NewGuid(), Width = 160, Height = 120, CaptionLabel = "Figure", CaptionText = "Caption", WrapMode = NoteImageWrapMode.Square };
        var file = NoteMediaStore.Put(_directory, image.Id, bytes);
        var doc = ScribDoc.Doc([new JsonObject { ["type"] = "paragraph", ["content"] = new JsonArray(new JsonObject { ["type"] = "image", ["attrs"] = ScribDocImages.Attributes(image, file) }) }]);
        var content = ScribDoc.Serialize(doc);
        return (new NoteDocument
        {
            ContentFormat = ScribDoc.Format,
            Content = content,
            Images = ScribDocImages.Attachments(doc, _directory),
            EditHistory = [new NoteEditHistoryEntry { Format = ScribDoc.Format, Content = content, Images = ScribDocImages.Attachments(doc, _directory) }]
        }, bytes);
    }
    [Fact]
    public void V2DeduplicatesCurrentAndHistoryAndMaterializesWithoutSourceFiles()
    {
        var (note, bytes) = Fixture(); var before = JsonSerializer.Serialize(note); var path = Path.Combine(_directory, "note.scribnote");
        NoteFileService.SaveNotePackage(path, note, _directory);
        Assert.Equal(before, JsonSerializer.Serialize(note));
        var package = JsonNode.Parse(File.ReadAllText(path))!;
        Assert.Equal(2, package["FormatVersion"]!.GetValue<int>()); Assert.Single(package["Media"]!.AsObject());
        Assert.Equal("", package["Document"]!["Images"]![0]!["Data"]!.GetValue<string>());
        File.Delete(NoteMediaStore.Resolve(_directory, note.Images[0].DataFilePath)!);
        var restored = NoteFileService.ReadNotePackage(path); var destination = Path.Combine(_directory, "new");
        Assert.Equal(0, NotePackageMedia.Materialize(restored, destination));
        Assert.Equal(bytes, File.ReadAllBytes(NoteMediaStore.Resolve(destination, restored.Images[0].DataFilePath)!));
        Assert.Equal(restored.Images[0].DataFilePath, restored.EditHistory[0].Images![0].DataFilePath);
        Assert.Equal("", restored.Images[0].Data); Assert.Equal("", restored.EditHistory[0].Images![0].Data);
        Assert.Equal(0, NotePackageMedia.Materialize(restored, destination)); Assert.Single(Directory.GetFiles(destination));
    }
    [Fact]
    public void MissingPicturesKeepReferencesAndInvalidManifestIsRejected()
    {
        var (note, _) = Fixture(); File.Delete(NoteMediaStore.Resolve(_directory, note.Images[0].DataFilePath)!);
        var package = NotePackageMedia.Capture(note, _directory); Assert.Single(package.Media!); Assert.Null(package.Media!.Values.Single());
        NotePackageMedia.Restore(package); Assert.Equal(2, NotePackageMedia.Materialize(package.Document, Path.Combine(_directory, "missing")));
        Assert.Single(ScribDocImages.Nodes(ScribDoc.Parse(package.Document.Content)));
        package.Media.Clear(); Assert.Throws<InvalidDataException>(() => NotePackageMedia.Restore(package));
    }
    [Fact]
    public void PortableProjectionIncludesCaptionWithoutMutatingWrapping()
    {
        var (note, _) = Fixture(); var original = ScribDoc.Parse(note.Content); var portable = ScribDocPortable.Project(original);
        Assert.Equal("inline", ScribDoc.Text(ScribDocImages.Nodes(portable).Single()["attrs"]?["wrap"]));
        Assert.Equal("square", ScribDoc.Text(ScribDocImages.Nodes(original).Single()["attrs"]?["wrap"]));
        Assert.Contains("Figure 1: Caption", ScribDocText.Export(original)); Assert.Equal(note.Content, ScribDoc.Serialize(original));
    }
    [Fact]
    public void PrivateFragmentPreservesOpenDepthAndOriginalMediaOnce()
    {
        var (note, bytes) = Fixture(); var doc = ScribDoc.Parse(note.Content);
        var slice = new JsonObject { ["content"] = doc["content"]!.DeepClone(), ["openStart"] = 1, ["openEnd"] = 1 };
        var envelope = DocumentFragment.Capture(slice, _directory); var read = DocumentFragment.Read(envelope.ToJsonString());
        Assert.Equal(1, ScribDoc.Integer(read["slice"]?["openStart"]));
        Assert.Equal(bytes, Convert.FromBase64String(read["media"]!.AsObject().Single().Value!.GetValue<string>()));
        Assert.Equal("square", ScribDoc.Text(ScribDocImages.Nodes(DocumentFragment.Document(read["slice"]!.AsObject())).Single()["attrs"]?["wrap"]));
        envelope["version"] = 2; Assert.Throws<InvalidDataException>(() => DocumentFragment.Read(envelope.ToJsonString()));
    }
    [Fact]
    public async Task BulkArchiveUsesTheSamePortableV2Format()
    {
        var (note, bytes) = Fixture(); var path = Path.Combine(_directory, "bulk.zip");
        var warnings = await SelectionExportService.ExportArchiveAsync([DocumentExportSnapshot.Capture(note) with { NoteMediaDirectory = _directory }], path, CancellationToken.None);
        Assert.Empty(warnings);
        using var archive = ZipFile.OpenRead(path); var entry = Assert.Single(archive.Entries);
        using var reader = new StreamReader(entry.Open()); var package = JsonSerializer.Deserialize<ScribNoteFile>(await reader.ReadToEndAsync())!;
        Assert.Equal(2, package.FormatVersion); Assert.Single(package.Media!); NotePackageMedia.Restore(package);
        Assert.Equal(Convert.ToBase64String(bytes), package.Document.EditHistory[0].Images![0].Data);
    }
    [Fact]
    public void ExistingScribDocInV1StillImportsWithItsPictures()
    {
        var (note, bytes) = Fixture(); note.Images[0].Data = Convert.ToBase64String(bytes); note.Images[0].DataFilePath = "";
        note.EditHistory.Clear(); var path = Path.Combine(_directory, "v1.scribnote");
        File.WriteAllText(path, JsonSerializer.Serialize(new ScribNoteFile { FormatVersion = 1, Document = note }));
        var loaded = NoteFileService.ReadNotePackage(path); var destination = Path.Combine(_directory, "v1-media");
        Assert.Equal(0, NotePackageMedia.Materialize(loaded, destination)); Assert.Equal(bytes, File.ReadAllBytes(NoteMediaStore.Resolve(destination, loaded.Images[0].DataFilePath)!));
    }
    [Fact]
    public void CancelledPackageExportPreservesExistingFileAndSource()
    {
        var (note, _) = Fixture(); var path = Path.Combine(_directory, "existing.scribnote"); File.WriteAllText(path, "KEEP");
        using var cancelled = new CancellationTokenSource(); cancelled.Cancel();
        Assert.Throws<OperationCanceledException>(() => NoteFileService.SaveNotePackage(path, note, _directory, cancelled.Token));
        Assert.Equal("KEEP", File.ReadAllText(path)); Assert.Empty(Directory.GetFiles(_directory, "*.tmp"));
    }
}
