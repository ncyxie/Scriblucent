using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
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
    /// <summary>The pictures in the project's README, of a made-up student's library: --showcase [--dark].
    /// With --film, the short film instead (see ShowcaseFilm): a sentence written, asked about, and found again in the note.
    /// SCRIBLUCENT_DICTIONARIES: a folder with en_US.aff and en_US.dic in it, so that the note is spell checked.</summary>
    private static void ProbeShowcase()
    {
        const string photosynthesis = """
            Plants, algae and some bacteria turn **light, water and carbon dioxide** into sugar and oxygen. Almost every food chain on Earth starts here.

            > [!tip] The idea in one line
            > Light energy goes in, chemical energy comes out, stored in glucose.

            $$6CO_2 + 6H_2O \rightarrow C_6H_{12}O_6 + 6O_2$$

            ## Two stages

            | Stage | Where | What goes in | What comes out |
            |---|---|---|---|
            | Light reactions | Thylakoids | Light, water | ATP, NADPH, oxygen |
            | Calvin cycle | Stroma | CO₂, ATP, NADPH | Sugar |

            Chlorophyll absorbs red and blue light and reflects green, which is why leaves look green.

            ## Before the test

            - [x] Draw a chloroplast from memory
            - [x] Learn the overall equation
            - [ ] Explain the Calvin cycle without notes
            """;
        const string beginning = """
            Plants, algae and some bacteria turn **light, water and carbon dioxide** into sugar and oxygen.

            > [!tip] The idea in one line
            > Light energy goes in, chemical energy comes out, stored in glucose.

            $$6CO_2 + 6H_2O \rightarrow C_6H_{12}O_6 + 6O_2$$

            ## Two stages

            - **Light reactions** make ATP and NADPH in the thylakoid membranes.
            - **The Calvin cycle** uses them to build sugar in the stroma.

            ## Why leaves are green

            """;
        var film = Environment.GetCommandLineArgs().Contains("--film"); var size = film ? new Size(1166, 725) : new Size(1330, 830);
        var dark = Environment.GetCommandLineArgs().Contains("--dark"); var theme = dark ? "Dark" : "Light";
        var store = Path.Combine(_output, "store-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(store);
        var biology = Guid.NewGuid(); var history = Guid.NewGuid(); var ago = 0;
        NoteDocument Note(string title, string text, Guid? group, string? icon = null, params string[] tags) => new()
        {
            Title = title, GroupId = group, Tags = [.. tags], Icon = icon, ContentFormat = ScribDoc.Format, LineSpacing = 1.5, FontSize = 15,
            Content = ScribDoc.Serialize(MarkdownScribDoc.Convert(text, new PlainContext()).Doc), LastModified = DateTime.Now.AddHours(-3 * ago), CreatedAt = DateTime.UtcNow.AddDays(-30 + ago++)
        };
        var light = Note("Photosynthesis", film ? beginning : photosynthesis, biology, null, "biology", "exam"); light.IsPinned = true;
        light.Schedules = [new() { ScheduledAt = DateTime.Today.AddHours(18), Note = "Explain it without notes" }];
        var plan = Note("Exam plan", "Monday: cells and energy. Tuesday: genetics. Wednesday: one past paper, on the clock.", null, null, "exam");
        plan.Schedules = [new() { ScheduledAt = DateTime.Today.AddDays(1).AddHours(9), Note = "Past paper, 90 minutes" }];
        NoteDocument Under(NoteDocument parent, NoteDocument page) { page.ParentNoteId = parent.Id; page.GroupId = parent.GroupId; return page; }
        NoteDocument[] notes =
        [
            light, Under(light, Note("Calvin cycle", "Carbon dioxide is fixed, reduced and turned into sugar.", biology)), Under(light, Note("Chloroplast sketch", "Outer membrane, stroma, grana.", biology)),
            Note("The cell cycle", "A cell spends most of its life in interphase: it grows, copies its DNA and prepares to divide.", biology, null, "biology"),
            Note("Enzymes", "Proteins that speed up reactions. Shape decides what fits the active site.", biology, null, "biology"),
            Note("Genetics", "Genes, alleles and why two brown-eyed parents can have a blue-eyed child.", biology, null, "biology", "exam"),
            plan,
            Note("Causes of World War I", "Alliances, militarism, empires and one very bad day in Sarajevo.", history, null, "history"),
            Note("The French Revolution", "From bread prices to the Bastille: 1789 to 1799.", history, null, "history"),
            Note("The Cold War", "Two powers, one wall and forty years of almost.", history, null, "history", "exam"),
            Note("Ser or estar?", "Ser for what something is. Estar for how it is right now.", null, null, "spanish"),
            Note("Essay ideas", "Why did cities grow so fast after 1850? Start with the railways.", null),
            Note("Reading list", "Sapiens. The Selfish Gene. A Short History of Nearly Everything.", null)
        ];
        File.WriteAllText(Path.Combine(store, "notes.json"), JsonSerializer.Serialize(new NotesStoreData
        {
            Notes = [.. notes],
            Groups = [new LibraryGroupData { GroupId = biology, Name = "Biology", NameVersion = 1, SortOrder = 0, BackgroundColor = "#EEF0FE" }, new LibraryGroupData { GroupId = history, Name = "History", NameVersion = 1, SortOrder = 1, BackgroundColor = "#FFFBEB" }]
        }));
        var settings = new AppSettings { Theme = theme, LastView = "Notes", EnableAiFeatures = true, NoteNavigatorPinned = false, FlashcardSchedulingAlgorithm = SpacedRepetitionAlgorithm.Fsrs6,
            SpellCheckCustomWords = ["thylakoid", "thylakoids", "stroma", "chloroplast", "grana", "ATP", "NADPH", "Calvin", "CO", "CO₂"] };
        var words = Environment.GetEnvironmentVariable("SCRIBLUCENT_DICTIONARIES") ?? throw new ArgumentException("SCRIBLUCENT_DICTIONARIES is not set.");
        Require(File.Exists(Path.Combine(words, "en_US.dic")), $"There is no en_US.dic in {words}: the pictures would say that a dictionary is missing.");
        SpellCheckDictionaryService.Folder = Path.Combine(store, "Dictionaries"); SpellCheckDictionaryService.DownloadClient = new(new DictionaryShelf(words));
        AppSettingsService.SettingsDirectoryOverride = store;
        typeof(AppSettingsService).GetField("_cachedSettings", BindingFlags.NonPublic | BindingFlags.Static)!.SetValue(null, settings);
        ThemeManager.SetTheme(theme); LoadNativeControlResources(theme); LocalizationService.SetCulture("en"); MotionPolicy.Configure(MotionPreference.Full, false);
        var main = new MainWindow(settings) { Width = 1400, Height = 860, Left = 10, Top = 10, WindowStartupLocation = WindowStartupLocation.Manual };
        _app.MainWindow = main; var vm = (MainViewModel)main.DataContext; vm.PersistenceDirectoryOverride = store; var rolling = false; ShowcaseFilm film_ = null!; var input = new PostedInput(ms => { if (rolling) film_.Play(ms); else Pump(ms); });
        void Shot(Window target, string name)
        {
            NoteMotionNative.BringToForeground(target); input.Move(target, new Point(420, 6)); Pump(700); var file = Path.Combine(_output, $"{name}-{theme.ToLowerInvariant()}.png");
            var seen = ShowcaseFilm.Seen(new WindowInteropHelper(target).Handle); seen.Inflate(-2, -2); NoteMotionNative.Capture(seen, file);
            // The corners Windows gives a window, which a picture of it does not have.
            var picture = BitmapFrame.Create(new MemoryStream(File.ReadAllBytes(file)), BitmapCreateOptions.None, BitmapCacheOption.OnLoad); var whole = new Rect(0, 0, picture.PixelWidth, picture.PixelHeight);
            var visual = new DrawingVisual(); using (var draw = visual.RenderOpen()) { draw.PushClip(new RectangleGeometry(whole, 10, 10)); draw.DrawImage(picture, whole); }
            var rounded = new RenderTargetBitmap(picture.PixelWidth, picture.PixelHeight, 96, 96, PixelFormats.Pbgra32); rounded.Render(visual);
            using var saved = File.Create(file); new PngBitmapEncoder { Frames = { BitmapFrame.Create(rounded) } }.Save(saved);
        }
        T Kept<T>(EditorDocumentKind kind, T document) where T : class, Scriblucent.Library.ILibraryDocument
        {
            bool? saved = null; vm.LibraryOf(kind)!.CommitFromEditor(document, r => saved = r); vm.LibraryOf(kind)!.FinishSaving(TimeSpan.FromSeconds(10)); Require(saved == true, "fixture"); return document;
        }
        try
        {
            main.Show(); var layer = (FrameworkElement)main.FindName("DashboardLoadingLayer");
            WaitLoading(() => vm.IsActiveDashboardReady && layer.Visibility == Visibility.Collapsed, 30000); Pump(1500);
            foreach (var kind in Enum.GetValues<EditorDocumentKind>()) vm.EnsureEditorStoreLoaded(kind);
            Until(() => new[] { EditorDocumentKind.Flashcards, EditorDocumentKind.Quiz, EditorDocumentKind.MindMap }.All(k => vm.LibraryOf(k)!.IsReady), "The libraries did not load.");
            if (!film) { vm.ToggleSidebarCommand.Execute(null); Pump(900); Shot(main, "dashboard"); }

            var service = main.EditorWorkspace;
            FrameworkElement Content(Guid id) => service.Window!.Sessions.Single(s => s.Key.Id == id).Content;
            void Press(FrameworkElement button, int settle = 900) => input.Click(button, new Point(button.ActualWidth / 2, button.ActualHeight / 2), settle);
            Button Saying(DependencyObject within, string key) => ControlTree(within).OfType<Button>().First(b => b.IsVisible && ControlTree(b).OfType<TextBlock>().Any(t => t.Text == LocalizationService.GetString(key)));
            FlashcardItem Card(string question, string answer, int days = 0) => days == 0 ? new() { Question = question, Answer = answer } : new()
            {
                Question = question, Answer = answer, Repetitions = 3, IntervalDays = days, EaseFactor = 2.5, Stability = days, Difficulty = 5, LastReviewedAt = DateTime.Today.AddDays(-days), DueDate = DateTime.Today
            };
            var cards = Kept(EditorDocumentKind.Flashcards, new FlashcardSetDocument
            {
                Title = "Photosynthesis cards", SourceNoteId = light.Id, Cards =
                [
                    Card("Why do leaves look green?", "Chlorophyll absorbs red and blue light and reflects green.", 6), Card("Where do the light reactions happen?", "In the thylakoid membranes", 4),
                    Card("What does the Calvin cycle make?", "Sugar", 10), Card("What do the light reactions give the Calvin cycle?", "ATP and NADPH", 8),
                    Card("Where does the oxygen come from?", "From the water that is split", 5), Card("Where does the Calvin cycle happen?", "In the stroma", 3),
                    Card("Which gas goes in, which comes out?", "Carbon dioxide in, oxygen out", 12), Card("What is glucose for a plant?", "Stored chemical energy", 7)
                ]
            });
            QuizQuestion Choice(string text, string why, string right, params string[] wrong) => new() { Question = text, Explanation = why, Type = QuizQuestionType.SingleChoice, Options = [new() { Text = wrong[0] }, new() { Text = right, IsCorrect = true }, .. wrong.Skip(1).Select(w => new QuizOption { Text = w })] };
            var quiz = Kept(EditorDocumentKind.Quiz, new QuizDocument
            {
                Title = "Photosynthesis quiz", SourceNoteId = light.Id, ShowAnswers = true, Questions =
                [
                    Choice("Where do the light reactions take place?", "The thylakoid membranes hold the chlorophyll that catches the light.", "Thylakoid membranes", "Stroma", "Cell wall", "Nucleus"),
                    Choice("Which gas do plants take in?", "Carbon dioxide is the source of carbon for sugar.", "Carbon dioxide", "Oxygen", "Nitrogen"),
                    new() { Question = "The Calvin cycle needs ATP.", Type = QuizQuestionType.TrueFalse, Options = [new() { Text = "True", IsCorrect = true }, new() { Text = "False" }] },
                    new() { Question = "Why do leaves look green?", Type = QuizQuestionType.PlainText, PlainTextAnswer = "Chlorophyll reflects green light" }
                ]
            });
            MindMapNode Topic(string text, string? colour, params MindMapNode[] inner) => new() { Text = text, BorderColor = colour, BorderThickness = colour is null ? 1 : 2, Children = [.. inner] };
            var map = Kept(EditorDocumentKind.MindMap, new MindMapDocument
            {
                Title = "Photosynthesis map", SourceNoteId = light.Id, Root = Topic("Photosynthesis", null,
                    Topic("Light reactions", "#3B82F6", Topic("Thylakoid membranes", null), Topic("Split water", null), Topic("Make ATP and NADPH", null)),
                    Topic("Calvin cycle", "#22C55E", Topic("Stroma", null), Topic("Fixes carbon dioxide", null), Topic("Makes sugar", null)),
                    Topic("Chlorophyll", "#A855F7", Topic("Absorbs red and blue", null), Topic("Reflects green", null)),
                    Topic("What it needs", "#F59E0B", Topic("Light", null), Topic("Water", null), Topic("Carbon dioxide", null)),
                    Topic("Why it matters", "#EC4899", Topic("Oxygen we breathe", null), Topic("Start of every food chain", null)),
                    Topic("What slows it down", "#14B8A6", Topic("Too little light", null), Topic("Cold", null), Topic("Dry soil", null)))
            });

            service.OpenNote(vm.Notes.Items.Single(n => n.Document.Id == light.Id));
            var window = service.Window!; (window.Left, window.Top, window.Width, window.Height) = (10, 10, size.Width, size.Height);
            Until(() => ((NoteEditorWindow)window.Sessions.Single(s => s.Key.Id == light.Id).Editor).WebEditorDocumentReady, "The note did not open."); Pump(1200);
            if (film) { Film(); return; }
            service.OpenFlashcards(cards); Pump(500); service.OpenQuiz(quiz); Pump(500); service.OpenMindMap(map); Pump(1200);
            ((MindMapPreviewWindow)window.Sessions.Single(s => s.Key.Id == map.Id).Editor).Zoom = .76; Pump(500); RemainingCall(window.Sessions.Single(s => s.Key.Id == map.Id).Editor, "CenterViewOnRoot"); Pump(700); Shot(window, "mindmap");
            service.OpenNote(vm.Notes.Items.Single(n => n.Document.Id == light.Id)); Pump(1500); service.ShowPageNavigator(); Pump(1500); Shot(window, "note");
            Press(ControlTree(window).OfType<Button>().First(b => b.Name == "PagesToggle"));

            service.OpenFlashcards(cards); Pump(1200); Shot(window, "flashcards");
            var set = Content(cards.Id); Press((Button)set.FindName("StartStudyModeButton"), 1300);
            RemainingCall(window.Sessions.Single(s => s.Key.Id == cards.Id).Editor, "FlipCurrentStudyCard"); Pump(1200); Shot(window, "study");
            Press(Saying(set, "ShowInNote"), 2500); Shot(window, "study-note");

            service.OpenQuiz(quiz); Pump(1000); var questions = Content(quiz.Id); Shot(window, "quiz"); Press((Button)questions.FindName("StartQuizButton"), 1200);
            var taking = (QuizTaking)((Border)questions.FindName("TakingHost")).Child;
            Press(ControlTree((ItemsControl)taking.FindName("OptionsList")).OfType<Button>().ElementAt(1)); Press((Button)taking.FindName("NextButton"), 1200); Shot(window, "quiz-checked");

            void Film()
            {
                service.OpenFlashcards(cards); Pump(900); service.OpenNote(vm.Notes.Items.Single(n => n.Document.Id == light.Id)); Pump(1500);
                var core = ((NoteEditorWindow)window.Sessions.Single(s => s.Key.Id == light.Id).Editor).WebEditor!.Core!;
                void Ask(string method, string with) { var answer = core.CallDevToolsProtocolMethodAsync(method, with); while (!answer.IsCompleted) ShowcaseFilm.Settle(); }
                var points = core.ExecuteScriptAsync("devicePixelRatio"); Until(() => points.IsCompleted, "The page did not answer."); var drawn = double.Parse(points.Result, System.Globalization.CultureInfo.InvariantCulture);
                Require(Math.Abs(drawn - ShowcaseFilm.Dpi / 96d) < .01, $"The note's page is drawn at {drawn}, not at {ShowcaseFilm.Dpi / 96d:0.###}.");
                // A hand: quick on the way, slow as it arrives.
                void Go(FrameworkElement to, int ms = 620)
                {
                    var from = film_.Pointer; var end = to.PointToScreen(new Point(to.ActualWidth / 2, to.ActualHeight / 2)); var steps = (int)Math.Round(ms * .06);
                    for (var i = 1; i <= steps; i++)
                    {
                        var t = i / (double)steps; film_.Pointer = from + (end - from) * (t * t * (3 - 2 * t));
                        input.Move(window, window.PointFromScreen(film_.Pointer));
                    }
                    film_.Play(130);
                }
                void Hit(FrameworkElement on, int settle) { Go(on); film_.IsDown = true; input.Down(90); film_.IsDown = false; input.Up(settle); }
                film_ = new ShowcaseFilm(new WindowInteropHelper(window).Handle, Path.Combine(_output, "film")); film_.Pointer = window.PointToScreen(new Point(900, 560));
                input.Move(window, new Point(900, 560)); Ask("Runtime.evaluate", "{\"expression\":\"scriblucent.editor().commands.focus('end');document.head.insertAdjacentHTML('beforeend','<style>*{caret-animation:manual}</style>')\"}"); Pump(700);
                void Next(string step) { film_.Step = step; film_.Play(220); }   // while nothing else moves
                film_.Start("Write"); rolling = true; film_.Play(500);
                foreach (var way in new[] { "keyDown", "keyUp" }) Ask("Input.dispatchKeyEvent", JsonSerializer.Serialize(new { type = way, key = "Enter", code = "Enter", windowsVirtualKeyCode = 13, text = way == "keyDown" ? "\r" : "" }));
                film_.Play(350);
                foreach (var letter in "Chlorophyll absorbs red and blue light and reflects green.") { Ask("Input.insertText", JsonSerializer.Serialize(new { text = letter.ToString() })); film_.Play(letter == ' ' ? 100 : 67); }
                film_.Play(880);
                Next("Recite"); Hit(ControlTree(window).OfType<TextBlock>().First(t => t.IsVisible && t.Text == cards.Title), 650);
                var set = Content(cards.Id); Hit((Button)set.FindName("StartStudyModeButton"), 1100); Hit((FrameworkElement)set.FindName("StudyModeCard"), 1080);
                Next("Get it right"); Hit(Saying(set, "ShowInNote"), 2600); Hit(Saying(set, "StudyGradeGood"), 1500);
                film_.Save();
            }
        }
        finally { foreach (Window window in _app.Windows.Cast<Window>().ToList()) window.Close(); }
    }
}
