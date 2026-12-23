using System.Text.Json.Nodes;
using Scriblucent.Models;
using Scriblucent.Services.WebEditor;
using Xunit;

namespace Scriblucent.Tests;

/// <summary>Notes as Word reads them (copying and the RTF export).</summary>
public class RichTextWriterTests
{
    private static JsonObject Node(string type, string attrs, params JsonNode[] content)
        => new() { ["type"] = type, ["attrs"] = JsonNode.Parse(attrs), ["content"] = new JsonArray(content) };
    private static JsonObject Text(string text, string marks = "[]") => new() { ["type"] = "text", ["text"] = text, ["marks"] = JsonNode.Parse(marks) };
    private static JsonObject Line(string text) => Node("paragraph", "{}", Text(text));
    private static JsonObject Item(params JsonNode[] content) => Node("listItem", "{}", content);

    private static async Task<string> Write(params JsonNode[] blocks)
    {
        var rtf = await PortableRichText.CreateAsync(ScribDoc.Doc(blocks), new NoteDocument { FontFamily = "Calibri", FontSize = 14, IndentSize = 48 }, "");
        Assert.All(rtf, letter => Assert.True(letter < 128));
        var depth = 0;
        for (var i = 0; i < rtf.Length; i++)
        {
            if (rtf[i] == '\\') { i++; continue; }
            depth += rtf[i] == '{' ? 1 : rtf[i] == '}' ? -1 : 0;
            Assert.True(depth > 0 || i == rtf.Length - 1);
        }
        Assert.Equal(0, depth);
        return rtf;
    }

    private static string ReadBack(string rtf)
    {
        var read = LegacyNoteConverter.Convert(new NoteDocument { Content = Convert.ToBase64String(System.Text.Encoding.ASCII.GetBytes(rtf)) });
        return ScribDocText.Plain(read.Document!);
    }

    [Fact]
    public async Task Text_survives_whatever_letters_it_has()
    {
        const string text = "ąčę {braces} \\slash — € 漢字 😀";
        Assert.Contains(text, ReadBack(await Write(Line(text))));
    }

    [Fact]
    public async Task Marks_are_written_on_their_own_text()
    {
        var rtf = await Write(Node("paragraph", "{}", Text("plain "), Text("strong", """[{"type":"bold"}]"""), Text("low", """[{"type":"subscript"}]"""),
            Text("there", """[{"type":"link","attrs":{"href":"https://example.com/a"}}]""")));
        Assert.Contains(@"plain {\b strong}{\sub low}", rtf);
        Assert.Contains(@"HYPERLINK ""https://example.com/a""", rtf);
    }

    [Fact]
    public async Task Nested_lists_step_in_and_keep_their_numbering()
    {
        var rtf = await Write(Node("bulletList", "{}", Item(Line("outer"), Node("orderedList", """{"start":3,"listStyle":"lowerAlpha"}""", Item(Line("inner")), Item(Line("next")))), Item(Line("last"))));
        Assert.Contains(@"\ls1\ilvl0\jclisttab\tx720\li720\fi-360", rtf);
        Assert.Contains(@"{\listtext c.\tab}\ls1\ilvl1\jclisttab\tx1440\li1440\fi-360", rtf);
        Assert.Contains(@"{\listtext d.\tab}", rtf);
        Assert.Contains(@"\levelnfc4\levelnfcn4\leveljc0\leveljcn0\levelfollow0\levelstartat3", rtf);
    }

    [Fact]
    public async Task Checkboxes_are_text_and_not_numbers()
    {
        var rtf = await Write(Node("taskList", "{}", Node("taskItem", """{"checked":true}""", Line("done")), Node("taskItem", """{"checked":false}""", Line("open"))));
        Assert.DoesNotContain(@"\ls1", rtf);
        var text = ReadBack(rtf);
        Assert.Contains("☑ done", text);
        Assert.Contains("☐ open", text);
    }

    [Fact]
    public async Task Tables_keep_merged_and_nested_cells()
    {
        var inner = Node("table", "{}", Node("tableRow", "{}", Node("tableCell", "{}", Line("in1")), Node("tableCell", "{}", Line("in2"))));
        var rtf = await Write(Node("table", "{}",
            Node("tableRow", "{}", Node("tableCell", """{"rowspan":2}""", Line("tall")), Node("tableCell", "{}", Line("beside"))),
            Node("tableRow", "{}", Node("tableCell", "{}", Line("host"), inner))));
        Assert.Contains(@"\clvmgf", rtf);
        Assert.Contains(@"\clvmrg", rtf);
        Assert.Equal(2, rtf.Split(@"\nestcell").Length - 1);
        // Two rows of two cells: the joined cell counts in both, and the host ends after its table.
        Assert.Equal(2, rtf.Split(@"\row").Length - 1);
        Assert.Equal(4, rtf.Split(@"\cell" + "\n").Length - 1);
        foreach (var word in new[] { "tall", "beside", "host", "in1", "in2" }) Assert.Contains(word, rtf);
    }

    [Fact]
    public async Task Code_keeps_its_lines_and_a_missing_picture_says_so()
    {
        Assert.Contains(@"one\line two", await Write(Node("codeBlock", "{}", Text("one\ntwo"))));
        var rtf = await Write(Node("paragraph", "{}", Node("image", """{"mediaId":"11111111-1111-1111-1111-111111111111","src":"gone.png"}""")));
        Assert.DoesNotContain(@"\pict", rtf);
        Assert.Contains("[", rtf);
    }
}
