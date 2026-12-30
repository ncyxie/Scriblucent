using System.IO;
using System.Text.Json.Nodes;
using Scriblucent.Models;
using Scriblucent.Services.Import;
using Scriblucent.Services.WebEditor;

namespace Scriblucent.Tests;

public class ObsidianImportTests
{
    private sealed class Links(params string[] notes) : IImportContext
    {
        public Guid? NoteId { get; } = Guid.NewGuid();
        public Guid? Place(Guid note, string name) => Places.TryGetValue(name.ToLowerInvariant(), out var id) ? id : Places[name.ToLowerInvariant()] = Guid.NewGuid();
        public Dictionary<string, Guid> Places { get; } = [];
        public JsonObject? File(string target) => target.StartsWith("missing", StringComparison.Ordinal) ? null
            : new JsonObject { ["mediaId"] = Guid.NewGuid().ToString(), ["src"] = "file.bin", ["name"] = target, ["size"] = 3, ["mime"] = "application/pdf" };
        public bool NewLineBreaks { get; init; } = true;
        public Dictionary<string, Guid> Ids { get; } = notes.ToDictionary(n => n, _ => Guid.NewGuid(), StringComparer.OrdinalIgnoreCase);
        public Guid? ResolveNote(string target) => Ids.TryGetValue(target.EndsWith(".md") ? target[..^3] : target, out var id) ? id : null;
        public JsonObject? Picture(string target, double? width, double? height, out bool found)
        {
            found = target != "missing.png";
            if (!found) return null;
            return new JsonObject { ["mediaId"] = Guid.NewGuid().ToString(), ["src"] = "picture.png", ["width"] = width ?? 100, ["height"] = height ?? 50 };
        }
    }

    // Every converted note is a document the app itself accepts (ScribDoc's own check).
    private static ImportedText Convert(string markdown, IImportContext? context = null)
    {
        var note = MarkdownScribDoc.Convert(markdown, context ?? new Links());
        Assert.True(ScribDoc.TryParse(ScribDoc.Serialize(note.Doc), out _), "The converted note is not a valid document: " + ScribDoc.Serialize(note.Doc));
        return note;
    }

    private static JsonArray Blocks(ImportedText note) => note.Doc["content"]!.AsArray();
    private static string Type(JsonNode? node) => ScribDoc.Text(node?["type"])!;
    private static IEnumerable<JsonObject> All(JsonNode? node)
    {
        if (node is not JsonObject obj) yield break;
        yield return obj;
        foreach (var child in obj["content"] as JsonArray ?? []) foreach (var inner in All(child)) yield return inner;
    }
    private static string[] Marks(JsonObject text) => (text["marks"] as JsonArray ?? []).Select(m => Type(m)).ToArray();
    private static JsonObject TextNode(ImportedText note, string text) => All(note.Doc).First(n => Type(n) == "text" && ScribDoc.Text(n["text"]) == text);

    [Fact]
    public void Headings_and_emphasis_become_the_editors_nodes_and_marks()
    {
        var note = Convert("# One\n#### Four\n\n**bold** *italic* ~~gone~~ ==marked== `code`");
        Assert.Equal(1, ScribDoc.Integer(Blocks(note)[0]!["attrs"]!["level"]));
        Assert.Equal(4, ScribDoc.Integer(Blocks(note)[1]!["attrs"]!["level"]));
        Assert.Equal(["bold"], Marks(TextNode(note, "bold")));
        Assert.Equal(["italic"], Marks(TextNode(note, "italic")));
        Assert.Equal(["strike"], Marks(TextNode(note, "gone")));
        Assert.Equal(["highlight"], Marks(TextNode(note, "marked")));
        Assert.Equal(["code"], Marks(TextNode(note, "code")));
    }

