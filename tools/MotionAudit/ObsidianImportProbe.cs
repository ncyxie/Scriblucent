using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Scriblucent;
using Scriblucent.Animations;
using Scriblucent.Localization;
using Scriblucent.Models;
using Scriblucent.Services;
using Scriblucent.Services.Import;
using Scriblucent.Services.WebEditor;
using Scriblucent.ViewModels;

internal static partial class Program
{
    /// <summary>
    /// Imports a vault covering Obsidian's Markdown into an isolated library and opens every note in
    /// the real web editor: each must load as itself, its pictures must show and a link between
    /// notes must open its note. Then imports again after a change, undoes the import, and times a
    /// 2,000-note vault and a table of 1,000 rows.
    /// </summary>
    private static void ProbeObsidianImport()
    {
        var settings = new AppSettings { EnableAiFeatures = false, EnableSpellCheck = false };
        typeof(AppSettingsService).GetField("_cachedSettings", BindingFlags.Static | BindingFlags.NonPublic)!.SetValue(null, settings);
        LoadNativeControlResources("Light"); LocalizationService.SetCulture("en"); MotionPolicy.Configure(MotionPreference.Full, false);
        var store = Path.Combine(_output, "store-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(store);
        WebEditorHost.MediaDirectoryOverride = Path.Combine(store, "NotesMedia");
        var vm = new MainViewModel(settings, loadPersistedContent: false, applyThemeAndCulture: false) { PersistenceDirectoryOverride = store };
        Require(vm.Notes.TrySave(), "Could not initialize the isolated note store."); vm.EnsureEditorStoreLoaded(EditorDocumentKind.Note);
        var clock = Stopwatch.StartNew(); while (!vm.Notes.IsReady && clock.ElapsedMilliseconds < 5000) Pump(25);
        var dashboard = new Window { DataContext = vm, Content = new TextBlock { Text = "Obsidian import probe" }, Width = 800, Height = 600, ShowInTaskbar = false };
        _app.MainWindow = dashboard; dashboard.Show();
        var service = new EditorWorkspaceService(dashboard, vm);
        void Pass(string text) => Console.WriteLine("PASS " + text);
        // Beside the window, as the app does it: the window draws the SVGs.
        NoteImportResult Imported(Func<ObsidianVault> open)
        {
            var (library, groups, media) = (vm.Notes.AllDocuments(), vm.Notes.GroupsByName(), vm.Notes.MediaPath);
            return Wait(Task.Run(() => NoteImport.Run(open(), library, groups, media)));
        }
        var root = Path.Combine(_output, "vault-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            WriteFixtureVault(root);
            var result = Imported(() => ObsidianVault.Open(root));
            vm.Notes.ApplyImport(result);
            Console.WriteLine($"imported {result.Added.Count} notes, {result.Media.Pictures} pictures, groups [{string.Join(", ", result.Groups.Keys)}]");
            Console.WriteLine($"simplified: {string.Join(", ", result.Simplified.Select(s => $"{s.Key}={s.Value}"))}");
            Console.WriteLine($"broken links: {string.Join(", ", result.BrokenLinks.Select(b => $"{b.Note}->{b.Target}"))}; missing: {string.Join(", ", result.MissingFiles.Select(m => $"{m.Note}->{m.File}"))}");
            Require(result.AddedPages == 8 && vm.Notes.Items.Count == 9, $"Expected 8 notes and a page for the inner folder, got {result.AddedPages} and {vm.Notes.Items.Count - result.AddedPages}.");
            Require(vm.Notes.GroupsByName().Keys.SequenceEqual(["Projects"]) && result.Added.Single(n => n.Document.Title == "2024").Document.Id == result.Added.Single(n => n.Document.Title == "Plan").Document.ParentNoteId, "The inner folder did not become a page in its folder's group.");
            Require(result.Added.Single(n => n.Document.Title == "Links").Document.Attachments.Single().Name == "doc.pdf", "The PDF did not come along.");
            Require(result.BrokenLinks.Any(b => b.Target == "Missing note") && result.MissingFiles.Any(m => m.File == "gone.png"), "Broken links and missing pictures were not reported.");
            Pass("a vault imports with its folders as groups and pages and its files, reporting broken links and missing pictures");

            // Every note loads in the real editor as the document the import stored.
            var protectedField = typeof(NoteEditorWindow).GetField("_protectedWebContent", BindingFlags.Instance | BindingFlags.NonPublic)!;
            foreach (var imported in result.Added)
            {
                var card = vm.Notes.Items.Single(n => n.Document.Id == imported.Document.Id);
                service.OpenNote(card);
                var session = service.Window!.Sessions.Single(s => s.Key.Id == card.Document.Id);
                var editor = (NoteEditorWindow)session.Editor;
                clock.Restart(); while (!editor.WebEditorDocumentReady && clock.ElapsedMilliseconds < 15000) Pump(25);
                Require(editor.WebEditorDocumentReady && !(bool)protectedField.GetValue(editor)!, $"\"{card.Document.Title}\" did not open in the editor.");
                var core = editor.WebEditor!.Core!;
                var expected = string.Concat(Texts(ScribDoc.Parse(card.Document.Content)));
                var shown = System.Text.Json.Nodes.JsonNode.Parse(Wait(core.ExecuteScriptAsync("scriblucent.editor().getText()")))!.GetValue<string>().Trim();
                Require(Squash(shown) == Squash(expected), $"\"{card.Document.Title}\" shows different text.\nexpected: {expected}\nshown: {shown}");
                var pictures = ScribDocImages.Nodes(ScribDoc.Parse(card.Document.Content)).Count();
                if (pictures > 0)
                {
                    clock.Restart();
                    while (Wait(core.ExecuteScriptAsync("[...document.images].filter(i=>i.complete&&i.naturalWidth>0).length")) != pictures.ToString() && clock.ElapsedMilliseconds < 5000) Pump(50);
                    Require(Wait(core.ExecuteScriptAsync("[...document.images].filter(i=>i.complete&&i.naturalWidth>0).length")) == pictures.ToString(), $"\"{card.Document.Title}\" did not show its {pictures} picture(s).");
                }
                if (card.Document.ImportOrigin!.Closed is { } closed)
                    Require(Wait(core.ExecuteScriptAsync("[...document.querySelectorAll('.note-toggle')].map(t=>t.dataset.blockId+t.classList.contains('folded')).join()"))
                        == '"' + string.Join(',', ScribDoc.Descendants(ScribDoc.Parse(card.Document.Content)).Where(n => ScribDoc.Text(n["type"]) == "toggle").Select(n => ScribDoc.Text(n["attrs"]!["blockId"]) + (closed.Contains(Guid.Parse(ScribDoc.Text(n["attrs"]!["blockId"])!)) ? "true" : "false"))) + '"',
                        $"\"{card.Document.Title}\" did not keep which sections are closed.");
                Require(!session.Editor.WorkspaceDirty, $"Opening \"{card.Document.Title}\" changed it.");
                if (card.Document.Title is "Formatting" or "Lists" or "Plan" or "Tables")
                {
                    var window = service.Window!; window.Width = 1100; window.Height = 900; window.Left = 20; window.Top = 20;
                    NoteMotionNative.BringToForeground(window); Pump(900);
                    NoteMotionNative.GetWindowRect(new System.Windows.Interop.WindowInteropHelper(window).Handle, out var r);
                    NoteMotionNative.Capture(new Rect(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top), Path.Combine(_output, $"obsidian-note-{card.Document.Title.ToLowerInvariant()}.png"));
                }
            }
            Pass($"all {result.Added.Count} notes open in the editor as imported, with their pictures, unchanged");

            // Links between notes show as links in the editor, and each names a note in the library.
            var links = vm.Notes.Items.Single(n => n.Document.Title == "Links");
            var plan = vm.Notes.Items.Single(n => n.Document.Title == "Plan");
            Require(links.Document.Content.Contains($"scriblucent-note://{plan.Document.Id:D}"), "The [[Plan]] link does not name the Plan note.");
            service.Window!.Close(); RespondToWorkspaceDialogs(ModernDialogResult.Primary, ModernDialogResult.Primary); Pump(500);
            service.OpenNote(links);
            var linksEditor = (NoteEditorWindow)service.Window!.Sessions.Single(s => s.Key.Id == links.Document.Id).Editor;
            clock.Restart(); while (!linksEditor.WebEditorDocumentReady && clock.ElapsedMilliseconds < 15000) Pump(25);
            var hrefs = System.Text.Json.Nodes.JsonNode.Parse(System.Text.Json.Nodes.JsonNode.Parse(Wait(linksEditor.WebEditor!.Core!.ExecuteScriptAsync(
                "JSON.stringify([...document.querySelectorAll('a[href^=\"scriblucent-note:\"]')].map(a=>a.getAttribute('href')))")))!.GetValue<string>())!.AsArray()
                .Select(h => h!.GetValue<string>()).ToList();
            Require(hrefs.Count == 6, $"Expected 6 links between notes in the editor, found {hrefs.Count}.");
            Require(hrefs.All(h => vm.Notes.Find(Guid.Parse(new Uri(h).Host)) is not null), "A link names a note that is not in the library.");
            var every = vm.Notes.Items.SelectMany(n => System.Text.RegularExpressions.Regex.Matches(n.Document.Content, "scriblucent-note://([0-9a-f-]{36})").Select(m => Guid.Parse(m.Groups[1].Value)));
            Require(every.All(id => vm.Notes.Find(id) is not null), "An imported link names a missing note.");
            var formatting = vm.Notes.Items.Single(n => n.Document.Title == "Formatting");
            foreach (var place in hrefs.Where(h => h.Contains(formatting.Document.Id.ToString("D"))).Select(h => h.Split('#')[1]))
                Require(ScribDoc.Descendants(ScribDoc.Parse(formatting.Document.Content)).Count(n => ScribDoc.Text(n["attrs"]?["blockId"]) == place) == 1, "A link to a place does not name one block.");
            Pass("links between imported notes show in the editor and each names its note (the click itself is the links probe's)");

            // Importing again: unchanged notes stay, a changed one updates, a note edited here is kept.
            File.WriteAllText(Path.Combine(root, "Tables.md"), "| a | b |\n|---|---|\n| changed | row |\n");
            var edited = vm.Notes.Items.Single(n => n.Document.Title == "Empty");
            edited.Document.Content = ScribDoc.Serialize(ScribDoc.FromPlainText("written in Scriblucent"));
            File.WriteAllText(Path.Combine(root, "Empty.md"), "changed in the vault");
            var again = Imported(() => ObsidianVault.Open(root));
            var updated = vm.Notes.ApplyImport(again);
            RespondToWorkspaceDialogs(ModernDialogResult.Primary, ModernDialogResult.Primary);
            Require(again.Added.Count == 0 && updated == 1 && again.KeptEdits.SequenceEqual(["Empty"]) && again.Unchanged == 6 && vm.Notes.Items.Count == 9,
                $"Importing again: added {again.Added.Count}, updated {updated}, kept [{string.Join(",", again.KeptEdits)}], unchanged {again.Unchanged}.");
            Require(vm.Notes.Items.Single(n => n.Document.Title == "Tables").Document.Content.Contains("changed"), "The changed note was not updated in place.");
            Require(vm.Notes.Items.Single(n => n.Document.Title == "Tables").Document.EditHistory.Count > 0, "The update did not keep the previous version.");
            Pass("importing again adds nothing twice, updates the changed note (keeping its previous version) and keeps notes edited here");

            // Undo moves the import to Trash.
            var trashed = vm.Notes.TrashImported(result.BatchId);
            RespondToWorkspaceDialogs(ModernDialogResult.Primary, ModernDialogResult.Primary);
            Require(trashed == 9 && vm.Notes.Items.Count == 0 && vm.Notes.Trash.Count == 9, $"Undo moved {trashed}; {vm.Notes.Items.Count} notes left.");
            Pass("undoing the import moves its notes to Trash");

            // A large vault.
            var large = Path.Combine(_output, "large-" + Guid.NewGuid().ToString("N")[..8]);
            for (var i = 0; i < 2000; i++)
            {
                var folder = Path.Combine(large, $"Area {i % 20}", $"Topic {i % 7}"); Directory.CreateDirectory(folder);
                File.WriteAllText(Path.Combine(folder, $"Note {i}.md"), $"---\ntags: [t{i % 9}]\n---\n# Note {i}\nSee [[Note {(i + 1) % 2000}]] and **bold** text.\n\n- [ ] task\n- item\n\n| a | b |\n|---|---|\n| 1 | 2 |\n");
            }
            clock.Restart();
            var vault = ObsidianVault.Open(large);
            var read = clock.ElapsedMilliseconds;
            var big = Imported(() => vault);
            var converted = clock.ElapsedMilliseconds - read;
            var applyClock = Stopwatch.StartNew();
            vm.Notes.ApplyImport(big);
            var applied = applyClock.ElapsedMilliseconds;
            Require(big.AddedPages == 2000 && vm.Notes.Items.Count == 2140 && big.BrokenLinks.Count == 0, $"The large vault imported {vm.Notes.Items.Count} notes with {big.BrokenLinks.Count} broken links.");
            Console.WriteLine($"2,000 notes: read {read} ms, converted {converted} ms (off the UI thread in the app), added {applied} ms on the UI thread; {big.Groups.Count} groups");
            Pass("a 2,000-note vault imports with every link resolved");

            // A database of 1,000 rows is one table in a note.
            var database = Path.Combine(_output, "database-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(database);
            File.WriteAllText(Path.Combine(database, "Rows.md"), "| Name | Done | Kind | Date | Notes |\n|---|---|---|---|---|\n" + string.Concat(Enumerable.Range(1, 1000).Select(i => $"| Row {i} | Yes | kind {i % 7} | 2026-01-{i % 28 + 1:00} | some words about row {i} |\n")));
            vm.Notes.ApplyImport(Imported(() => ObsidianVault.Open(database)));
            for (var i = 0; i < 2; i++)
            {
                clock.Restart(); var note = vm.Notes.Items.Single(n => n.Document.Title == (i == 0 ? "Rows" : "Note 1")); service.OpenNote(note);
                var opened = (NoteEditorWindow)service.Window!.Sessions.Single(s => s.Key.Id == note.Document.Id).Editor;
                while (!opened.WebEditorDocumentReady && clock.ElapsedMilliseconds < 20000) Pump(10);
                Require(opened.WebEditorDocumentReady, "A note with 1,000 table rows did not open.");
                Console.WriteLine($"opened {(i == 0 ? "1,000 table rows" : "a short note")} in {clock.ElapsedMilliseconds} ms");
            }
        }
        finally
        {
            RespondToWorkspaceDialogs(ModernDialogResult.Primary, ModernDialogResult.Primary);
            service.Window?.Close(); Pump(300);
            WindowCloseCascade.TryCloseOwnedWindows(dashboard); dashboard.Close(); Pump(100);
            WebEditorHost.MediaDirectoryOverride = null;
        }
    }

    // The letters a note shows, whatever separates its blocks.
    private static string Squash(string text) => new(text.Where(c => !char.IsWhiteSpace(c)).ToArray());

    private static IEnumerable<string> Texts(System.Text.Json.Nodes.JsonNode? node)
    {
        if (node is not System.Text.Json.Nodes.JsonObject obj) yield break;
        if (ScribDoc.Text(obj["type"]) == "text") yield return ScribDoc.Text(obj["text"]) ?? "";
        foreach (var child in obj["content"] as System.Text.Json.Nodes.JsonArray ?? []) foreach (var text in Texts(child)) yield return text;
    }

    private static void WriteFixtureVault(string root)
    {
        void Write(string relative, string text) { var path = Path.Combine(root, relative); Directory.CreateDirectory(Path.GetDirectoryName(path)!); File.WriteAllText(path, text); }
        Directory.CreateDirectory(Path.Combine(root, ".obsidian"));
        File.WriteAllText(Path.Combine(root, ".obsidian", "app.json"), "{\"strictLineBreaks\": false}");
        Write("Formatting.md", """
            # Heading one
            ## Heading two
            ##### Heading five

            Plain **bold** *italic* ~~strike~~ ==highlight== `code` <u>under</u> H<sub>2</sub>O x<sup>2</sup>
            Next line after a single break.

            ---

            > A quote
            > over two lines

            > [!warning] Watch out
            > Callout body with **bold**.

            ```csharp
            var x = 1;
            ```

            Hidden %%comment%% text ^block-id

            > [!question]- A closed question
            > Its answer.

            > [!tip]+ An open one
            > Its text.

            ==🔴Red== and ==🟢green== marks, a note^[written in place].

            Inline $e = mc^2$ math.

            $$
            \int_0^1 x\,dx
            $$

            A footnote[^1].

            [^1]: The footnote text.
            """);
        Write("Lists.md", """
            - one
              - two
                - three
            - [ ] open task
            - [x] done task
            - [-] cancelled task
              - nested bullet

            3. third
            4. fourth

            - ```
              code first
              ```
            """);
        Write("Tables.md", """
            | Left | Centre | Right |
            |:-----|:------:|------:|
            | [[Links\|link]] | **b** | 3 |
            | short |
            """);
        Write("Projects/2024/Plan.md", """
            ---
            tags: [project, planning]
            aliases: [Roadmap]
            created: 2024-03-05
            status: active
            owner: "[[Links]]"
            ---
            # Plan #inline-tag

            ![[diagram.png|200]]
            ![Photo](../../attachments/photo.png)
            ![[gone.png]]
            ![[Lists]]
            """);
        Write("Links.md", """
            [[Plan]] [[Roadmap|via alias]] [[Tables#Left]] [markdown](Lists.md) [web](https://example.com) <https://autolink.example>
            [[Formatting#Heading two]] [[Formatting#^block-id|to a line]]
            [[Missing note]] ![[doc.pdf]] ![[vector.svg]]
            """);
        Write("Empty.md", "");
        Write("Only properties.md", "---\nstatus: draft\n---\n");
        Write("Projects/Overview.md", "Overview of [[Plan]].");
        Directory.CreateDirectory(Path.Combine(root, "attachments"));
        File.WriteAllBytes(Path.Combine(root, "attachments", "diagram.png"), FixturePng(Colors.CornflowerBlue));
        File.WriteAllBytes(Path.Combine(root, "attachments", "photo.png"), FixturePng(Colors.MediumPurple));
        File.WriteAllBytes(Path.Combine(root, "attachments", "doc.pdf"), "%PDF-1.4"u8.ToArray());
        File.WriteAllText(Path.Combine(root, "attachments", "vector.svg"), "<svg xmlns='http://www.w3.org/2000/svg'/>");
    }

    /// <summary>A small export as Notion packs it: pages in a zip inside a zip, a database, a picture and a file.</summary>
    private static string WriteFixtureExport(string folder)
    {
        const string trip = "11111111111111111111111111111111", packing = "22222222222222222222222222222222", places = "33333333333333333333333333333333", museum = "44444444444444444444444444444444", cafe = "55555555555555555555555555555555";
        static string Html(string id, string title, string body, string properties = "") => $"<html><head><title>{title}</title></head><body><article id=\"{Guid.Parse(id)}\" class=\"page sans\"><header><h1 class=\"page-title\">{title}</h1>{properties}</header><div class=\"page-body\">{body}</div></article></body></html>";
        static string Row(string kind) => $"<table class=\"properties\"><tbody><tr class=\"property-row property-row-select\"><th>Kind</th><td><span class=\"selected-value\">{kind}</span></td></tr></tbody></table>";
        static void Zip(Stream to, params (string Name, byte[] Bytes)[] files)
        {
            using var zip = new System.IO.Compression.ZipArchive(to, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true);
            foreach (var (name, bytes) in files) { using var entry = zip.CreateEntry(name).Open(); entry.Write(bytes); }
        }
        static byte[] Bytes(string text) => System.Text.Encoding.UTF8.GetBytes(text);
        using var inner = new MemoryStream();
        Zip(inner,
            ($"Trip to Rome {trip}.html", Bytes(Html(trip, "Trip to Rome",
                $"<p>Everything for the trip: <a href=\"Trip%20to%20Rome%20{trip}/Packing%20{packing}.html\">Packing</a> and <a href=\"Trip%20to%20Rome%20{trip}/Places%20{places}.html\">Places</a>.</p>"
                + "<figure class=\"block-color-yellow_background callout\"><div style=\"font-size:1.5em\"><span class=\"icon\">💡</span></div><div style=\"width:100%\"><p><strong>Book early</strong></p><p>The museum sells out a week ahead.</p></div></figure>"
                + "<h2>To do</h2><ul class=\"to-do-list\"><li><div class=\"checkbox checkbox-on\"></div><span>Tickets</span></li></ul><ul class=\"to-do-list\"><li><div class=\"checkbox checkbox-off\"></div><span>Hotel</span></li></ul>"
                + "<ul class=\"toggle\"><li><details open=\"\"><summary>Costs</summary><p>Around <mark class=\"highlight-red\">400 euros</mark>.</p></details></li></ul>"
                + "<div class=\"column-list\"><div style=\"width:50%\" class=\"column\"><p>Morning: walk</p></div><div style=\"width:50%\" class=\"column\"><p>Evening: dinner</p></div></div>"
                + $"<figure class=\"image\"><a href=\"Trip%20to%20Rome%20{trip}/map.png\"><img style=\"width:240px\" src=\"Trip%20to%20Rome%20{trip}/map.png\"/></a></figure><figure><div class=\"source\"><a href=\"Trip%20to%20Rome%20{trip}/tickets.pdf\">tickets.pdf</a></div></figure>"))),
            ($"Trip to Rome {trip}/map.png", FixturePng(Colors.SeaGreen)), ($"Trip to Rome {trip}/tickets.pdf", Bytes("%PDF-1.4")),
            ($"Trip to Rome {trip}/Packing {packing}.html", Bytes(Html(packing, "Packing", "<ul class=\"bulleted-list\"><li>Shoes</li></ul>"))),
            ($"Trip to Rome {trip}/Places {places}.html", Bytes(Html(places, "Places", $"<table class=\"collection-content\"><thead><tr><th>Name</th><th>Kind</th></tr></thead><tbody><tr><td class=\"cell-title\"><a href=\"Places%20{places}/Museum%20{museum}.html\">Museum</a></td><td><span class=\"selected-value\">Art</span></td></tr><tr><td class=\"cell-title\"><a href=\"Places%20{places}/Cafe%20{cafe}.html\">Cafe</a></td><td><span class=\"selected-value\">Food</span></td></tr></tbody></table>"))),
            ($"Trip to Rome {trip}/Places {places}/Museum {museum}.html", Bytes(Html(museum, "Museum", "<p>Closed on Mondays.</p>", Row("Art")))),
            ($"Trip to Rome {trip}/Places {places}/Cafe {cafe}.html", Bytes(Html(cafe, "Cafe", "", Row("Food")))));
        var path = Path.Combine(folder, "Export-3f1c0a52-7be1-4c1d-9a51-2f7d1f0f6c11.zip");
        using var outer = File.Create(path);
        Zip(outer, ("Export-3f1c0a52-7be1-4c1d-9a51-2f7d1f0f6c11-Part-1.zip", inner.ToArray()));
        return path;
    }

    private static byte[] FixturePng(Color color)
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen()) dc.DrawRectangle(new SolidColorBrush(color), null, new Rect(0, 0, 640, 360));
        var bitmap = new RenderTargetBitmap(640, 360, 96, 96, PixelFormats.Pbgra32); bitmap.Render(visual);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = new MemoryStream(); encoder.Save(stream); return stream.ToArray();
    }

