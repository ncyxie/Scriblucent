using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Documents;
using Scriblucent.Models;
using Scriblucent.Services;
using Scriblucent.Services.WebEditor;
using Scriblucent.ViewModels;

namespace Scriblucent.Tests;

public class WebPictureConversionTests
{
    private static void Sta(Action action)
    {
        Exception? error = null;
        var thread = new Thread(() => { try { action(); } catch (Exception caught) { error = caught; } });
        thread.SetApartmentState(ApartmentState.STA); thread.Start(); thread.Join();
        if (error is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error).Throw();
    }

    private static NoteImageAttachment Picture(NoteImageWrapMode wrap = NoteImageWrapMode.Inline) => new()
    {
        Id = Guid.NewGuid(), DataFilePath = "picture.png", Width = 240, Height = 160, WrapMode = wrap,
        CaptionLabel = "Figure", CaptionText = "Details", CaptionNumbering = CaptionNumbering.RomanLower,
        CaptionSeparator = " : ", CaptionPosition = CaptionPosition.Above, CaptionExcludeLabel = true
    };

    private static JsonObject Read(NoteDocument note)
    {
        var result = NoteContentReader.Read(note);
        Assert.True(result.Status == NoteContentStatus.Ready, result.Reason);
        Assert.NotNull(result.Document);
        Assert.True(ScribDoc.TryParse(ScribDoc.Serialize(result.Document), out _));
        return result.Document;
    }

    [Theory]
    [InlineData(NoteImageWrapMode.None,"inFront")]
    [InlineData(NoteImageWrapMode.Square,"square")]
    [InlineData(NoteImageWrapMode.TopAndBottom,"topBottom")]
    [InlineData(NoteImageWrapMode.Inline,"inline")]
    public void Legacy_modes_and_all_caption_options_survive_conversion(NoteImageWrapMode wrap, string expected) => Sta(() =>
    {
        var image = Picture(wrap); image.Left = 40; image.Top = 80; image.ZIndex = 5;
        var note = new NoteDocument { Content = wrap == NoteImageWrapMode.Inline ? "Before \uFFFC after" : "Before and after", Images = [image] };
        var original = JsonSerializer.Serialize(note);
        var doc = Read(note); var node = Assert.Single(ScribDocImages.Nodes(doc)); var a = node["attrs"]!;
        Assert.Equal(image.Id.ToString(), ScribDoc.Text(a["mediaId"])); Assert.Equal(expected, ScribDoc.Text(a["wrap"]));
        Assert.Equal("Details", ScribDoc.Text(a["caption"]?["text"])); Assert.Equal(2, ScribDoc.Integer(a["caption"]?["numbering"]));
        Assert.Equal(1, ScribDoc.Integer(a["caption"]?["position"])); Assert.Equal(" : ", ScribDoc.Text(a["caption"]?["separator"]));
        Assert.True(ScribDoc.Flag(a["caption"]?["excludeLabel"]));
        var restored = Assert.Single(ScribDocImages.Attachments(doc, "unused"));
        Assert.Equal(wrap, restored.WrapMode); Assert.Equal(image.CaptionPosition, restored.CaptionPosition);
        Assert.Equal(image.CaptionNumbering, restored.CaptionNumbering); Assert.Equal(image.ZIndex, restored.ZIndex);
        Assert.Equal(original, JsonSerializer.Serialize(note));
    });

