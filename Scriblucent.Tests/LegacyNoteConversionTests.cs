using System.IO.Packaging;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using Scriblucent.Models;
using Scriblucent.Services;
using Scriblucent.Services.WebEditor;
using List = System.Windows.Documents.List;

namespace Scriblucent.Tests;

public class LegacyNoteConversionTests
{
    private static void Sta(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() => { try { action(); } catch (Exception e) { failure = e; } });
        thread.SetApartmentState(ApartmentState.STA); thread.Start(); thread.Join();
        if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }

    private static NoteDocument Stored(FlowDocument flow, string format = "XamlPackage", LegacyDocument.MetadataEntry[]? metadata = null)
    {
        flow.FontFamily = new FontFamily("Calibri"); flow.FontSize = 14;
        using var stream = new MemoryStream();
        new TextRange(flow.ContentStart, flow.ContentEnd).Save(stream, format);
        if (metadata is not null)
        {
            stream.Position = 0;
            using var package = Package.Open(stream, FileMode.Open, FileAccess.ReadWrite);
            using var part = package.CreatePart(new Uri("/Scriblucent/ListMetadata.json", UriKind.Relative), "application/json").GetStream();
            JsonSerializer.Serialize(part, new LegacyDocument.Metadata(1, metadata));
        }
        return new NoteDocument { Content = Convert.ToBase64String(stream.ToArray()), IndentSize = 48 };
    }

    private static JsonObject Read(NoteDocument note)
    {
        var result = NoteContentReader.Read(note);
        Assert.True(result.Status == NoteContentStatus.Ready, result.Reason);
        Assert.NotNull(result.Document);
        Assert.True(ScribDoc.TryParse(ScribDoc.Serialize(result.Document), out _));
        return result.Document;
    }

    /// <summary>An imported file may say nothing of alignment and colour; a document by itself justifies, in black.</summary>
    [Fact]
    public void Text_that_names_no_alignment_or_colour_gets_none_and_named_ones_stay() => Sta(() =>
    {
        const string rtf = @"{\rtf1\ansi{\fonttbl{\f0 Arial;}}{\colortbl;\red200\green0\blue0;}\f0\fs24 plain\par\qj\cf1 justified\par}";
        var doc = Read(new NoteDocument { Content = Convert.ToBase64String(System.Text.Encoding.ASCII.GetBytes(rtf)) });
        Assert.Null(doc["content"]![0]!["attrs"]?["textAlign"]);
        Assert.Equal("justify", ScribDoc.Text(doc["content"]![1]!["attrs"]?["textAlign"]));
        string? Colour(int line) => ScribDoc.Text(doc["content"]![line]!["content"]![0]!["marks"]?.AsArray().FirstOrDefault(m => ScribDoc.Text(m!["type"]) == "textStyle")?["attrs"]?["color"]);
        Assert.Null(Colour(0));
        Assert.Equal("#C80000", Colour(1));
    });

    [Theory]
    [InlineData("XamlPackage")]
    [InlineData("Rich Text Format")]
    public void Rich_text_keeps_marks_links_unicode_spacing_and_empty_paragraphs(string format) => Sta(() =>
    {
        var p = new Paragraph { Margin = new Thickness(24, 4, 0, 8), TextIndent = 12, TextAlignment = TextAlignment.Center, LineHeight = 28 };
        var r = new Run("Ąžuolas") { FontFamily = new FontFamily("Arial"), FontSize = 22, FontWeight = FontWeights.Bold,
            FontStyle = FontStyles.Italic, Foreground = Brushes.Red, Background = Brushes.Yellow, TextDecorations = TextDecorations.Underline };
        p.Inlines.Add(r); p.Inlines.Add(new LineBreak());
        p.Inlines.Add(new Hyperlink(new Run("site")) { NavigateUri = new Uri("https://example.com") });
        var flow = new FlowDocument(p); flow.Blocks.Add(new Paragraph());
        var note = Stored(flow, format); var original = note.Content;
        var doc = Read(note); var paragraph = doc["content"]![0]!;
        Assert.Equal("center", ScribDoc.Text(paragraph["attrs"]?["textAlign"]));
        Assert.Equal(24, ScribDoc.Number(paragraph["attrs"]?["indent"]));
        Assert.Equal(2, doc["content"]!.AsArray().Count);
        var marks = paragraph["content"]![0]!["marks"]!.AsArray();
        Assert.Contains(marks, m => ScribDoc.Text(m?["type"]) == "bold");
        Assert.Contains(marks, m => ScribDoc.Text(m?["type"]) == "italic");
        Assert.Contains(marks, m => ScribDoc.Text(m?["type"]) == "highlight");
        Assert.Contains("Ąžuolas\nsite", ScribDocText.Plain(doc));
        Assert.Contains("https://example.com", ScribDoc.Serialize(doc));
        Assert.Equal(original, note.Content); Assert.Null(note.ContentFormat);
    });

    [Fact]
    public void Lists_keep_nesting_check_states_numbering_and_continuation() => Sta(() =>
    {
        var first = Guid.NewGuid(); var second = Guid.NewGuid();
        var numbered = new List { MarkerStyle = TextMarkerStyle.Decimal, StartIndex = 4, Margin = new Thickness(0), Padding = new Thickness(54, 0, 0, 0) };
        var item = new ListItem(new Paragraph(new Run("First")));
        var nested = new List(new ListItem(new Paragraph(new Run("Nested")))) { MarkerStyle = TextMarkerStyle.LowerLatin, Margin = new Thickness(48,0,0,0) };
        item.Blocks.Add(nested); numbered.ListItems.Add(item);
        var next = new List(new ListItem(new Paragraph(new Run("Next")))) { MarkerStyle = TextMarkerStyle.Decimal, StartIndex = 5, Margin = new Thickness(0) };
        var checks = new List { MarkerStyle = TextMarkerStyle.None, Margin = new Thickness(0), Padding = new Thickness(30,0,0,0) };
        checks.ListItems.Add(new ListItem(new Paragraph(new Run("☑ Done"))));
        checks.ListItems.Add(new ListItem(new Paragraph(new Run("☐ Pending"))));
        var flow = new FlowDocument(numbered); flow.Blocks.Add(new Paragraph(new Run("Gap"))); flow.Blocks.Add(next); flow.Blocks.Add(checks);
        var doc = Read(Stored(flow, metadata: [new(0, first, null, true), new(2, second, first, true), new(3, Guid.NewGuid(), null, true, true)]));
        var blocks = doc["content"]!;
        Assert.Equal(4, ScribDoc.Integer(blocks[0]!["attrs"]!["start"]));
        Assert.Equal("lowerAlpha", ScribDoc.Text(blocks[0]!["content"]![0]!["content"]![1]!["attrs"]!["listStyle"]));
        Assert.Equal(first.ToString(), ScribDoc.Text(blocks[2]!["attrs"]!["continuesFrom"]));
        Assert.True(ScribDoc.Flag(blocks[3]!["content"]![0]!["attrs"]!["checked"]), ScribDoc.Serialize(doc));
        Assert.False(ScribDoc.Flag(blocks[3]!["content"]![1]!["attrs"]!["checked"]));
        Assert.DoesNotContain("☑ Done", ScribDoc.Serialize(doc));
    });

    [Fact]
    public void Typography_split_lists_merge_without_losing_run_sizes() => Sta(() =>
    {
        var group = Guid.NewGuid(); var one = Guid.NewGuid(); var two = Guid.NewGuid();
        var a = new List(new ListItem(new Paragraph(new Run("Small")))) { MarkerStyle = TextMarkerStyle.Disc, Margin = new Thickness(0) };
        var b = new List(new ListItem(new Paragraph(new Run("Large") { FontSize = 24 }))) { MarkerStyle = TextMarkerStyle.Disc, Margin = new Thickness(0) };
        var flow = new FlowDocument(a); flow.Blocks.Add(b);
        var doc = Read(Stored(flow, metadata: [new(0, one, null, false, false, group), new(1, two, null, false, false, group)]));
        Assert.Single(doc["content"]!.AsArray());
        Assert.Equal(2, doc["content"]![0]!["content"]!.AsArray().Count);
        Assert.Contains("24px", ScribDoc.Serialize(doc));
    });

    [Fact]
    public void Unsupported_or_damaged_documents_never_return_an_empty_editable_replacement() => Sta(() =>
    {
        var table = new Table { Margin = new Thickness(20) }; var row = new TableRow(); row.Cells.Add(new TableCell(new Paragraph(new Run("Do not drop"))));
        var rows = new TableRowGroup(); rows.Rows.Add(row); table.RowGroups.Add(rows);
        Assert.Equal(NoteContentStatus.Unsupported, NoteContentReader.Read(Stored(new FlowDocument(table))).Status);
        var picture = new NoteDocument { Content = "Text", Images = [new()] };
        Assert.Equal(NoteContentStatus.Unsupported, NoteContentReader.Read(picture).Status);
        var framed = new Paragraph(new Run("Border")) { BorderThickness = new Thickness(1) };
        Assert.Equal(NoteContentStatus.Unsupported, NoteContentReader.Read(Stored(new FlowDocument(framed))).Status);
        var broken = new NoteDocument { Content = Convert.ToBase64String("{\\rtf broken"u8.ToArray()) };
        Assert.Equal(NoteContentStatus.Unreadable, NoteContentReader.Read(broken).Status);
        Assert.Equal(NoteContentStatus.Unreadable, NoteContentReader.Read(new() { Content = "not json", ContentFormat = ScribDoc.Format }).Status);
        Assert.Equal(NoteContentStatus.Unsupported, NoteContentReader.Read(new() { Content = "future", ContentFormat = "scribdoc/9" }).Status);
    });

    [Fact]
    public void Fingerprint_and_format_survive_packages_and_copies()
    {
        var original = "A\r\nĄžuolas";
        var note = new NoteDocument { Content = ScribDoc.Serialize(ScribDoc.FromPlainText("Edited")), ContentFormat = ScribDoc.Format, SourceContentHash = NoteContentReader.Hash(original) };
        Assert.True(NoteContentReader.MatchesImport(note, original));
        Assert.False(NoteContentReader.MatchesImport(note, "Other"));
        var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".scribnote");
        try
        {
            NoteFileService.SaveNotePackage(path, note);
            var imported = NoteFileService.LoadNotePackage(path);
            var copy = EditorHosting.Clone(imported);
            Assert.Equal(note.Content, copy.Content); Assert.Equal(note.ContentFormat, copy.ContentFormat);
            Assert.Equal(note.SourceContentHash, copy.SourceContentHash);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void History_text_is_format_aware_and_plain_text_preserves_final_blank_lines()
    {
        var doc = Read(new() { Content = "Ąžuolas\n\n" });
        Assert.Equal(3, doc["content"]!.AsArray().Count);
        Assert.Equal("Ąžuolas", NoteContentReader.Plain(ScribDoc.Serialize(doc), ScribDoc.Format));
        Assert.Null(NoteContentReader.Plain("{broken", ScribDoc.Format));
    }

    [Theory]
    [InlineData("{\"type\":\"doc\",\"content\":[]}")]
    [InlineData("{\"type\":\"doc\",\"content\":[{\"type\":\"paragraph\",\"attrs\":{\"future\":1}}]}")]
    [InlineData("{\"type\":\"doc\",\"content\":[{\"type\":\"bulletList\",\"content\":[{\"type\":\"paragraph\"}]}]}")]
    [InlineData("{\"type\":\"doc\",\"content\":[{\"type\":\"paragraph\",\"content\":[{\"type\":\"text\",\"text\":\"x\",\"marks\":[{\"type\":\"future\"}]}]}]}")]
    public void Editing_rejects_lossy_or_invalid_schema(string content)
    {
        var result = NoteContentReader.Read(new() { Content = content, ContentFormat = ScribDoc.Format });
        Assert.Equal(NoteContentStatus.Unreadable, result.Status); Assert.Null(result.Document);
    }

    [Fact]
    public void Checkboxes_split_across_runs_and_standalone_paragraphs_keep_their_state() => Sta(() =>
    {
        var p = new Paragraph(new Run("☑")); p.Inlines.Add(new Span(new Run(" Complete")));
        var flow = new FlowDocument(p); flow.Blocks.Add(new Paragraph(new Run("☐ Next")));
        var doc = Read(Stored(flow));
        Assert.Single(doc["content"]!.AsArray());
        Assert.Equal("taskList", ScribDoc.Text(doc["content"]![0]!["type"]));
        Assert.True(ScribDoc.Flag(doc["content"]![0]!["content"]![0]!["attrs"]!["checked"]));
        Assert.Equal("☑ Complete\n☐ Next", ScribDocText.Plain(doc));
    });

    [Fact]
    public void Theme_defaults_follow_the_theme_but_explicit_black_and_translucent_highlights_survive() => Sta(() =>
    {
        var color = Color.FromArgb(96, 70, 90, 240);
        var p = new Paragraph(new Run("Default") { Foreground = Brushes.White });
        p.Inlines.Add(new Run("Chosen") { Foreground = Brushes.Black, Background = new SolidColorBrush(color) });
        var doc = Read(Stored(new FlowDocument(p)));
        var text = ScribDoc.Serialize(doc);
        Assert.DoesNotContain("#FFFFFF", text); Assert.Contains("#000000", text); Assert.Contains("rgba(", text);
        var preview = ScribDocFlowBuilder.Build(doc);
        var runs = ((Paragraph)preview.Blocks.FirstBlock).Inlines.OfType<Run>().ToArray();
        Assert.Equal(color.A, Assert.IsType<SolidColorBrush>(runs[^1].Background).Color.A);
    });

    [Fact]
    public void Unmatched_pictures_gradients_and_invalid_metadata_stay_protected() => Sta(() =>
    {
        foreach (var flow in new[] {
            new FlowDocument(new Paragraph(new Run("Photo \uFFFC"))),
            new FlowDocument(new Paragraph(new Run("Gradient") { Foreground = new LinearGradientBrush(Colors.Blue, Colors.Red, 0) })) })
            Assert.Equal(NoteContentStatus.Unsupported, NoteContentReader.Read(Stored(flow)).Status);
        var list = new List(new ListItem(new Paragraph(new Run("Keep")))) { Margin = new Thickness(0) };
        Assert.Equal(NoteContentStatus.Unsupported, NoteContentReader.Read(Stored(new FlowDocument(list),
            metadata: [new(0, Guid.NewGuid(), Guid.NewGuid(), false)])).Status);
    });

    [Fact]
    public void Simplifying_keeps_every_word_but_drops_formatting_the_editor_cannot_hold() => Sta(() =>
    {
        var framed = new Paragraph(new Run("Framed")) { BorderThickness = new Thickness(1), Background = Brushes.Yellow };
        var semibold = new Paragraph(new Run("Semibold") { FontWeight = FontWeights.SemiBold });
        semibold.Inlines.Add(new Run(" gradient") { Foreground = new LinearGradientBrush(Colors.Blue, Colors.Red, 0) });
        semibold.Inlines.Add(new Floater(new Paragraph(new Run("aside"))));
        var table = new Table { Margin = new Thickness(20) }; var row = new TableRow(); row.Cells.Add(new TableCell(new Paragraph(new Run("Cell"))));
        var rows = new TableRowGroup(); rows.Rows.Add(row); table.RowGroups.Add(rows);
        var list = new List(new ListItem(new Paragraph(new Run("Boxed")))) { MarkerStyle = TextMarkerStyle.Box };
        var note = Stored(new FlowDocument(framed) { Blocks = { semibold, table, list } });
        var original = note.Content;

        Assert.Equal(NoteContentStatus.Unsupported, NoteContentReader.Read(note).Status);
        var result = LegacyNoteConverter.Convert(note, simplify: true);
        Assert.True(result.Status == NoteContentStatus.Ready, result.Reason);
        var doc = result.Document!;
        var text = ScribDocText.Plain(doc);
        foreach (var word in new[] { "Framed", "Semibold", "gradient", "aside", "Cell", "Boxed" }) Assert.Contains(word, text);
        var json = ScribDoc.Serialize(doc);
        Assert.Contains("\"bold\"", json);
        Assert.Contains("\"table\"", json);
        Assert.Contains("\"square\"", json);
        Assert.Equal(original, note.Content);
    });

    [Fact]
    public void Simplifying_never_drops_pictures() => Sta(() =>
    {
        var result = LegacyNoteConverter.Convert(Stored(new FlowDocument(new Paragraph(new Run("Photo ￼")))), simplify: true);
        Assert.Equal(NoteContentStatus.Unsupported, result.Status);
        Assert.Equal(LegacyNoteConverter.PicturesReason, result.Reason);
    });

    [Fact]
    public void Empty_paragraph_typography_survives_conversion_without_synthetic_text() => Sta(() =>
    {
        var paragraph = new Paragraph { FontFamily = new FontFamily("Georgia"), FontSize = 32, FontWeight = FontWeights.Bold, FontStyle = FontStyles.Italic };
        var note = Stored(new FlowDocument(paragraph));
        var original = note.Content;
        var doc = Read(note);
        Assert.Equal(original, note.Content);
        Assert.True(ScribDoc.TryParse(ScribDoc.Serialize(doc), out _));
        Assert.Equal("", ScribDocText.Plain(doc));
        Assert.Contains("emptyMarks", ScribDoc.Serialize(doc));
        var rebuilt = (Paragraph)ScribDocFlowBuilder.Build(doc, new FontFamily("Calibri"), 14).Blocks.FirstBlock;
        Assert.Equal("Georgia", rebuilt.FontFamily.Source);
        Assert.Equal(32, rebuilt.FontSize);
        Assert.Equal(FontWeights.Bold, rebuilt.FontWeight);
        Assert.Equal(FontStyles.Italic, rebuilt.FontStyle);
    });

    [Fact]
    public void Preview_cache_includes_the_encoding_not_only_the_content() => Sta(() =>
    {
        var note = new NoteDocument { Content = ScribDoc.Serialize(ScribDoc.FromPlainText("Readable text")) };
        note.CardPreview = NotePreviewService.Build(note);
        var oldHash = NotePreviewService.SourceHash(note);
        note.ContentFormat = ScribDoc.Format;
        Assert.NotEqual(oldHash, NotePreviewService.SourceHash(note));
        Assert.Equal("Readable text", NotePreviewService.Build(note).Text);
    });
}
