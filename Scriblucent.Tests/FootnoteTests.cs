using System.Text.Json.Nodes;
using Scriblucent.Services.WebEditor;

namespace Scriblucent.Tests;

public sealed class FootnoteTests
{
    private const string First = "00000000-0000-4000-8000-000000000001", Second = "00000000-0000-4000-8000-000000000002";
    private static string Ref(string id) => $$$"""{"type":"footnoteRef","attrs":{"id":"{{{id}}}"}}""";
    private static string Text(string text) => $$"""{"type":"text","text":"{{text}}"}""";
    private static string Line(params string[] inside) => $$"""{"type":"paragraph","content":[{{string.Join(',', inside)}}]}""";
    private static string Words(string id, string text) => $$$"""{"type":"footnote","attrs":{"id":"{{{id}}}"},"content":[{{{Line(Text(text))}}}]}""";
    private static string List(params string[] notes) => $$"""{"type":"footnotes","content":[{{string.Join(',', notes)}}]}""";
    private static string Note(params string[] blocks) => $$"""{"type":"doc","content":[{{string.Join(',', blocks)}}]}""";
    private static readonly string Two = Note(Line(Text("One"), Ref(First), Text(" and two"), Ref(Second), Text(".")), List(Words(First, "First words"), Words(Second, "Second {words}")));

    [Fact]
    public void The_list_is_a_notes_last_block_with_every_id_once()
    {
        Assert.True(ScribDoc.TryParse(Two, out _));
        Assert.False(ScribDoc.TryParse(Note(List(Words(First, "a"))), out _));
        Assert.False(ScribDoc.TryParse(Note(Line(Ref(First)), List(Words(First, "a")), Line(Text("after"))), out _));
        Assert.False(ScribDoc.TryParse(Note(Line(Ref(First)), List(Words(First, "a"), Words(First, "b"))), out _));
        Assert.False(ScribDoc.TryParse(Note(Line(Ref("no id"))), out _));
        Assert.False(ScribDoc.TryParse(Note($$"""{"type":"blockquote","content":[{{List(Words(First, "a"))}}]}"""), out _));
        Assert.Single(ScribDoc.Start(ScribDoc.Serialize(ScribDoc.Parse(Two)))!["content"]!.AsArray());
    }

    [Fact]
    public void Exported_text_has_numbers_in_brackets_and_the_words_at_the_end()
    {
        Assert.Equal("One[1] and two[2].\r\n---\r\n[1] First words\r\n[2] Second {words}", ScribDocText.Export(ScribDoc.Parse(Two)));
        // What cards and search read, and what AI reads, has the words without numbers among them.
        Assert.Equal("One and two.\nFirst words\nSecond {words}", ScribDocText.Plain(ScribDoc.Parse(Two)));
        Assert.DoesNotContain("1", ScribDocMarkdown.Write(ScribDoc.Parse(Two), ""));
        Assert.Contains("First words", ScribDocMarkdown.Write(ScribDoc.Parse(Two), ""));
    }

    [Fact]
    public void Word_gets_real_footnotes()
    {
        var rtf = RichTextWriter.Write(ScribDoc.Parse(Two), "", "Calibri", 14, 1, 48);
        Assert.Equal(2, rtf.Split(@"\footnote ").Length - 1);
        Assert.Contains(@"\ftnbj\pard", rtf);
        Assert.Matches(@"One\{\\super\\chftn\{\\footnote \\pard[^{}]*\{\\super\\chftn\} First words\}\} and two", rtf);
        Assert.Contains(@"Second \{words\}}}.\par", rtf);
        Assert.DoesNotContain("First words", rtf[(rtf.IndexOf("First words", StringComparison.Ordinal) + 1)..]);
        Assert.Equal(0, rtf.Replace(@"\\", "").Replace(@"\{", "").Replace(@"\}", "").Sum(c => c == '{' ? 1 : c == '}' ? -1 : 0));
    }

    [Fact]
    public void A_copied_piece_keeps_the_words_of_its_numbers()
    {
        var slice = new JsonObject { ["content"] = new JsonArray(JsonNode.Parse(Line(Text("One"), Ref(First)))), ["openStart"] = 1, ["openEnd"] = 1, ["footnotes"] = new JsonArray(JsonNode.Parse(Words(First, "First words"))) };
        var read = DocumentFragment.Read(DocumentFragment.Capture(slice, "").ToJsonString())["slice"]!.AsObject();
        Assert.True(JsonNode.DeepEquals(slice, read));
        var doc = DocumentFragment.Document(read);
        Assert.True(ScribDoc.TryParse(ScribDoc.Serialize(doc), out _));
        DocumentFragment.Keep(read, doc);
        Assert.True(JsonNode.DeepEquals(slice, read));
        slice["footnotes"]!.AsArray().Add(JsonNode.Parse(Words(First, "Twice")));
        Assert.Throws<System.IO.InvalidDataException>(() => DocumentFragment.Read(DocumentFragment.Capture(slice, "").ToJsonString()));
    }
}