    [Fact]
    public void Inline_slots_preserve_order_and_rich_text_including_split_explicit_markers() => Sta(() =>
    {
        var first = Picture(); first.InlineAnchorOffset = 4;
        var second = Picture(); second.InlineAnchorOffset = 20;
        var flow = new FlowDocument(new Paragraph(new Bold(new Run("Bold \uFFFC middle \uFFFC end"))));
        using var stream = new MemoryStream(); new TextRange(flow.ContentStart, flow.ContentEnd).Save(stream, DataFormats.XamlPackage);
        var note = new NoteDocument { Content = Convert.ToBase64String(stream.ToArray()), Images = [second, first] };
        var nodes = ScribDocImages.Nodes(Read(note)).ToArray();
        Assert.Equal(new[] { first.Id.ToString(), second.Id.ToString() }, nodes.Select(n => ScribDoc.Text(n["attrs"]?["mediaId"])));
        Assert.Contains("bold", ScribDoc.Serialize(Read(note)));
        note.Content = $"Before [[ScriblucentImage:{second.Id}]] and [[ScriblucentImage:{first.Id}]]";
        Assert.Equal(new[] { second.Id.ToString(), first.Id.ToString() }, ScribDocImages.Nodes(Read(note)).Select(n => ScribDoc.Text(n["attrs"]?["mediaId"])));
        var paragraph = new Paragraph(new Run("Before [[Scriblucent"));
        paragraph.Inlines.Add(new Bold(new Run($"Image:{second.Id}]] and [[Scriblucent")));
        paragraph.Inlines.Add(new Run($"Image:{first.Id}]] after"));
        var split = new FlowDocument(paragraph);
        using var splitStream = new MemoryStream(); new TextRange(split.ContentStart, split.ContentEnd).Save(splitStream, DataFormats.XamlPackage);
        note.Content = Convert.ToBase64String(splitStream.ToArray());
        var converted = Read(note);
        Assert.Equal(new[] { second.Id.ToString(), first.Id.ToString() }, ScribDocImages.Nodes(converted).Select(n => ScribDoc.Text(n["attrs"]?["mediaId"])));
        Assert.DoesNotContain("ScriblucentImage", ScribDocText.Plain(converted));
        Assert.Contains("bold", ScribDoc.Serialize(ScribDocImages.Nodes(converted).Last()));
    });

    [Fact]
    public void Ambiguous_or_incomplete_slots_keep_the_legacy_editor_without_touching_the_source() => Sta(() =>
    {
        var image = Picture();
        foreach (var note in new[] {
            new NoteDocument { Content = "No slot", Images = [image] },
            new NoteDocument { Content = "\uFFFC \uFFFC", Images = [image] },
            new NoteDocument { Content = "\uFFFC", Images = [image,image] } })
        {
            var original = JsonSerializer.Serialize(note);
            Assert.Equal(NoteContentStatus.NeedsLegacyEditor, NoteContentReader.Read(note).Status);
            Assert.Equal(original, JsonSerializer.Serialize(note));
        }
    });

    [Theory]
    [InlineData("../outside.png")]
    [InlineData("..\\outside.png")]
    [InlineData("https://external/picture.png")]
    [InlineData(".")]
    public void Unsafe_media_references_are_rejected_in_both_documents_and_the_file_store(string path)
    {
        var image = Picture();
        var doc = ScribDoc.Doc([new JsonObject { ["type"] = "paragraph", ["content"] = new JsonArray(new JsonObject
            { ["type"] = "image", ["attrs"] = ScribDocImages.Attributes(image, path) }) }]);
        Assert.False(ScribDoc.TryParse(ScribDoc.Serialize(doc), out _));
        Assert.Null(NoteMediaStore.Resolve(Path.GetTempPath(), path));
    }