    private static void CaptureWindow(Window window, string name)
    {
        NoteMotionNative.GetWindowRect(new System.Windows.Interop.WindowInteropHelper(window).Handle, out var r);
        NoteMotionNative.Capture(new Rect(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top), Path.Combine(_output, name));
    }

    /// <summary>The import dialog and the menu row on screen, in a theme: the preview of the
    /// fixture vault, the result after importing it, and the notes menu with its import rows.</summary>
    private static void ProbeObsidianDialog()
    {
        var theme = Environment.GetCommandLineArgs().Contains("--dark") ? "Dark" : "Light";
        var settings = new AppSettings { EnableAiFeatures = false, EnableSpellCheck = false };
        typeof(AppSettingsService).GetField("_cachedSettings", BindingFlags.Static | BindingFlags.NonPublic)!.SetValue(null, settings);
        ThemeManager.SetTheme(theme); LoadNativeControlResources(theme); LocalizationService.SetCulture(Environment.GetCommandLineArgs().Contains("--lt") ? "lt" : "en");
        MotionPolicy.Configure(MotionPreference.Full, false);
        var store = Path.Combine(_output, "store-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(store);
        WebEditorHost.MediaDirectoryOverride = Path.Combine(store, "NotesMedia");
        var vm = new MainViewModel(settings, loadPersistedContent: false, applyThemeAndCulture: false) { PersistenceDirectoryOverride = store };
        Require(vm.Notes.TrySave(), "Could not initialize the isolated note store."); vm.EnsureEditorStoreLoaded(EditorDocumentKind.Note);
        var menu = new Scriblucent.Controls.DashboardCreateMenu
        {
            CreateLabel = LocalizationService.GetString("NewNoteAction"), QuickAddLabel = LocalizationService.GetString("QuickAddNote"),
            ImportLabel = LocalizationService.GetString("ImportNotes")
        };
        var dashboard = new Window { DataContext = vm, Width = 900, Height = 700, Left = 60, Top = 60, WindowStartupLocation = WindowStartupLocation.Manual,
            Content = new Grid { Background = (Brush)Application.Current.FindResource("WindowBackground"), Children = { menu } } };
        _app.MainWindow = dashboard; dashboard.Show(); NoteMotionNative.BringToForeground(dashboard); Pump(600);
        var root = Path.Combine(_output, "vault-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            menu.IsOpen = true; Pump(600);
            var handle = new System.Windows.Interop.WindowInteropHelper(dashboard).Handle;
            NoteMotionNative.GetWindowRect(handle, out var r);
            NoteMotionNative.Capture(new Rect(r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top), Path.Combine(_output, $"obsidian-menu-{theme.ToLowerInvariant()}.png"));
            menu.IsOpen = false; Pump(300);

            WriteFixtureVault(root);
            var dialog = new Scriblucent.Views.NoteImportDialog(vm) { Owner = dashboard };
            dialog.Show(); Pump(650);
            Require(((System.Windows.Controls.RadioButton)dialog.FindName("FilesMode")).IsChecked == true, "Files is not the default mode.");
            CaptureWindow(dialog, "import-files-" + theme + ".png");
            ((System.Windows.Controls.RadioButton)dialog.FindName("VaultMode")).IsChecked = true; Pump(700);
            var vaults = (System.Collections.ObjectModel.ObservableCollection<ObsidianVaultInfo>)typeof(Scriblucent.Views.NoteImportDialog)
                .GetField("_vaults", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(dialog)!;
            vaults.Insert(0, new ObsidianVaultInfo(root, "Fixture vault", DateTime.Now));
            ((ListBox)dialog.FindName("VaultList")).SelectedIndex = 0;
            ((RadioButton)dialog.FindName("FilesMode")).IsChecked = true; Pump(150);
            Require(Equals(((Button)dialog.FindName("PrimaryButton")).Content, LocalizationService.GetString("ChooseImportFiles")), "With no files chosen, the main button does not choose them.");
            ((RadioButton)dialog.FindName("VaultMode")).IsChecked = true;
            var status = (TextBlock)dialog.FindName("StatusText");
            var clock = Stopwatch.StartNew();
            while (status.Text == LocalizationService.GetString("NoteImportReading") && clock.ElapsedMilliseconds < 5000) Pump(50);
            Pump(400);
            Console.WriteLine("preview: " + status.Text + " | " + ((TextBlock)dialog.FindName("DetailText")).Text);
            CaptureWindow(dialog, "obsidian-dialog-preview-" + theme + ".png");
            typeof(Scriblucent.Views.NoteImportDialog).GetMethod("Primary_Click", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(dialog, [dialog, new RoutedEventArgs()]);
            clock.Restart();
            while (vm.Notes.Items.Count == 0 && clock.ElapsedMilliseconds < 10000) Pump(50);
            Pump(600);
            Console.WriteLine("done: " + status.Text);
            CaptureWindow(dialog, "obsidian-dialog-done-" + theme + ".png");
            Require(vm.Notes.Items.Count == 9, $"The dialog imported {vm.Notes.Items.Count} notes.");
            Console.WriteLine("PASS the import dialog previews, imports and reports");
            dialog.Close(); Pump(300);
            var filesDialog = new Scriblucent.Views.NoteImportDialog(vm) { Owner = dashboard }; filesDialog.Show(); Pump(200);
            var textFile = Path.Combine(root, "extra.txt"); File.WriteAllText(textFile, "File import text");
            typeof(Scriblucent.Views.NoteImportDialog).GetField("_files", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(filesDialog, new[] { textFile });
            typeof(Scriblucent.Views.NoteImportDialog).GetMethod("Primary_Click", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(filesDialog, [filesDialog, new RoutedEventArgs()]);
            clock.Restart(); while (vm.Notes.Items.Count < 10 && clock.ElapsedMilliseconds < 10000) Pump(50);
            Require(vm.Notes.Items.Count == 10, "File mode did not import its selected files.");
            CaptureWindow(filesDialog, "import-files-done-" + theme + ".png"); filesDialog.Close(); Pump(100);
            // Notion: the empty tab, the export's preview and its result.
            var notion = new Scriblucent.Views.NoteImportDialog(vm) { Owner = dashboard }; notion.Show(); Pump(300);
            var notionStatus = (TextBlock)notion.FindName("StatusText"); var notionMode = (RadioButton)notion.FindName("NotionMode");
            notionMode.IsChecked = true; Pump(500); CaptureWindow(notion, "import-notion-empty-" + theme + ".png");
            Require(Equals(((Button)notion.FindName("PrimaryButton")).Content, LocalizationService.GetString("NotionChooseFile")), "With no export chosen, the main button does not choose it.");
            typeof(Scriblucent.Views.NoteImportDialog).GetField("_notionFile", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(notion, WriteFixtureExport(_output));
            ((RadioButton)notion.FindName("FilesMode")).IsChecked = true; Pump(100); notionMode.IsChecked = true; Pump(50);
            clock.Restart(); while (!((Button)notion.FindName("PrimaryButton")).IsEnabled && clock.ElapsedMilliseconds < 8000) Pump(50);
            Pump(300); Console.WriteLine("notion preview: " + notionStatus.Text + " | " + ((TextBlock)notion.FindName("DetailText")).Text + " | " + ((TextBlock)notion.FindName("ReportText")).Text);
            CaptureWindow(notion, "import-notion-preview-" + theme + ".png");
            var before = vm.Notes.Items.Count;
            typeof(Scriblucent.Views.NoteImportDialog).GetMethod("Primary_Click", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(notion, [notion, new RoutedEventArgs()]);
            clock.Restart(); while (vm.Notes.Items.Count == before && clock.ElapsedMilliseconds < 10000) Pump(50);
            Pump(500); Console.WriteLine("notion done: " + notionStatus.Text); CaptureWindow(notion, "import-notion-done-" + theme + ".png");
            Require(vm.Notes.Items.Count == before + 4, $"The Notion export brought {vm.Notes.Items.Count - before} notes.");
            notion.Close(); Pump(200);
            Console.WriteLine("PASS a Notion export previews and imports from its own tab");
            var trip = new Scriblucent.NoteEditorWindow(); trip.LoadFromDocument(vm.Notes.Items.Single(n => n.Document.Title == "Trip to Rome").Document); trip.Width = 900; trip.Height = 1000; trip.Show();
            clock.Restart(); while (!trip.WebEditorDocumentReady && clock.ElapsedMilliseconds < 15000) Pump(50);
            Require(trip.WebEditorDocumentReady, "The Notion page did not open."); Pump(900); CaptureWindow(trip, "import-notion-note-" + theme + ".png");
            trip.DisposeHostedEditor(); trip.Close(); Pump(100);
            var editor = new Scriblucent.NoteEditorWindow(); editor.LoadFromDocument(new NoteDocument { Title = "Custom table" }); editor.Show();
            clock.Restart(); while (!editor.WebEditorDocumentReady && clock.ElapsedMilliseconds < 15000) Pump(50);
            Require(editor.WebEditorDocumentReady, "Custom table editor did not open.");
            var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
            timer.Tick += (_, _) => {
                timer.Stop(); var size = Application.Current.Windows.OfType<Scriblucent.Views.InsertTableDialog>().Single();
                Require(!((Scriblucent.Controls.InlineValidationPresenter)size.FindName("ValidationText")).IsError, "Default sizes triggered an opening error.");
                ((TextBox)size.FindName("RowsBox")).Text = "100"; ((TextBox)size.FindName("ColumnsBox")).Text = "20";
                Pump(200); CaptureWindow(size, "custom-table-" + theme + ".png");
                ((Button)size.FindName("ConfirmButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            };
            timer.Start(); var watch = Stopwatch.StartNew();
            typeof(Scriblucent.NoteEditorWindow).GetMethod("CustomTableSize_Click", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(editor, [editor, new RoutedEventArgs()]);
            Pump(500); Require(editor.FlushWebEditor(), "Custom table did not flush.");
            var content = System.Text.Json.Nodes.JsonNode.Parse(editor.WebEditor!.Mirror!.Content)!["content"]!.AsArray();
            var table = content.First(node => node?["type"]?.ToString() == "table")!;
            Require(table["content"]!.AsArray().Count == 100 && table["content"]![0]!["content"]!.AsArray().Count == 20, "Custom dimensions were changed.");
            Console.WriteLine("PASS file mode and maximum custom table insert; dialog plus insertion " + watch.ElapsedMilliseconds + " ms");
            editor.DisposeHostedEditor(); editor.Close();

        }
        finally
        {
            dashboard.Close(); Pump(100);
            WebEditorHost.MediaDirectoryOverride = null;
        }
    }
}