    [Fact]
    public void Lists_checklists_and_nesting_follow_the_editors_list_styles()
    {
        var note = Convert("- a\n  - b\n- [ ] todo\n- [x] done\n\n3. three\n4. four");
        var blocks = Blocks(note);
        Assert.Equal("bulletList", Type(blocks[0]));
        Assert.Equal("disc", ScribDoc.Text(blocks[0]!["attrs"]!["listStyle"]));
        var nested = All(blocks[0]).Skip(1).First(n => Type(n) == "bulletList");
        Assert.Equal("circle", ScribDoc.Text(nested["attrs"]!["listStyle"]));
        // A run of checklist items is its own checklist.
        Assert.Equal("taskList", Type(blocks[1]));
        var items = blocks[1]!["content"]!.AsArray();
        Assert.Equal([false, true], items.Select(i => ScribDoc.Flag(i!["attrs"]!["checked"]) == true));
        Assert.Equal("orderedList", Type(blocks[2]));
        Assert.Equal(3, ScribDoc.Integer(blocks[2]!["attrs"]!["start"]));
        // The space after a checkbox is not text; any other mark in it is a checked task.
        Assert.Equal(["todo", "done"], items.Select(item => ScribDoc.Text(item!["content"]![0]!["content"]![0]!["text"])));
        Assert.Equal([true, true], Blocks(Convert("- [-] cancelled\n- [?] asked"))[0]!["content"]!.AsArray().Select(i => ScribDoc.Flag(i!["attrs"]!["checked"]) == true));
        Assert.All(All(note.Doc).Where(n => Type(n) is "listItem" or "taskItem"), item => Assert.Equal("paragraph", Type(item["content"]![0])));
    }

    [Fact]
    public void Links_between_notes_resolve_to_internal_links()
    {
        var links = new Links("Target", "Other");
        var note = Convert("[[Target]] [[Other|shown]] [[Target#Part]] [md](Other.md) [[Nowhere]] [web](https://example.com)", links);
        Assert.Equal($"scriblucent-note://{links.Ids["Target"]:D}", ScribDoc.Text(TextNode(note, "Target")["marks"]![0]!["attrs"]!["href"]));
        Assert.Equal($"scriblucent-note://{links.Ids["Other"]:D}", ScribDoc.Text(TextNode(note, "shown")["marks"]![0]!["attrs"]!["href"]));
        Assert.Equal($"scriblucent-note://{links.Ids["Target"]:D}#{links.Places["part"]:D}", ScribDoc.Text(TextNode(note, "Target > Part")["marks"]![0]!["attrs"]!["href"]));
        Assert.Equal($"scriblucent-note://{links.Ids["Other"]:D}", ScribDoc.Text(TextNode(note, "md")["marks"]![0]!["attrs"]!["href"]));
        Assert.Empty(Marks(All(note.Doc).First(n => Type(n) == "text" && ScribDoc.Text(n["text"])!.Contains("Nowhere"))));
        Assert.Equal("https://example.com", ScribDoc.Text(TextNode(note, "web")["marks"]![0]!["attrs"]!["href"]));
        Assert.Equal(["Nowhere"], note.BrokenLinks);
    }

    [Fact]
    public void Links_open_the_heading_or_block_they_name()
    {
        var links = new Links();
        var note = Convert("[[#Part]] [[#^here]] [[#^table]]\n\n## Part\n\ntext ^here\n\n| a |\n|---|\n| b |\n^table\n\n- item ^there\n", links);
        string Href(string text) => ScribDoc.Text(TextNode(note, text)["marks"]![0]!["attrs"]!["href"])!;
        string BlockId(string type) => ScribDoc.Text(All(note.Doc).First(n => Type(n) == type && n["attrs"]?["blockId"] is not null)["attrs"]!["blockId"])!;
        Assert.Equal($"scriblucent-note://{links.NoteId:D}#{BlockId("heading")}", Href("Part"));
        Assert.Equal($"scriblucent-note://{links.NoteId:D}#{BlockId("table")}", Href("^table"));
        Assert.Equal(links.Places["^here"].ToString(), BlockId("paragraph"));
        Assert.Contains(All(note.Doc), n => ScribDoc.Text(n["attrs"]?["blockId"]) == links.Places["^there"].ToString());
        Assert.DoesNotContain('\uE002', ScribDoc.Serialize(note.Doc));
    }

