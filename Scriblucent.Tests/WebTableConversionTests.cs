using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using Scriblucent.Models;
using Scriblucent.Services;
using Scriblucent.Services.WebEditor;

namespace Scriblucent.Tests;

public class WebTableConversionTests
{
    private static void Sta(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() => { try { action(); } catch (Exception error) { failure = error; } });
        thread.SetApartmentState(ApartmentState.STA); thread.Start(); thread.Join();
        if (failure is not null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
    }

    private static NoteDocument Stored(FlowDocument flow, string format)
    {
        flow.FontFamily = new FontFamily("Calibri"); flow.FontSize = 14;
        using var stream = new MemoryStream();
        new TextRange(flow.ContentStart, flow.ContentEnd).Save(stream, format);
        return new NoteDocument { Content = Convert.ToBase64String(stream.ToArray()) };
    }

    private static JsonObject Read(NoteDocument note)
    {
        var result = NoteContentReader.Read(note);
        var diagnostic = result.Reason;
        if (result.Status != NoteContentStatus.Ready && LegacyNoteConverter.TryDecode(note.Content, out var bytes, out var format))
        {
            var flow = LegacyNoteConverter.Load(bytes, format);
            diagnostic += ": list gutters " + string.Join("; ", LegacyDocument.Lists(flow.Blocks).Select(list => $"padding {list.Padding}, margins {string.Join(',', list.ListItems.Select(item => item.Margin.ToString()))}"));
        }
        Assert.True(result.Status == NoteContentStatus.Ready, diagnostic);
        Assert.NotNull(result.Document);
        Assert.True(ScribDoc.TryParse(ScribDoc.Serialize(result.Document), out _));
        return result.Document;
    }

    [Theory]
    [InlineData("XamlPackage")]
    [InlineData("Rich Text Format")]
    public void Native_tables_keep_widths_header_shading_insets_and_rich_cell_content(string format) => Sta(() =>
    {
        var table = LegacyTableFixtures.Create(3, 2);
        table.Columns[0].Width = new GridLength(240); table.Columns[1].Width = new GridLength(130);
        var rows = NoteTableData.Rows(table);
        LegacyTableFixtures.ToggleHeader(table);
        var p = (Paragraph)rows[0].Cells[0].Blocks.FirstBlock;
        p.Inlines.Clear(); p.Inlines.Add(new Run("Heading"));
        p.Inlines.Add(new Run(" plain") { FontWeight = FontWeights.Normal });
        rows[1].Cells[0].Background = new SolidColorBrush(Color.FromArgb(55, 70, 170, 105));
        var body = (Paragraph)rows[1].Cells[0].Blocks.FirstBlock;
        body.TextAlignment = TextAlignment.Right; body.Inlines.Clear();
        body.Inlines.Add(new Run("Ąžuolas") { FontWeight = FontWeights.Bold, FontSize = 22 });
        rows[1].Cells[1].Blocks.Clear();
        rows[1].Cells[1].Blocks.Add(new Paragraph(new Hyperlink(new Run("site")) { NavigateUri = new Uri("https://example.com") }));
        rows[2].Cells[0].Blocks.Clear();
        rows[2].Cells[0].Blocks.Add(new System.Windows.Documents.List(new ListItem(new Paragraph(new Run("Item")) { Margin = new Thickness(0) }) { Margin = new Thickness(0) })
        { Margin = new Thickness(0), Padding = new Thickness(48, 0, 0, 0), MarkerStyle = TextMarkerStyle.Disc });
        var source = Stored(new FlowDocument(table), format); var original = source.Content;
        var doc = Read(source); var converted = doc["content"]![0]!.AsObject();
        Assert.True(ScribDocTables.TryRead(converted, out var grid));
        Assert.Equal(3, grid.Rows); Assert.Equal(2, grid.Columns);
        Assert.InRange(grid.Widths[0], 239, 241); Assert.InRange(grid.Widths[1], 129, 131);
        // RTF itself flattens the row's header metadata into cell/run formatting.
        Assert.Equal(format == DataFormats.XamlPackage ? "tableHeader" : "tableCell", ScribDoc.Text(converted["content"]![0]!["content"]![0]!["type"]));
        if (format == DataFormats.XamlPackage) Assert.Contains("fontWeight", ScribDoc.Serialize(doc));
        Assert.Equal("right", ScribDoc.Text(converted["content"]![1]!["content"]![0]!["content"]![0]!["attrs"]?["textAlign"]));
        var flow = ScribDocFlowBuilder.Build(doc, new FontFamily("Calibri"), 14);
        var rebuilt = (Table)flow.Blocks.FirstBlock;
        Assert.InRange(rebuilt.Columns[0].Width.Value, 239, 241);
        if (format == DataFormats.XamlPackage) Assert.True(LegacyTableFixtures.HasHeader(rebuilt));
        Assert.NotNull(NoteTableData.Rows(rebuilt)[1].Cells[0].Background);
        Assert.Contains("Ąžuolas", new TextRange(flow.ContentStart, flow.ContentEnd).Text);
        Assert.Equal(original, source.Content); Assert.Null(source.ContentFormat);
    });

