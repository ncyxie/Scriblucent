using System.Text.Json.Nodes;
using Scriblucent.Models;
using Scriblucent.Services;
using Scriblucent.Services.WebEditor;

namespace Scriblucent.Tests;

public sealed class ShownNoteTests
{
    private static readonly Guid Other = Guid.Parse("00000000-0000-4000-8000-0000000000aa");
    private const string Block = "00000000-0000-4000-8000-000000000011", Foot = "00000000-0000-4000-8000-000000000021";
    private static JsonObject Text(string text) => new() { ["type"] = "text", ["text"] = text };
    private static JsonObject Line(params JsonObject[] inside) => new() { ["type"] = "paragraph", ["content"] = new JsonArray(inside) };
    private static JsonObject Heading(string text, int level) => new() { ["type"] = "heading", ["attrs"] = new JsonObject { ["level"] = level }, ["content"] = new JsonArray(Text(text)) };
    private static JsonObject Ref(string id) => new() { ["type"] = "footnoteRef", ["attrs"] = new JsonObject { ["id"] = id } };
    private static JsonObject Words(string id, string text) => new() { ["type"] = "footnotes", ["content"] = new JsonArray(new JsonObject { ["type"] = "footnote", ["attrs"] = new JsonObject { ["id"] = id }, ["content"] = new JsonArray(Line(Text(text))) }) };
    private static JsonObject Shows(object? part = null)
    {
        var attrs = new JsonObject { ["note"] = Other.ToString(), ["title"] = "Definitions" };
        foreach (var (name, value) in System.Text.Json.JsonSerializer.SerializeToNode(part ?? new { })!.AsObject()) attrs[name] = value?.DeepClone();
        return new() { ["type"] = ScribDocEmbeds.Type, ["attrs"] = attrs };
    }
    private static JsonObject Part(object? part = null) => (JsonObject)Shows(part)["attrs"]!;
    private static JsonObject Source()
    {
        var marked = Line(Text("One block")); marked["attrs"] = new JsonObject { ["blockId"] = Block };
        return ScribDoc.Doc([Line(Text("Start")), Heading("Water", 1), Line(Text("Wet"), Ref(Foot)), Heading("Sea", 2), Line(Text("Salt")), Heading("Fire", 1), marked, Words(Foot, "Very")]);
    }
    private static string Said(JsonArray? blocks) => string.Join("|", blocks!.OfType<JsonObject>().Select(block => string.Concat(ScribDoc.Descendants(block).Select(n => ScribDoc.Text(n["text"])))));

    [Theory]
    [InlineData(null, 0, 0, "Start|Water|Wet|Sea|Salt|Fire|One block|Very")]
    [InlineData("Water", 0, 3, "Water|Wet|Sea|Salt|Very")]
    [InlineData("Sea", 1, 3, "Sea|Salt")]
    [InlineData("Sea", 7, 9, "Sea|Salt")]
    [InlineData("Ocean", 1, 3, "Sea|Salt")] // Reworded: as many headings as before.
    [InlineData("Ocean", 1, 4, null)]
    public void A_part_is_a_heading_with_all_under_it(string? heading, int nth, int of, string? expected)
    {
        var taken = ScribDocEmbeds.Take(Source(), Part(new { heading, nth, of }), int.MaxValue, out var rest);
        Assert.False(rest);
        if (expected is null) { Assert.Null(taken); return; }
        Assert.Equal(expected, Said(taken));
        Assert.True(ScribDoc.TryParse(ScribDoc.Serialize(ScribDoc.Doc(taken!.Select(block => (JsonObject)block!.DeepClone()).ToArray())), out _));
    }

    [Fact]
    public void A_block_is_found_by_its_id_and_a_long_note_stops_early()
    {
        Assert.Equal("One block", Said(ScribDocEmbeds.Take(Source(), Part(new { block = Block.ToUpperInvariant() }), int.MaxValue, out _)));
        Assert.Null(ScribDocEmbeds.Take(Source(), Part(new { block = Foot }), int.MaxValue, out _));
        Assert.Equal("Start", Said(ScribDocEmbeds.Take(Source(), Part(), 1, out var rest)));
        Assert.True(rest);
    }