    [Fact]
    public void Files_come_along_after_the_text_that_names_them()
    {
        var note = Convert("![[report.pdf#page=3]]\n\nSee [the report](report.pdf) and [[talk.mp3]].\n\n- ![[clip.mp4]]\n\n![[missing.pdf]]");
        Assert.Equal(["attachment", "paragraph", "attachment", "bulletList", "paragraph"], Blocks(note).Select(Type));
        Assert.Equal("talk.mp3", ScribDoc.Text(Blocks(note)[2]!["attrs"]!["name"]));
        Assert.Equal("See the report and talk.mp3.", string.Concat(All(Blocks(note)[1]).Select(n => ScribDoc.Text(n["text"]))));
        Assert.Equal(["paragraph", "attachment"], Blocks(note)[3]!["content"]![0]!["content"]!.AsArray().Select(Type));
        Assert.Equal(["missing.pdf"], note.MissingFiles);
    }

    [Fact]
    public void What_folds_becomes_a_section_and_what_was_closed_stays_closed()
    {
        var note = Convert("> [!faq]- Why?\n> because\n\n> [!tip]+ Open\n> yes\n\n<details>\n<summary>More</summary>\n\nHidden **text**\n\n<details open><summary>Deeper</summary>\n\n- item\n\n</details>\n\nend\n\n</details>\n\nafter");
        Assert.Equal(["toggle", "toggle", "toggle", "paragraph"], Blocks(note).Select(Type));
        string Title(JsonNode? toggle) => string.Concat(All(toggle!["content"]![0]).Select(n => ScribDoc.Text(n["text"])));
        Assert.Equal(["Why?", "Open", "More"], Blocks(note).Take(3).Select(Title));
        var question = Blocks(note)[0]!["content"]![1]!["content"]![0]!;
        Assert.Equal(("callout", "question"), (Type(question), ScribDoc.Text(question["attrs"]!["kind"])));
        Assert.Equal(["paragraph", "toggle", "paragraph"], Blocks(note)[2]!["content"]![1]!["content"]!.AsArray().Select(Type));
        Assert.Equal(new[] { 0, 2 }.Select(i => ScribDoc.Text(Blocks(note)[i]!["attrs"]!["blockId"])), note.Closed.Select(id => id.ToString()));
    }

    [Fact]
    public void Colours_footnotes_in_place_and_other_schemes_take_a_readable_form()
    {
        var note = Convert("==🔴Important== text^[a *note*] `x^[2]` $y^[3]$ [app](zotero://select/1)");
        Assert.Equal("rgba(239, 68, 68, 0.3)", ScribDoc.Text(TextNode(note, "Important")["marks"]![0]!["attrs"]!["color"]));
        Assert.Contains(All(Blocks(note)[^1]), n => ScribDoc.Text(n["text"]) == "note");
        Assert.Equal(["code"], Marks(TextNode(note, "x^[2]")));
        Assert.Contains(All(note.Doc), n => ScribDoc.Text(n["attrs"]?["latex"]) == "y^[3]");
        Assert.Equal(["zotero://select/1"], note.BrokenLinks);
    }

    [Fact]
    public void Footnotes_arrive_as_footnotes_in_the_order_of_their_numbers()
    {
        var note = Convert("| a |\n|---|\n| Cell[^late] |\n\nFirst[^x], again[^late] and here^[in place].\n\n[^x]: Words with **bold**.\n\n    A second paragraph.\n[^late]: Late words[^x].\n[^unused]: Never.");
        var numbers = All(note.Doc).Where(n => Type(n) == "footnoteRef").Select(n => ScribDoc.Text(n["attrs"]!["id"])).ToList();
        var list = Blocks(note)[^1]!["content"]!.AsArray();
        Assert.Equal(["Late words.", "Words with bold.A second paragraph.", "in place"], list.Select(words => string.Concat(All(words!).Select(n => ScribDoc.Text(n["text"])))));
        Assert.Equal(list.Select(words => ScribDoc.Text(words!["attrs"]!["id"])), numbers.Distinct());
        Assert.Equal(4, numbers.Count);
        Assert.True(ScribDoc.TryParse(ScribDoc.Serialize(note.Doc), out _));
        Assert.Empty(note.Simplified);
    }

