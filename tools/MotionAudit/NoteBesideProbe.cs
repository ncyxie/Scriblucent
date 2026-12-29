using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Scriblucent;
using Scriblucent.Animations;
using Scriblucent.Controls;
using Scriblucent.Localization;
using Scriblucent.Models;
using Scriblucent.Services;
using Scriblucent.Services.Import;
using Scriblucent.Services.WebEditor;
using Scriblucent.ViewModels;
using Scriblucent.Views;

internal static partial class Program
{
    private const string HeartNote = """
        # Build
        The heart is a hollow muscle, about as large as a fist, and it sits a little to the left of the middle of the chest.

        It has **four chambers**: two atria above and two ventricles below. Between them stand valves.

        The valves stop the blood from flowing back when a chamber empties.

        The wall of the left ventricle is the *thickest*, because it pushes the blood through the whole body.

        # Work
        1. The right side sends the blood to the lungs, where it takes in oxygen.
        2. The left side sends the blood with oxygen to the whole body.
        3. At rest the heart beats 60 to 100 times a minute.

        The sinus node gives the rhythm. A doctor hears it with a stethoscope: two sounds, made by the closing valves. More on [the web](https://example.org).

        | Animal | Beats a minute |
        | --- | --- |
        | Blue whale | 8 |
        | Mouse | 600 |

        The work of one beat is $W = p V$ and the flow of a minute is $Q = V f$.

        # Supply
        The heart feeds itself through the coronary arteries.

        When a coronary artery is blocked, a part of the muscle dies: that is a heart attack.

        ## Prevention
        Moving every day, not smoking and little salt keep the arteries open.

        Leaking valves no longer stop the blood from flowing back: that is heard as a murmur.
        """;
    private const string RevolutionNote = """
        # The start
        The French Revolution began in 1789, when the people of Paris stormed the Bastille.

        # The end
        In 1799 Napoleon took power.
        """;

    private static readonly string[] Things =
    [
        """{"type":"paragraph","content":[{"type":"image","attrs":{"mediaId":"127ad7cf-f9c9-4a46-9f3a-7e6bd9cd861a","src":"none.png","width":200,"height":120}}]}""",
        """{"type":"attachment","attrs":{"mediaId":"227ad7cf-f9c9-4a46-9f3a-7e6bd9cd861b","src":"a.mp3","name":"heartbeat.mp3","size":1000,"mime":"audio/mpeg"}}""",
        """{"type":"toggle","attrs":{"level":0,"blockId":"327ad7cf-f9c9-4a46-9f3a-7e6bd9cd861c"},"content":[{"type":"toggleTitle","content":[{"type":"text","text":"More"}]},{"type":"toggleBody","content":[{"type":"paragraph","content":[{"type":"text","text":"Folded away."}]}]}]}"""
    ];

    private sealed class PlainContext : IMarkdownContext
    {
        public bool NewLineBreaks => true;
        public Guid? ResolveNote(string target) => null;
        public JsonObject? Picture(string target, double? width, double? height, out bool found) { found = false; return null; }
    }