    [Fact]
    public void Merged_and_nested_tables_keep_their_logical_grid_and_widths() => Sta(() =>
    {
        var table = LegacyTableFixtures.Create(2, 3); var rows = NoteTableData.Rows(table);
        rows[0].Cells.RemoveAt(1); rows[0].Cells[0].ColumnSpan = 2;
        ((Paragraph)rows[0].Cells[0].Blocks.FirstBlock).Inlines.Add(new Run("Span"));
        var nested = LegacyTableFixtures.Create(1, 2); nested.Columns[0].Width = new GridLength(80);
        rows[1].Cells[1].Blocks.Add(nested);
        var doc = Read(Stored(new FlowDocument(table), DataFormats.XamlPackage));
        Assert.True(ScribDocTables.TryRead(doc["content"]![0]!.AsObject(), out var grid));
        Assert.Equal(3, grid.Columns); Assert.Equal(5, grid.Cells.Count);
        Assert.Equal(2, grid.Cells[0].ColumnSpan);
        var flow = ScribDocFlowBuilder.Build(doc);
        var rebuilt = (Table)flow.Blocks.FirstBlock;
        Assert.Equal(3, rebuilt.Columns.Count); Assert.Equal(2, NoteTableData.Rows(rebuilt)[0].Cells[0].ColumnSpan);
        Assert.Single(LegacyTableFixtures.EnumerateCells(rebuilt));
    });

    [Fact]
    public void Rowspan_occupancy_allows_empty_covered_rows_but_rejects_overlaps_holes_and_conflicting_widths()
    {
        JsonObject Cell(int rs = 1, int cs = 1, double width = 160) => new()
        {
            ["type"] = "tableCell", ["attrs"] = new JsonObject { ["rowspan"] = rs, ["colspan"] = cs,
                ["colwidth"] = new JsonArray(Enumerable.Repeat(width, cs).Select(w => (JsonNode?)JsonValue.Create(w)).ToArray()) },
            ["content"] = new JsonArray(ScribDoc.Paragraph("X"))
        };
        JsonObject Row(params JsonNode[] cells) => new() { ["type"] = "tableRow", ["content"] = new JsonArray(cells) };
        JsonObject Table(params JsonNode[] rows) => new() { ["type"] = "table", ["content"] = new JsonArray(rows) };
        var valid = Table(Row(Cell(2)), Row());
        Assert.True(ScribDoc.TryParse(ScribDoc.Serialize(ScribDoc.Doc([valid])), out _));
        foreach (var invalid in new[] { Table(Row(Cell(3)), Row()), Table(Row(Cell(), Cell()), Row(Cell())),
            Table(Row(Cell(width: 100)), Row(Cell(width: 200))), Table(Row(Cell(cs: 2)), Row(Cell())) })
            Assert.False(ScribDoc.TryParse(ScribDoc.Serialize(ScribDoc.Doc([invalid])), out _));
    }

    [Fact]
    public void Missing_or_star_columns_use_native_default_and_round_trip_preferred_widths() => Sta(() =>
    {
        var table = LegacyTableFixtures.Create(2, 2);
        table.Columns[0].Width = new GridLength(1, GridUnitType.Star); table.Columns.RemoveAt(1);
        var doc = Read(Stored(new FlowDocument(table), DataFormats.XamlPackage));
        var flow = ScribDocFlowBuilder.Build(doc); var rebuilt = (Table)flow.Blocks.FirstBlock;
        Assert.Equal(new[] { 160d, 160d }, rebuilt.Columns.Select(c => c.Width.Value));
    });