    [Theory]
    [InlineData("Use `# %% [[ ]]` here\n\nKept", "Use # %% [[ ]] here|Kept")]
    [InlineData("Use ``a ` %%`` and %%hidden%% this\n\nKept", "Use a ` %% and  this|Kept")]
    [InlineData("100%% sure\n\nKept", "100%% sure|Kept")]
    [InlineData("%% never closed\n\nKept", "%% never closed|Kept")]
    [InlineData("%%\nhidden\n\nhidden\n%%\n\nKept", "Kept")]
    [InlineData("> %% hidden\n> hidden %%\n\nKept", "|Kept")]
    [InlineData("a %% b\n\nc %% d", "a %% b|c %% d")]
    public void Comments_go_and_nothing_else(string markdown, string text)
        => Assert.Equal(text, string.Join("|", Blocks(Convert(markdown)).Select(block => string.Concat(All(block).Select(n => ScribDoc.Text(n["text"]))))));

    [Fact]
    public void A_callouts_title_keeps_all_its_words()
    {
        var links = new Links("Page");
        var note = Convert("> [!note] See [[Page]], `code` and **bold**\n> body\n\n> [!tip]- Fold [[Page]] `code`\n> body\n\n> [!info] ![[photo.png]] With $x$\n\n> [!bug]\n> body", links);
        Assert.Equal(["callout", "toggle", "callout", "callout"], Blocks(note).Select(Type));
        Assert.Equal(["See Page, code and bold", null, "With", null], Blocks(note).Select(b => ScribDoc.Text(b!["attrs"]!["title"])));
        Assert.Equal(["link"], Marks(All(Blocks(note)[1]!["content"]![0]).First(n => ScribDoc.Text(n["text"]) == "Page")));
        Assert.Equal(["image", "mathInline"], Blocks(note)[2]!["content"]![0]!["content"]!.AsArray().Select(Type));
    }

    [Fact]
    public void A_file_keeps_the_words_of_its_link()
    {
        var note = Convert("[Read this first](report.pdf)\n\n[talk.mp3](talk.mp3)");
        Assert.Equal(["paragraph", "attachment", "attachment"], Blocks(note).Select(Type));
        Assert.Contains(All(note.Doc), n => ScribDoc.Text(n["text"]) == "Read this first");
    }

    [Fact]
    public void An_embedded_note_is_shown_inside_whole_or_in_part()
    {
        var links = new Links(); var id = links.Ids["Other"] = Guid.NewGuid();
        var note = Convert("Before ![[Other]] after\n\n- ![[Other#Water]]\n\n# Title ![[Other]]\n\n> ![[Other]]\n\n| a |\n|---|\n| b ![[Other]] |\n\n![[Other]]\n\n![[Nowhere]]", links);
        var shown = All(note.Doc).Where(n => Type(n) == ScribDocEmbeds.Type).ToList();
        Assert.Equal(6, shown.Count(n => ScribDocEmbeds.Note(n) == id));
        Assert.All(shown, n => Assert.Equal("Other", ScribDoc.Text(n["attrs"]!["title"])));
        Assert.Equal([links.Places["water"].ToString()], shown.Select(n => ScribDoc.Text(n["attrs"]!["block"])).OfType<string>());
        // In the middle of a line it stands after it; alone there is no empty line with it.
        Assert.Equal(["paragraph", ScribDocEmbeds.Type, "bulletList", "heading", ScribDocEmbeds.Type], Blocks(note).Take(5).Select(Type));
        Assert.Equal(["table", ScribDocEmbeds.Type, "paragraph"], Blocks(note).Skip(6).Select(Type));
        Assert.Equal(["Nowhere"], note.BrokenLinks);
        Assert.Empty(note.Simplified);
    }

    [Fact]
    public void Pictures_embed_with_their_size_and_missing_ones_are_reported()
    {
        var note = Convert("![[photo.png|300]] ![alt](photo.png) ![[missing.png]] ![[doc.pdf]]");
        var images = All(note.Doc).Where(n => Type(n) == "image").ToList();
        Assert.Equal(2, images.Count);
        Assert.Equal(300, ScribDoc.Number(images[0]["attrs"]!["width"]));
        Assert.Equal(["missing.png"], note.MissingFiles);
        Assert.Contains(All(note.Doc), n => Type(n) == "attachment");
    }