    /// <summary>The note beside a card, a quiz's results or a map, as a person uses it (--note-beside --kind=Quiz [--dark] [--lt] [--narrow]), or how fast and smooth it is (--speed, real screen).</summary>
    private static void ProbeNoteBeside(EditorDocumentKind kind, string theme, string language, bool narrow, bool speed)
    {
        var settings = new AppSettings { EnableAiFeatures = false, EnableSpellCheck = false };
        typeof(AppSettingsService).GetField("_cachedSettings", BindingFlags.Static | BindingFlags.NonPublic)!.SetValue(null, settings);
        LoadNativeControlResources(theme); LocalizationService.SetCulture(language); MotionPolicy.Configure(MotionPreference.Full, false);
        var store = Path.Combine(_output, "store"); if (Directory.Exists(store)) Directory.Delete(store, true); Directory.CreateDirectory(store); var media = WebEditorHost.MediaDirectoryOverride = Path.Combine(store, "NotesMedia");
        var vm = new MainViewModel(settings, false, false) { PersistenceDirectoryOverride = store };
        Require(vm.TrySaveNotes(), "Could not initialize the isolated library.");
        foreach (var each in Enum.GetValues<EditorDocumentKind>()) vm.EnsureEditorStoreLoaded(each);
        Until(() => vm.IsNotesDashboardReady && new[] { EditorDocumentKind.Flashcards, EditorDocumentKind.Quiz, EditorDocumentKind.MindMap }.All(k => vm.LibraryOf(k)!.IsReady), "The libraries did not load.");
        var dashboard = new Window { DataContext = vm, Content = new TextBlock { Text = "Beside" }, Width = 700, Height = 500, ShowInTaskbar = false };
        _app.MainWindow = dashboard; dashboard.Show();
        EditorWorkspaceService? dashboardService = null;
        var service = new EditorWorkspaceService(dashboard, vm, id => dashboardService!.OpenNote(vm.FindNoteById(id)!)); dashboardService = service; var input = new PostedInput(Pump);
        var failed = 0;
        void Check(bool ok, string what) { if (!ok) failed++; Console.WriteLine((ok ? "PASS " : "FAIL ") + what); }
        bool Soon(Func<bool> met, int ms = 8000) { var wait = Stopwatch.StartNew(); while (!met() && wait.ElapsedMilliseconds < ms) Pump(10); return met(); }
        string Word(string key) => LocalizationService.GetString(key);
        T Wait<T>(Task<T> task) { Until(() => task.IsCompleted, "The page did not answer."); return task.GetAwaiter().GetResult(); }

        string Drawn()
        {
            var visual = new DrawingVisual(); using (var draw = visual.RenderOpen()) { draw.DrawRectangle(Brushes.MistyRose, null, new Rect(0, 0, 400, 240)); draw.DrawEllipse(Brushes.IndianRed, null, new Point(200, 120), 90, 80); }
            var image = new RenderTargetBitmap(400, 240, 96, 96, PixelFormats.Pbgra32); image.Render(visual); var png = new PngBitmapEncoder { Frames = { BitmapFrame.Create(image) } }; using var bytes = new MemoryStream(); png.Save(bytes);
            return NoteMediaStore.Put(media, new Guid("127ad7cf-f9c9-4a46-9f3a-7e6bd9cd861a"), bytes.ToArray());
        }
        NoteDocument Note(string title, string markdown, params string[] blocks)
        {
            var written = MarkdownScribDoc.Convert(markdown, new PlainContext()).Doc; foreach (var block in blocks) ((JsonArray)written["content"]!).Add(JsonNode.Parse(block));
            var note = vm.AddNoteFromDocument(new NoteDocument { Title = title, Content = ScribDoc.Serialize(written), ContentFormat = ScribDoc.Format });
            Require(vm.TrySaveNotes(), "fixture"); return note.Document;
        }
        // One tall paragraph of many lines, as an article pasted from the web is.
        string Lakes(int from) => string.Join("\n", Enumerable.Range(from, 80).Select(i => $"Line {i} is about a lake {i * 7} metres deep and the people who lived beside it for {i % 90} years."));
        var heart = Note("The heart", speed && kind == EditorDocumentKind.Quiz ? HeartNote + "\n\n" + string.Join("\n\n", Enumerable.Range(0, 4500).Select(i => $"Paragraph {i} tells about something else: day {i * 7 % 365} of the year, a lake of {i} metres and the people who lived beside it for {i % 90} years.")) : kind == EditorDocumentKind.MindMap ? Lakes(0) + "\n\n" + HeartNote.Replace("The wall of the", Lakes(80) + "\nThe wall of the") + "\n" + Lakes(160) : HeartNote, kind == EditorDocumentKind.MindMap ? [.. Things.Select(block => block.Replace("none.png", Drawn()))] : []); var revolution = Note("The French Revolution", RevolutionNote);
        EditorSession session;
        switch (kind)
        {
            case EditorDocumentKind.Flashcards:
                service.OpenFlashcards(new FlashcardSetDocument
                {
                    Title = "The heart cards", SourceNoteId = heart.Id, Cards =
                    [
                        new() { Question = "Which wall of the heart is the thickest?", Answer = "The left ventricle's" },
                        new() { Question = "What stops the blood from flowing back?", Answer = "The valves" },
                        new() { Question = "What gives the pace in the right atrium?", Answer = "The sinus node, a small pacemaker" },
                        new() { Question = "When was the Treaty of Westphalia signed?", Answer = "1648" },
                        new() { Question = "How often does the heart of a mouse beat?", Answer = "600 times a minute" },
                        new() { Question = "When did the French Revolution begin?", Answer = "1789", LinkedNoteId = revolution.Id },
                        new() { Question = "How is the work of one beat found?", Answer = "W = pV" }
                    ]
                }, true);
                break;
            case EditorDocumentKind.Quiz:
                QuizQuestion Q(string text, string right, params string[] wrong) => new() { Question = text, Type = QuizQuestionType.SingleChoice, Options = [new() { Text = right, IsCorrect = true }, .. wrong.Select(w => new QuizOption { Text = w })] };
                service.OpenQuiz(new QuizDocument
                {
                    Title = "The heart quiz", SourceNoteId = heart.Id, Questions =
                    [
                        Q("Which node gives the heart its rhythm?", "The sinus node", "The vagus nerve", "The aorta"),
                        Q("How many times a minute does the heart beat at rest?", "60 to 100", "20 to 40", "150 to 200"),
                        Q("What feeds the heart itself?", "The coronary arteries", "The lungs"),
                        new() { Question = "The valves stop the blood from flowing back.", Type = QuizQuestionType.TrueFalse, Options = [new() { Text = "True", IsCorrect = true }, new() { Text = "False" }] },
                        new() { Question = "Name the instrument a doctor listens to the heart with", Type = QuizQuestionType.PlainText, PlainTextAnswer = "Stethoscope" }
                    ]
                }, true);
                break;
            default:
                MindMapNode N(string text, params MindMapNode[] inner) => new() { Text = text, Children = [.. inner] };
                service.OpenMindMap(new MindMapDocument
                {
                    Title = "The heart map", SourceNoteId = heart.Id, Root = N("The heart",
                        N("Build", N("Hollow muscle"), N("Four chambers"), N("Valves"), N("Left wall is thickest")),
                        N("Work", N("Right side: lungs"), N("60 to 100 beats"), N("Sinus node: rhythm")),
                        N("Supply", N("Coronary arteries"), N("Prevention", N("No smoking"), N("Little salt"))))
                }, true);
                break;
        }
        var window = service.Window!; window.ShowInTaskbar = false; session = window.Sessions.Single();
        (window.Width, window.Height) = narrow ? (760, 620) : (1240, 780); Pump(900);
        var whole = (FrameworkElement)window.Content;
        FrameworkElement Named(string name) => (FrameworkElement)session.Content.FindName(name);
        void Click(FrameworkElement on, int settle = 250) => input.Click(on, new Point(on.ActualWidth / 2, on.ActualHeight / 2), settle);
        NotePanel? Beside() => ControlTree(session.Content).OfType<NotePanel>().FirstOrDefault();
        bool IsOpen() => Beside() is { IsOpen: true };
        WebEditorSurface? Surface() => Beside() is { } at ? ControlTree(at).OfType<WebEditorSurface>().FirstOrDefault() : null;
        string Js(string script) => Wait(Surface()!.Core!.ExecuteScriptAsync(script));
        // The words under the mark, read where it is drawn.
        string Marked()
        {
            if (Surface() is null) return "";
            return JsonNode.Parse(Js("""
                (() => { const tile = document.querySelector('.find-layer > .active'); if (!tile) return ''; const b = tile.getBoundingClientRect(), v = document.getElementById('editor').getBoundingClientRect();
                  if (b.bottom < v.top || b.top > v.bottom) return 'OUT OF SIGHT';
                  const tiles = [...document.querySelectorAll('.find-layer > .active')].map(t => t.getBoundingClientRect()), first = tiles[0], last = tiles[tiles.length - 1];
                  if (tile.classList.contains('section')) return 'SECTION ' + Math.round(b.height) + ' ' + (document.caretRangeFromPoint(b.left + 30, Math.max(v.top + 2, b.top + 14))?.startContainer.textContent ?? '');
                  const a = document.caretRangeFromPoint(first.left + 5, first.top + first.height / 2), z = document.caretRangeFromPoint(last.right - 5, last.top + last.height / 2);
                  if (!a || !z) return 'NO TEXT'; const r = document.createRange(); r.setStart(a.startContainer, a.startOffset); r.setEnd(z.startContainer, z.startOffset); return r.toString(); })()
                """))!.GetValue<string>();
        }
        bool Marks(string words) { var said = ""; var ok = Soon(() => Surface() is { } s && !s.IsParked && (said = Marked()).Contains(words), 6000); if (!ok) Console.WriteLine($"  marked: '{said}'"); return ok; }
        void Picture(string name)
        {
            Pump(350); window.UpdateLayout(); var size = new Size(whole.ActualWidth, whole.ActualHeight); const double scale = 1.25;
            var visual = new DrawingVisual();
            using (var draw = visual.RenderOpen())
            {
                draw.DrawRectangle(new VisualBrush(whole) { Stretch = Stretch.None, ViewboxUnits = BrushMappingMode.Absolute, Viewbox = new Rect(size) }, null, new Rect(size));
                if (Surface() is { IsVisible: true } page && !page.IsParked)
                {
                    var data = JsonNode.Parse(Wait(page.Core!.CallDevToolsProtocolMethodAsync("Page.captureScreenshot", "{}")))!["data"]!.GetValue<string>();
                    var shot = BitmapFrame.Create(new MemoryStream(Convert.FromBase64String(data)), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
                    draw.DrawImage(shot, new Rect(page.TranslatePoint(new Point(), whole), page.RenderSize));
                }
            }
            var target = new RenderTargetBitmap((int)(size.Width * scale), (int)(size.Height * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32); target.Render(visual);
            var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(target));
            using var file = File.Create(Path.Combine(_output, $"{kind}-{name}-{theme}-{language}{(narrow ? "-narrow" : "")}.png")); encoder.Save(file);
        }
        string Says() => Beside() is { } at ? string.Join(" | ", ControlTree(at).OfType<TextBlock>().Where(t => t.IsVisible && t.Text != "").Select(t => t.Text)) : "";
        Button In(string tip) => ControlTree(Beside()!).OfType<Button>().Single(b => b.IsVisible && (b.ToolTip as string == Word(tip) || b.Content as string == Word(tip)));

        object? copied = null;
        if (speed) Speed(); else if (kind == EditorDocumentKind.Flashcards) Studying(); else if (kind == EditorDocumentKind.Quiz) Results(); else Map();
        Console.WriteLine(failed == 0 ? "ALL PASS" : $"FAILED {failed}");
        window.Close(); Pump(300); dashboard.Close();
        if (failed > 0) throw new InvalidOperationException($"{failed} checks failed.");

        void Speed()
        {
            // As in the app, a page waits ready from its start.
            WebEditorSpare.Schedule(TimeSpan.Zero); for (var i = 0; i < 100 && !WebEditorSpare.IsReady; i++) Pump(100); Pump(1000);
            var canvas = (Canvas)Named("MapCanvas"); FrameworkElement ask;
            if (kind == EditorDocumentKind.Flashcards) { Click(Named("StartStudyModeButton"), 900); var view = Named("StudyModeViewBorder"); view.Focus(); input.Key(view, Key.Space); Pump(1200); ask = Named("StudyModeNoteButton"); }
            else if (kind == EditorDocumentKind.Quiz)
            {
                Click(Named("StartQuizButton"), 900); var taking = ControlTree(session.Content).OfType<QuizTaking>().Single();
                for (var i = 0; i < 5; i++) { if (i == 4) RespondToWorkspaceDialogs(ModernDialogResult.Primary); Click((FrameworkElement)taking.FindName("NextButton"), 700); }
                Pump(4000); ask = ControlTree(taking).OfType<Button>().Where(b => b.IsVisible && b.DataContext is QuizResultItem).Skip(1).First();
            }
            else { Click(canvas.Children.OfType<Border>().First(b => b.Tag is MindMapNode n && n.Text == "Build"), 600); ask = (FrameworkElement)((ContentControl)Named("NodePlate")).Content; }
            if (kind == EditorDocumentKind.Quiz && Environment.GetCommandLineArgs().Contains("--film"))
            {
                var asks = ControlTree(session.Content).OfType<Button>().Where(b => b.IsVisible && b.DataContext is QuizResultItem).Take(2).ToList();
                Slide("first", () => Click(asks[0], 0), true); Pump(1500); Slide("away", () => Click(In("Close"), 0), false); Pump(1500);
                Film("open", () => Click(asks[1], 0)); Pump(1500); Film("close", () => Click(In("Close"), 0));
                return;
            }
            for (var round = 1; round <= 6; round++)
            {
                Slide($"open {round}", () => Click(ask, 0), true); Pump(1200);
                Slide($"close {round}", () => Click(In("Close"), 0), false); Pump(900);
            }
        }

        // What the screen really shows, picture by picture where it changes.
        void Film(string name, Action act)
        {
            var (from, to) = (whole.PointToScreen(new Point(whole.ActualWidth - 480, 40)), whole.PointToScreen(new Point(whole.ActualWidth, whole.ActualHeight)));
            var (width, height) = ((int)(to.X - from.X), (int)(to.Y - from.Y)); var shots = new List<(double At, System.Drawing.Bitmap Picture)>(); var start = Stopwatch.StartNew();
            var camera = new Thread(() => { while (start.ElapsedMilliseconds < 1300 && shots.Count < 140) { var shot = new System.Drawing.Bitmap(width, height); using (var g = System.Drawing.Graphics.FromImage(shot)) g.CopyFromScreen((int)from.X, (int)from.Y, 0, 0, shot.Size); shots.Add((start.Elapsed.TotalMilliseconds, shot)); Thread.Sleep(3); } });
            camera.Start(); act(); while (camera.IsAlive) Pump(5);
            foreach (var (at, shot) in shots) { shot.Save(Path.Combine(_output, $"film-{name}-{at:0000}.png")); shot.Dispose(); }
        }

        void Slide(string name, Action act, bool opens)
        {
            double shown = -1; var frames = new List<(double At, double Width)>(); var start = Stopwatch.StartNew(); var last = TimeSpan.MinValue;
            EventHandler frame = (_, e) => { if (((RenderingEventArgs)e).RenderingTime == last) return; last = ((RenderingEventArgs)e).RenderingTime; frames.Add((start.Elapsed.TotalMilliseconds, Beside() is { Parent: FrameworkElement host } ? host.ActualWidth : 0)); if (opens && shown < 0 && Surface() is { IsVisible: true, IsParked: false }) shown = start.Elapsed.TotalMilliseconds; };
            var work = new List<(double At, double Ms, string What)>(); var began = new Dictionary<DispatcherOperation, double>();
            var method = typeof(DispatcherOperation).GetField("_method", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            DispatcherHookEventHandler begin = (_, e) => began[e.Operation] = start.Elapsed.TotalMilliseconds, end = (_, e) => { if (began.Remove(e.Operation, out var at)) { var ran = (method?.GetValue(e.Operation) as Delegate)?.Method; work.Add((at, start.Elapsed.TotalMilliseconds - at, e.Operation.Priority + " " + ran?.DeclaringType?.Name + "." + ran?.Name)); } };
            var hooks = Dispatcher.CurrentDispatcher.Hooks; hooks.OperationStarted += begin; hooks.OperationCompleted += end;
            CompositionTarget.Rendering += frame; act();
            while (start.ElapsedMilliseconds < (!opens ? 700 : shown < 0 ? 5000 : shown + 500)) Pump(5);
            CompositionTarget.Rendering -= frame; hooks.OperationStarted -= begin; hooks.OperationCompleted -= end;
            var moving = frames.Where((f, i) => i > 0 && Math.Abs(f.Width - frames[i - 1].Width) > .01).ToList();
            var gaps = moving.Zip(moving.Skip(1), (a, b) => b.At - a.At).ToList();
            Console.WriteLine($"{name}: moves {moving.FirstOrDefault().At:0} to {moving.LastOrDefault().At:0} ms, {moving.Count} pictures ({(moving.Count > 1 ? (moving.Count - 1) * 1000 / (moving[^1].At - moving[0].At) : 0):0}/s), longest gap {gaps.DefaultIfEmpty(0).Max():0.0} ms, over 10 ms: {gaps.Count(g => g > 10)}{(opens ? $"; note there at {shown:0} ms" : "")}");
            if (moving.Count < 2) return;
            var during = work.Where(w => w.At >= moving[0].At - 5 && w.At <= moving[^1].At).ToList();
            Console.WriteLine($"   the window's own work: {during.Sum(w => w.Ms) / moving.Count:0.0} ms a picture; longest: {string.Join("  ", during.OrderByDescending(w => w.Ms).Take(3).Select(w => $"{w.At:0}+{w.Ms:0.0} {w.What}"))}");
        }

        void Studying()
        {
            Click(Named("StartStudyModeButton"), 900);
            var button = (Button)Named("StudyModeNoteButton"); var view = Named("StudyModeViewBorder");
            Check(button.Visibility == Visibility.Hidden, "no button before the card is turned"); var place = Named("StudyModeCard").TranslatePoint(new Point(), whole);
            void Turn() { view.Focus(); input.Key(view, Key.Space); Soon(() => Named("StudyModeGrades").IsVisible, 3000); Pump(100); }
            void Next() { input.Key(view, Key.D3); Pump(900); }
            input.Key(view, Key.S); Pump(200); Check(!IsOpen(), "nor does its key do anything");
            Turn(); Check(button.IsVisible, "it is there after"); Check(Named("StudyModeCard").TranslatePoint(new Point(), whole) == place, "and the card has not moved"); Picture("turned");
            var clock = Stopwatch.StartNew(); Click(button, 0); Check(Soon(IsOpen, 1000), $"the panel opens ({clock.ElapsedMilliseconds} ms)");
            Check(Marks("thickest"), $"with the place marked ({clock.ElapsedMilliseconds} ms)"); Check(Says().StartsWith("The heart"), "named after the note"); Picture("found");
            Check(!Says().Contains(Word("NotePlaceMaybe")), "and it is sure");
            Check(Js("document.querySelector('.ProseMirror').isContentEditable") == "false", "the page is only read");
            Next(); Check(!IsOpen(), "the next card closes it"); Turn(); input.Key(view, Key.S);
            Check(Marks("valves stop"), "two places: the first"); Console.WriteLine("  " + Says()); Picture("several");
            if (ControlTree(Beside()!).OfType<Button>().Any(b => b.IsVisible && b.ToolTip as string == Word("NotePlaceNext"))) { Click(In("NotePlaceNext")); Check(Marks("murmur"), "and the second"); Picture("second"); }
            else Check(false, "arrows to go on");
            input.Key(view, Key.Escape); Pump(400); Check(!IsOpen() && Named("StudyModeViewBorder").IsVisible, "Escape closes the note, not the study");
            Next(); Turn(); Click(button, 900); Check(Says().Contains(Word("NotePlaceMaybe")) && Marks("sinus node"), "not sure: it says so"); Picture("maybe");
            Next(); Turn(); Click(button, 900); Check(Says().Contains(Word("NotePlaceNone")), "nothing related is said so"); Picture("nothing");
            Next(); Turn(); Click(button, 100); Check(Marks("Mouse"), "a row of a table"); Picture("table");
            Next(); Turn(); Click(button, 100); Check(Marks("1789") && Says().StartsWith("The French"), "a card's own note"); Picture("own");
            Next(); Turn(); Click(button, 100); Check(Marks("work of one beat"), "a formula"); Picture("formula");
            Click(In("Close"), 500); Check(!IsOpen(), "its own button closes it"); Around(button, view);
        }

        // What can happen to the note and the window meanwhile.
        void Around(Button button, FrameworkElement view)
        {
            var bar = (DocumentBar)Named("Bar"); Click(button, 100); Check(Marks("work of one beat"), "open once more"); var study = Named("StudyModeViewBorder");
            var had = Beside()!.ActualWidth; var edge = Beside()!.TranslatePoint(new Point(3, 200), whole); var wide = 0d;
            // Out and half-way back, slowly: the lines follow while the edge is held, not only once it is let go.
            var page = ControlTree(Beside()!).OfType<WebEditorSurface>().Single(); var still = typeof(WebEditorSurface).GetField("_still", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var pictures = new HashSet<object>(); void Look(object? s, EventArgs e) { if (still.GetValue(page) is { } picture) pictures.Add(picture); }
            void Fits(string where) { Pump(400); var fits = still.GetValue(page) is Grid { Children: { Count: > 0 } parts } ? parts.OfType<Image>().Sum(i => i.Width) : 0; Check(Math.Abs(fits - page.ActualWidth) < 2, $"{where}, still held, its lines fit the room ({fits:0} of {page.ActualWidth:0})"); }
            CompositionTarget.Rendering += Look; var clock = Stopwatch.StartNew(); input.Move(whole, edge); input.Down(); input.Move(whole, new Point(edge.X - 180, edge.Y), 45, 16); var took = clock.ElapsedMilliseconds; var seen = pictures.Count;
            Fits("pulled wider"); Picture("held-wide"); input.Move(whole, new Point(edge.X - 90, edge.Y), 25, 16); Fits("and narrower"); Picture("held"); input.Up(60); CompositionTarget.Rendering -= Look;
            Check(seen > 4, $"the page drew itself {seen} times in {took} ms of dragging"); Pump(700); wide = Beside()!.ActualWidth; Check(still.GetValue(page) is null && page.IsReady, "let go, the page itself is back");
            Check(narrow || Math.Abs(wide - had - 90) < 3, $"its edge can be pulled ({had:0} to {wide:0})"); Check(Marks("work of one beat"), "and the place is still in sight"); Picture("wide");
            Click(In("Close"), 600); Click(button, 600); Check(narrow || Math.Abs(Beside()!.ActualWidth - wide) < 1, "it opens as wide again");
            Click(Named("FullscreenButton"), 1500); Check(window.ActualHeight > 780 || narrow, $"studying over the whole screen ({window.ActualWidth:0} x {window.ActualHeight:0})"); Check(IsOpen() && Marks("work of one beat"), "the note goes along"); Picture("fullscreen");
            input.Key(view, Key.Escape); Pump(700); Check(!IsOpen() && study.IsVisible, "Escape closes the note first"); Click(Named("FullscreenButton"), 1500); Check(study.IsVisible, "and the window is as before");
            Click(button, 100); Marks("work of one beat"); Click(In("NotePanelOpenHere"), 0); Check(Soon(() => window.Sessions.Count == 2 && !session.Content.IsVisible, 8000), "on to the note itself"); Pump(1500); window.FocusDocument(session.Key); Pump(900);
            Check(study.IsVisible && button.IsVisible && IsOpen() && Marks("work of one beat"), "and back at the same card, the note still beside it");
            bar.Relink(revolution.Id); Pump(900); Check(IsOpen() && Says().StartsWith("The French") && Says().Contains(Word("NotePlaceNone")), $"another note linked: that one is asked ('{Says()}')");
            bar.Relink(heart.Id); Check(Marks("work of one beat"), "and the first again"); bar.Relink(null); Pump(700); Check(!IsOpen(), "no note, no panel"); Check(!button.IsVisible, "nor a button"); bar.Relink(heart.Id); Pump(300); Check(button.IsVisible, "linked again it is back");
            Click(button, 900); heart.IsDeleted = true; vm.Notes.Remove(vm.FindNoteById(heart.Id)!); Click(In("Close"), 500); input.Key(view, Key.S); Pump(500); Check(!IsOpen(), "a note thrown away meanwhile opens nothing"); Picture("gone");
        }

        void Results()
        {
            if (session.Editor is QuizPreviewWindow { IsEditMode: true } quiz) { quiz.IsEditMode = false; Pump(300); }
            Click(Named("StartQuizButton"), 900);
            QuizTaking Taking() => ControlTree(session.Content).OfType<QuizTaking>().Single();
            FrameworkElement T(string name) => (FrameworkElement)Taking().FindName(name);
            Check(!ControlTree(Taking()).OfType<Button>().Any(b => b.IsVisible && ControlTree(b).OfType<TextBlock>().Any(t => t.Text == Word("ShowInNote"))), "nothing while questions are asked");
            for (var i = 0; i < 5; i++)
            {
                if (i < 4) { var options = ControlTree(T("OptionsList")).OfType<Button>().ToList(); Click(options[i % 2], 120); }
                if (i == 4) RespondToWorkspaceDialogs(ModernDialogResult.Primary);
                Click(T("NextButton"), 700);
            }
            Check(Soon(() => Taking().ShowsResults && T("ResultsView").IsVisible), "the results"); Pump(2500); Picture("results");
            List<Button> Buttons() => [.. ControlTree(T("ResultsQuestionsList")).OfType<Button>().Where(b => b.IsVisible && b.DataContext is QuizResultItem)];
            Check(Buttons().Count(b => !((QuizResultItem)b.DataContext).IsCorrect) == Taking().LastAttempt!.TotalQuestions - Taking().LastAttempt!.CorrectCount, "a button at each missed question");
            var missed = Buttons().Where(b => !((QuizResultItem)b.DataContext).IsCorrect).ToList();
            Click(missed[0], 0); Check(Marks(((QuizResultItem)missed[0].DataContext).HeaderText.Contains("times a minute") ? "60 to 100" : "valves"), "the first one's place"); Picture("found");
            Check(((QuizResultItem)missed[0].DataContext).IsInNote, "and its button says which"); var second = Buttons().Where(b => !((QuizResultItem)b.DataContext).IsCorrect).Skip(1).First(); second.BringIntoView(); Pump(300); Click(second, 0);
            Check(Marks("valves"), "the second one's"); T("ResultsQuestionsList").Focus(); ControlTree(T("ResultsQuestionsList")).OfType<ScrollViewer>().First().ScrollToEnd(); Pump(400); input.Move(whole, new Point(5, 5), 1, 300); var right = Buttons().Last(b => ((QuizResultItem)b.DataContext).IsCorrect);
            Check(right.Opacity == 0, "on a right one it waits for the pointer"); right.BringIntoView(); Pump(300); input.Move(right, new Point(-40, 12), 2, 300); Check(right.Opacity == 1, "and comes"); Picture("hover");
            Click(right, 0); Check(Marks("sinus node") || Marks("coronary"), "its place too"); Picture("right");
            input.Key(Taking(), Key.Escape); Pump(500); Check(!IsOpen() && Taking().ShowsResults, "Escape closes the note, not the results");
            var bar = (DocumentBar)Named("Bar"); var had = Buttons().Count; bar.Relink(null); Pump(300); Check(Buttons().Count == 0, "no note, no buttons"); bar.Relink(heart.Id); Pump(300); Check(Buttons().Count == had, "linked again they are back");
            Click(Buttons().Last(), 700); Click(T("RetryAllButton"), 700); Check(!IsOpen() && !Taking().ShowsResults, "a new attempt closes it");
        }

        // Words chosen with the pointer in the note, copied by key and by the menu.
        void Copying()
        {
            void Mouse(string type, double x, double y, string button, int buttons) => Wait(Surface()!.Core!.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent",
                new JsonObject { ["type"] = type, ["x"] = x, ["y"] = y, ["button"] = button, ["buttons"] = buttons, ["clickCount"] = type == "mouseMoved" ? 0 : 1 }.ToJsonString()));
            var at = JsonNode.Parse(Js("(() => { const p = [...document.querySelectorAll('.ProseMirror p')].find(p => p.textContent.startsWith('The valves stop')).getBoundingClientRect(); return [p.left + 2, p.top + 14, p.right - 12]; })()"))!.AsArray().Select(n => n!.GetValue<double>()).ToArray();
            Mouse("mousePressed", at[0], at[1], "left", 1); for (var i = 1; i <= 8; i++) Mouse("mouseMoved", at[0] + (at[2] - at[0]) * i / 8, at[1], "left", 1); Mouse("mouseReleased", at[2], at[1], "left", 0); Pump(300);
            var chosen = JsonNode.Parse(Js("document.getSelection().toString()"))!.GetValue<string>(); Check(chosen.StartsWith("The valves"), $"words can be chosen in the note ('{chosen}')"); Picture("chosen-words");
            using var kept = new KeptClipboard();
            string Copied() { try { return Clipboard.GetText(); } catch (System.Runtime.InteropServices.COMException) { return ""; } }
            Clipboard.Clear();
            foreach (var type in new[] { "rawKeyDown", "keyUp" }) Wait(Surface()!.Core!.CallDevToolsProtocolMethodAsync("Input.dispatchKeyEvent", $"{{\"type\":\"{type}\",\"modifiers\":2,\"key\":\"c\",\"code\":\"KeyC\",\"windowsVirtualKeyCode\":67}}"));
            Check(Soon(() => Copied().StartsWith("The valves"), 2000), $"Ctrl+C copies them ('{Copied()}')"); Clipboard.Clear();
            Mouse("mousePressed", at[0] + 40, at[1], "right", 2); Mouse("mouseReleased", at[0] + 40, at[1], "right", 0);
            var menu = default(ContextMenu); Check(Soon(() => (menu = PresentationSource.CurrentSources.OfType<System.Windows.Interop.HwndSource>().Select(s => s.RootVisual).OfType<FrameworkElement>().SelectMany(r => ControlTree(r).OfType<ContextMenu>()).FirstOrDefault(m => m.IsOpen)) is not null, 2000), "a right click opens a menu");
            if (menu is null) return;
            var copy = menu.Items.OfType<MenuItem>().First(); Check(copy.IsEnabled, $"with '{copy.Header}'"); copy.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)); menu.IsOpen = false;
            Check(Soon(() => Copied().StartsWith("The valves"), 2000), $"which copies them ('{Copied()}')");
            menu.Items.OfType<MenuItem>().ElementAt(1).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)); Pump(200); Clipboard.Clear(); menu.Items.OfType<MenuItem>().First().RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
            Check(Soon(() => Copied() is var all && all.Contains("hollow muscle") && all.Contains("murmur") && all.Contains("Blue whale"), 2000), "all of it can be chosen and copied");
            copied = Clipboard.GetData(DocumentFragment.ClipboardFormat); Check(copied is not null && Clipboard.ContainsText(TextDataFormat.Html), "with its tables and headings"); Check(Clipboard.GetText(TextDataFormat.Html) is var web && web.Contains("data:image/png;base64,") && !web.Contains("media.scriblucent"), "and its picture");
        }

        // Nothing in the note beside can be taken hold of; words, links and folding stay.
        void Reading()
        {
            string Text(string script) => JsonNode.Parse(Js(script))!.ToString();
            void Mouse(string type, double x, double y, int buttons) => Wait(Surface()!.Core!.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent",
                new JsonObject { ["type"] = type, ["x"] = x, ["y"] = y, ["button"] = type == "mouseMoved" && buttons == 0 ? "none" : "left", ["buttons"] = buttons, ["clickCount"] = type == "mouseMoved" ? 0 : 1 }.ToJsonString()));
            double[] Middle(string of) { Js($"document.querySelector('{of}').scrollIntoView({{ block: 'center' }})"); Pump(250); return JsonNode.Parse(Js($"(() => {{ const r = document.querySelector('{of}').getBoundingClientRect(); return [r.left + r.width / 2, r.top + r.height / 2, r.right]; }})()"))!.AsArray().Select(n => n!.GetValue<double>()).ToArray(); }
            const string Held = "['.picture-selected', '.picture-actions', '.picture-drag-ghost', '.picture-drop-marker', '.ProseMirror-selectednode', '.table-resizing', '.resize-cursor'].filter(c => document.querySelector(c)).join(' ')";
            foreach (var thing in new[] { ".picture-box", ".note-attachment", ".note-math" })
            {
                var at = Middle(thing); var where = Text($"(() => {{ const r = document.querySelector('{thing}').getBoundingClientRect(); return r.left + ' ' + r.width; }})()");
                Mouse("mousePressed", at[0], at[1], 1); for (var i = 1; i <= 5; i++) Mouse("mouseMoved", at[0] + 12 * i, at[1] + 6 * i, 1); Pump(150); var during = Text(Held); Mouse("mouseReleased", at[0] + 60, at[1] + 30, 0); Pump(150);
                Mouse("mousePressed", at[0], at[1], 1); Mouse("mouseReleased", at[0], at[1], 0); Pump(200); var after = Text(Held); if (thing == ".picture-box") Picture("picture-pressed");
                Check(during == "" && after == "" && where == Text($"(() => {{ const r = document.querySelector('{thing}').getBoundingClientRect(); return r.left + ' ' + r.width; }})()"), $"{thing} stays as it is when pressed on and pulled ('{during}', '{after}')");
            }
            var edge = Middle(".ProseMirror th"); Mouse("mouseMoved", edge[2] + 1, edge[1], 0); Pump(100); var over = Text(Held); Mouse("mousePressed", edge[2] + 1, edge[1], 1); Mouse("mouseMoved", edge[2] + 30, edge[1], 1); Pump(100); var pulled = Text(Held); Mouse("mouseReleased", edge[2] + 30, edge[1], 0); Pump(100);
            Check(over == "" && pulled == "" && Middle(".ProseMirror th")[2] == edge[2], $"a table's column edge is no handle ('{over}', '{pulled}')");
            Check(Text("[...document.querySelectorAll('.structural-menu-trigger, .attachment-actions')].filter(b => b.getClientRects().length).length") == "0", "no menu or button that could do nothing");
            var fold = Middle(".toggle-disclosure"); Mouse("mousePressed", fold[0], fold[1], 1); Mouse("mouseReleased", fold[0], fold[1], 0); Pump(400); var folded = Text("document.querySelector('.note-toggle').classList.contains('folded')"); Picture("read-only-things");
            fold = Middle(".toggle-disclosure"); Mouse("mousePressed", fold[0], fold[1], 1); Mouse("mouseReleased", fold[0], fold[1], 0); Pump(400); Check(folded == "true" && Text("document.querySelector('.note-toggle').classList.contains('folded')") == "false", "a section still folds and opens");
            // It stays folded: the mark of the part it ends goes as far as it shows.
            fold = Middle(".toggle-disclosure"); Mouse("mousePressed", fold[0], fold[1], 1); Mouse("mouseReleased", fold[0], fold[1], 0); Pump(300);
        }

        // From the note beside the map to the same words in the note itself, and back to what was written there.
        void Writing()
        {
            NoteEditorWindow? Note() => window.Sessions.FirstOrDefault(s => s.Key.Id == heart.Id)?.Editor as NoteEditorWindow;
            string There(string script) => JsonNode.Parse(Wait(Note()!.WebEditor!.Core!.ExecuteScriptAsync(script)))!.ToString();
            const string After = "(() => { const { state } = scriblucent.editor(); return state.selection.empty ? state.doc.textBetween(state.selection.from, Math.min(state.doc.content.size, state.selection.from + 24), ' ') : 'CHOSEN'; })()";
            const string Seen = "(() => { const e = scriblucent.editor(), c = e.view.coordsAtPos(e.state.selection.from); return document.hasFocus() + ' ' + (c.top > 0 && c.bottom < innerHeight); })()";
            const string Where = "(() => { const e = scriblucent.editor(), c = e.view.coordsAtPos(e.state.selection.from); return Math.round(c.top) + ' of ' + innerHeight + ', scrolled ' + Math.round(document.getElementById('editor').scrollTop); })()";
            const string Mark = "document.querySelector('.find-layer > .place') ? 'place' : 'none'";
            void Shot(string name) => File.WriteAllBytes(Path.Combine(_output, name + ".png"), Convert.FromBase64String(JsonNode.Parse(Wait(Note()!.WebEditor!.Core!.CallDevToolsProtocolMethodAsync("Page.captureScreenshot", "{}")))!["data"]!.GetValue<string>()));
            bool Lands(string words) { var said = ""; var ok = Soon(() => Note() is { WebEditorDocumentReady: true } && (said = There(After)).StartsWith(words), 10000); if (!ok) Console.WriteLine($"  the caret is before '{said}'"); return ok; }
            var clock = Stopwatch.StartNew(); Click(In("NotePanelOpenHere"), 0);
            Check(Lands("Between them"), $"the note opens with the caret at the sentence ({clock.ElapsedMilliseconds} ms)"); Pump(1200); Check(There(Seen).EndsWith("true"), $"in sight ({There(Where)})");
            Wait(Note()!.WebEditor!.Core!.CallDevToolsProtocolMethodAsync("Input.insertText", "{\"text\":\"Four doors: \"}")); Pump(300);
            Check(There("scriblucent.editor().state.doc.textContent.includes('Four doors: Between them')") == "true", "and one writes right there");
            window.HandleEditorShortcut("ctrl+tab"); Pump(300); Check(Named("MapCanvas").IsVisible && IsOpen(), "back at the map the note is still beside it");
            Check(Soon(() => Surface() is { IsParked: false } && Js("document.querySelector('.ProseMirror').textContent").Contains("Four doors: Between"), 5000) && Marks("Between them"), "with what was written"); Picture("written");
            var at = JsonNode.Parse(Js("(() => { const p = [...document.querySelectorAll('.ProseMirror p')].find(p => p.textContent.includes('The wall of')), r = document.createRange(), w = document.createTreeWalker(p, 4); while (!w.nextNode().data.startsWith('The wall of')); r.setStart(w.currentNode, 12); r.setEnd(w.currentNode, 13); document.getElementById('editor').scrollTop += r.getBoundingClientRect().top - 200; const b = r.getBoundingClientRect(); return [b.left + 1, b.top + b.height / 2]; })()"))!.AsArray().Select(n => n!.GetValue<double>()).ToArray();
            foreach (var type in new[] { "mousePressed", "mouseReleased" }) Wait(Surface()!.Core!.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent", new JsonObject { ["type"] = type, ["x"] = at[0], ["y"] = at[1], ["button"] = "right", ["buttons"] = type == "mousePressed" ? 2 : 0, ["clickCount"] = 1 }.ToJsonString()));
            var menu = default(ContextMenu); Check(Soon(() => (menu = PresentationSource.CurrentSources.OfType<System.Windows.Interop.HwndSource>().Select(s => s.RootVisual).OfType<FrameworkElement>().SelectMany(r => ControlTree(r).OfType<ContextMenu>()).FirstOrDefault(m => m.IsOpen)) is not null, 2000), "the menu"); if (menu is null) return;
            menu.Items.OfType<MenuItem>().Last().RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)); menu.IsOpen = false;
            Check(Lands("the left ventricle"), "'Edit in the note' goes to the words clicked on, in the note open already"); Pump(600); Check(There(Seen).EndsWith("true"), $"in sight too ({There(Where)})"); Check(There(Mark) == "place", "marked as in the panel"); Shot("there-marked");
            Wait(Note()!.WebEditor!.Core!.CallDevToolsProtocolMethodAsync("Input.dispatchKeyEvent", "{\"type\":\"rawKeyDown\",\"key\":\"ArrowRight\",\"code\":\"ArrowRight\",\"windowsVirtualKeyCode\":39}")); Pump(200); Check(There(Mark) == "none", "until a key is pressed"); window.HandleEditorShortcut("ctrl+tab"); Pump(400);
            // Several words chosen, and the click on one of them.
            void Point(string type, double x, string button, int buttons) => Wait(Surface()!.Core!.CallDevToolsProtocolMethodAsync("Input.dispatchMouseEvent", new JsonObject { ["type"] = type, ["x"] = x, ["y"] = at[1], ["button"] = button, ["buttons"] = buttons, ["clickCount"] = type == "mouseMoved" ? 0 : 1 }.ToJsonString()));
            Point("mousePressed", at[0], "left", 1); for (var i = 1; i <= 6; i++) Point("mouseMoved", at[0] + 25 * i, "left", 1); Point("mouseReleased", at[0] + 150, "left", 0); Pump(250);
            var chosen = JsonNode.Parse(Js("document.getSelection().toString()"))!.GetValue<string>().Trim(); Point("mousePressed", at[0] + 60, "right", 2); Point("mouseReleased", at[0] + 60, "right", 0); menu = null;
            if (Soon(() => (menu = PresentationSource.CurrentSources.OfType<System.Windows.Interop.HwndSource>().Select(s => s.RootVisual).OfType<FrameworkElement>().SelectMany(r => ControlTree(r).OfType<ContextMenu>()).FirstOrDefault(m => m.IsOpen)) is not null, 2000))
            { menu!.Items.OfType<MenuItem>().Last().RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent)); menu.IsOpen = false; }
            const string MarkedThere = "(() => { const b = [...document.querySelectorAll('.find-layer > .place')].map(t => t.getBoundingClientRect()); if (!b.length) return ''; const l = b[b.length - 1], a = document.caretRangeFromPoint(b[0].left + 5, b[0].top + 8), z = document.caretRangeFromPoint(l.right - 5, l.top + 8), r = document.createRange(); r.setStart(a.startContainer, a.startOffset); r.setEnd(z.startContainer, z.startOffset); return r.toString(); })()";
            var marked = ""; Check(chosen.Contains(' ') && Soon(() => (marked = There(MarkedThere).Trim()) == chosen, 3000), $"several words chosen are all marked in the note ('{chosen}', marked '{marked}')"); Shot("there-several");
            window.HandleEditorShortcut("ctrl+tab"); Pump(400);
            Check(window.Sessions.Count == 2, "still one tab for the note"); Check(Soon(() => Marks("Between them"), 100) || IsOpen(), "and the map is as it was");
        }

        // What was copied beside the map, put into the note itself.
        void Pasting()
        {
            if (window.Sessions.FirstOrDefault(s => s.Key.Id == heart.Id) is not { Editor: NoteEditorWindow note } there || copied is null) { Check(false, "the note is open and something was copied"); return; }
            int Count(string of) => int.Parse(Wait(note.WebEditor!.Core!.ExecuteScriptAsync($"document.querySelectorAll('.ProseMirror {of}').length")));
            window.FocusDocument(there.Key); Pump(900); string[] parts = ["table", "h2", "ol", ".note-math", ".picture-box"]; var had = parts.Select(Count).ToArray();
            using var kept = new KeptClipboard(); Clipboard.SetData(DocumentFragment.ClipboardFormat, copied); Wait(note.WebEditor!.Core!.ExecuteScriptAsync("scriblucent.editor().commands.focus('end')"));
            typeof(NoteEditorWindow).GetMethod("PasteIntoWebEditor", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(note, [EditorPasteMode.KeepFormatting]);
            Check(had.All(n => n > 0) && Soon(() => parts.Select(Count).SequenceEqual(had.Select(n => 2 * n)), 4000), $"all copied from beside goes into a note whole ({string.Join(", ", parts.Zip(had, parts.Select(Count)).Select(p => $"{p.First} {p.Second} > {p.Third}"))})");
        }

        // What stays above the map keeps its foot over the note too once the map goes under it.
        void Edge()
        {
            var edge = (PinnedEdge)Named("ListEdge"); edge.Visibility = Visibility.Visible;
            var list = (ScrollViewer)Named("MapScrollViewer"); list.ScrollToVerticalOffset(60); Pump(400); Picture("edge");
            Check(edge.Shown == 1, "the map has gone under the bar"); var sheet = Named("Bar");
            Check(Math.Abs(edge.TranslatePoint(new Point(edge.ActualWidth, 0), whole).X - (sheet.TranslatePoint(new Point(sheet.ActualWidth, 0), whole).X - 24)) < 1, "and the bar's edge goes as far as the bar"); Check(edge.GetValue(PinnedEdge.UnderRightProperty) is not null, "its corner lies on the note");
            edge.Visibility = Visibility.Collapsed; Pump(100);
        }

        void Map()
        {
            var canvas = (Canvas)Named("MapCanvas"); var plate = Named("NodePlate"); var bar = (DocumentBar)Named("Bar");
            Border Node(string text) => canvas.Children.OfType<Border>().Single(b => b.Tag is MindMapNode n && n.Text == text);
            // A glide places the map only every 120 ms at most: at rest is standing still for longer than that.
            void Rests(ScrollViewer map) { var at = (map.HorizontalOffset, map.VerticalOffset); var still = Stopwatch.StartNew(); Soon(() => { var now = (map.HorizontalOffset, map.VerticalOffset); if (now != at) { at = now; still.Restart(); } return still.ElapsedMilliseconds > 350; }); }
            void Choose(string text) { Node(text).BringIntoView(new Rect(-150, -60, 480, 160)); Pump(250); Click(Node(text), 350); }
            Rect At(FrameworkElement of) => of.TransformToAncestor(whole).TransformBounds(new Rect(of.RenderSize));
            bool Beside(string text) { var p = At(plate); var near = At(Node(text)); near.Inflate(12, 12); return plate.IsVisible && near.IntersectsWith(p) && !canvas.Children.OfType<Border>().Where(b => b.Tag is MindMapNode n && n.Text != text).Any(b => At(b).IntersectsWith(p)); }
            foreach (var (text, name) in new[] { ("Valves", "chosen"), ("Build", "chosen-parent"), ("Sinus node: rhythm", "chosen-left"), ("The heart", "chosen-root") }) { Choose(text); Check(Beside(text), $"the button beside '{text}', over no other branch"); Picture(name); }
            Choose("Valves"); input.Modifiers = ModifierKeys.Control; input.Wheel(Named("MapScrollViewer"), new Point(300, 200), -120); input.Modifiers = ModifierKeys.None; Pump(700); Check(Beside("Valves"), "and after zooming"); Picture("zoomed");
            input.Wheel(Named("MapScrollViewer"), new Point(300, 200), -240); Pump(500); Rests((ScrollViewer)Named("MapScrollViewer")); Check(Beside("Valves") || !plate.IsVisible, "and scrolling"); Choose("Valves");
            Click((FrameworkElement)((ContentControl)plate).Content, 0); Check(Marks("valves"), "its place"); Check(!plate.IsVisible, "the button is not needed now"); Picture("found"); Copying(); Reading();
            Edge(); Writing();
            Choose("60 to 100 beats"); Check(Marks("60 to 100"), "the note follows"); Choose("Build"); Check(Marks("SECTION"), "a big branch is its whole part"); Picture("section");
            Choose("Supply"); Check(Marks("SECTION"), "with what is under it"); Picture("section-inner"); Choose("The heart"); Pump(500); Check(IsOpen(), "the middle is the note"); Picture("root");
            Choose("Four chambers"); Check(Marks("four chambers"), "and back"); bar.Relink(null); Pump(700); Check(!IsOpen() && !plate.IsVisible, "no note, no panel and no button"); bar.Relink(heart.Id); Pump(400); Check(plate.IsVisible, "linked again the button is back"); Click((FrameworkElement)((ContentControl)plate).Content, 0); Check(Marks("four chambers"), "and its place"); input.Key(Named("MapScrollViewer"), Key.Escape); Pump(500); Check(!IsOpen() && plate.IsVisible, "Escape closes it and leaves the branch chosen"); Check(((PinnedEdge)Named("ListEdge")).GetValue(PinnedEdge.UnderRightProperty) is null, "and the bar's corner lies on the map again");
            Pasting();
        }
    }
}