    [Fact]
    public void Rgb_and_alpha_shading_survive_native_rendering() => Sta(() =>
    {
        var json = """{"type":"doc","content":[{"type":"table","content":[{"type":"tableRow","content":[{"type":"tableCell","attrs":{"colwidth":[210],"shading":"rgb(80, 140, 230)","borderColor":"rgba(80,80,80,0.5)"},"content":[{"type":"paragraph"}]}]}]}]}""";
        Assert.True(ScribDoc.TryParse(json, out var doc));
        var table = (Table)ScribDocFlowBuilder.Build(doc!).Blocks.FirstBlock;
        var cell = NoteTableData.Rows(table)[0].Cells[0];
        Assert.Equal(Color.FromRgb(80, 140, 230), ((SolidColorBrush)cell.Background).Color);
        Assert.Equal(128, ((SolidColorBrush)cell.BorderBrush).Color.A);
    });

    /// <summary>Whole rows joined into one cell: the second row has no cells of its own, and the page leaves its content out.</summary>
    [Theory]
    [InlineData("{\"type\":\"tableRow\"}")]
    [InlineData("{\"type\":\"tableRow\",\"content\":[]}")]
    public void Whole_rows_joined_into_one_cell_stay_a_table(string empty) => Sta(() =>
    {
        var json = $$"""{"type":"doc","content":[{"type":"table","content":[{"type":"tableRow","content":[{"type":"tableCell","attrs":{"colspan":2,"rowspan":2,"colwidth":[160,90]},"content":[{"type":"paragraph","content":[{"type":"text","text":"joined"}]}]}]},{{empty}},{"type":"tableRow","content":[{"type":"tableCell","content":[{"type":"paragraph"}]},{"type":"tableCell","content":[{"type":"paragraph"}]}]}]}]}""";
        Assert.True(ScribDoc.TryParse(json, out var doc));
        Assert.True(ScribDocTables.TryRead(doc!["content"]![0]!.AsObject(), out var grid));
        Assert.Equal((3, 2), (grid.Rows, grid.Columns));
        var table = (Table)ScribDocFlowBuilder.Build(doc).Blocks.FirstBlock;
        Assert.Equal(new[] { 1, 0, 2 }, NoteTableData.Rows(table).Select(row => row.Cells.Count));
    });

    /// <summary>A card draws a filled cell's words so they read on the fill, whatever the theme; a tint leaves them the note's.</summary>
    [Theory]
    [InlineData("#00b0f0", "#FF000000")]
    [InlineData("rgb(0, 0, 90)", "#FFFFFFFF")]
    [InlineData("rgba(80,140,230,0.216)", null)]
    public void Words_read_on_a_filled_cell(string shading, string? expected) => Sta(() =>
    {
        var json = $$"""{"type":"doc","content":[{"type":"table","content":[{"type":"tableRow","content":[{"type":"tableCell","attrs":{"shading":"{{shading}}"},"content":[{"type":"paragraph"}]}]}]}]}""";
        Assert.True(ScribDoc.TryParse(json, out var doc));
        var cell = NoteTableData.Rows((Table)ScribDocFlowBuilder.Build(doc!).Blocks.FirstBlock)[0].Cells[0];
        Assert.Equal(expected, cell.ReadLocalValue(TextElement.ForegroundProperty) is SolidColorBrush own ? own.Color.ToString() : null);
    });

    [Fact]
    public void Table_with_images_or_unsupported_table_spacing_stays_on_legacy_path() => Sta(() =>
    {
        var table = LegacyTableFixtures.Create(2, 2); table.Margin = new Thickness(24, 0, 0, 0);
        Assert.Equal(NoteContentStatus.Unsupported, NoteContentReader.Read(Stored(new FlowDocument(table), DataFormats.XamlPackage)).Status);
        var picture = Stored(new FlowDocument(LegacyTableFixtures.Create(1, 1)), DataFormats.XamlPackage); picture.Images = [new()];
        Assert.Equal(NoteContentStatus.Unsupported, NoteContentReader.Read(picture).Status);
    });
}
