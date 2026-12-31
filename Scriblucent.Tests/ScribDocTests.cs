using System.Text.Json.Nodes;
using Scriblucent.Models;
using Scriblucent.Services;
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

    [Theory]
    [InlineData(@"a \ud83e b", "a \uFFFD b")]
    [InlineData(@"\uDD2C\uD83E\n", "\uFFFD\uFFFD\n")]
    [InlineData(@"\ud83e\udd2c \ud83e\ud83e\udd2c", "🤬 \uFFFD🤬")]
    [InlineData(@"C:\\udder \u0105 🤬", "C:\\udder ą 🤬")]
    public void Half_a_character_does_not_keep_the_rest_from_being_read(string written, string read)
        => Assert.Equal(read, JsonNode.Parse(ScribDoc.WithoutHalves($"[\"{written}\"]"))![0]!.GetValue<string>());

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
    public void AI_reads_lists_and_tables_as_Markdown_without_addresses_and_pictures()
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
            "# Title\n\nIntro with site end\n- one\n  2. nested\n- two\n- done\n\n| A | B x |\n|---|---|\n| 1 | 2 |",
            ScribDocMarkdown.Write(doc, "Title"));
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

public class WebEditorClipboardTests
{
    [Fact]
    public void Clipboard_html_offsets_are_utf8_bytes()
    {
        const string fragment = "<p>Ąžuolas <b>ir</b> šaltinis – ✓</p>";
        var payload = Scriblucent.Services.WebEditor.ClipboardHtml.Wrap(fragment);
        var bytes = System.Text.Encoding.UTF8.GetBytes(payload);
        int Offset(string name) => int.Parse(System.Text.RegularExpressions.Regex.Match(payload, name + @":(\d+)").Groups[1].Value);
        Assert.Equal(fragment, System.Text.Encoding.UTF8.GetString(bytes, Offset("StartFragment"), Offset("EndFragment") - Offset("StartFragment")));
        Assert.Equal(bytes.Length, Offset("EndHTML"));
        Assert.StartsWith("<html>", System.Text.Encoding.UTF8.GetString(bytes, Offset("StartHTML"), 6));
        Assert.StartsWith("<html>", Scriblucent.Services.WebEditor.ClipboardHtml.Page(payload));
    }

    /// <summary>A clipboard another program has open: the format is there, but reads as nothing or as empty at first.</summary>
    private sealed class BusyClipboard(int busy, object? meanwhile = null) : System.Windows.IDataObject
    {
        public object? GetData(string format, bool autoConvert) => busy-- > 0 ? meanwhile : "there";
        public object? GetData(string format) => GetData(format, true);
        public object? GetData(Type format) => GetData(format.FullName!, true);
        public bool GetDataPresent(string format, bool autoConvert) => format != "missing";
        public bool GetDataPresent(string format) => GetDataPresent(format, true);
        public bool GetDataPresent(Type format) => true;
        public string[] GetFormats(bool autoConvert) => [];
        public string[] GetFormats() => [];
        public void SetData(object data) { }
        public void SetData(string format, object data) { }
        public void SetData(Type format, object data) { }
        public void SetData(string format, object data, bool autoConvert) { }
    }

    [Fact]
    public void Clipboard_format_is_read_again_while_another_program_holds_it()
    {
        Assert.Equal("there", Scriblucent.Services.EditorPaste.Read(new BusyClipboard(3), "HTML Format"));
        Assert.Equal("there", Scriblucent.Services.EditorPaste.Read(new BusyClipboard(3, ""), "HTML Format"));
        Assert.Null(Scriblucent.Services.EditorPaste.Read(new BusyClipboard(0), "missing"));
        Assert.Null(Scriblucent.Services.EditorPaste.Read(new BusyClipboard(1000), "HTML Format"));
    }

    [Fact]
    public void Clipboard_page_is_what_follows_the_header()
        => Assert.Equal("<html><body class=\"a\"><p>x</p></body></html>", Scriblucent.Services.WebEditor.ClipboardHtml.Page("Version:1.0\r\n<html><body class=\"a\"><p>x</p></body></html>"));