    [Fact]
    public void Immutable_replacements_and_self_contained_packages_preserve_original_media()
    {
        var root = Path.Combine(Path.GetTempPath(), "Scriblucent-picture-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var image = Picture(); var oldBytes = new byte[] { 0x89,0x50,0x4E,0x47,1 }; var newBytes = new byte[] { 0x89,0x50,0x4E,0x47,2 };
            var oldFile = NoteMediaStore.Put(root, image.Id, oldBytes); var newFile = NoteMediaStore.Put(root, image.Id, newBytes);
            Assert.NotEqual(oldFile,newFile); Assert.Equal(oldBytes, File.ReadAllBytes(Path.Combine(root,oldFile)));
            var doc = ScribDoc.Doc([new JsonObject { ["type"] = "paragraph", ["content"] = new JsonArray(new JsonObject
                { ["type"] = "image", ["attrs"] = ScribDocImages.Attributes(image, oldFile) }) }]);
            var note = new NoteDocument { Content = ScribDoc.Serialize(doc), ContentFormat = ScribDoc.Format,
                Images = ScribDocImages.Attachments(doc, root, selfContained: true) };
            var package = Path.Combine(root,"test.scribnote"); NoteFileService.SaveNotePackage(package,note);
            var imported = NoteFileService.ReadNotePackage(package); var importedDoc = Read(imported);
            var destination = Path.Combine(root,"import"); ScribDocImages.Materialize(importedDoc,imported.Images,destination);
            var src = ScribDoc.Text(Assert.Single(ScribDocImages.Nodes(importedDoc))["attrs"]?["src"])!;
            Assert.Equal(oldBytes,File.ReadAllBytes(Path.Combine(destination,src)));
            imported.Images[0].Data = Convert.ToBase64String(newBytes);
            ScribDocImages.Materialize(importedDoc, imported.Images, destination);
            var replaced = ScribDoc.Text(Assert.Single(ScribDocImages.Nodes(importedDoc))["attrs"]?["src"])!;
            Assert.Equal(newBytes, File.ReadAllBytes(Path.Combine(destination,replaced)));
            Assert.Equal(oldBytes, File.ReadAllBytes(Path.Combine(destination,src)));
            Assert.Equal(image.Id,Assert.Single(MainViewModel.CloneImageAttachments(note.Images,preserveIds:true)).Id);
            Assert.NotEqual(image.Id,Assert.Single(MainViewModel.CloneImageAttachments(note.Images)).Id);
        }
        finally { Directory.Delete(root,true); }
    }

    [Fact]
    public void Inline_preview_matches_identity_instead_of_attachment_order() => Sta(() =>
    {
        var first = Picture(); var second = Picture();
        var content = new JsonArray(new JsonObject { ["type"] = "image", ["attrs"] = ScribDocImages.Attributes(first,"first.png") },
            new JsonObject { ["type"] = "text", ["text"] = " middle " }, new JsonObject { ["type"] = "image", ["attrs"] = ScribDocImages.Attributes(second,"second.png") });
        var doc = ScribDoc.Doc([new JsonObject { ["type"] = "paragraph", ["content"] = content }]);
        var preview = NotePreviewService.Build(new NoteDocument { Content = ScribDoc.Serialize(doc), ContentFormat = ScribDoc.Format, Images = [second,first] });
        Assert.Equal(2,preview.Parts.Sum(part => part.ImageCount));
        Assert.Equal("\uFFFC middle \uFFFC",preview.Text);
    });

    [Theory]
    [InlineData("XamlPackage")]
    [InlineData("Rich Text Format")]
    public void Embedded_pictures_from_rich_clipboard_keep_the_image_and_its_surrounding_text(string format) => Sta(() =>
    {
        var path=Path.Combine(AppContext.BaseDirectory,"TestData","Images","pixel.png");
        var source=new System.Windows.Media.Imaging.BitmapImage(); source.BeginInit(); source.CacheOption=System.Windows.Media.Imaging.BitmapCacheOption.OnLoad;
        source.UriSource=new Uri(path);source.EndInit();source.Freeze();
        var p=new Paragraph(new Run("Before "));p.Inlines.Add(new InlineUIContainer(new System.Windows.Controls.Image { Source=source,Width=120,Height=80 }));p.Inlines.Add(new Run(" after"));
        using var stream=new MemoryStream();new TextRange(p.ContentStart,p.ContentEnd).Save(stream,format);
        var note=new NoteDocument { Content=Convert.ToBase64String(stream.ToArray()) };
        var result=NoteContentReader.Read(note);
        Assert.True(result.Status==NoteContentStatus.Ready,result.Reason);
        Assert.Single(ScribDocImages.Nodes(result.Document));Assert.Single(result.Media!);
        Assert.Contains("Before",ScribDocText.Plain(result.Document!));Assert.Contains("after",ScribDocText.Plain(result.Document!));
        Assert.NotEmpty(result.Media![0].Data);
        Assert.Equal(ScribDoc.Serialize(result.Document!),ScribDoc.Serialize(NoteContentReader.Read(note).Document!));
    });
}
