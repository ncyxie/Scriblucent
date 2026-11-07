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
    /// 2,000-note vault.
    /// </summary>
    private static void ProbeObsidianImport()
    {
        var settings = new AppSettings { EnableAutoSave = false, EnableAiFeatures = false, EnableSpellCheck = false };
        typeof(AppSettingsService).GetField("_cachedSettings", BindingFlags.Static | BindingFlags.NonPublic)!.SetValue(null, settings);
        LoadNativeControlResources("Light"); LocalizationService.SetCulture("en"); MotionPolicy.Configure(MotionPreference.Full, false);
        var store = Path.Combine(_output, "store-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(store);
        WebEditorHost.MediaDirectoryOverride = Path.Combine(store, "NotesMedia");
        var vm = new MainViewModel(settings, loadPersistedContent: false, applyThemeAndCulture: false) { PersistenceDirectoryOverride = store };
        Require(vm.TrySaveNotes(), "Could not initialize the isolated note store."); vm.EnsureEditorStoreLoaded(EditorDocumentKind.Note);
        var clock = Stopwatch.StartNew(); while (!vm.IsNotesDashboardReady && clock.ElapsedMilliseconds < 5000) Pump(25);
        var dashboard = new Window { DataContext = vm, Content = new TextBlock { Text = "Obsidian import probe" }, Width = 800, Height = 600, ShowInTaskbar = false };
        _app.MainWindow = dashboard; dashboard.Show();
        var service = new EditorWorkspaceService(dashboard, vm);
        void Pass(string text) => Console.WriteLine("PASS " + text);
        var root = Path.Combine(_output, "vault-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            WriteFixtureVault(root);
            var result = ObsidianImport.Run(ObsidianVault.Open(root), vm.AllNoteDocuments(), vm.NoteGroupsByName(), vm.NotesMediaPath);
            vm.ApplyVaultImport(result);
            Console.WriteLine($"imported {result.Added.Count} notes, {result.Pictures} pictures, groups [{string.Join(", ", result.Groups.Keys)}]");
            Console.WriteLine($"simplified: {string.Join(", ", result.Simplified.Select(s => $"{s.Key}={s.Value}"))}");
            Console.WriteLine($"broken links: {string.Join(", ", result.BrokenLinks.Select(b => $"{b.Note}->{b.Target}"))}; missing: {string.Join(", ", result.MissingFiles.Select(m => $"{m.Note}->{m.File}"))}");
            Require(result.Added.Count == 8 && vm.Notes.Count == 8, $"Expected 8 imported notes, got {result.Added.Count}.");
            Require(vm.NoteGroupsByName().ContainsKey("Projects / 2024"), "The nested folder did not become its group.");
            Require(result.BrokenLinks.Any(b => b.Target == "Missing note") && result.MissingFiles.Any(m => m.File == "gone.png"), "Broken links and missing pictures were not reported.");
            Pass("a vault imports into groups by folder, reporting broken links and missing pictures");

            // Every note loads in the real editor as the document the import stored.
            var protectedField = typeof(NoteEditorWindow).GetField("_protectedWebContent", BindingFlags.Instance | BindingFlags.NonPublic)!;
            foreach (var imported in result.Added)
            {
                var card = vm.Notes.Single(n => n.Document.Id == imported.Document.Id);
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
            var links = vm.Notes.Single(n => n.Document.Title == "Links");
            var plan = vm.Notes.Single(n => n.Document.Title == "Plan");
            Require(links.Document.Content.Contains($"scriblucent-note://{plan.Document.Id:D}"), "The [[Plan]] link does not name the Plan note.");
            service.Window!.Close(); RespondToWorkspaceDialogs(ModernDialogResult.Primary, ModernDialogResult.Primary); Pump(500);
            service.OpenNote(links);
            var linksEditor = (NoteEditorWindow)service.Window!.Sessions.Single(s => s.Key.Id == links.Document.Id).Editor;
            clock.Restart(); while (!linksEditor.WebEditorDocumentReady && clock.ElapsedMilliseconds < 15000) Pump(25);
            var hrefs = System.Text.Json.Nodes.JsonNode.Parse(System.Text.Json.Nodes.JsonNode.Parse(Wait(linksEditor.WebEditor!.Core!.ExecuteScriptAsync(
                "JSON.stringify([...document.querySelectorAll('a[href^=\"scriblucent-note:\"]')].map(a=>a.getAttribute('href')))")))!.GetValue<string>())!.AsArray()
                .Select(h => h!.GetValue<string>()).ToList();
            Require(hrefs.Count == 4, $"Expected 4 links between notes in the editor, found {hrefs.Count}.");
            Require(hrefs.All(h => vm.FindNoteById(Guid.Parse(new Uri(h).Host)) is not null), "A link names a note that is not in the library.");
            var every = vm.Notes.SelectMany(n => System.Text.RegularExpressions.Regex.Matches(n.Document.Content, "scriblucent-note://([0-9a-f-]{36})").Select(m => Guid.Parse(m.Groups[1].Value)));
            Require(every.All(id => vm.FindNoteById(id) is not null), "An imported link names a missing note.");
            Pass("links between imported notes show in the editor and each names its note (the click itself is the links probe's)");

            // Importing again: unchanged notes stay, a changed one updates, a note edited here is kept.
            File.WriteAllText(Path.Combine(root, "Tables.md"), "| a | b |\n|---|---|\n| changed | row |\n");
            var edited = vm.Notes.Single(n => n.Document.Title == "Empty");
            edited.Document.Content = ScribDoc.Canonicalize(ScribDoc.FromPlainText("written in Scriblucent"))!.ToJsonString();
            File.WriteAllText(Path.Combine(root, "Empty.md"), "changed in the vault");
            var again = ObsidianImport.Run(ObsidianVault.Open(root), vm.AllNoteDocuments(), vm.NoteGroupsByName(), vm.NotesMediaPath);
            var updated = vm.ApplyVaultImport(again);
            RespondToWorkspaceDialogs(ModernDialogResult.Primary, ModernDialogResult.Primary);
            Require(again.Added.Count == 0 && updated == 1 && again.KeptEdits.SequenceEqual(["Empty"]) && again.Unchanged == 6,
                $"Importing again: added {again.Added.Count}, updated {updated}, kept [{string.Join(",", again.KeptEdits)}], unchanged {again.Unchanged}.");
            Require(vm.Notes.Single(n => n.Document.Title == "Tables").Document.Content.Contains("changed") && vm.Notes.Count == 8, "The changed note was not updated in place.");
            Require(vm.Notes.Single(n => n.Document.Title == "Tables").Document.EditHistory.Count > 0, "The update did not keep the previous version.");
            Pass("importing again adds nothing twice, updates the changed note (keeping its previous version) and keeps notes edited here");

            // Undo moves the import to Trash.
            var trashed = vm.TrashImportedNotes(result.BatchId);
            RespondToWorkspaceDialogs(ModernDialogResult.Primary, ModernDialogResult.Primary);
            Require(trashed == 8 && vm.Notes.Count == 0 && vm.TrashedNotes.Count == 8, $"Undo moved {trashed}; {vm.Notes.Count} notes left.");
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
            var big = ObsidianImport.Run(vault, vm.AllNoteDocuments(), vm.NoteGroupsByName(), vm.NotesMediaPath);
            var converted = clock.ElapsedMilliseconds - read;
            var applyClock = Stopwatch.StartNew();
            vm.ApplyVaultImport(big);
            var applied = applyClock.ElapsedMilliseconds;
            Require(vm.Notes.Count == 2000 && big.BrokenLinks.Count == 0, $"The large vault imported {vm.Notes.Count} notes with {big.BrokenLinks.Count} broken links.");
            Console.WriteLine($"2,000 notes: read {read} ms, converted {converted} ms (off the UI thread in the app), added {applied} ms on the UI thread; {big.Groups.Count} groups");
            Pass("a 2,000-note vault imports with every link resolved");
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

    private static byte[] FixturePng(Color color)
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen()) dc.DrawRectangle(new SolidColorBrush(color), null, new Rect(0, 0, 640, 360));
        var bitmap = new RenderTargetBitmap(640, 360, 96, 96, PixelFormats.Pbgra32); bitmap.Render(visual);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = new MemoryStream(); encoder.Save(stream); return stream.ToArray();
    }

    /// <summary>The import dialog and the menu row on screen, in a theme: the preview of the
    /// fixture vault, the result after importing it, and the notes menu with its import rows.</summary>
    private static void ProbeObsidianDialog()
    {
        var theme = Environment.GetCommandLineArgs().Contains("--dark") ? "Dark" : "Light";
        var settings = new AppSettings { EnableAutoSave = false, EnableAiFeatures = false, EnableSpellCheck = false };
        typeof(AppSettingsService).GetField("_cachedSettings", BindingFlags.Static | BindingFlags.NonPublic)!.SetValue(null, settings);
        ThemeManager.SetTheme(theme); LoadNativeControlResources(theme); LocalizationService.SetCulture(Environment.GetCommandLineArgs().Contains("--lt") ? "lt" : "en");
        MotionPolicy.Configure(MotionPreference.Full, false);
        var store = Path.Combine(_output, "store-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(store);
        WebEditorHost.MediaDirectoryOverride = Path.Combine(store, "NotesMedia");
        var vm = new MainViewModel(settings, loadPersistedContent: false, applyThemeAndCulture: false) { PersistenceDirectoryOverride = store };
        Require(vm.TrySaveNotes(), "Could not initialize the isolated note store."); vm.EnsureEditorStoreLoaded(EditorDocumentKind.Note);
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
            CaptureScreen(dialog, "import-files-" + theme + ".png");
            ((System.Windows.Controls.RadioButton)dialog.FindName("VaultMode")).IsChecked = true; Pump(700);
            var vaults = (System.Collections.ObjectModel.ObservableCollection<ObsidianVaultInfo>)typeof(Scriblucent.Views.NoteImportDialog)
                .GetField("_vaults", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(dialog)!;
            vaults.Insert(0, new ObsidianVaultInfo(root, "Fixture vault", DateTime.Now));
            ((ListBox)dialog.FindName("VaultList")).SelectedIndex = 0;
            ((RadioButton)dialog.FindName("FilesMode")).IsChecked = true; Pump(150);
            Require(!((Button)dialog.FindName("PrimaryButton")).IsEnabled, "A stale vault preview enabled file import.");
            ((RadioButton)dialog.FindName("VaultMode")).IsChecked = true;
            var status = (TextBlock)dialog.FindName("StatusText");
            var clock = Stopwatch.StartNew();
            while (status.Text == LocalizationService.GetString("ObsidianReading") && clock.ElapsedMilliseconds < 5000) Pump(50);
            Pump(400);
            void Shot(string name)
            {
                NoteMotionNative.GetWindowRect(new System.Windows.Interop.WindowInteropHelper(dialog).Handle, out var d);
                NoteMotionNative.Capture(new Rect(d.Left, d.Top, d.Right - d.Left, d.Bottom - d.Top), Path.Combine(_output, $"obsidian-dialog-{name}-{theme.ToLowerInvariant()}.png"));
            }
            Console.WriteLine("preview: " + status.Text + " | " + ((TextBlock)dialog.FindName("DetailText")).Text);
            Shot("preview");
            typeof(Scriblucent.Views.NoteImportDialog).GetMethod("Primary_Click", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(dialog, [dialog, new RoutedEventArgs()]);
            clock.Restart();
            while (vm.Notes.Count == 0 && clock.ElapsedMilliseconds < 10000) Pump(50);
            Pump(600);
            Console.WriteLine("done: " + status.Text);
            Shot("done");
            Require(vm.Notes.Count == 8, $"The dialog imported {vm.Notes.Count} notes.");
            Console.WriteLine("PASS the import dialog previews, imports and reports");
            dialog.Close(); Pump(300);
            var filesDialog = new Scriblucent.Views.NoteImportDialog(vm) { Owner = dashboard }; filesDialog.Show(); Pump(200);
            var textFile = Path.Combine(root, "extra.txt"); File.WriteAllText(textFile, "File import text");
            typeof(Scriblucent.Views.NoteImportDialog).GetField("_files", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(filesDialog, new[] { textFile });
            typeof(Scriblucent.Views.NoteImportDialog).GetMethod("Primary_Click", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(filesDialog, [filesDialog, new RoutedEventArgs()]);
            clock.Restart(); while (vm.Notes.Count < 9 && clock.ElapsedMilliseconds < 10000) Pump(50);
            Require(vm.Notes.Count == 9, "File mode did not import its selected files.");
            CaptureScreen(filesDialog, "import-files-done-" + theme + ".png"); filesDialog.Close(); Pump(100);
            var editor = new Scriblucent.NoteEditorWindow(); editor.LoadFromDocument(new NoteDocument { Title = "Custom table" }); editor.Show();
            clock.Restart(); while (!editor.WebEditorDocumentReady && clock.ElapsedMilliseconds < 15000) Pump(50);
            Require(editor.WebEditorDocumentReady, "Custom table editor did not open.");
            var timer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(400) };
            timer.Tick += (_, _) => {
                timer.Stop(); var size = Application.Current.Windows.OfType<Scriblucent.Views.InsertTableDialog>().Single();
                Require(!((Scriblucent.Controls.InlineValidationPresenter)size.FindName("ValidationText")).IsError, "Default sizes triggered an opening error.");
                var help = (Button)size.FindName("HelpButton");
                help.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); Pump(100);
                var helpPopup = (System.Windows.Controls.Primitives.Popup)typeof(Scriblucent.Views.InsertTableDialog).GetField("_help", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(size)!;
                Require(helpPopup.IsOpen, "Size help did not open.");
                help.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Require(!helpPopup.IsOpen, "Size help did not toggle closed.");
                ((TextBox)size.FindName("RowsBox")).Text = "100"; ((TextBox)size.FindName("ColumnsBox")).Text = "20";
                Pump(200); CaptureScreen(size, "custom-table-" + theme + ".png");
                ((Button)size.FindName("ConfirmButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            };
            timer.Start(); var watch = Stopwatch.StartNew();
            typeof(Scriblucent.NoteEditorWindow).GetMethod("CustomTableSize_Click", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(editor, [editor, new RoutedEventArgs()]);
            Pump(500); Require(editor.FlushWebEditor(), "Custom table did not flush.");
            var content = System.Text.Json.Nodes.JsonNode.Parse(editor.WebEditor!.Mirror!.Content)!["content"]!.AsArray();
            var table = content.First(node => node?["type"]?.ToString() == "table")!;
            Require(table["content"]!.AsArray().Count == 100 && table["content"]![0]!["content"]!.AsArray().Count == 20, "Custom dimensions were changed.");
            Console.WriteLine("PASS file mode and maximum custom table insert; dialog plus insertion " + watch.ElapsedMilliseconds + " ms");
            editor.DisposeHostedEditor(); WindowContentEnterHelper.AllowImmediateClose(editor); editor.Close();

        }
        finally
        {
            dashboard.Close(); Pump(100);
            WebEditorHost.MediaDirectoryOverride = null;
        }
    }
}
