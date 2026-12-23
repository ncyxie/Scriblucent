using System.IO;
using System.Reflection;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using Scriblucent;
using Scriblucent.Animations;
using Scriblucent.Controls;
using Scriblucent.Localization;
using Scriblucent.Models;
using Scriblucent.Services;
using Scriblucent.Services.WebEditor;
using Scriblucent.ViewModels;

internal static partial class Program
{
    /// <summary>A long note opens after its window and is read on another thread: nothing the user
    /// does meanwhile may lose text, save a half-opened note or overwrite a damaged one.</summary>
    private static void ProbeWebEditorLongNote()
    {
        var settings = new AppSettings { EnableAutoSave = false, EnableAiFeatures = false, EnableSpellCheck = false };
        typeof(AppSettingsService).GetField("_cachedSettings", BindingFlags.Static | BindingFlags.NonPublic)!.SetValue(null, settings);
        LoadNativeControlResources("Light"); LocalizationService.SetCulture("en"); MotionPolicy.Configure(MotionPreference.Full, false);
        var store = Path.Combine(_output, "store"); Directory.CreateDirectory(store);
        var vm = new MainViewModel(settings, loadPersistedContent: false, applyThemeAndCulture: false) { PersistenceDirectoryOverride = store };
        Require(vm.TrySaveNotes(), "Could not initialize the isolated library.");
        vm.EnsureEditorStoreLoaded(EditorDocumentKind.Note);
        Until(() => vm.IsNotesDashboardReady, "The isolated dashboard did not load.");
        var dashboard = new Window { DataContext = vm, Content = new TextBlock { Text = "Long note probe" }, Width = 800, Height = 600, ShowInTaskbar = false };
        _app.MainWindow = dashboard; dashboard.Show();
        var service = new EditorWorkspaceService(dashboard, vm);
        var checks = new List<string>();
        void Pass(string text) { checks.Add("PASS " + text); Console.WriteLine(checks[^1]); }
        static object? Field(object owner, string name) => owner.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(owner);

        const int lines = 4000;
        JsonObject Line(string text) => new()
        {
            ["type"] = "paragraph",
            ["attrs"] = new JsonObject { ["lineHeight"] = 1.5 },
            ["content"] = new JsonArray(new JsonObject { ["type"] = "text", ["text"] = text,
                ["marks"] = new JsonArray(new JsonObject { ["type"] = "textStyle", ["attrs"] = new JsonObject { ["fontFamily"] = "Calibri", ["fontSize"] = "14" } }) })
        };
        string Long(string name, JsonObject? picture = null, int lines = lines, JsonObject[]? first = null)
        {
            var blocks = Enumerable.Range(0, lines).Select(i => (JsonNode)Line($"{name} line {i} with a few ordinary words ąčęėįšųūž")).ToList();
            blocks.InsertRange(0, first ?? []);
            if (picture is not null) blocks.Insert(1, new JsonObject { ["type"] = "paragraph", ["content"] = new JsonArray(picture) });
            return ScribDoc.Serialize(ScribDoc.Doc(blocks.ToArray()!));
        }
        NoteCardViewModel Add(string title, string content) => vm.AddNoteFromDocument(new NoteDocument { Title = title, Content = content, ContentFormat = ScribDoc.Format, FontFamily = "Calibri", FontSize = 14 });
        (EditorSession Session, NoteEditorWindow Editor) Start(NoteCardViewModel note)
        {
            service.OpenNote(note);
            var session = service.Window!.Sessions.Single(s => s.Key.Id == note.Document.Id);
            return (session, (NoteEditorWindow)session.Editor);
        }
        (EditorSession Session, NoteEditorWindow Editor) Open(NoteCardViewModel note)
        {
            var opened = Start(note);
            Until(() => opened.Editor.WebEditorDocumentReady, "The note did not load.");
            return opened;
        }
        string Plain(string content) => ScribDocText.Plain(ScribDoc.Parse(content));
        void Type(NoteEditorWindow editor, string text) => editor.WebEditor!.Command(EditorCommand.Paste, new JsonObject { ["text"] = text });

        // The page's native window lies over the note's area (elsewhere, or hidden, only the note's background shows).
        bool InSight(NoteEditorWindow editor)
        {
            var surface = editor.WebEditor!; var view = (FrameworkElement)Field(surface, "_view")!;
            return view.IsVisible && PresentationSource.FromVisual(surface) is not null && Math.Abs(view.TranslatePoint(new Point(), surface).X) < 1;
        }
        // Pumps until the note is in sight; before that the page must never lie there without its text.
        void ArrivesDrawn(NoteEditorWindow editor, string error)
        {
            var timer = System.Diagnostics.Stopwatch.StartNew();
            while (!InSight(editor) && timer.ElapsedMilliseconds < 15000) Pump(10);
            Require(InSight(editor), error + " never came into sight.");
            var view = ((Microsoft.Web.WebView2.Wpf.WebView2)Field(editor.WebEditor!, "_view")!);
            // Moved into the window it redraws; until then the box shows its own background, so nothing flashes.
            var drawing = System.Diagnostics.Stopwatch.StartNew(); bool Drawn() => WindowPicture.Take(view.Handle) is { } picture && !WindowPicture.IsBlank(picture);
            while (!Drawn() && drawing.ElapsedMilliseconds < 400) Pump(10);
            Require(Drawn(), error + " stayed empty.");
        }

        string Script(NoteEditorWindow editor, string script)
        {
            var task = editor.WebEditor!.Core!.ExecuteScriptAsync(script); Wait(task); return task.Result;
        }
        void Press(NoteEditorWindow editor, string letter)
        {
            foreach (var type in new[] { "keyDown", "keyUp" })
                Wait(editor.WebEditor!.Core!.CallDevToolsProtocolMethodAsync("Input.dispatchKeyEvent",
                    new JsonObject { ["type"] = type, ["key"] = letter, ["text"] = type == "keyDown" ? letter : "" }.ToJsonString()));
        }
        // A note whose first blocks are on the page while the rest is still on its way.
        (EditorSession Session, NoteEditorWindow Editor) Started(NoteCardViewModel note)
        {
            var opened = Start(note);
            Until(() => opened.Editor.WebEditor?.Core is not null && Script(opened.Editor, "scriblucent.editor().state.doc.childCount") is var count && int.TryParse(count, out var shown) && shown >= 200, "The note's first blocks did not show.");
            Require(!opened.Editor.WebEditorDocumentReady, "The whole note came at once: nothing was shown early.");
            return opened;
        }

        try
        {
            // The first note of the window: the page also has to wait for the window's entrance.
            var entrance = Add("Entrance", Long("Entrance"));
            var (_, entering) = Start(entrance);
            ArrivesDrawn(entering, "A long note opened with its window");
            Open(Add("Short", ScribDoc.Serialize(ScribDoc.Doc([Line("A short note")]))));

            var content = Long("Plain"); Require(content.Length > ScribDoc.LongLength, "The fixture is not a long note.");
            var plain = Add("Plain", content);
            var (session, editor) = Start(plain);
            Require(!editor.WebEditorDocumentReady, "The window waited for the long note.");
            Require(!editor.WorkspaceDirty && !editor.WorkspaceAutoSaveEligible, "A note still opening counts as edited.");
            ArrivesDrawn(editor, "A long note in a tab");
            Until(() => editor.WebEditorDocumentReady, "The long note did not load.");
            Pump(300);
            Require(editor.WebEditor!.Mirror!.Content == content && !editor.WorkspaceDirty, "Opening changed the long note.");
            Require(service.Window!.SaveSession(session, false) && plain.Document.Content == content, "Saving an untouched long note changed it.");
            Pass("the window comes first, and opening and saving leave the stored text exactly as it was");

            Type(editor, "FIRST ");
            Pump(2500);
            Require(editor.WebEditor.Mirror!.PlainText.StartsWith("FIRST Plain line 0", StringComparison.Ordinal) && editor.WorkspaceDirty, "The copy kept after a pause in typing is missing the typed text.");
            Type(editor, "SECOND ");
            Pump(700);
            Type(editor, "THIRD ");
            Require(service.Window.SaveSession(session, false), "A long note did not save.");
            Require(Plain(plain.Document.Content).StartsWith("FIRST SECOND THIRD Plain line 0", StringComparison.Ordinal), "Text typed just before saving was lost.");
            Pump(2500);
            Require(Plain(editor.WebEditor.Mirror!.Content).StartsWith("FIRST SECOND THIRD ", StringComparison.Ordinal) && !editor.WorkspaceDirty, "An older copy replaced a newer one.");
            Pass("text typed right before a save is in it, and a late older copy never replaces a newer one");

            for (var i = 0; i < 3; i++) { editor.WebEditor.Command(EditorCommand.Undo); Pump(60); }
            Wait(editor.WebEditor.FlushAsync());
            Require(editor.WebEditor.Mirror!.Content == content, "Undo did not bring the long note back exactly.");
            Require(service.Window.SaveSession(session, false) && plain.Document.Content == content, "The undone long note did not save as it was.");
            Pass("undo brings back the exact note");

            var behind = Add("Behind", Long("Behind"));
            service.OpenNoteInBackground(behind);
            session = service.Window.Sessions.Single(s => s.Key.Id == behind.Document.Id); editor = (NoteEditorWindow)session.Editor;
            Until(() => editor.WebEditorDocumentReady, "A long note in a background tab did not load.");
            Pump(500);
            Require(!InSight(editor), "A background tab's page came into sight.");
            service.Window.FocusDocument(session.Key);
            ArrivesDrawn(editor, "A long note first shown after loading behind");
            var covered = Add("Covered", Long("Covered"));
            (_, editor) = Start(covered);
            var page = (IWindowMotionParticipant)editor.WebEditor!;
            Pump(60); page.FreezeAsync(); // what a dialog or the side panel does
            Until(() => editor.WebEditorDocumentReady, "A long note under a dialog did not load.");
            Pump(600);
            Require(!InSight(editor), "The page came into sight over a dialog.");
            page.Thaw();
            ArrivesDrawn(editor, "A long note after a dialog closed");
            Pass("the page comes into sight only with its text: with its window, in a tab, from behind and after a dialog");

            // A disk that does not answer: opening the file waits until it is let go.
            var slow = Add("Slow", Long("Slow", lines: 16000)); var slowly = slow.Document.Content;
            var hasty = Add("Hasty", Long("Hasty", lines: 16000)); var hastily = hasty.Document.Content;
            Require(vm.TrySaveNotes(), "The library did not save.");
            Until(() => { if (slow.Document.Text.Inside is null && hasty.Document.Text.Inside is null) return true; slow.Document.LastModified = slow.Document.LastModified.AddSeconds(1); vm.TrySaveNotes(); return false; }, "The texts did not move to their files.");
            HeldFile Hold(NoteCardViewModel note)
            {
                // Whatever read the texts before this (search, the card) is done, and nothing holds them any more.
                Pump(1500);
                typeof(NoteText).GetField("_read", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(note.Document.Text, null);
                return new HeldFile(Path.Combine(note.Document.Text.Folder!, note.Document.Text.File!));
            }
            using (var disk = Hold(slow))
            {
                var opening = System.Diagnostics.Stopwatch.StartNew();
                (session, editor) = Start(slow);
                var returned = opening.ElapsedMilliseconds;
                Until(() => disk.IsWanted, "Nothing asked for the held file: the check proves nothing.");
                double longest = 0; var pause = System.Diagnostics.Stopwatch.StartNew();
                for (var i = 0; i < 100; i++) { Pump(10); longest = Math.Max(longest, pause.Elapsed.TotalMilliseconds); pause.Restart(); }
                Require(returned < 1000 && longest < 250, $"The window stood still while the disk did not answer (opening {returned} ms, then up to {longest:0} ms).");
                Require(!editor.WebEditorDocumentReady && editor.WebEditor!.IsParked, "The note opened, or its empty page came into the window, without its file.");
                Require(!editor.WorkspaceDirty && !editor.WorkspaceAutoSaveEligible, "A note waiting for its file counts as edited.");
                editor.TitleTextBox.Text = "Slow, renamed";
                disk.Release();
                ArrivesDrawn(editor, "A note from a slow disk");
                Until(() => editor.WebEditorDocumentReady, "The note did not open after its file came.");
                Require(editor.WebEditor!.Mirror!.Content == slowly, "A slow disk changed the note.");
                Require(service.Window!.SaveSession(session, false) && slow.Document.Title == "Slow, renamed" && slow.Document.Content == slowly, "A title typed while the disk did not answer was lost.");
                Console.WriteLine($"INFO a disk that does not answer: opening returned after {returned} ms, longest pause {longest:0} ms");
            }
            using (var disk = Hold(hasty))
            {
                (session, editor) = Start(hasty);
                Until(() => disk.IsWanted, "Nothing asked for the second held file.");
                service.OpenNote(slow); Pump(200);
                disk.Release();
                Until(() => editor.WebEditorDocumentReady, "A note left while it waited for its file did not open.");
                Require(editor.WebEditor!.Mirror!.Content == hastily, "The note left behind holds other text.");
            }
            Pass("a disk that does not answer never stops the window, and the note comes whole once it does");

            // What is sent around a long text arrives around it, though the text travels by another way.
            var ordered = Add("Ordered", ScribDoc.Serialize(ScribDoc.Doc([Line("End")])));
            (_, editor) = Open(ordered);
            var expected = "";
            for (var i = 0; i < 6; i++)
            {
                var body = new string((char)('a' + i), ScribDoc.LongLength + 50_000 * i);
                Type(editor, $"<{i}"); Type(editor, body); Type(editor, $"{i}>");
                if (i == 3) { Type(editor, body); expected += $"<{i}{body}{i}>{body}"; } else expected += $"<{i}{body}{i}>";
            }
            Wait(editor.WebEditor!.FlushAsync());
            Require(editor.WebEditor.Mirror!.PlainText.StartsWith(expected + "End", StringComparison.Ordinal), "Long and short messages reached the page in another order, or changed.");
            Pass("long texts and the short messages around them reach the page in the order they were sent");

            const string Scroll = "document.getElementById('editor').scrollTop";
            var ahead = Add("Ahead", Long("Ahead", lines: 16000)); var written = ahead.Document.Content;
            (session, editor) = Started(ahead);
            Script(editor, "scriblucent.editor().view.dom.focus({ preventScroll: true }); " + Scroll + " = 1500");
            Press(editor, "x");
            Script(editor, "document.querySelector('#editor p').dispatchEvent(new InputEvent('beforeinput', { bubbles: true, cancelable: true, inputType: 'deleteContentBackward' }))");
            Require(!editor.WebEditorDocumentReady, "The note was whole before it could be typed into: the check proves nothing.");
            Until(() => editor.WebEditorDocumentReady, "The note shown early did not become whole.");
            Pump(500);
            Require(editor.WebEditor!.Mirror!.Content == written && !editor.WorkspaceDirty, "Typing into a half-loaded note changed it.");
            Require(Script(editor, Scroll) == "1500", "The note scrolled away from its reader when the rest arrived: " + Script(editor, Scroll));
            Require(Script(editor, "scriblucent.editor().state.doc.childCount") == "16000", "Part of the note is missing on the page.");
            Press(editor, "x");
            Until(() => editor.WorkspaceDirty, "A whole note does not take typing.");
            Wait(editor.WebEditor.FlushAsync());
            Require(Plain(editor.WebEditor.Mirror!.Content).StartsWith("xAhead line 0", StringComparison.Ordinal), "The first key typed into the whole note went elsewhere.");
            Pass("a long note can be read and scrolled while the rest arrives, is not changed meanwhile, and stays where it was scrolled to");

            // A checkbox and a callout's title have handlers of their own, and an input method writes past
            // every event that can be refused.
            JsonObject[] controls =
            [
                new() { ["type"] = "taskList", ["content"] = new JsonArray(new JsonObject { ["type"] = "taskItem", ["content"] = new JsonArray(Line("Task")) }) },
                new() { ["type"] = "callout", ["attrs"] = new JsonObject { ["title"] = "Title" }, ["content"] = new JsonArray(Line("Inside")) }
            ];
            var clicked = Add("Clicked", Long("Clicked", lines: 16000, first: controls));
            (session, editor) = Started(clicked);
            const string Tick = "document.querySelector('.note-check').dispatchEvent(new MouseEvent('mousedown', { bubbles: true, cancelable: true }))";
            Script(editor, Tick);
            var refused = Script(editor, "(() => { const title = document.querySelector('#editor input'); return !title.dispatchEvent(new InputEvent('beforeinput', { bubbles: true, cancelable: true, inputType: 'insertText', data: 'x' })); })()");
            Script(editor, "scriblucent.editor().view.dom.focus({ preventScroll: true })");
            Wait(editor.WebEditor!.Core!.CallDevToolsProtocolMethodAsync("Input.imeSetComposition", "{\"text\":\"ime\",\"selectionStart\":3,\"selectionEnd\":3}"));
            Wait(editor.WebEditor!.Core!.CallDevToolsProtocolMethodAsync("Input.insertText", "{\"text\":\"ime\"}"));
            Require(!editor.WebEditorDocumentReady, "The note was whole before it was clicked: the check proves nothing.");
            Require(refused == "true", "A callout's title takes typing that cannot be kept.");
            Until(() => editor.WebEditorDocumentReady, "The clicked note did not become whole."); Pump(500);
            Require(editor.WebEditor!.Mirror!.Content == clicked.Document.Content && !editor.WorkspaceDirty, "A click or an input method changed a half-loaded note.");
            Require(!Script(editor, "scriblucent.editor().view.dom.textContent.slice(0, 200)").Contains("ime"), "The page shows text the note does not hold.");
            Script(editor, Tick); Wait(editor.WebEditor.FlushAsync());
            Require(editor.WebEditor.Mirror!.Content.Contains("\"checked\":true"), "A whole note's checkbox does not answer.");
            Pass("checkboxes, titles and input methods change nothing until the note is whole, and work from then on");

            // The answer to a question asked meanwhile comes before the app has read the whole note.
            var linked = Add("Linked", Long("Linked", lines: 16000));
            (_, editor) = Started(linked);
            Script(editor, "scriblucent.editor().commands.setTextSelection({ from: 1, to: 7 })");
            var pasted = (Task)typeof(NoteEditorWindow).GetMethod("PastePageLinkAsync", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(editor, ["https://example.com/", "Example"])!;
            Wait(pasted);
            Until(() => editor.WebEditorDocumentReady, "The linked note did not load."); Wait(editor.WebEditor!.FlushAsync());
            Require(editor.WebEditor.Mirror!.Content.Contains("https://example.com/") && editor.WorkspaceDirty, "A link pasted while the note was loading was dropped.");
            var cut = Add("Cut", Long("Cut", lines: 16000));
            (_, editor) = Started(cut);
            Script(editor, "scriblucent.editor().commands.setTextSelection({ from: 1, to: 5 })");
            var chosen = editor.WebEditor!.RequestAsync(HostMessage.CopySelection, new JsonObject()); Wait(chosen);
            Require(ScribDoc.Text(chosen.Result["text"]) == "Cut ", "The chosen text was not read.");
            typeof(NoteEditorWindow).GetMethod("SendWebEditorCommand", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(editor,
                [EditorCommand.CutSelection, new JsonObject { ["version"] = chosen.Result["version"]?.DeepClone(), ["selection"] = chosen.Result["selection"]?.DeepClone() }]);
            Until(() => editor.WebEditorDocumentReady, "The cut note did not load."); Wait(editor.WebEditor.FlushAsync());
            Require(Plain(editor.WebEditor.Mirror!.Content).StartsWith("line 0 ", StringComparison.Ordinal), "Text cut while the note was loading stayed in it.");
            Pass("a link pasted and text cut while the note is loading reach the whole note");

            var broken = Add("Broken", Long("Broken", lines: 16000)); var kept = broken.Document.Content;
            (session, editor) = Started(broken);
            Type(editor, "LOST ");
            var flush = editor.WebEditor!.FlushAsync();
            Script(editor, "scriblucent.editor().view.updateState = () => { throw new Error('The check stops the load here.'); }");
            Until(() => (bool)Field(editor, "_webEditorFailed")!, "A load that failed halfway is not reported.");
            Until(() => flush.IsCompleted, "A save asked during a failed load was never answered.");
            Require(flush.IsFaulted && editor.WebEditor?.Mirror is null, "Part of a note was taken for the whole.");
            Pump(600);
            Require(broken.Document.Content == kept && !InSight(editor), "A half-loaded note was saved or stayed open for editing.");
            ((Button)editor.FindName("RetryEditorButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Until(() => !(bool)Field(editor, "_webEditorFailed")! && editor.WebEditorDocumentReady, "Retry did not bring the note back.");
            Require(editor.WebEditor!.Mirror!.Content == kept, "Retry brought back only part of the note.");
            Pass("a load that fails halfway never passes its part off as the note, and Retry brings it whole");

            var held = Add("Held", Long("Held", lines: 16000));
            (session, editor) = Started(held);
            Type(editor, "PASTED ");
            Wait(editor.WebEditor!.FlushAsync());
            Require(Plain(editor.WebEditor.Mirror!.Content) is var whole && whole.StartsWith("PASTED Held line 0", StringComparison.Ordinal) && whole.Contains("Held line 15999 "), "A paste or a save during loading lost text.");
            Until(() => editor.WebEditorDocumentReady, "The note did not load."); Pump(300);
            Require(editor.WorkspaceDirty && service.Window.SaveSession(session, false) && Plain(held.Document.Content).StartsWith("PASTED Held line 0", StringComparison.Ordinal), "A paste during loading was not saved.");
            Pass("what is pasted while the rest arrives goes into the whole note, and a save waits for all of it");

            var named = Add("Named", Long("Named", lines: 16000));
            (_, editor) = Started(named);
            editor.TitleTextBox.Focus(); System.Windows.Input.Keyboard.Focus(editor.TitleTextBox);
            Require(editor.TitleTextBox.IsKeyboardFocused, "The title did not take the keyboard.");
            Until(() => editor.WebEditorDocumentReady, "The note did not load."); Pump(400);
            Require(editor.TitleTextBox.IsKeyboardFocused, "The arriving note took the keyboard from its title.");
            Pass("the title keeps the keyboard while the note arrives");

            var early = Add("Early", Long("Early")); var before = early.Document.Content;
            (session, editor) = Start(early);
            editor.TitleTextBox.Text = "Early, renamed";
            Require(service.Window.SaveSession(session, false), "Saving while the note opens failed.");
            Require(early.Document.Title == "Early, renamed" && early.Document.Content == before, "Saving while the note opens changed its text or lost the title.");
            Require(editor.WebEditorDocumentReady && editor.WebEditor!.Mirror!.Content == before, "The note was not fully open after an early save.");
            Pass("a new title saved while the note is still opening is kept, with the whole text");

            var titled = Add("Titled", Long("Titled"));
            (_, editor) = Start(titled);
            editor.TitleTextBox.Text = "Titled, changed";
            Until(() => editor.WebEditorDocumentReady, "The note did not load.");
            Require(editor.WorkspaceDirty, "A title changed while the note was opening counts as saved.");
            Pass("a title changed while the note opens still counts as unsaved");

            var closed = Add("Closed", Long("Closed")); before = closed.Document.Content;
            (session, editor) = Start(closed);
            service.Window.CloseDocument(session.Key);
            Until(() => !service.Window!.Sessions.Contains(session), "A note still opening did not close.");
            Pump(1500);
            Require(closed.Document.Content == before, "Closing a note while it opens changed it.");
            (_, editor) = Open(closed);
            Require(editor.WebEditor!.Mirror!.Content == before, "The note did not open again after an early close.");
            Pass("closing at once loses nothing, and the note opens again");

            var one = Add("One", Long("One")); var two = Add("Two", Long("Two"));
            var (_, first) = Start(one); var (_, second) = Start(two);
            Until(() => first.WebEditorDocumentReady && second.WebEditorDocumentReady, "Two long notes did not open together.");
            Require(first.WebEditor!.Mirror!.Content == one.Document.Content && second.WebEditor!.Mirror!.Content == two.Document.Content, "Two long notes mixed their text.");
            Pass("two long notes opened one right after the other keep their own text");

            foreach (var (name, damage) in new (string, Func<string, string>)[] { ("cut off", s => s[..^40]), ("unknown block", s => s.Insert(s.LastIndexOf("\"paragraph\"", StringComparison.Ordinal), "\"mystery\",\"was\":")) })
            {
                var damaged = Add("Damaged " + name, damage(Long("Damaged"))); before = damaged.Document.Content;
                (session, editor) = Start(damaged);
                Until(() => (bool)Field(editor, "_protectedWebContent")!, $"A damaged long note ({name}) is not shown protected.");
                Pump(600);
                Require(!InSight(editor), $"The start of a damaged long note ({name}) stayed open for editing.");
                editor.TitleTextBox.Text = "Damaged, renamed";
                Require(service.Window.SaveSession(session, false) && damaged.Document.Title == "Damaged, renamed" && damaged.Document.Content == before && damaged.Document.ContentFormat == ScribDoc.Format,
                    $"Saving a damaged long note ({name}) touched its text.");
                var rushed = Add("Rushed " + name, before);
                (session, editor) = Start(rushed);
                editor.TitleTextBox.Text = "Rushed, renamed";
                Require(service.Window.SaveSession(session, false) && rushed.Document.Content == before, $"Saving a damaged long note ({name}) while it opens touched its text.");
            }
            Pass("a damaged long note is shown protected and its text is never overwritten, not even by an early save");

            // A picture added after the last save must survive a browser crash and its retry.
            var visual = new System.Windows.Media.DrawingVisual();
            using (var dc = visual.RenderOpen()) dc.DrawRectangle(System.Windows.Media.Brushes.CornflowerBlue, null, new Rect(0, 0, 300, 200));
            var bitmap = new System.Windows.Media.Imaging.RenderTargetBitmap(300, 200, 96, 96, System.Windows.Media.PixelFormats.Pbgra32); bitmap.Render(visual);
            var png = new System.Windows.Media.Imaging.PngBitmapEncoder(); png.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
            using var bytes = new MemoryStream(); png.Save(bytes);
            JsonObject Picture(out string file)
            {
                var id = Guid.NewGuid(); file = NoteMediaStore.Put(WebEditorHost.MediaDirectory, id, bytes.ToArray());
                return new JsonObject { ["type"] = "image", ["attrs"] = ScribDocImages.Attributes(new NoteImageAttachment { Id = id, Width = 240, Height = 160, WrapMode = NoteImageWrapMode.Inline }, file) };
            }
            var pictured = Add("Pictured", Long("Pictured", Picture(out var stored)));
            (session, editor) = Open(pictured);
            Require(NoteMediaStore.IsRetained(WebEditorHost.MediaDirectory, stored), "An open long note does not hold on to its picture.");
            Type(editor, "SEEN ");
            Require(service.Window.SaveSession(session, false) && pictured.Document.Images.Count == 1, "Saving a long note lost its picture.");
            Pass("a long note's picture is held while open and listed when saved");

            (session, editor) = Open(plain);
            editor.WebEditor!.Command(EditorCommand.ReplaceDocument, new JsonObject { ["doc"] = ScribDoc.Parse(Long("Plain", Picture(out var added))) });
            Wait(editor.WebEditor.FlushAsync()); Pump(100);
            var confirmed = editor.WebEditor.Mirror!.Content;
            using (var browser = System.Diagnostics.Process.GetProcessById((int)editor.WebEditor.Core!.BrowserProcessId))
            {
                Require(browser.ProcessName == "msedgewebview2" && Path.GetFullPath(editor.WebEditor.Core.Environment.UserDataFolder) == Path.GetFullPath(WebEditorHost.ProfileDirectory), "The isolated browser process was not found.");
                browser.Kill();
            }
            Until(() => (bool)Field(editor, "_webEditorFailed")!, "A browser crash did not enter recovery.");
            Require(plain.Document.Content == content && !editor.FlushWebEditor(), "A crash changed the stored note.");
            ((Button)editor.FindName("RetryEditorButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Until(() => !(bool)Field(editor, "_webEditorFailed")! && editor.WebEditorDocumentReady && ((Button)editor.FindName("RetryEditorButton")).IsEnabled, "Retry did not recover the long note.");
            ArrivesDrawn(editor, "A recovered long note");
            Require(editor.WebEditor!.Mirror!.Content == confirmed && editor.WorkspaceDirty, "Retry lost unsaved changes of the long note.");
            Require(NoteMediaStore.IsRetained(WebEditorHost.MediaDirectory, added), "The recovered note does not hold on to its new picture.");
            Require(service.Window.SaveSession(session, false) && plain.Document.Content == confirmed && plain.Document.Images.Count == 1, "The recovered long note did not save whole.");
            Pass("after a browser crash the long note returns with its unsaved text and new picture");
        }
        finally
        {
            RespondToWorkspaceDialogs(Enumerable.Repeat(ModernDialogResult.Primary, 12).ToArray());
            WindowCloseCascade.TryCloseOwnedWindows(dashboard); dashboard.Close();
            File.WriteAllLines(Path.Combine(_output, "web-editor-long.txt"), checks);
        }
    }
}