    [Fact]
    public void Tables_keep_their_header_alignment_and_shape()
    {
        var note = Convert("| a | b |\n|---|:-:|\n| 1 | [[X\\|y]] |\n| 2 |");
        var table = Blocks(note)[0]!.AsObject();
        Assert.Equal("table", Type(table));
        var rows = table["content"]!.AsArray();
        Assert.All(rows[0]!["content"]!.AsArray(), cell => Assert.Equal("tableHeader", Type(cell)));
        Assert.All(rows, row => Assert.Equal(2, row!["content"]!.AsArray().Count));
        Assert.Equal("center", ScribDoc.Text(rows[1]!["content"]![1]!["content"]![0]!["attrs"]!["textAlign"]));
        Assert.Equal("y", ScribDoc.Text(All(rows[1]).First(n => Type(n) == "text" && ScribDoc.Text(n["text"]) == "y")["text"]));
    }

    [Fact]
    public void A_long_table_of_bold_words_stays_a_table()
    {
        var note = Convert("| a | b | c |\n|---|---|---|\n" + string.Concat(Enumerable.Range(0, 2000).Select(row => $"| **{row}** | **b** | **c** |\n")));
        Assert.All(note.Doc["content"]!.AsArray(), block => Assert.Equal("table", (string?)block!["type"]));
        Assert.Equal(2001, note.Doc["content"]!.AsArray().Sum(table => table!["content"]!.AsArray().Count));
        Assert.Empty(note.Simplified);
    }

    [Fact]
    public void Front_matter_gives_tags_aliases_and_dates_and_the_rest_a_table()
    {
        var note = Convert("---\ntags: [project, \"#work\"]\naliases:\n  - Alt\ncreated: 2024-03-05 10:20\nstatus: done\n---\nText #inline and #2024 and `#code`");
        Assert.Equal(["project", "work", "inline"], note.Tags);
        Assert.Equal(new DateTime(2024, 3, 5, 10, 20, 0), note.Created);
        Assert.Equal("table", Type(Blocks(note)[0]));
        Assert.Contains(Simplification.Properties, note.Simplified);
    }

    [Fact]
    public void Obsidian_only_syntax_takes_the_editors_form()
    {
        var note = Convert("> [!warning] Careful\n> body\n\n> [!faq]-\n> folded\n\nSee %%hidden%% this ^abc123\n\n$x^2$ and\n\n$$\n\\frac{a}{b}\n$$\n\n```dataview\nlist\n```\n\nNote[^1]\n\n[^1]: The footnote.");
        var callout = Blocks(note)[0]!;
        Assert.Equal("callout", Type(callout));
        Assert.Equal("warning", ScribDoc.Text(callout["attrs"]!["kind"]));
        Assert.Equal("Careful", ScribDoc.Text(callout["attrs"]!["title"]));
        Assert.Equal("body", ScribDoc.Text(All(callout).First(n => Type(n) == "text")["text"]));
        // An alias names its kind; a callout without a title shows its kind's name.
        var folded = Blocks(note)[1]!["content"]![1]!["content"]![0]!;
        Assert.Equal("question", ScribDoc.Text(folded["attrs"]!["kind"]));
        Assert.Null(folded["attrs"]!["title"]);
        Assert.DoesNotContain(All(note.Doc), n => ScribDoc.Text(n["text"])?.Contains("hidden") == true || ScribDoc.Text(n["text"])?.Contains("^abc123") == true);
        Assert.Contains(All(note.Doc), n => Type(n) == "mathInline" && ScribDoc.Text(n["attrs"]!["latex"]) == "x^2");
        Assert.Contains(All(note.Doc), n => Type(n) == "mathBlock" && ScribDoc.Text(n["attrs"]!["latex"]) == "\\frac{a}{b}");
        Assert.Contains(All(note.Doc), n => Type(n) == "codeBlock" && ScribDoc.Text(n["attrs"]?["language"]) == "dataview");
        Assert.Equal("footnotes", Type(Blocks(note)[^1]));
        Assert.Equal(["query"], note.Simplified);
    }

    [Fact]
    public void A_single_line_break_follows_the_vaults_setting()
    {
        Assert.Contains(All(Convert("one\ntwo").Doc), n => Type(n) == "hardBreak");
        Assert.DoesNotContain(All(Convert("one\ntwo", new Links { NewLineBreaks = false }).Doc), n => Type(n) == "hardBreak");
    }