    [Fact]
    public void Text_export_uses_tabs_for_depth_and_crlf()
    {
        var doc = (System.Text.Json.Nodes.JsonObject)System.Text.Json.Nodes.JsonNode.Parse("""
        {"type":"doc","content":[
          {"type":"paragraph","content":[{"type":"text","text":"Plan"}]},
          {"type":"bulletList","content":[{"type":"listItem","content":[{"type":"paragraph","content":[{"type":"text","text":"one"}]},
            {"type":"orderedList","content":[{"type":"listItem","content":[{"type":"paragraph","content":[{"type":"text","text":"sub"}]}]}]}]}]}
        ]}
        """)!;
        Assert.Equal("Plan\r\n• one\r\n\t1. sub", Scriblucent.Services.WebEditor.ScribDocText.Export(doc));
    }
}

public class ScribDocStyleTests
{
    private static System.Text.Json.Nodes.JsonObject StyledDoc() => (System.Text.Json.Nodes.JsonObject)System.Text.Json.Nodes.JsonNode.Parse("""
    {"type":"doc","content":[
      {"type":"heading","attrs":{"level":2},"content":[{"type":"text","text":"Title"}]},
      {"type":"blockquote","content":[{"type":"paragraph","content":[{"type":"text","text":"Said"}]}]},
      {"type":"codeBlock","content":[{"type":"text","text":"a = 1\nb = 2"}]},
      {"type":"horizontalRule"},
      {"type":"paragraph","content":[{"type":"text","text":"x","marks":[{"type":"code"}]}]}
    ]}
    """)!;

    [Fact]
    public void Plain_text_keeps_headings_quotes_code_and_dividers()
        => Assert.Equal("Title\nSaid\na = 1\nb = 2\n---\nx", ScribDocText.Plain(StyledDoc()));

    [Fact]
    public void Print_and_previews_keep_every_block() => Sta(() =>
    {
        var flow = ScribDocFlowBuilder.Build(StyledDoc(), new System.Windows.Media.FontFamily("Calibri"), 14, 1.15);
        var text = new System.Windows.Documents.TextRange(flow.ContentStart, flow.ContentEnd).Text;
        Assert.Contains("Title", text);
        Assert.Contains("Said", text);
        Assert.Contains("a = 1", text);
        var heading = (System.Windows.Documents.Paragraph)flow.Blocks.FirstBlock;
        Assert.Equal(System.Windows.FontWeights.Bold, heading.FontWeight);
        Assert.True(heading.FontSize > 18);
        Assert.IsType<System.Windows.Documents.Section>(flow.Blocks.ElementAt(1));
    });

    private const string Id = "11111111-1111-1111-1111-111111111111";

    [Theory]
    [InlineData("""{"type":"paragraph"}""", true)]
    [InlineData("""{"type":"paragraph","content":null,"attrs":null}""", true)]
    [InlineData("""{"type":"mystery"}""", false)]
    [InlineData("""{"type":"paragraph","extra":1}""", false)]
    [InlineData("""{"type":"paragraph","attrs":{"mystery":1}}""", false)]
    [InlineData("""{"type":"paragraph","type":"paragraph"}""", false)]
    [InlineData("""{"type":"paragraph","content":[{"type":"text","text":""}]}""", false)]
    [InlineData("""{"type":"paragraph","content":[{"type":"paragraph"}]}""", false)]
    [InlineData("""{"type":"paragraph","content":[{"type":"text","text":"a","marks":[{"type":"mystery"}]}]}""", false)]
    [InlineData("""{"type":"paragraph","attrs":{"blockId":"not an id"}}""", false)]
    [InlineData("""{"type":"paragraph","attrs":{"blockId":"ID"}}""", true)]
    [InlineData("""{"type":"paragraph","attrs":{"blockId":"ID"}},{"type":"paragraph","attrs":{"blockId":"ID"}}""", false)]
    [InlineData("""{"type":"bulletList","content":[{"type":"paragraph"}]}""", false)]
    [InlineData("""{"type":"toggle","content":[{"type":"toggleTitle"},{"type":"toggleBody","content":[{"type":"paragraph"}]}]}""", true)]
    [InlineData("""{"type":"toggle","content":[{"type":"toggleBody","content":[{"type":"paragraph"}]},{"type":"toggleTitle"}]}""", false)]
    public void Only_a_note_the_editor_can_hold_is_accepted(string blocks, bool accepted)
        => Assert.Equal(accepted, ScribDoc.TryParse($$"""{"type":"doc","content":[{{blocks.Replace("ID", Id)}}]}""", out _));

