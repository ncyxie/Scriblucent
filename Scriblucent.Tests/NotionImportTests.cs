using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;
using Scriblucent.Models;
using Scriblucent.Services;
using Scriblucent.Services.Import;
using Scriblucent.Services.WebEditor;

namespace Scriblucent.Tests;

public class NotionImportTests
{
    private static readonly byte[] Png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAIAAAABCAIAAAB7QOjdAAAAD0lEQVR4nGP4z8Dwn4EBAAj+Af9IxWaQAAAAAElFTkSuQmCC");
    private const string Home = "11111111111111111111111111111111", Sub = "22222222222222222222222222222222", Tasks = "33333333333333333333333333333333",
        Bare = "44444444444444444444444444444444", Full = "55555555555555555555555555555555", Place = "66666666-6666-6666-6666-666666666666";

    /// <summary>An export as Notion packs it: a zip whose zip has the pages in an Export folder.</summary>
    private sealed class Export : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "scriblucent-notion-" + Guid.NewGuid().ToString("N") + ".zip");
        public string Media => Path + ".media";
        public Export(params (string Name, object Content)[] files)
        {
            const string root = "Export-d2b14fbf-86de-4508-a1b2-6515ff8d7aab";
            using var inner = new MemoryStream();
            Write(inner, files.Select(file => (root + "/" + file.Name, file.Content)));
            using var outer = File.Create(Path);
            Write(outer, [(root + "-Part-1.zip", inner.ToArray())]);
        }
        private static void Write(Stream stream, IEnumerable<(string Name, object Content)> files)
        {
            using var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true);
            foreach (var (name, content) in files)
            {
                using var entry = zip.CreateEntry(name).Open();
                entry.Write(content as byte[] ?? Encoding.UTF8.GetBytes((string)content));
            }
        }
        public void Dispose() { File.Delete(Path); if (Directory.Exists(Media)) Directory.Delete(Media, true); }
    }

    private static string Html(string id, string title, string body, string properties = "")
        => $"<html><head><title>{title}</title></head><body><article id=\"{Guid.Parse(id)}\" class=\"page sans\"><header><h1 class=\"page-title\">{title}</h1><p class=\"page-description\"></p>"
            + (properties.Length > 0 ? $"<table class=\"properties\"><tbody>{properties}</tbody></table>" : "") + $"</header><div class=\"page-body\">{body}</div></article></body></html>";

    private static NoteImportResult Import(Export export, IEnumerable<NoteDocument>? library = null)
    {
        using var source = NotionExport.Open(export.Path);
        var result = NoteImport.Run(source, library ?? [], new Dictionary<string, Guid>(), export.Media);
        Assert.All(result.Added, note => Assert.True(ScribDoc.TryParse(note.Document.Content, out _), "Not a valid document: " + note.Document.Content));
        return result;
    }

    private static NoteDocument Note(NoteImportResult result, string title) => result.Added.Single(note => note.Document.Title == title).Document;
    private static JsonArray Blocks(NoteDocument note) => ScribDoc.Parse(note.Content)["content"]!.AsArray();
    private static string Type(JsonNode? node) => ScribDoc.Text(node?["type"])!;
    private static List<JsonObject> All(NoteDocument note) => [.. ScribDoc.Descendants(ScribDoc.Parse(note.Content))];
    private static string Shown(JsonNode node) => string.Concat(ScribDoc.Descendants(node.AsObject()).Select(n => ScribDoc.Text(n["text"])));
    private static JsonObject TextNode(NoteDocument note, string text) => All(note).First(n => ScribDoc.Text(n["text"]) == text);
    private static string? Href(JsonObject text) => ScribDoc.Text(text["marks"]?[0]?["attrs"]?["href"]);

    [Fact]
    public void Pages_from_html_keep_their_tree_links_files_and_table_rows()
    {
        using var export = new Export(
            ("index.html", "<html></html>"),
            ($"Home {Home}.html", Html(Home, "Home: a title / with signs",
                $"<p><a href=\"Home%20{Home}/Sub%20{Sub}.html\">Sub</a> <a href=\"Home%20{Home}/Sub%20{Sub}.html#{Place}\">place</a> <a href=\"https://www.notion.so/me/Sub-{Sub}?pvs=4\">address</a></p>"
                + $"<figure class=\"block-color-default image\"><a href=\"Home%20{Home}/pic.png\"><img style=\"width:240px\" src=\"Home%20{Home}/pic.png\"/></a><figcaption>A caption</figcaption></figure>"
                + $"<figure><div class=\"source\"><a href=\"Home%20{Home}/%25D0%25BA.pdf\">report.pdf</a></div></figure>")),
            ($"Home {Home}/pic.png", Png), ($"Home {Home}/%D0%BA.pdf", "pdf"),
            ($"Home {Home}/Sub {Sub}.html", Html(Sub, "Sub", $"<h2 id=\"{Place}\">Heading</h2>")),
            ($"Home {Home}/Tasks {Tasks}.html", Html(Tasks, "Tasks",
                "<table class=\"collection-content\"><thead><tr><th><span class=\"icon property-icon\"><svg><title>x</title></svg></span>Name</th><th>Done</th><th>Kind</th></tr></thead><tbody>"
                + $"<tr><td class=\"cell-title\"><a href=\"Tasks%20{Tasks}/Bare%20{Bare}.html\">Bare</a></td><td><div class=\"checkbox checkbox-on\"></div></td><td><span class=\"selected-value\">a</span><span class=\"selected-value\">b</span></td></tr>"
                + $"<tr><td class=\"cell-title\"><a href=\"Tasks%20{Tasks}/Full%20{Full}.html\">Full</a></td><td></td><td></td></tr></tbody></table>")),
            ($"Home {Home}/Tasks {Tasks}/Bare {Bare}.html", Html(Bare, "Bare", "", "<tr class=\"property-row property-row-checkbox\"><th>Done</th><td><div class=\"checkbox checkbox-on\"></div></td></tr>")),
            ($"Home {Home}/Tasks {Tasks}/Full {Full}.html", Html(Full, "Full", "<p>text</p>",
                "<tr class=\"property-row property-row-created_time\"><th>Created</th><td><time>@March 1, 2024 9:12 AM</time></td></tr>"
                + "<tr class=\"property-row property-row-multi_select\"><th>Tags</th><td><span class=\"selected-value\">home office</span><span class=\"selected-value\">coffee</span></td></tr>"
                + "<tr class=\"property-row property-row-text\"><th>Empty</th><td></td></tr>")));
        Assert.True(NotionExport.Is(export.Path));
        var result = Import(export);
        Assert.Equal(["Full", "Home: a title / with signs", "Sub", "Tasks"], result.Added.Select(note => note.Document.Title).Order());
        var home = Note(result, "Home: a title / with signs");
        Assert.Equal((null, result.Groups["Notion"]), (home.ParentNoteId, home.GroupId));
        Assert.Equal(home.Id, Note(result, "Sub").ParentNoteId);
        Assert.Equal(Note(result, "Tasks").Id, Note(result, "Full").ParentNoteId);
        Assert.Empty(result.BrokenLinks);
        Assert.Empty(result.MissingFiles);

        var sub = $"scriblucent-note://{Note(result, "Sub").Id:D}";
        Assert.Equal([sub, $"{sub}#{Place}", sub], new[] { "Sub", "place", "address" }.Select(text => Href(TextNode(home, text))));
        Assert.Equal(Place, ScribDoc.Text(Blocks(Note(result, "Sub"))[0]!["attrs"]!["blockId"]));
        Assert.Equal(["paragraph", "paragraph", "paragraph", "attachment"], Blocks(home).Select(Type));
        Assert.Equal(240, Assert.Single(home.Images).Width);
        Assert.Equal("к.pdf", Assert.Single(home.Attachments).Name);
        Assert.Equal("pdf", File.ReadAllText(Path.Combine(export.Media, home.Attachments[0].DataFilePath)));

        // A row with text of its own is a page the table links to; the other stays a row.
        var tasks = Note(result, "Tasks");
        Assert.Equal(["NameDoneKind", "Bare☑a, b", "Full"], Blocks(tasks)[0]!["content"]!.AsArray().Select(row => Shown(row!)));
        Assert.Null(Href(TextNode(tasks, "Bare")));
        Assert.Equal($"scriblucent-note://{Note(result, "Full").Id:D}", Href(TextNode(tasks, "Full")));
        var full = Note(result, "Full");
        Assert.Equal(["home office", "coffee"], full.Tags);
        Assert.Equal(new DateTime(2024, 3, 1, 9, 12, 0), full.CreatedAt.ToLocalTime());
        Assert.Equal(["table", "paragraph"], Blocks(full).Select(Type));
        Assert.DoesNotContain("Empty", full.Content);

        // The same export again changes nothing.
        using var source = NotionExport.Open(export.Path);
        Assert.Equal((1, 1), (source.Databases, source.RowsOnly));
        var again = NoteImport.Run(source, result.Added.Select(note => note.Document), result.Groups, null);
        Assert.Equal((0, 0, 4), (again.Added.Count, again.Updated.Count, again.Unchanged));
    }

    [Fact]
    public void Html_blocks_become_the_editors_own()
    {
        using var export = new Export(($"Blocks {Home}.html", Html(Home, "Blocks",
            $"<details id=\"{Place}\"><summary style=\"font-weight:600;font-size:1.5em;line-height:1.3;margin:0\">Big</summary><div class=\"indented\"><p>inside <a href=\"#{Place}\">up</a></p></div></details>"
            + "<ul class=\"toggle\"><li><details open=\"\"><summary>Small</summary><p>hidden</p></details></li></ul>"
            + "<ul class=\"to-do-list\"><li><div class=\"checkbox checkbox-on\"></div> <span>one</span><div class=\"indented\"></div></li></ul><ul class=\"to-do-list\"><li><div class=\"checkbox checkbox-off\"></div> <span>two</span></li></ul>"
            + "<ol type=\"1\" class=\"numbered-list\" start=\"1\"><li>a<ol type=\"a\" start=\"1\"><li>deep</li></ol></li></ol><ol type=\"1\" class=\"numbered-list\" start=\"2\"><li>b</li></ol>"
            + "<figure class=\"block-color-blue_background callout\"><div style=\"font-size:1.5em\"><span class=\"icon\">💡</span></div><div style=\"width:100%\"><p><strong>Title</strong></p><p>body</p></div></figure>"
            + "<figure class=\"equation\"><div><span class=\"katex\"><math><annotation encoding=\"application/x-tex\">x^2</annotation></math></span></div></figure>"
            + "<div class=\"column-list\"><div style=\"width:25%\" class=\"column\"><p>left</p></div><div style=\"width:75%\" class=\"column\"><p>right</p></div></div>"
            + "<pre class=\"code\"><code class=\"language-Python\">print(1)\nx</code></pre>"
            + "<figure><a href=\"https://example.com\" class=\"bookmark source\"><div class=\"bookmark-info\"><div class=\"bookmark-title\">Site</div></div></a></figure>"
            + "<nav class=\"table_of_contents\"><a href=\"#x\">no</a></nav>"
            + "<p class=\"block-color-red\">red <mark class=\"highlight-yellow_background\">mark</mark> <span style=\"border-bottom:0.05em solid\">under</span> <span class=\"notion-text-equation-token\"><math><annotation>y</annotation></math></span><br/>next</p>")));
        var note = Note(Import(export), "Blocks");
        var blocks = Blocks(note);
        Assert.Equal(["toggle", "toggle", "taskList", "orderedList", "callout", "mathBlock", "columns", "codeBlock", "paragraph", "paragraph"], blocks.Select(Type));
        Assert.Equal([2, 0], blocks.Take(2).Select(toggle => ScribDoc.Integer(toggle!["attrs"]!["level"])!.Value));
        Assert.Equal([("one", true), ("two", false)], blocks[2]!["content"]!.AsArray().Select(item => (Shown(item!), ScribDoc.Flag(item!["attrs"]!["checked"])!.Value)));
        Assert.Equal(2, blocks[3]!["content"]!.AsArray().Count);
        Assert.Equal(("tip", "💡", "Title", "#337EA9", "body"), (ScribDoc.Text(blocks[4]!["attrs"]!["kind"]), ScribDoc.Text(blocks[4]!["attrs"]!["icon"]), ScribDoc.Text(blocks[4]!["attrs"]!["title"]), ScribDoc.Text(blocks[4]!["attrs"]!["tint"]), Shown(blocks[4]!)));
        Assert.Equal("x^2", ScribDoc.Text(blocks[5]!["attrs"]!["latex"]));
        Assert.Equal([25d, 75d], blocks[6]!["attrs"]!["weights"]!.AsArray().Select(w => ScribDoc.Number(w)!.Value));
        Assert.Equal(("python", "print(1)\nx"), (ScribDoc.Text(blocks[7]!["attrs"]!["language"]), Shown(blocks[7]!)));
        Assert.Equal("https://example.com", Href(TextNode(note, "Site")));
        Assert.Equal(["textStyle", "highlight"], TextNode(note, "mark")["marks"]!.AsArray().Select(Type));
        Assert.Contains("underline", TextNode(note, "under")["marks"]!.AsArray().Select(Type));
        // A closed section is closed here too, and a link to it opens it.
        Assert.Equal($"scriblucent-note://{note.Id:D}#{Place}", Href(TextNode(note, "up")));
        Assert.Equal(Place, ScribDoc.Text(blocks[0]!["attrs"]!["blockId"]));
        Assert.NotNull(blocks[1]!["attrs"]!["blockId"]);
        Assert.Equal([Guid.Parse(Place)], note.ImportOrigin!.Closed!);
    }

    [Fact]
    public void Pages_from_markdown_keep_their_tree_callouts_and_databases()
    {
        using var export = new Export(
            ($"Home {Home}.md", $"# Home\n\n[Sub](Home%20{Home}/Sub%20{Sub}.md)\n\n[Tasks](Home%20{Home}/Tasks%20{Tasks}.csv)\n\n<aside>\n💡 **Remember** this [link](https://a.b)\n\nsecond\n\n</aside>\n\nA #word, not a tag, [[brackets]] and 50%% off\n\n![pic.png](Home%20{Home}/pic.png)\n"),
            ($"Home {Home}/pic.png", Png),
            ($"Home {Home}/Sub {Sub}.md", "# Sub\n\n---\n\ntext\n\n---\n"),
            ($"Home {Home}/Tasks {Tasks}.csv", "﻿Name,Done\nBare,Yes\nFull,No\n"),
            ($"Home {Home}/Tasks {Tasks}_all.csv", "﻿Name,Done,Notes: x\nBare,Yes,\"a, \"\"b\"\"\"\nFull,No,\n"),
            ($"Home {Home}/Tasks {Tasks}/Bare {Bare}.md", "# Bare\n\nDone: Yes\nNotes: x: a, \"b\"\n"),
            ($"Home {Home}/Tasks {Tasks}/Full {Full}.md", "# Full\n\nDone: No\n\nDone: this line is text\n"));
        var result = Import(export);
        Assert.Equal(["Full", "Home", "Sub", "Tasks"], result.Added.Select(note => note.Document.Title).Order());
        var home = Note(result, "Home");
        Assert.Equal([Note(result, "Sub").Id, Note(result, "Tasks").Id], new[] { "Sub", "Tasks" }.Select(text => Guid.Parse(Href(TextNode(home, text))!["scriblucent-note://".Length..])));
        Assert.Equal(["paragraph", "paragraph", "callout", "paragraph", "paragraph"], Blocks(home).Select(Type));
        Assert.Equal(("tip", "💡"), (ScribDoc.Text(Blocks(home)[2]!["attrs"]!["kind"]), ScribDoc.Text(Blocks(home)[2]!["attrs"]!["icon"])));
        Assert.Equal("Remember this linksecond", Shown(Blocks(home)[2]!));
        Assert.Equal("A #word, not a tag, [[brackets]] and 50%% off", Shown(Blocks(home)[3]!));
        Assert.Empty(home.Tags);
        Assert.Single(home.Images);
        Assert.Equal(["horizontalRule", "paragraph", "horizontalRule"], Blocks(Note(result, "Sub")).Select(Type));
        var tasks = Note(result, "Tasks");
        Assert.Equal(["NameDoneNotes: x", "BareYesa, \"b\"", "FullNo"], Blocks(tasks)[0]!["content"]!.AsArray().Select(row => Shown(row!)));
        Assert.Equal(Note(result, "Full").Id, Guid.Parse(Href(TextNode(tasks, "Full"))!["scriblucent-note://".Length..]));
        Assert.Equal(["table", "paragraph"], Blocks(Note(result, "Full")).Select(Type));
        Assert.Empty(result.BrokenLinks);
    }

    [Fact]
    public void One_page_nested_past_any_sense_comes_as_its_text()
    {
        using var export = new Export(($"Deep {Home}.html", Html(Home, "Deep", string.Concat(Enumerable.Repeat("<ul><li>", 1500)) + "deep text")), ($"Fine {Sub}.html", Html(Sub, "Fine", "<p>ok</p>")),
            ($"Deep too {Bare}.html", Html(Bare, "Deep too", string.Concat(Enumerable.Repeat("<details><summary>t</summary>", 700)) + "end")));
        var result = Import(export);
        Assert.Equal(3, result.Added.Count);
        Assert.Contains("deep text", Note(result, "Deep").Content);
        Assert.Equal(2, result.Simplified[Simplification.Html]);
        var markdown = MarkdownScribDoc.Convert(new string('>', 3000) + " deep\nnext", new Alone());
        Assert.EndsWith(" deepnext", Shown(markdown.Doc));
        var property = MarkdownScribDoc.Convert("words", new Alone(), [new("Status", [new string('>', 3000) + " deep"])]);
        Assert.EndsWith(" deepwords", Shown(property.Doc));
    }

    private sealed class Alone : IImportContext
    {
        public bool NewLineBreaks => true;
        public Guid? ResolveNote(string target) => null;
        public JsonObject? Picture(string target, double? width, double? height, out bool found) { found = false; return null; }
    }

    [Fact]
    public async Task A_zip_without_notion_pages_is_refused_and_leaves_nothing_behind()
    {
        using var export = new Export(("photo.png", Png), ("read me.md", "text"));
        Assert.Throws<InvalidDataException>(() => NotionExport.Open(export.Path));
        // Our own page archive is a .zip of another kind.
        var pages = export.Path + ".pages.zip";
        try
        {
            await NoteBranchArchive.ExportAsync([new NoteDocument { Title = "Page", Content = ScribDoc.Serialize(ScribDoc.FromPlainText("text")), ContentFormat = ScribDoc.Format }], pages, System.IO.Path.GetTempPath(), CancellationToken.None);
            Assert.False(NotionExport.Is(pages));
        }
        finally { File.Delete(pages); }
        using var again = File.Open(export.Path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
    }

    // ---- the form of exports since 2025: folders have only the title, <aside> callouts, data-… attributes ----

    private static string Emoji(string icon) => $"<span class=\"icon\" data-emoji=\"{icon}\"></span>";
    private static string Column(string name, string icon) => $"<th><span class=\"icon property-icon\"><img src=\"https://app.notion.com/icons/{icon}_gray.svg\"/></span>{name}</th>";

    [Fact]
    public void Newer_exports_keep_their_tree_though_folders_have_only_a_title()
    {
        using var export = new Export(
            ($"Home {Home}.html", Html(Home, "Home", $"<figure class=\"link-to-page\"><a href=\"Home/Sub%20{Sub}.html\" data-notion-page-id=\"{Guid.Parse(Sub)}\">{Emoji("🛑")}Sub</a></figure>")),
            ($"Home/Sub {Sub}.html", Html(Sub, "Sub", "<p>text</p>")),
            // Two pages of one title have one folder.
            ($"Home/Twin {Tasks}.html", Html(Tasks, "Twin", "<p>first</p>")),
            ($"Home/Twin {Bare}.html", Html(Bare, "Twin", $"<a href=\"Twin/Child%20{Full}.html\">Child</a>")),
            ($"Home/Twin/Child {Full}.html", Html(Full, "Child", "<p>text</p>")));
        var result = Import(export);
        Assert.Equal(5, result.Added.Count);
        Assert.Equal(Note(result, "Home").Id, Note(result, "Sub").ParentNoteId);
        Assert.Equal(result.Added.Single(note => Shown(ScribDoc.Parse(note.Document.Content)) == "Child").Document.Id, Note(result, "Child").ParentNoteId);
        Assert.Equal("🛑 Sub", Shown(Blocks(Note(result, "Home"))[0]!));
        Assert.Empty(result.BrokenLinks);
    }

    [Fact]
    public void Newer_exports_keep_callouts_equations_columns_and_checklists()
    {
        using var export = new Export(($"Home {Home}.html", Html(Home, "Home",
            $"<aside class=\"block-color-red_background callout\" data-notion-callout=\"\" style=\"display:flex\"><div>{Emoji("💡")}</div><div style=\"width:100%\"><strong>See this</strong><br/>Inside</div></aside>"
            + "<div class=\"column-list\" data-notion-column-list=\"\"><div class=\"column\" style=\"width:25%\" data-notion-column-ratio=\"0.25\"><p>Left</p></div><div class=\"column\" style=\"width:75%\"><p>Right</p></div></div>"
            + "<figure class=\"equation\" data-notion-equation=\"E = mc^2\"><div class=\"equation-container\"><span class=\"katex\"><span class=\"katex-html\">E</span></span></div></figure>"
            + "<p>So <span data-notion-inline-equation=\"h=1-q\" class=\"notion-text-equation-token\"><span class=\"katex\">h</span></span> holds, <a href=\"+41 79 000 00 00\" class=\"phone-value\">+41 79 000 00 00</a> or <a href=\"me@example.com\">me@example.com</a></p>"
            + "<ul class=\"to-do-list\"><li>open</li><li><div class=\"checkbox checkbox-on\"></div>done</li></ul>")));
        var result = Import(export);
        var note = Note(result, "Home");
        Assert.Equal(["callout", "columns", "mathBlock", "paragraph", "taskList"], Blocks(note).Select(Type));
        var callout = Blocks(note)[0]!;
        Assert.Equal(("tip", "💡", "See this", "Inside"), (ScribDoc.Text(callout["attrs"]!["kind"]), ScribDoc.Text(callout["attrs"]!["icon"]), ScribDoc.Text(callout["attrs"]!["title"]), Shown(callout)));
        Assert.Equal(["E = mc^2", "h=1-q"], All(note).Select(n => ScribDoc.Text(n["attrs"]?["latex"])).OfType<string>());
        Assert.Equal("mailto:me@example.com", Href(TextNode(note, "me@example.com")));
        Assert.Equal([false, true], All(note).Where(n => Type(n) == "taskItem").Select(n => (bool)n["attrs"]!["checked"]!));
        Assert.Empty(result.BrokenLinks);
        Assert.Empty(result.MissingFiles);
    }

    [Fact]
    public void Newer_exports_keep_databases_with_the_rows_their_view_hides()
    {
        using var export = new Export(
            ($"Home {Home}.html", Html(Home, "Home",
                $"<div id=\"{Guid.Parse(Tasks)}\" class=\"collection-content\"><h4 class=\"collection-title\">Logins</h4><div class=\"collection-content-wrapper\"><table class=\"collection-content\"><colgroup><col style=\"width:60%\"/></colgroup>"
                + $"<thead><tr>{Column("Name", "font")}{Column("Fee", "hashtag")}</tr></thead><tbody><tr><td class=\"cell-title\"><a href=\"Home/Logins/Alpha%20{Bare}.html\">Alpha</a></td><td>9</td></tr></tbody></table></div></div>")),
            ($"Home/Logins {Tasks}.csv", "\uFEFFName,Fee,Note\nAlpha,9,\nBeta,12,x\nGamma,3,\n"),
            ($"Home/Logins/Alpha {Bare}.html", Html(Bare, "Alpha", "", "<tr class=\"property-row property-row-number\"><th>Fee</th><td>9</td></tr>")),
            ($"Home/Logins/Gamma {Full}.html", Html(Full, "Gamma", "<p>words</p>")));
        var result = Import(export);
        // Alpha says nothing its row does not; Gamma is a page of its own, so only Beta is added.
        Assert.Equal(["Gamma", "Home"], result.Added.Select(note => note.Document.Title).Order());
        Assert.Equal("LoginsNameFeeAlpha9Beta12", Shown(ScribDoc.Parse(Note(result, "Home").Content)));
        Assert.Equal(Note(result, "Home").Id, Note(result, "Gamma").ParentNoteId);
        Assert.Empty(result.Media.Online);
        Assert.Empty(result.BrokenLinks);
    }
}