    [Fact]
    public void The_page_is_told_what_there_is_or_why_there_is_nothing()
    {
        string? Why(string? title, JsonObject? doc, object? part = null, bool own = false) => ScribDoc.Text(EmbeddedNotes.Shown(title, doc, Part(part), own, 1000)["why"]);
        Assert.Null(Why("Definitions", Source()));
        Assert.Equal("missing", Why(null, null));
        Assert.Equal("unreadable", Why("Definitions", null));
        Assert.Equal("self", Why("Definitions", Source(), own: true));
        Assert.Null(Why("Definitions", Source(), new { heading = "Sea", nth = 1, of = 3 }, own: true));
        Assert.Equal("part", Why("Definitions", Source(), new { heading = "Air" }));
        Assert.Equal("empty", Why("Definitions", ScribDoc.Doc([Line()])));
        var shown = EmbeddedNotes.Shown("Definitions", Source(), Part(), false, 1000);
        Assert.Equal(["Water", "Sea", "Fire"], shown["headings"]!.AsArray().Select(part => ScribDoc.Text(part!["heading"])));
        Assert.Equal(ScribDoc.Text(shown["have"]), ScribDoc.Text(EmbeddedNotes.Shown("Definitions", Source(), Part(), false, 1000)["have"]));
        Assert.NotEqual(ScribDoc.Text(shown["have"]), ScribDoc.Text(EmbeddedNotes.Shown("Terms", Source(), Part(), false, 1000)["have"]));
    }

    [Fact]
    public void Files_for_other_programs_have_its_text_under_its_name()
    {
        var third = Shows(); third["attrs"]!["title"] = "Third";
        var source = ScribDoc.Doc([Line(Text("Osmosis"), Ref(Foot)), third, Words(Foot, "Slow")]);
        var own = "00000000-0000-4000-8000-000000000031";
        var doc = ScribDoc.Doc([Line(Text("Before")), Shows(), Line(Text("After"), Ref(own)), Words(own, "Mine")]);
        var filled = ScribDocEmbeds.Filled(doc, id => id == Other ? ("Terms", source) : null);
        Assert.Equal("Before\r\nTerms\r\nOsmosis[1]\r\nThird\r\nAfter[2]\r\n---\r\n[1] Slow\r\n[2] Mine", ScribDocText.Export(filled));
        Assert.True(ScribDoc.TryParse(ScribDoc.Serialize(filled), out _));
        Assert.Equal("Before\r\nDefinitions\r\nAfter[1]\r\n---\r\n[1] Mine", ScribDocText.Export(ScribDocEmbeds.Filled(doc, _ => null)));
        // Cards and search have its name, AI nothing.
        Assert.Contains("[Definitions]", ScribDocText.Plain(doc));
        Assert.DoesNotContain("Definitions", ScribDocMarkdown.Write(doc, ""));
    }

    [Fact]
    public void Only_a_note_with_a_real_id_is_stored()
    {
        Assert.True(ScribDoc.TryParse(ScribDoc.Serialize(ScribDoc.Doc([Shows(new { block = Block })])), out _));
        Assert.False(ScribDoc.TryParse(ScribDoc.Serialize(ScribDoc.Doc([Shows(new { note = "x" })])), out _));
        Assert.False(ScribDoc.TryParse(ScribDoc.Serialize(ScribDoc.Doc([Shows(new { block = "x" })])), out _));
        Assert.False(ScribDoc.TryParse(ScribDoc.Serialize(ScribDoc.Doc([Shows(new { more = 1 })])), out _));
    }

    [Fact]
    public void Copied_with_the_note_it_shows_it_shows_the_copy()
    {
        var shown = new NoteDocument { Id = Other, Title = "Definitions", ContentFormat = ScribDoc.Format, Content = ScribDoc.Serialize(ScribDoc.Doc([Line(Text("a"))])) };
        var note = new NoteDocument { Title = "Cells", ContentFormat = ScribDoc.Format, Content = ScribDoc.Serialize(ScribDoc.Doc([Shows()])) };
        Guid To(IReadOnlyList<NoteDocument> copies) => ScribDocEmbeds.Note((JsonObject)ScribDoc.Parse(copies[0].Content)["content"]![0]!);
        var both = NoteBranchCopy.Copy([note, shown]);
        Assert.Equal(both[1].Id, To(both));
        Assert.Equal(Other, To(NoteBranchCopy.Copy([note])));
    }
}