    [Fact]
    public void Nesting_past_the_limit_is_refused()
    {
        static string Nested(int depth) => depth == 0 ? """{"type":"paragraph"}""" : $$"""{"type":"blockquote","content":[{{Nested(depth - 1)}}]}""";
        Assert.True(ScribDoc.TryParse($$"""{"type":"doc","content":[{{Nested(20)}}]}""", out _));
        Assert.False(ScribDoc.TryParse($$"""{"type":"doc","content":[{{Nested(70)}}]}""", out _));
    }

    [Fact]
    public void A_note_naming_a_file_is_never_taken_for_one_without()
    {
        var file = Id.Replace("-", "") + ".png";
        JsonObject[] naming =
        [
            new() { ["type"] = "attachment", ["attrs"] = new JsonObject { ["mediaId"] = Id, ["src"] = file } },
            new() { ["type"] = "callout", ["attrs"] = new JsonObject { ["iconSrc"] = file }, ["content"] = new JsonArray(new JsonObject { ["type"] = "paragraph" }) },
            new() { ["type"] = "paragraph", ["content"] = new JsonArray(new JsonObject { ["type"] = "image", ["attrs"] = new JsonObject { ["mediaId"] = Id, ["src"] = file } }) }
        ];
        foreach (var block in naming) Assert.True(ScribDocFiles.MayHave(ScribDoc.Serialize(ScribDoc.Doc([block]))));
        Assert.False(ScribDocFiles.MayHave(ScribDoc.Serialize(ScribDoc.FromPlainText("Only text"))));
    }

    [Fact]
    public void A_long_note_gives_its_first_blocks_unchanged()
    {
        var whole = ScribDoc.FromPlainText(string.Join("\n", Enumerable.Range(0, 3000).Select(i => $"line {i} ąčę \U0001F600")));
        var start = ScribDoc.Start(ScribDoc.Serialize(whole))!;
        var blocks = start["content"]!.AsArray();
        Assert.Equal(200, blocks.Count);
        for (var i = 0; i < blocks.Count; i++) Assert.Equal(ScribDoc.Serialize(whole["content"]![i]!), ScribDoc.Serialize(blocks[i]!));
        // Cut by length in the middle of a block, or of one letter: only whole blocks are given.
        var wide = ScribDoc.Start(ScribDoc.Serialize(ScribDoc.FromPlainText(string.Join("\n", Enumerable.Repeat(string.Concat(Enumerable.Repeat("\U0001F600", 997)), 400)))))!;
        Assert.InRange(wide["content"]!.AsArray().Count, 1, 199);
    }

    [Theory]
    [InlineData("""{"type":"doc","content":[{"type":"paragraph"}]}""")]
    [InlineData("""{"content":[{"type":"mystery"}],"type":"doc"}""")]
    [InlineData("""{"content":[{"text":"loose","type":"text"}],"type":"doc"}""")]
    [InlineData("""{"content":[],"type":"doc"}""")]
    [InlineData("""{"content":[{"type":"paragraph" "x"}],"type":"doc"}""")]
    [InlineData("not a note")]
    [InlineData("")]
    public void A_note_that_cannot_show_its_start_gives_none(string content) => Assert.Null(ScribDoc.Start(content));

    [Fact]
    public void A_first_block_too_long_to_show_early_gives_no_start()
        => Assert.Null(ScribDoc.Start(ScribDoc.Serialize(ScribDoc.FromPlainText(new string('x', 150_000)))));

