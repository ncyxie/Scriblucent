using System.Text.Json.Nodes;
using Scriblucent.Services.WebEditor;

namespace Scriblucent.Tests;

public class ScribDocTests
{
    [Fact]
    public void Serialize_sorts_keys_so_equal_documents_store_identically()
    {
        var a = JsonNode.Parse("""{"type":"doc","content":[{"type":"paragraph","attrs":{"z":1,"a":2},"content":[{"text":"hi","type":"text"}]}]}""")!;
        var b = JsonNode.Parse("""{"content":[{"content":[{"type":"text","text":"hi"}],"attrs":{"a":2,"z":1},"type":"paragraph"}],"type":"doc"}""")!;
        Assert.Equal(ScribDoc.Serialize(a), ScribDoc.Serialize(b));
        Assert.Equal("""{"content":[{"attrs":{"a":2,"z":1},"content":[{"text":"hi","type":"text"}],"type":"paragraph"}],"type":"doc"}""", ScribDoc.Serialize(a));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not json")]
    [InlineData("""{"type":"paragraph"}""")]
    [InlineData("[1,2]")]
    public void Unreadable_content_parses_as_an_empty_document(string? content)
        => Assert.Equal(ScribDoc.Serialize(ScribDoc.Empty()), ScribDoc.Serialize(ScribDoc.Parse(content)));

    [Fact]
    public void Plain_text_becomes_one_paragraph_per_line_and_reads_back_unchanged()
    {
        const string text = "First line\r\n\r\nThird {braces} line\nlast";
        var doc = ScribDoc.FromPlainText(text);
        Assert.Equal(4, ((JsonArray)doc["content"]!).Count);
        Assert.Equal("First line\n\nThird {braces} line\nlast", ScribDocText.Plain(ScribDoc.Parse(ScribDoc.Serialize(doc))));
    }

    // The former shaping also collapses the tabs between table cells into single spaces.
    [Fact]
    public void Ai_text_matches_the_former_editor_shaping()
    {
        var doc = (JsonObject)JsonNode.Parse("""
        {"type":"doc","content":[
          {"type":"paragraph","content":[{"type":"text","text":"Intro  with   "},{"type":"text","text":"site","marks":[{"type":"link","attrs":{"href":"https://example.com"}}]},{"type":"text","text":" end"}]},
          {"type":"bulletList","content":[
            {"type":"listItem","content":[{"type":"paragraph","content":[{"type":"text","text":"one"}]},
              {"type":"orderedList","attrs":{"listStyle":"lowerAlpha","start":2},"content":[
                {"type":"listItem","content":[{"type":"paragraph","content":[{"type":"text","text":"nested"}]}]}]}]},
            {"type":"listItem","content":[{"type":"paragraph","content":[{"type":"text","text":"two"}]}]}]},
          {"type":"taskList","content":[{"type":"taskItem","attrs":{"checked":true},"content":[{"type":"paragraph","content":[{"type":"text","text":"done"}]}]}]},
          {"type":"paragraph"},{"type":"paragraph"},{"type":"paragraph"},
          {"type":"table","content":[
            {"type":"tableRow","content":[{"type":"tableCell","content":[{"type":"paragraph","content":[{"type":"text","text":"A"}]}]},{"type":"tableCell","content":[{"type":"paragraph","content":[{"type":"text","text":"B\tx"}]}]}]},
            {"type":"tableRow","content":[{"type":"tableCell","content":[{"type":"paragraph","content":[{"type":"text","text":"1"}]}]},{"type":"tableCell","content":[{"type":"paragraph","content":[{"type":"image","attrs":{"wrap":"inline"}},{"type":"text","text":"2"}]}]}]}]}
        ]}
        """)!;
        Assert.Equal(
            "Intro with site (https://example.com) end\n• one\n  b. nested\n\n• two\n\n☑ done\n\nA B x\n--- ---\n1 2",
            ScribDocText.Ai(doc));
    }

    [Fact]
    public void Plain_text_keeps_picture_slots_for_card_previews()
    {
        var doc = (JsonObject)JsonNode.Parse("""
        {"type":"doc","content":[
          {"type":"paragraph","content":[{"type":"text","text":"before "},{"type":"image","attrs":{"wrap":"inline"}},{"type":"text","text":" after"},{"type":"hardBreak"},{"type":"text","text":"next"}]},
          {"type":"image","attrs":{"wrap":"topBottom"}},
          {"type":"orderedList","content":[{"type":"listItem","content":[{"type":"paragraph"}]}]}
        ]}
        """)!;
        Assert.Equal("before ￼ after\nnext\n￼\n1. ", ScribDocText.Plain(doc));
    }
}