    [Fact]
    public void Code_takes_no_other_mark_and_text_nodes_never_repeat_marks()
    {
        var note = Convert("**bold `code` more**");
        Assert.Equal(["code"], Marks(TextNode(note, "code")));
        var texts = All(note.Doc).Where(n => Type(n) == "text").ToList();
        Assert.All(texts, t => Assert.NotEqual(0, ScribDoc.Text(t["text"])!.Length));
    }

    // ---- the vault ----

    private sealed class TempVault : IDisposable
    {
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "scriblucent-vault-" + Guid.NewGuid().ToString("N"));
        public TempVault() { Directory.CreateDirectory(Path.Combine(Root, ".obsidian")); }
        public void Write(string relative, string text) { var path = Path.Combine(Root, relative); Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllText(path, text); }
        public void WriteBytes(string relative, byte[] bytes) { var path = Path.Combine(Root, relative); Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllBytes(path, bytes); }
        public void Dispose() { try { Directory.Delete(Root, true); } catch (IOException) { } }
    }

    private static readonly byte[] Png = System.Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAIAAAABCAIAAAB7QOjdAAAAD0lEQVR4nGP4z8Dwn4EBAAj+Af9IxWaQAAAAAElFTkSuQmCC");

    [Fact]
    public void Vault_links_prefer_the_nearest_note_and_aliases_resolve()
    {
        using var vault = new TempVault();
        vault.Write("A/Note.md", "a");
        vault.Write("B/Note.md", "b");
        vault.Write("B/From.md", "[[Note]] [[Nick]] [[A/Note]]");
        vault.Write("Long/Path/Aliased.md", "---\naliases: [Nick]\n---\nx");
        vault.Write(".obsidian/hidden.md", "not a note");
        var opened = ObsidianVault.Open(vault.Root);
        Assert.Equal(4, opened.Notes.Count);
        var from = opened.Notes.Single(n => n.RelativePath == "B/From.md");
        Assert.Equal("B/Note.md", opened.ResolveNote("Note", from)!.RelativePath);
        Assert.Equal("A/Note.md", opened.ResolveNote("A/Note", from)!.RelativePath);
        Assert.Equal("Long/Path/Aliased.md", opened.ResolveNote("Nick", from)!.RelativePath);
        Assert.Null(opened.ResolveNote("Nope", from));
    }

    [Fact]
    public void A_markdown_file_on_its_own_brings_its_files()
    {
        using var vault = new TempVault();
        vault.Write("page.md", "[paper](files/paper.pdf) and [other](Other.md)");
        vault.Write("files/paper.pdf", "pdf");
        var result = NoteFileImport.Prepare([Path.Combine(vault.Root, "page.md")], new AppSettings());
        Assert.Empty(result.Errors);
        var file = Assert.Single(Assert.Single(result.Notes).Attachments);
        Assert.Equal(("paper.pdf", "pdf"), (file.Name, System.Text.Encoding.UTF8.GetString(System.Convert.FromBase64String(file.Data!))));
    }

    [Fact]
    public void Folders_inside_folders_are_pages_and_the_top_ones_groups()
    {
        using var vault = new TempVault();
        vault.Write("Work/Plan.md", "a");
        vault.Write("Work/Deep/Low.md", "b");
        vault.Write("Work/Deep/Named/Named.md", "own page");
        vault.Write("Work/Deep/Named/Inside.md", "c");
        vault.Write("Root.md", "d");
        var source = ObsidianVault.Open(vault.Root);
        var result = NoteImport.Run(source, [], new Dictionary<string, Guid>(), null);
        NoteDocument Note(string title) => result.Added.Single(a => a.Document.Title == title).Document;
        Assert.Equal((5, 6), (result.AddedPages, result.Added.Count));
        Assert.Equal(["Work"], result.Groups.Keys);
        Assert.Equal(Note("Deep").Id, Note("Low").ParentNoteId);
        Assert.Equal(Note("Deep").Id, Note("Named").ParentNoteId);
        Assert.Equal(Note("Named").Id, Note("Inside").ParentNoteId);
        Assert.Null(Note("Plan").ParentNoteId);
        Assert.Null(Note("Root").GroupId);
        Assert.All(result.Added.Where(a => a.Document.Title != "Root"), a => Assert.Equal(result.Groups["Work"], a.Document.GroupId));

        // A new note joins the page its folder became, wherever that page is now; with the page in
        // Trash, the group. A library from before pages held pages keeps its groups.
        var library = result.Added.Select(a => a.Document).ToList();
        vault.Write("Work/Deep/New.md", "e");
        var elsewhere = Guid.NewGuid(); Note("Deep").GroupId = elsewhere;
        var again = Assert.Single(NoteImport.Run(ObsidianVault.Open(vault.Root), library, result.Groups, null).Added).Document;
        Assert.Equal((Note("Deep").Id, elsewhere), (again.ParentNoteId, again.GroupId));
        Note("Deep").IsDeleted = true;
        again = Assert.Single(NoteImport.Run(ObsidianVault.Open(vault.Root), library, result.Groups, null).Added).Document;
        Assert.Equal((null, result.Groups["Work"]), (again.ParentNoteId, again.GroupId));
        var before = new Dictionary<string, Guid> { ["Work / Deep"] = Guid.NewGuid() };
        Assert.Equal(before["Work / Deep"], NoteImport.Run(source, [], before, null).Added.Single(a => a.Document.Title == "Low").Document.GroupId);
    }

    [Fact]
    public void Import_groups_folders_stores_pictures_and_imports_again_without_duplicates()
    {
        using var vault = new TempVault();
        var media = Path.Combine(vault.Root, "..", "media-" + Guid.NewGuid().ToString("N"));
        try
        {
            vault.Write("Projects/2024/Plan.md", "# Plan\n![[pic.png]] [[Notes]] ![[talk.mp3]] [x](obsidian://open?vault=v&file=Notes)");
            vault.Write("Notes.md", "plain");
            vault.Write("talk.mp3", "sound");
            vault.WriteBytes("attachments/pic.png", Png);
            var first = NoteImport.Run(ObsidianVault.Open(vault.Root), [], new Dictionary<string, Guid>(), media);
            Assert.Equal(2, first.AddedPages);
            var plan = first.Added.Single(a => a.Source.Title == "Plan").Document;
            Assert.Equal(first.Groups["Projects"], plan.GroupId);
            Assert.Single(plan.Images);
            var sound = Assert.Single(plan.Attachments);
            Assert.Equal(("talk.mp3", "audio/mpeg", 5L), (sound.Name, sound.Mime, sound.Size));
            Assert.Equal("sound", File.ReadAllText(Path.Combine(media, sound.DataFilePath)));
            Assert.Equal(2, plan.Content.Split($"scriblucent-note://{first.Added.Single(a => a.Source.Title == "Notes").Document.Id:D}").Length - 1);
            Assert.True(File.Exists(Path.Combine(media, plan.Images[0].DataFilePath)));
            var notes = first.Added.Select(a => a.Document).ToList();
            Assert.Contains($"scriblucent-note://{notes.Single(n => n.Title == "Notes").Id:D}", plan.Content);

            // Unchanged files are skipped; a changed one updates; a note edited here keeps its edits.
            vault.Write("Notes.md", "plain, changed");
            var again = NoteImport.Run(ObsidianVault.Open(vault.Root), notes, first.Groups, media);
            Assert.Empty(again.Added);
            Assert.Equal(1, again.Unchanged);
            Assert.Equal(notes.Single(n => n.Title == "Notes").Id, Assert.Single(again.Updated).Document.Id);

            notes.Single(n => n.Title == "Notes").Content = "edited in Scriblucent";
            var kept = NoteImport.Run(ObsidianVault.Open(vault.Root), notes, first.Groups, media);
            Assert.Empty(kept.Updated);
            Assert.Equal(["Notes"], kept.KeptEdits);
        }
        finally { try { Directory.Delete(media, true); } catch (IOException) { } }
    }

    [Fact]
    public void A_preview_stores_no_pictures()
    {
        using var vault = new TempVault();
        vault.Write("Note.md", "![[pic.png]]");
        vault.WriteBytes("pic.png", Png);
        var preview = NoteImport.Run(ObsidianVault.Open(vault.Root), [], new Dictionary<string, Guid>(), mediaDirectory: null);
        Assert.Equal(1, preview.Media.Pictures);
        Assert.Empty(preview.Added.Single().Document.Images);
    }
}