    [Theory]
    [InlineData(10, 50, 2)]
    [InlineData(3, 5000, 3)]
    public void A_preview_takes_whole_blocks_until_it_has_enough_letters(int blocks, int letters, int kept) => Sta(() =>
    {
        var text = string.Join("\n", Enumerable.Range(0, blocks).Select(i => $"{i} " + new string('x', 30)));
        var start = ScribDocFlowBuilder.BuildStart(ScribDoc.FromPlainText(text), letters);
        Assert.Equal(kept, start.Blocks.Count);
        Assert.StartsWith("0 xxx", new System.Windows.Documents.TextRange(start.ContentStart, start.ContentEnd).Text);
    });

    [Theory]
    [InlineData(0)]
    [InlineData(5)]
    [InlineData(300)]
    public void A_long_notes_card_shows_what_its_whole_text_gives(int blankLines) => Sta(() =>
    {
        NoteDocument Note(int lines) => new()
        {
            ContentFormat = ScribDoc.Format,
            Content = ScribDoc.Serialize(ScribDoc.FromPlainText(string.Concat(Enumerable.Repeat("\n", blankLines)) + string.Join("\n", Enumerable.Range(0, lines).Select(i => $"Line {i}, ąčę " + new string('x', 40)))))
        };
        var whole = Note(5000); var small = Note(60);
        Assert.True(ScribDoc.IsLong(whole)); Assert.False(ScribDoc.IsLong(small));
        string Card(NoteDocument note) { var card = NotePreviewService.Build(note); card.SourceHash = ""; return System.Text.Json.JsonSerializer.Serialize(card); }
        Assert.Contains("Line 0", Card(whole));
        Assert.Equal(Card(small), Card(whole));
    });

    [Fact]
    public void The_parts_of_a_note_make_the_whole_of_it() => Sta(() =>
    {
        var family = new System.Windows.Media.FontFamily("Calibri");
        var doc = ScribDoc.FromPlainText(string.Join("\n", Enumerable.Range(0, 205).Select(i => $"Line {i}")));
        var shown = new System.Windows.Documents.FlowDocument();
        foreach (var part in ScribDocFlowBuilder.PortableParts(doc)) ScribDocFlowBuilder.AddPart(shown, part, "", family, 14, 1, 48);
        var whole = ScribDocFlowBuilder.BuildPortable(doc, "", family);
        string Text(System.Windows.Documents.FlowDocument flow) => new System.Windows.Documents.TextRange(flow.ContentStart, flow.ContentEnd).Text;
        Assert.Equal(205, shown.Blocks.Count);
        Assert.Equal(Text(whole), Text(shown));
    });

    [Fact]
    public void A_display_formula_may_carry_a_font_size_and_keeps_it_in_flow_and_rtf() => Sta(() =>
    {
        const string sized = """{"content":[{"attrs":{"fontSize":"28px","latex":"x^2"},"type":"mathBlock"}],"type":"doc"}""";
        const string plain = """{"content":[{"attrs":{"latex":"x^2"},"type":"mathBlock"}],"type":"doc"}""";
        Assert.True(ScribDoc.TryParse(sized, out var doc));
        Assert.True(ScribDoc.TryParse(plain, out _));
        Assert.False(ScribDoc.TryParse("""{"content":[{"attrs":{"fontSize":"bad","latex":"x^2"},"type":"mathBlock"}],"type":"doc"}""", out _));
        Assert.False(ScribDoc.TryParse("""{"content":[{"attrs":{"fontSize":"0px","latex":"x^2"},"type":"mathBlock"}],"type":"doc"}""", out _));
        var flow = ScribDocFlowBuilder.Build(doc!, new System.Windows.Media.FontFamily("Calibri"), 14);
        Assert.Equal(28, Assert.IsType<System.Windows.Documents.Paragraph>(flow.Blocks.FirstBlock).FontSize);
        var rtf = RichTextWriter.Write(doc!, "", "Calibri", 14, 1, 48);
        Assert.Contains(@"\fs42", rtf); // 28 DIP = 21 pt = 42 half-points
    });

    private static void Sta(Action test)
    {
        Exception? failure = null;
        var thread = new Thread(() => { try { test(); } catch (Exception error) { failure = error; } });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure is not null) throw failure;
    }
}
