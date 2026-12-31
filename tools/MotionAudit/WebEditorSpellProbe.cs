using System.IO;
using System.Reflection;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using Scriblucent;
using Scriblucent.Animations;
using Scriblucent.Localization;
using Scriblucent.Models;
using Scriblucent.Services;
using Scriblucent.ViewModels;

internal static partial class Program
{
    /// <summary>
    /// Spell-check in the web editor with an in-memory dictionary (as --spell-check uses):
    /// squiggles under the misspelled words only, the spelling menu's suggestion, Ignore and its
    /// undo item, Add to Dictionary, turning spell-check off, and the context menu's place.
    /// </summary>
    private static void ProbeWebEditorSpell()
    {
        DictionaryOf("This", "is", "a", "and", "beside", "correct", "word", "text", "note");
        var settings = new AppSettings
        {
            EnableAiFeatures = false, EnableSpellCheck = true,
            IsEditorFontPanelOpen = true
        };
        typeof(AppSettingsService).GetField("_cachedSettings", BindingFlags.Static | BindingFlags.NonPublic)!.SetValue(null, settings);
        LoadNativeControlResources("Light"); LocalizationService.SetCulture("en");
        MotionPolicy.Configure(MotionPreference.Full, false);
        var store = Path.Combine(_output, "store");
        Directory.CreateDirectory(store);
        var vm = new MainViewModel(settings, loadPersistedContent: false, applyThemeAndCulture: false) { PersistenceDirectoryOverride = store };
        Require(vm.Notes.TrySave(), "Could not initialize the isolated note store.");
        vm.EnsureEditorStoreLoaded(EditorDocumentKind.Note);
        var startup = System.Diagnostics.Stopwatch.StartNew();
        while (!vm.Notes.IsReady && startup.ElapsedMilliseconds < 5000) Pump(25);
        var dashboard = new Window { DataContext = vm, Content = new TextBlock { Text = "Dashboard" }, Width = 800, Height = 600, ShowActivated = false, ShowInTaskbar = false };
        _app.MainWindow = dashboard;
        dashboard.Show(); Pump(50);
        var service = new EditorWorkspaceService(dashboard, vm);
        var checks = new List<string>();
        void Pass(string text) { checks.Add("PASS " + text); Console.WriteLine("PASS " + text); }
        var note = vm.Notes.AddFromFile(new NoteDocument { Title = "Spelling", SpellCheckLanguages = ["en_US"], Content = "This is mispeled text and wrod beside a nnote" });
        try
        {
            service.OpenNote(note);
            var window = service.Window!;
            window.ShowInTaskbar = false;
            var session = window.Sessions.Single(s => s.Key.Id == note.Document.Id);
            var editor = (NoteEditorWindow)session.Editor;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            while (editor.WebEditor is not { IsReady: true, Mirror: not null } && clock.ElapsedMilliseconds < 15000) Pump(25);
            Require(editor.WebEditor is { IsReady: true, Mirror: not null }, "The web editor did not become ready.");
            var core = editor.WebEditor!.Core!;
            string Js(string script) => Wait(core.ExecuteScriptAsync(script));
            string[] Marked() => JsonNode.Parse(JsonNode.Parse(Js("JSON.stringify(document.querySelectorAll('.spell-block > div').length ? scriblucent.misspelled() : [])"))!.GetValue<string>())!
                .AsArray().Select(node => node!.GetValue<string>()).ToArray();
            void WaitForMarks(Func<string[], bool> done, string because)
            {
                var wait = System.Diagnostics.Stopwatch.StartNew();
                while (!done(Marked()) && wait.ElapsedMilliseconds < 4000) Pump(50);
                Require(done(Marked()), $"{because}: {string.Join(",", Marked())}.");
            }
            ContextMenu RightClick(string word)
            {
                var point = JsonNode.Parse(JsonNode.Parse(Js($$"""
                    (() => {
                      const walker = document.createTreeWalker(document.querySelector('.note-surface'), NodeFilter.SHOW_TEXT);
                      for (let n = walker.nextNode(); n; n = walker.nextNode()) {
                        const i = n.textContent.indexOf('{{word}}');
                        if (i < 0) continue;
                        const r = document.createRange(); r.setStart(n, i); r.setEnd(n, i + {{word.Length}});
                        const b = r.getBoundingClientRect();
                        return JSON.stringify({ x: b.x + b.width / 2, y: b.y + b.height / 2 });
                      }
                      return 'null';
                    })()
                    """))!.GetValue<string>())!;
                var x = point["x"]!.GetValue<double>().ToString(System.Globalization.CultureInfo.InvariantCulture);
                var y = point["y"]!.GetValue<double>().ToString(System.Globalization.CultureInfo.InvariantCulture);
                Wait(core.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent", $"{{\"type\":\"mousePressed\",\"x\":{x},\"y\":{y},\"button\":\"right\",\"clickCount\":1}}"));
                Wait(core.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent", $"{{\"type\":\"mouseReleased\",\"x\":{x},\"y\":{y},\"button\":\"right\",\"clickCount\":1}}"));
                Pump(500);
                var menu = PresentationSource.CurrentSources.OfType<HwndSource>().Select(source => source.RootVisual).OfType<DependencyObject>()
                    .SelectMany(ControlTree).OfType<ContextMenu>().FirstOrDefault(m => m.IsOpen);
                Require(menu is not null, $"Right-click on '{word}' did not open a menu.");
                return menu!;
            }
            void Choose(ContextMenu menu, string header)
            {
                var item = menu.Items.OfType<MenuItem>().FirstOrDefault(candidate => (string)candidate.Header == header);
                Require(item is not null, $"The menu has no '{header}': {string.Join(" | ", menu.Items.OfType<MenuItem>().Select(candidate => candidate.Header))}.");
                item!.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                menu.IsOpen = false;
                Pump(300);
            }

            WaitForMarks(marks => marks.OrderBy(m => m).SequenceEqual(new[] { "mispeled", "nnote", "wrod" }), "The misspelled words are not the ones marked");
            window.Topmost = true; window.Activate(); Pump(300);
            CaptureScreen(window, "web-spell-Light.png");
            window.Topmost = false;
            pass("squiggles under exactly the misspelled words");

            bool UnderlinesMatch() => Js("""
                (() => {
                  const text = document.querySelector('.note-surface p').firstChild;
                  const expected = ['mispeled','wrod','nnote'].flatMap(word => {
                    const start=text.textContent.indexOf(word), range=document.createRange();
                    range.setStart(text,start);range.setEnd(text,start+word.length);
                    return Array.from(range.getClientRects()).filter(r=>r.width>0);
                  });
                  const pieces=Array.from(document.querySelectorAll('.spell-block > div')).map(e=>e.getBoundingClientRect());
                  return expected.length===pieces.length && expected.every(r=>pieces.some(p=>Math.abs(p.left-r.left)<1 && Math.abs(p.top-(r.bottom-3))<1 && Math.abs(p.width-r.width)<1));
                })()
                """) == "true";
            Pump(250); Require(UnderlinesMatch(), "Initial underline geometry does not match the words.");
            Js("document.getElementById('editor').style.width='200px'"); Pump(350);
            Require(UnderlinesMatch(), "Underlines stayed at old positions after a host-only width change.");
            Js("document.getElementById('editor').style.width=''"); Pump(350);
            Require(UnderlinesMatch(), "Underlines stayed at old positions after releasing a frozen width.");
            var originalWidth = window.Width; window.MinWidth = 0; window.Width = 600; Pump(350);
            Require(UnderlinesMatch(), "Underlines stayed at old positions after resizing the window.");
            window.Width = originalWidth; Pump(350);
            Require(UnderlinesMatch(), "Underlines did not recover after expanding the window.");
            pass("underline geometry follows host width, frozen-width release, window shrink and expansion");

            var spelling = RightClick("wrod");
            Require(spelling.Items.OfType<MenuItem>().First().Header as string == "word", "The first suggestion for 'wrod' is not 'word'.");
            Choose(spelling, "word");
            Require(Js("scriblucent.editor().state.doc.textContent").Contains("and word beside", StringComparison.Ordinal), "The suggestion did not replace the word.");
            WaitForMarks(marks => !marks.Contains("wrod") && !marks.Contains("word"), "The corrected word is still marked");
            pass("a suggestion replaces the word");

            Choose(RightClick("mispeled"), LocalizationService.GetString("SpellCheckIgnore"));
            WaitForMarks(marks => !marks.Contains("mispeled"), "Ignore left the mark");
            Choose(RightClick("mispeled"), LocalizationService.GetString("SpellCheckUnignoreWord"));
            WaitForMarks(marks => marks.Contains("mispeled"), "Stop ignoring did not bring the mark back");
            pass("Ignore in this note, and its undo item");

            Choose(RightClick("nnote"), LocalizationService.GetString("SpellCheckAddToDictionary"));
            WaitForMarks(marks => !marks.Contains("nnote"), "Add to Dictionary left the mark");
            Require(AppSettingsService.Load().SpellCheckCustomWords.Contains("nnote"), "The word was not added to the custom dictionary.");
            pass("Add to Dictionary");

            var plain = RightClick("beside");
            Require(plain.Items.OfType<MenuItem>().Any(item => (string)item.Header == LocalizationService.GetString("Copy")), "A correct word did not get the normal menu.");
            var defaults = new ContextMenu();
            if (Application.Current.TryFindResource(typeof(ContextMenu)) is Style style) defaults.Style = style;
            Require(plain.HorizontalOffset - defaults.HorizontalOffset > 0 && plain.VerticalOffset - defaults.VerticalOffset > 0,
                "The menu lost the style's offset correction.");
            plain.IsOpen = false; Pump(200);
            pass("a correct word gets the normal menu, placed with the style's offsets");

            // Formulas sitting right between misspelled words get the formula menu, not the spelling menu;
            // right-clicking the adjacent misspelled word afterwards still gets the spelling menu.
            Js("""
                (() => {
                  const e = scriblucent.editor();
                  e.commands.setContent({ type: 'doc', content: [
                    { type: 'paragraph', content: [{ type: 'text', text: 'mispeled' }, { type: 'mathInline', attrs: { latex: 'x^2' } }, { type: 'text', text: 'wrod' }] },
                    { type: 'mathBlock', attrs: { latex: 'E = mc^2' } },
                    { type: 'paragraph', content: [{ type: 'text', text: 'mispeled' }] },
                    { type: 'paragraph', content: [{ type: 'text', text: 'note' }] }
                  ] });
                })()
                """);
            WaitForMarks(marks => marks.Contains("mispeled") && marks.Contains("wrod"), "The misspelled words around formulas were not marked");
            ContextMenu RightClickElement(string selector)
            {
                var point = JsonNode.Parse(JsonNode.Parse(Js($"(() => {{ const b = document.querySelector('{selector}').getBoundingClientRect(); return JSON.stringify({{ x: b.x + b.width / 2, y: b.y + b.height / 2 }}); }})()"))!.GetValue<string>())!;
                var x = point["x"]!.GetValue<double>().ToString(System.Globalization.CultureInfo.InvariantCulture);
                var y = point["y"]!.GetValue<double>().ToString(System.Globalization.CultureInfo.InvariantCulture);
                Wait(core.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent", $"{{\"type\":\"mousePressed\",\"x\":{x},\"y\":{y},\"button\":\"right\",\"clickCount\":1}}"));
                Wait(core.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent", $"{{\"type\":\"mouseReleased\",\"x\":{x},\"y\":{y},\"button\":\"right\",\"clickCount\":1}}"));
                Pump(500);
                var menu = PresentationSource.CurrentSources.OfType<HwndSource>().Select(source => source.RootVisual).OfType<DependencyObject>()
                    .SelectMany(ControlTree).OfType<ContextMenu>().FirstOrDefault(m => m.IsOpen);
                Require(menu is not null, $"Right-click on '{selector}' did not open a menu.");
                return menu!;
            }
            var inlineFormulaMenu = RightClickElement(".note-math-inline");
            var inlineHeaders = inlineFormulaMenu.Items.OfType<MenuItem>().Select(item => item.Header as string).ToArray();
            Require(inlineHeaders.Contains(LocalizationService.GetString("FormulaEdit"))
                && inlineHeaders.Contains(LocalizationService.GetString("FormulaToDisplay"))
                && inlineHeaders.Contains(LocalizationService.GetString("Delete"))
                && !inlineHeaders.Contains(LocalizationService.GetString("SpellCheckIgnore")),
                $"Inline formula between misspelled words opened wrong menu: {string.Join(" | ", inlineHeaders)}");
            Choose(inlineFormulaMenu, LocalizationService.GetString("FormulaEdit"));
            Require(Js("!!document.activeElement?.matches('.note-math-source')") == "true", "Edit formula from context menu did not open and focus the formula editor.");
            Js("document.activeElement.dispatchEvent(new KeyboardEvent('keydown',{key:'Escape',bubbles:true,cancelable:true}))"); Pump(150);
            // Copying a clicked inline or display formula puts its LaTeX on the clipboard and pastes cleanly with formatting.
            var copyInlineMenu = RightClickElement(".note-math-inline");
            Choose(copyInlineMenu, LocalizationService.GetString("Copy"));
            Pump(300);
            Require(Clipboard.GetText() == "$x^2$", $"Copying an inline formula put '{Clipboard.GetText()}' on the clipboard instead of '$x^2$'.");
            Js("(() => { const e = scriblucent.editor(); e.commands.setTextSelection(e.state.doc.content.size - 1); })()"); Pump(100);
            var pasteInlineMenu = RightClickElement(".note-surface > p:last-child");
            Choose(pasteInlineMenu, LocalizationService.GetString("PasteKeepFormatting"));
            Pump(300);
            Require(Js("document.querySelectorAll('.note-math-inline').length") == "2", "Pasting a copied inline formula with formatting did not insert a second inline formula.");
            var blockFormulaMenu = RightClickElement(".note-math-block");
            var blockHeaders = blockFormulaMenu.Items.OfType<MenuItem>().Select(item => item.Header as string).ToArray();
            Require(blockHeaders.Contains(LocalizationService.GetString("FormulaEdit"))
                && blockHeaders.Contains(LocalizationService.GetString("FormulaToInline"))
                && blockHeaders.Contains(LocalizationService.GetString("Delete"))
                && !blockHeaders.Contains(LocalizationService.GetString("SpellCheckIgnore")),
                $"Display formula between misspelled lines opened wrong menu: {string.Join(" | ", blockHeaders)}");
            Choose(blockFormulaMenu, LocalizationService.GetString("Copy"));
            Pump(300);
            Require(Clipboard.GetText() == "$$E = mc^2$$", $"Copying a display formula put '{Clipboard.GetText()}' on the clipboard instead of '$$E = mc^2$$'.");
            var pasteBlockMenu = RightClickElement(".note-surface > p:last-child");
            Choose(pasteBlockMenu, LocalizationService.GetString("PasteKeepFormatting"));
            Pump(300);
            Require(Js("document.querySelectorAll('.note-math-block').length") == "2", "Pasting a copied display formula with formatting did not insert a second display formula.");
            var deleteBlockMenu = RightClickElement(".note-math-block");
            Choose(deleteBlockMenu, LocalizationService.GetString("Delete"));
            Require(Js("document.querySelectorAll('.note-math-block').length") == "1", "Delete from display formula context menu did not delete the formula.");
            var adjacentWordMenu = RightClick("wrod");
            Require(adjacentWordMenu.Items.OfType<MenuItem>().First().Header as string == "word",
                "Right-clicking a misspelled word after selecting a formula did not open the spelling menu.");
            adjacentWordMenu.IsOpen = false; Pump(200);
            pass("formulas between misspelled words open the formula menu (Edit, Switch, Delete), and adjacent misspelled words still open the spelling menu");

            // Right-click menus on attachments, embeds, dividers, footnotes, and text selections expose and execute Delete & context actions.
            Js("""
                (() => {
                  const e = scriblucent.editor();
                  e.commands.setContent({ type: 'doc', content: [
                    { type: 'paragraph', content: [{ type: 'text', text: 'note text' }, { type: 'footnoteRef', attrs: { id: '00000000-0000-4000-8000-000000000001' } }, { type: 'text', text: ' word' }] },
                    { type: 'horizontalRule' },
                    { type: 'attachment', attrs: { mediaId: '753756a8-2196-4e4d-9b27-a1ccab333c14', src: 'sample.pdf', name: 'Report.pdf', size: 512, mime: 'application/pdf' } },
                    { type: 'noteEmbed', attrs: { note: '00000000-0000-4000-8000-0000000000aa', title: 'Linked note' } },
                    { type: 'footnotes', content: [{ type: 'footnote', attrs: { id: '00000000-0000-4000-8000-000000000001' }, content: [{ type: 'paragraph', content: [{ type: 'text', text: 'correct text' }] }] }] }
                  ] });
                })()
                """);
            Pump(300);
            var attachmentMenu = RightClickElement(".note-attachment");
            var attachmentHeaders = attachmentMenu.Items.OfType<MenuItem>().Select(item => item.Header as string).ToArray();
            Require(attachmentHeaders.Contains(LocalizationService.GetString("NotePreview"))
                && attachmentHeaders.Contains(LocalizationService.GetString("NoteSaveCopy"))
                && attachmentHeaders.Contains(LocalizationService.GetString("NoteOpenExternal"))
                && attachmentHeaders.Contains(LocalizationService.GetString("Delete")),
                $"Attachment right-click menu missing actions: {string.Join(" | ", attachmentHeaders)}");
            Choose(attachmentMenu, LocalizationService.GetString("Delete"));
            Require(Js("document.querySelectorAll('.note-attachment').length") == "0", "Delete from attachment context menu did not delete the attachment.");

            var embedMenu = RightClickElement(".note-embed");
            var embedHeaders = embedMenu.Items.OfType<MenuItem>().Select(item => item.Header as string).ToArray();
            Require(embedHeaders.Contains(LocalizationService.GetString("Delete")),
                $"Embed right-click menu missing Delete: {string.Join(" | ", embedHeaders)}");
            Choose(embedMenu, LocalizationService.GetString("Delete"));
            Require(Js("document.querySelectorAll('.note-embed').length") == "0", "Delete from embed context menu did not delete the embed.");

            var hrMenu = RightClickElement(".note-surface hr");
            var hrDel = hrMenu.Items.OfType<MenuItem>().FirstOrDefault(i => (string)i.Header == LocalizationService.GetString("Delete"));
            Require(hrDel is { IsEnabled: true }, "Horizontal rule right-click menu did not enable Delete.");
            Choose(hrMenu, LocalizationService.GetString("Delete"));
            Require(Js("document.querySelectorAll('.note-surface hr').length") == "0", "Delete from divider context menu did not delete the divider.");

            var fnRefMenu = RightClickElement(".footnote-ref");
            var fnRefHeaders = fnRefMenu.Items.OfType<MenuItem>().Select(item => item.Header as string).ToArray();
            Require(fnRefHeaders.Contains(LocalizationService.GetString("FootnoteEditMenu"))
                && fnRefHeaders.Contains(LocalizationService.GetString("FootnoteDelete")),
                $"Footnote reference context menu missing actions: {string.Join(" | ", fnRefHeaders)}");
            Choose(fnRefMenu, LocalizationService.GetString("FootnoteEditMenu"));
            Require(Js("scriblucent.editor().state.selection.$from.parent.textContent") == "\"correct text\"",
                "Edit footnote from reference context menu did not jump to the footnote body.");

            var fnBodyMenu = RightClickElement(".note-footnote p");
            var fnBodyHeaders = fnBodyMenu.Items.OfType<MenuItem>().Select(item => item.Header as string).ToArray();
            Require(fnBodyHeaders.Contains(LocalizationService.GetString("FootnoteBack"))
                && fnBodyHeaders.Contains(LocalizationService.GetString("FootnoteDelete")),
                $"Footnote body context menu missing actions: {string.Join(" | ", fnBodyHeaders)}");
            Choose(fnBodyMenu, LocalizationService.GetString("FootnoteBack"));
            Require(Js("scriblucent.editor().state.selection.$from.parent.textContent").Contains("note text", StringComparison.Ordinal),
                "Back to text from footnote body context menu did not return to the main paragraph.");

            var fnDeleteMenu = RightClickElement(".footnote-number");
            Choose(fnDeleteMenu, LocalizationService.GetString("FootnoteDelete"));
            Require(Js("document.querySelectorAll('.footnote-ref, .note-footnote').length") == "0",
                "Delete footnote from footnote number context menu did not remove the footnote.");

            Js("scriblucent.editor().commands.setTextSelection({ from: 1, to: 5 })"); Pump(100);
            var selectionMenu = RightClick("note");
            var delSelection = selectionMenu.Items.OfType<MenuItem>().FirstOrDefault(i => (string)i.Header == LocalizationService.GetString("Delete"));
            Require(delSelection is { IsEnabled: true }, "Text selection context menu did not enable Delete.");
            Choose(selectionMenu, LocalizationService.GetString("Delete"));
            Require(!Js("scriblucent.editor().state.doc.textContent").Contains("note", StringComparison.Ordinal),
                "Delete from text selection context menu did not delete the selected text.");
            pass("right-click menus on attachments, embeds, dividers, footnotes, and text selections expose and execute Delete and block actions");

            settings.EnableSpellCheck = false;
            editor.ApplySpellCheckPreference(false);
            WaitForMarks(marks => marks.Length == 0, "Turning spell-check off left marks");
            pass("turning spell-check off removes the marks");
        }
        catch (Exception error)
        {
            Console.WriteLine("FAIL " + error.Message);
            throw;
        }
        finally
        {
            RespondToWorkspaceDialogs(ModernDialogResult.Primary, ModernDialogResult.Primary, ModernDialogResult.Primary);
            WindowCloseCascade.TryCloseOwnedWindows(dashboard);
            dashboard.Close(); Pump(100);
            File.WriteAllLines(Path.Combine(_output, "web-editor-spell.txt"), checks);
        }

        void pass(string text) => Pass(text);
    }

    /// <summary>Only this English dictionary is there; the person's own are never touched, and none is fetched.</summary>
    private static void DictionaryOf(params string[] words)
    {
        SpellCheckDictionaryService.Folder = Path.Combine(_output, "dictionaries");
        var folder = Directory.CreateDirectory(Path.Combine(SpellCheckDictionaryService.Folder, "en_US")).FullName;
        File.WriteAllText(Path.Combine(folder, "en_US.aff"), "SET UTF-8\nTRY esianrtolcdugmphbyfvkwz\n");
        File.WriteAllLines(Path.Combine(folder, "en_US.dic"), [words.Length.ToString(), .. words]);
    }
}
