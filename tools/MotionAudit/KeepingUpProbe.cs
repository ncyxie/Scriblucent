using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Scriblucent;
using Scriblucent.Animations;
using Scriblucent.Controls;
using Scriblucent.Library;
using Scriblucent.Localization;
using Scriblucent.Models;
using Scriblucent.Services;
using Scriblucent.Services.AI;
using Scriblucent.Services.Import;
using Scriblucent.Services.WebEditor;
using Scriblucent.ViewModels;
using Scriblucent.Views;

internal static partial class Program
{
    /// <summary>A set whose note was written on since, looked through with the real model on this computer (--keeping-up --kind=Quiz [--dark] [--lt] [--narrow]); --own stops before the model is needed.</summary>
    private static void ProbeKeepingUp(EditorDocumentKind kind, string theme, string language, bool narrow, bool own)
    {
        var settings = new AppSettings { EnableAiFeatures = true, EnableSpellCheck = false, Theme = theme, Language = language, LastView = "Notes", AiModelKey = (AiModel.Find(Environment.GetEnvironmentVariable("SCRIBLUCENT_AI_MODEL")) ?? AiModel.Faster).Key };
        typeof(AppSettingsService).GetField("_cachedSettings", BindingFlags.Static | BindingFlags.NonPublic)!.SetValue(null, settings);
        var store = Path.Combine(_output, "store"); if (Directory.Exists(store)) Directory.Delete(store, true); Directory.CreateDirectory(store); AppSettingsService.SettingsDirectoryOverride = store; WebEditorHost.MediaDirectoryOverride = Path.Combine(store, "NotesMedia");
        ThemeManager.SetTheme(theme); LoadNativeControlResources(theme); LocalizationService.SetCulture(language); MotionPolicy.Configure(MotionPreference.Full, false); StudyRun.NextSeed = () => 7;
        var main = new MainWindow(settings) { Width = 1200, Height = 800, Left = 10, Top = 10, WindowStartupLocation = WindowStartupLocation.Manual, ShowInTaskbar = false };
        _app.MainWindow = main; var vm = (MainViewModel)main.DataContext; vm.PersistenceDirectoryOverride = store; main.Show();
        var layer = (FrameworkElement)main.FindName("DashboardLoadingLayer"); WaitLoading(() => vm.IsActiveDashboardReady && layer.Visibility == Visibility.Collapsed, 30000); Pump(600);
        foreach (var each in Enum.GetValues<EditorDocumentKind>()) vm.EnsureEditorStoreLoaded(each);
        Until(() => vm.IsNotesDashboardReady && new[] { EditorDocumentKind.Flashcards, EditorDocumentKind.Quiz, EditorDocumentKind.MindMap }.All(k => vm.LibraryOf(k)!.IsReady), "The libraries did not load.");
        var service = main.EditorWorkspace; var input = new PostedInput(Pump);
        var failed = 0;
        void Check(bool ok, string what) { if (!ok) failed++; Console.WriteLine((ok ? "PASS " : "FAIL ") + what); }
        bool Soon(Func<bool> met, int ms = 6000) { var wait = Stopwatch.StartNew(); while (!met() && wait.ElapsedMilliseconds < ms) Pump(10); return met(); }
        string Word(string key) => LocalizationService.GetString(key);
        string Written(string markdown) => ScribDoc.Serialize(MarkdownScribDoc.Convert(markdown, new PlainContext()).Doc);

        var heart = vm.AddNoteFromDocument(new NoteDocument { Title = "The heart", Content = Written(HeartNote.Replace("60 to 100", "about 70")), ContentFormat = ScribDoc.Format, LastModified = DateTime.Now.AddHours(-1) });
        Require(vm.TrySaveNotes(), "fixture");
        void Write(string markdown) { heart.Document.Content = Written(markdown); heart.Document.LastModified = DateTime.Now; heart.NotifyContentChanged(); Require(vm.TrySaveNotes(), "note"); Pump(50); }
        QuizQuestion Q(string text, string right, params string[] wrong) => new() { Question = text, Type = QuizQuestionType.SingleChoice, LastAttemptCorrect = true, Options = [new() { Text = wrong[0] }, new() { Text = right, IsCorrect = true }, .. wrong.Skip(1).Select(w => new QuizOption { Text = w })] };
        MindMapNode N(string text, params MindMapNode[] inner) => new() { Text = text, Children = [.. inner] };
        var key = new EditorDocumentKey(kind, Guid.NewGuid()); var library = vm.LibraryOf(kind)!; ILibraryItem Item() => library.Find(key.Id)!;
        switch (kind)
        {
            case EditorDocumentKind.Flashcards:
                vm.FlashcardSets.AddOrUpdate(new FlashcardSetDocument { Id = key.Id, Title = "The heart cards", SourceNoteId = heart.Document.Id, AiModelDisplayName = "Qwen3.5 4B", Cards = [
                    new() { Question = "Which wall of the heart is the thickest?", Answer = "The left ventricle's" }, new() { Question = "What stops the blood from flowing back?", Answer = "The valves" },
                    new() { Question = "How often does the heart beat at rest?", Answer = "About 70 times a minute", DueDate = DateTime.Now.AddDays(40), Repetitions = 4, IntervalDays = 45, IsKnown = true, LastReviewedAt = DateTime.Now.AddDays(-5) }, new() { Question = "What gives the heart its rhythm?", Answer = "The sinus node" }] }); break;
            case EditorDocumentKind.Quiz:
                vm.Quizzes.AddOrUpdate(new QuizDocument { Id = key.Id, Title = "The heart quiz", SourceNoteId = heart.Document.Id, Questions = [
                    Q("Which node gives the heart its rhythm?", "The sinus node", "The vagus nerve", "The aorta"), Q("How many times a minute does the heart beat at rest?", "About 70", "20 to 40", "150 to 200"),
                    new() { Question = "The heart beats about 70 times a minute at rest.", Type = QuizQuestionType.TrueFalse, Options = [new() { Text = Word("QuizOptionTrue"), IsCorrect = true }, new() { Text = Word("QuizOptionFalse") }] }] }); break;
            default:
                vm.MindMaps.AddOrUpdate(new MindMapDocument { Id = key.Id, Title = "The heart map", SourceNoteId = heart.Document.Id, LayoutMode = "Downward", Root = N("The heart",
                    N("Build", N("Hollow muscle"), N("Four chambers"), N("Valves"), N("Left wall is thickest")), N("Work", N("Right side: lungs"), N("Heart beats about 70 times a minute at rest"), N("Sinus node: rhythm")), N("Supply", N("Coronary arteries"), N("Prevention", N("No smoking"), N("Little salt")))) }); break;
        }
        Pump(200); var fixture = key;
        EditorWorkspaceWindow window = null!; EditorSession session = null!; FrameworkElement whole = null!; NewsLine line = null!;
        void Open()
        {
            service.OpenItem(Item()); window = service.Window!; window.ShowInTaskbar = false; session = window.Sessions.Single(s => s.Key == key);
            (window.Width, window.Height) = narrow ? (760, 640) : (1240, 780); line = ((IStudySetEditor)session.Editor).News; whole = (FrameworkElement)window.Content; Pump(900);
        }
        void Shut() { window.CloseDocument(key); Pump(700); }
        FrameworkElement Named(string name) => (FrameworkElement)session.Content.FindName(name);
        void Click(FrameworkElement on, int settle = 250) => input.Click(on, new Point(on.ActualWidth / 2, on.ActualHeight / 2), settle);
        string Of(string field) => ((TextBlock)typeof(SetLine).GetField(field, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(line)!).Text;
        string Says() => line.IsVisible ? $"{Of("_what")} | {Of("_more")}" : "";
        Button On(DependencyObject at, string word) => ControlTree(at).OfType<Button>().First(b => b.IsVisible && (b.Content as string == Word(word) || b.ToolTip as string == Word(word) || b.Content is IconLabel label && label.Text == Word(word)));
        bool Has(DependencyObject at, string word) => ControlTree(at).OfType<Button>().Any(b => b.IsVisible && (b.Content as string == Word(word) || b.ToolTip as string == Word(word) || b.Content is IconLabel label && label.Text == Word(word)));
        void Picture(string name, FrameworkElement? of = null) { Pump(350); var encoder = new PngBitmapEncoder { Frames = { BitmapFrame.Create(Snapshot(of ?? whole, 1.25)) } }; using var file = File.Create(Path.Combine(_output, $"{name}-{theme}-{language}{(narrow ? "-narrow" : "")}.png")); encoder.Save(file); }
        string[] Holds() => session.Editor switch
        {
            FlashcardsPreviewWindow cards => [.. cards.ToDocument().Cards.Select(c => $"{c.Question} = {c.Answer}")],
            QuizPreviewWindow quiz => [.. quiz.ToDocument().Questions.Select(q => $"{q.Question} = {string.Join(" / ", q.Options.Select(o => (o.IsCorrect ? "*" : "") + o.Text))}{q.PlainTextAnswer} ({q.Explanation})")],
            MindMapPreviewWindow map => [.. MindMapSelectionOperations.Nodes(map.CaptureExportDocument(new()).Root).Select(n => n.Text)],
            _ => []
        };
        Review? Found() => (Review?)typeof(NewsLine).GetField("_review", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(line);
        NotePanel? Beside() => ControlTree(session.Content).OfType<NotePanel>().FirstOrDefault();
        FrameworkElement Answers(ReviewItem item) => kind == EditorDocumentKind.MindMap
            ? ControlTree(Named("OfferPlates")).OfType<FloatingCard>().Where(p => p.IsVisible).First()
            : ControlTree(ControlTree(session.Content).OfType<ReviewList>().Single()).OfType<RowCard>().ElementAt(Found()!.Items.OrderBy(i => i.Finding.Update!.Old is null).ToList().IndexOf(item));

        // A set of one's own: linked while it is empty, or once it has something, and the note written in before the set was ever left.
        foreach (var empty in new[] { true, false })
        {
            key = new(kind, Guid.NewGuid());
            if (kind == EditorDocumentKind.Flashcards) service.OpenFlashcards(new FlashcardSetDocument { Id = key.Id, Title = "My own" }, true); else if (kind == EditorDocumentKind.Quiz) service.OpenQuiz(new QuizDocument { Id = key.Id, Title = "My own" }, true); else service.OpenMindMap(new MindMapDocument { Id = key.Id, Title = "My own", Root = N("My own") }, true);
            window = service.Window!; window.ShowInTaskbar = false; session = window.Sessions.Single(s => s.Key == key); whole = (FrameworkElement)window.Content; line = ((IStudySetEditor)session.Editor).News; Pump(700);
            void Link() { ((DocumentBar)Named("Bar")).Relink(heart.Document.Id); Pump(400); }
            void Make()
            {
                if (session.Editor is MindMapPreviewWindow map) ((MindMapNode)typeof(MindMapPreviewWindow).GetField("_root", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(map)!).Children.Add(N("Build", N("Four chambers")));
                else ((IStudySetEditor)session.Editor).Take(new(new(new StudyUpdate(null, new("What stops the blood from flowing back?", "The valves", "", ""))), _ => () => { }));
                Pump(300);
            }
            if (empty) { Link(); Make(); } else { Make(); Link(); }
            Check(!line.IsVisible, "a set of one's own, just linked, says nothing");
            ((DocumentBar)Named("Bar")).Notes!.Open(heart.Document.Id, null); NoteEditorWindow? Tab() => window.Sessions.FirstOrDefault(s => s.Key.Id == heart.Document.Id)?.Editor as NoteEditorWindow;
            Check(Soon(() => Tab() is { WebEditorDocumentReady: true }, 15000), "the note opens"); Pump(600); var typed = Tab()!.WebEditor!.Core!;
            foreach (var step in new[] { ("Runtime.evaluate", "{\"expression\":\"scriblucent.editor().commands.focus('end')\"}"), ("Input.insertText", $"{{\"text\":\" Sentence {(empty ? "one" : "two")}: the right atrium takes in the blood that comes back from the body.\"}}") }) { var done = typed.CallDevToolsProtocolMethodAsync(step.Item1, step.Item2); Soon(() => done.IsCompleted); }
            Pump(900); window.FocusDocument(key); Check(Soon(() => line.IsVisible, 4000) && Says().StartsWith(Word("NewsChanged"), StringComparison.Ordinal), $"linked {(empty ? "while empty" : "with something in it")}, what was written in the note since is told of: '{Says()}'"); if (empty) Picture("own");
            if (!empty) Lines();
            foreach (var each in window.Sessions.ToList()) { Require(window.SaveSession(each, manual: true), "save"); Soon(() => !each.IsDirty); } Shut();
        }
        if (own) { Console.WriteLine(failed == 0 ? "ALL PASS" : $"FAILED {failed}"); window.Close(); main.Close(); if (failed > 0) throw new InvalidOperationException($"{failed} checks failed."); return; }
        window.Close(); Pump(700); Write(HeartNote.Replace("60 to 100", "about 70")); key = fixture;

        // The two lines above a set, the foot of the bar and the keyboard's border, in what nothing but a review shows.
        void Lines()
        {
            var bar = (DocumentBar)Named("Bar"); bar.Ai.Show(true, animate: false); Pump(300);
            Check(line.IsVisible && !bar.Ai.IsVisible, "one line at a time: that the note changed goes first");
            window.FocusDocument(new(EditorDocumentKind.Note, heart.Document.Id)); Pump(700); window.FocusDocument(key); Pump(900);
            Check(line.IsVisible && !bar.Ai.IsVisible, "and still one after going to the note and back"); Picture("lines");
            if (kind == EditorDocumentKind.MindMap) return;
            bar.ShowTags(true); Pump(500); Check(bar.TagsBox.IsVisible, "the tags are open"); bar.ShowOnlyTools(true); window.FocusDocument(new(EditorDocumentKind.Note, heart.Document.Id)); Pump(500); window.FocusDocument(key); Pump(500);
            Check(!bar.TagsBox.IsVisible && !line.IsVisible && !bar.Ai.IsVisible, "while studying only the bar stays, after going to the note and back too"); bar.ShowOnlyTools(false); Pump(300); Check(bar.TagsBox.IsVisible && line.IsVisible && !bar.Ai.IsVisible, "then the tags and the line are there again"); bar.ShowTags(false); Pump(400);
            var editor = (IStudySetEditor)session.Editor; editor.ShowReview(new([.. Enumerable.Range(1, 16).Select(i => new ReviewItem(new(new StudyUpdate(null, new($"What is said of the valves in place {i}?", "They keep the blood from flowing back", "", ""))), _ => () => { }))])); Pump(500);
            ScrollViewer List() => ControlTree(ControlTree(session.Content).OfType<ReviewList>().Single()).OfType<ScrollViewer>().First(); Button Of(int row, int button) => ControlTree(ControlTree(List()).OfType<RowCard>().ElementAt(row)).OfType<Button>().Where(b => b.IsVisible).ElementAt(button);
            Click(Of(0, 0), 900); Check(Soon(() => Beside() is { IsOpen: true }), "the note beside the review"); Pump(1200);
            // The border of the keyboard goes with its button, on every picture of the way.
            Of(3, 2).Focus(); input.Key(Of(3, 2), Key.Tab); Pump(300); var held = Of(4, 0); System.Windows.Documents.Adorner? Ring() => ControlTree(System.Windows.Documents.AdornerLayer.GetAdornerLayer(held)!).OfType<System.Windows.Documents.Adorner>().FirstOrDefault(a => a.AdornedElement == held);
            Check(held.IsKeyboardFocused && Ring() is not null, "the keyboard's border is on a button");
            double off = 0; var seen = 0; var timer = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(4) };
            timer.Tick += (_, _) => { if (Ring() is not { } ring) return; seen++; off = Math.Max(off, Math.Abs(ring.TranslatePoint(new Point(), whole).Y - held.TranslatePoint(new Point(), whole).Y)); };
            timer.Start(); for (var turn = 0; turn < 8; turn++) input.Wheel(List(), new Point(200, 200), turn < 4 ? -120 : 120, 110); Pump(400); timer.Stop();
            Check(seen > 30 && off < 1, $"scrolled, it stays on the button: {off:0.0} away at most, looked {seen} times");
            input.Wheel(List(), new Point(200, 200), -360, 900); Feet("the review"); Picture("feet-review");
            Click(On(Beside()!, "Close"), 700); editor.ShowReview(null); Pump(300);
        }
        // What stays above the list ends in one foot, as wide as the bar, over a note beside it too.
        void Feet(string what)
        {
            var bar = Named("Bar"); double Right(FrameworkElement of) => of.TranslatePoint(new Point(of.ActualWidth, 0), whole).X; var feet = ControlTree(session.Content).OfType<PinnedEdge>().Where(e => e.IsVisible && e.Shown > 0).ToList();
            Check(feet.Count == 1 && Math.Abs(Right(feet[0]) - (Right(bar) - 24)) < 1, $"{what}: one foot as wide as the bar: {string.Join(", ", feet.Select(f => Right(f)))} of {Right(bar) - 24}");
            Check(feet.All(f => f.GetValue(PinnedEdge.UnderRightProperty) is not null) , "and its corner lies on the note");
        }

        // From here on.
        Open(); Check(Soon(() => Item().Document.NoteSeen is not null), "a linked set begins to remember its note by itself"); Check(!line.IsVisible, "and says nothing"); Check(!session.IsDirty, "nor is it edited"); var seen = Item().Document.NoteSeen!; Shut();
        // Formatting, a comma and a corrected letter are no news.
        Write(HeartNote.Replace("60 to 100", "about 70").Replace("**four chambers**: two", "four chambers, two").Replace("empties", "emties")); Open(); Pump(600); Check(!line.IsVisible, "other formatting is no news"); Shut();
        // Now something is.
        const string More = "\n\nThe electric signal of the heart can be drawn on paper: the drawing is called an electrocardiogram.\n";
        var now = HeartNote.Replace("When a coronary artery is blocked", "A stent is a small tube that keeps a narrow artery open.\n\nWhen a coronary artery is blocked") + More; Write(now);
        (kind switch { EditorDocumentKind.Flashcards => vm.ShowFlashcardsCommand, EditorDocumentKind.Quiz => vm.ShowQuizzesCommand, _ => vm.ShowMindMapsCommand }).Execute(null); Check(Soon(() => Item().HasNoteNews), "its card on the dashboard tells that the note changed"); Pump(900); Check(ControlTree(main).OfType<TextBlock>().Any(t => t.IsVisible && t.Text == Word("NewsTag")), "in words"); Picture("dashboard", (FrameworkElement)main.Content);
        Open(); Check(Soon(() => line.IsVisible), "the line comes"); Check(Says().StartsWith(Word("NewsChanged"), StringComparison.Ordinal), $"it says '{Says()}'"); Picture("changed");
        Check(Math.Abs(line.ActualHeight - 44) < .5, "as high as the other line"); var before = Holds();
        Click(On(line, "NewsLook"), 120); Check(Soon(() => Says().StartsWith(Word("NewsReading"), StringComparison.Ordinal)), $"it reads: '{Says()}'"); Picture("reading"); Click(On(line, "AiStop"), 500);
        Check(StudyRun.Current is null && (Says().StartsWith(Word("NewsChanged"), StringComparison.Ordinal) || Found() is not null), $"Stop stops: '{Says()}'"); if (Found() is not null) Click(On(line, "NewsLater"));
        var clock = Stopwatch.StartNew(); Click(On(line, "NewsLook"), 120); Until(() => StudyRun.Current is null && Found() is not null || !line.IsVisible, "Nothing came.", 90000); Pump(700);
        Console.WriteLine($"FIGURES {clock.Elapsed.TotalSeconds:0.0} s for {Found()!.Items.Count}"); var items = Found()!.Items;
        foreach (var item in items) Console.WriteLine("  " + (item.Finding.Update is { } u ? $"{(u.Old is { } o ? $"{o.Item.Question} = {o.Item.Answer} ({o.Item.Fact})  ->  " : "NEW ")}{u.Item.Kind} {u.Item.Question} = {u.Item.Answer} / {string.Join(", ", u.Item.Wrong)} ({u.Item.Fact})" : $"NEW BRANCH {item.Finding.Branch!.Main}{(item.Finding.Branch.Under is null ? " (new)" : "")} > {string.Join(" ; ", item.Finding.Branch.Ideas.Select(i => i.Text + (i.Details.Count > 0 ? " > " + string.Join(", ", i.Details) : "")))}"));
        Check(items.Count >= 2 && items.Any(i => i.Finding.Update is { Old: not null }), "what no longer fits and what is new"); Check(Says().Contains(items.Count.ToString()), $"it counts them: '{Says()}'"); Picture("review");
        Check(Holds().SequenceEqual(before), "nothing is in the set yet"); Check(!session.IsDirty, "nor is it edited");
        // Where it comes from.
        Click(On(Answers(items.First(i => i.Finding.Update is { Old: not null }) is var first && kind != EditorDocumentKind.MindMap ? first : items[0]), "ShowInNote"), 900); Check(Soon(() => Beside() is { IsOpen: true }), "the note opens beside it"); Pump(1500); Picture("review-note");
        Click(On(Beside()!, "Close"), 700); Check(!Beside()!.IsOpen, "and closes");
        // Studying goes on as ever, and what is only offered cannot be chosen.
        if (kind != EditorDocumentKind.MindMap)
        {
            var (start, exit) = kind == EditorDocumentKind.Flashcards ? ("StartStudyModeButton", "ExitStudyModeButton") : ("StartQuizButton", "ExitQuizButton");
            bool Reviews() => ControlTree(session.Content).OfType<ReviewList>().Any(l => l.IsVisible);
            Click(Named(start), 900); Check(!Reviews(), "studying takes the review's place"); Picture("study"); Click(Named(exit), 900); Check(Reviews() && line.IsVisible, "and it is there again after");
        }
        else
        {
            const BindingFlags inside = BindingFlags.NonPublic | BindingFlags.Instance; var passed = new List<string>();
            MindMapNode Held(string field) => (MindMapNode)typeof(MindMapPreviewWindow).GetField(field, inside)!.GetValue(session.Editor)!;
            void Ask(string method, params object[] with) { typeof(MindMapPreviewWindow).GetMethod(method, inside)!.Invoke(session.Editor, with); passed.Add(Held("_selectedNode").Text); }
            Ask("SelectSingleNode", Held("_root").Children[2]); Ask("SelectFirstChildOfCurrent"); for (var i = 0; i < 3; i++) Ask("SelectSibling", 1); Ask("SelectFirstChildOfCurrent"); for (var i = 0; i < 4; i++) Ask("SelectSibling", 1);
            Check(passed[^1] == "Little salt", $"what is only offered cannot be chosen: {string.Join(", ", passed)}");
        }
        // Put off, and there again without reading.
        Click(On(line, "NewsLater"), 500); Check(Says().StartsWith(Word("NewsChanged"), StringComparison.Ordinal) && Holds().SequenceEqual(before), "Later puts it off"); Click(On(line, "NewsLook"), 500); Check(Found()?.Items == items && StudyRun.Current is null, "and it is there again at once");
        // One by one.
        var decided = 0;
        while (items.Any(i => i.IsTaken is null))
        {
            var had = Holds(); var next = items.First(i => i.IsTaken is null); FrameworkElement at;
            if (kind == EditorDocumentKind.MindMap) { if (!Soon(() => ControlTree(Named("OfferPlates")).OfType<FloatingCard>().Any(p => p.IsVisible), 3000)) { Check(false, "a plate to answer on"); break; } at = Answers(next); }
            else { at = Answers(next); at.BringIntoView(); Pump(350); }
            var isOld = Has(at, "NewsUpdate"); var take = decided != 1; Click(On(at, isOld ? take ? "NewsUpdate" : "NewsKeep" : take ? "Add" : "NewsSkip"), 700);
            var what = $"{(isOld ? take ? "Update" : "Keep" : take ? "Add" : "Skip")}"; Check(take ? !Holds().SequenceEqual(had) && (isOld ? Holds().Length == had.Length : Holds().Length > had.Length) : Holds().SequenceEqual(had), $"{what} does what it says: {string.Join(" ; ", Holds().Except(had))}");
            if (decided++ == 0)
            {
                Picture("decided");
                if (kind != EditorDocumentKind.MindMap) { Click(On(at, "Undo"), 600); Check(Holds().SequenceEqual(had), "Undo takes it back"); Click(On(at, isOld ? "NewsUpdate" : "Add"), 600); Check(!Holds().SequenceEqual(had), "and it can be taken again"); }
            }
            if (!take && kind == EditorDocumentKind.MindMap) { Picture("skipped"); Click(ControlTree(Named("Undone")).OfType<Button>().First(b => b.IsVisible), 800); Check(items.Count(i => i.IsTaken is null) > 0, "a branch left comes back"); at = Answers(next); Click(On(at, Has(at, "NewsUpdate") ? "NewsUpdate" : "Add"), 700); }
        }
        Check(Says().StartsWith(Word("NewsAllDone"), StringComparison.Ordinal), $"then '{Says()}'"); Picture("done"); Check(Item().Document.NoteSeen != seen, "and the note is remembered as it is now");
        Click(On(line, "NewsDone"), 700); Check(!line.IsVisible, "Done closes the line"); Picture("after"); foreach (var it in Holds().Except(before)) Console.WriteLine("  + " + it);
        if (session.Editor is FlashcardsPreviewWindow learned) Check(learned.ToDocument().Cards.Single(c => c.Repetitions == 4).DueDate <= DateTime.Now, "a card that was learned the old way comes again today");
        Check(session.IsDirty && window.SaveSession(session, manual: false) && Soon(() => !session.IsDirty), "the set is edited, and saved"); Shut(); Check(Soon(() => !Item().HasNoteNews), "the dashboard's mark is gone"); Open(); Pump(700); Check(!line.IsVisible, "opened again it is quiet"); Shut();
        // Not now.
        Write(now + "\n\nThe pulse is felt at the wrist, where an artery runs close under the skin.\n"); Open(); Check(Soon(() => line.IsVisible), "another change is told of"); Click(On(line, "NewsNotNow"), 900); Check(!line.IsVisible, "Not now closes it"); Shut(); Open(); Pump(700); Check(!line.IsVisible, "and it stays closed"); Shut();
        // Written in its own tab, with the set open: told of on coming back; all taken at once.
        Write(now + "\n\nThe pulse is felt at the wrist, where an artery runs close under the skin.\n\nBlood pressure is measured with a cuff around the upper arm.\n"); Open(); Soon(() => line.IsVisible); before = Holds();
        Click(On(line, "NewsLook"), 120); Until(() => StudyRun.Current is null, "Nothing came.", 90000); Pump(800); Console.WriteLine($"  '{Says()}'");
        if (Found() is { Left: > 0 }) { if (Has(line, "NewsTakeAll")) Click(On(line, "NewsTakeAll"), 900); else Click(On(Answers(Found()!.Items[0]), "Add"), 900); Check(Found()!.Left == 0 && Holds().Length > before.Length, $"all taken at once: {string.Join(" ; ", Holds().Except(before))}"); }
        if (session.Editor is MindMapPreviewWindow) { input.Modifiers = ModifierKeys.Control; input.Key(Named("MapScrollViewer"), Key.Z); input.Modifiers = ModifierKeys.None; Pump(500); Check(Holds().Length < Item().Document switch { MindMapDocument m => 99, _ => 0 }, "undo works on"); }
        Console.WriteLine(failed == 0 ? "ALL PASS" : $"FAILED {failed}");
        window.Close(); Pump(300); main.Close(); StudyRun.Shutdown();
        if (failed > 0) throw new InvalidOperationException($"{failed} checks failed.");
    }

    /// <summary>How smooth a long review scrolls beside the set's own list, and what the dashboard's look for changed notes costs in a big library (--keeping-up --speed --library-source=, real screen).</summary>
    private static void ProbeKeepingUpSpeed(string source)
    {
        var settings = new AppSettings { EnableAiFeatures = true, EnableSpellCheck = false, LastView = "Flashcards", Theme = "Light" };
        typeof(AppSettingsService).GetField("_cachedSettings", BindingFlags.Static | BindingFlags.NonPublic)!.SetValue(null, settings);
        var store = Path.Combine(_output, "store"); if (Directory.Exists(store)) Directory.Delete(store, true); CopyLibrary(source, store); AppSettingsService.SettingsDirectoryOverride = store;
        ThemeManager.SetTheme("Light"); LoadNativeControlResources("Light"); LocalizationService.SetCulture("en"); MotionPolicy.Configure(MotionPreference.Full, false);
        var main = new MainWindow(settings) { Width = 1400, Height = 900, ShowInTaskbar = false }; _app.MainWindow = main; var vm = (MainViewModel)main.DataContext; vm.PersistenceDirectoryOverride = store; main.Show();
        var layer = (FrameworkElement)main.FindName("DashboardLoadingLayer"); WaitLoading(() => vm.IsActiveDashboardReady && layer.Visibility == Visibility.Collapsed, 60000);
        foreach (var each in Enum.GetValues<EditorDocumentKind>()) vm.EnsureEditorStoreLoaded(each); Until(() => vm.LibraryOf(EditorDocumentKind.Flashcards)!.IsReady && vm.IsNotesDashboardReady, "The libraries did not load.", 60000); Pump(2000);
        // Every set of the dashboard made from a note of its own that was changed since, and those the longest: the worst there is.
        var sets = vm.FlashcardSets.Items.ToList(); string Text(NoteCardViewModel note) { var text = NoteContentReader.MarkdownAsync(note.Document); Until(() => text.IsCompleted, "The note was not read.", 10000); return text.Result ?? ""; }
        var notes = vm.Notes.OrderByDescending(n => Text(n).Length).Take(sets.Count).ToList(); Console.WriteLine($"FIGURES the longest notes: {string.Join(", ", notes.Select(n => Text(n).Length))} characters"); var changed = NoteRecord.Take("Something else stood here before, with other words in it.");
        for (var i = 0; i < Math.Min(sets.Count, notes.Count); i++) { if (sets[i].Count == 0) sets[i].Document.Cards = [new() { Question = "What stood here?", Answer = "Something else" }]; sets[i].Document.SourceNoteId = notes[i].Document.Id; sets[i].Document.NoteSeen = new(notes[i].Document.Id, default, changed); }
        double Longest(Func<Task> work, out double whole)
        {
            double longest = 0; var beat = Stopwatch.StartNew(); var timer = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(1) };
            timer.Tick += (_, _) => { longest = Math.Max(longest, beat.Elapsed.TotalMilliseconds); beat.Restart(); }; timer.Start(); Pump(300); longest = 0; var clock = Stopwatch.StartNew(); var task = work(); Until(() => task.IsCompleted, "It did not end.", 60000); whole = clock.Elapsed.TotalMilliseconds; Pump(100); timer.Stop(); return longest;
        }
        var idle = Longest(() => Task.Delay(500), out _);
        var first = Longest(vm.CheckNoteNewsAsync, out var took); Console.WriteLine($"FIGURES {sets.Count} sets, {vm.Notes.Count} notes, tagged {vm.FlashcardSets.Items.Count(i => i.HasNoteNews)}: first look {took:0} ms in all, longest pause of the window {first:0.0} ms (doing nothing {idle:0.0})");
        var again = Longest(vm.CheckNoteNewsAsync, out took); Console.WriteLine($"FIGURES looked again: {took:0.0} ms in all, longest pause {again:0.0} ms");
        foreach (var set in sets) set.Document.NoteSeen = null; var none = Longest(vm.CheckNoteNewsAsync, out took); Console.WriteLine($"FIGURES with nothing to look at: {took:0.0} ms, longest pause {none:0.0} ms");

        var input = new PostedInput(Pump);
        string Scrolled(ScrollViewer view)
        {
            var gaps = new List<double>(); var last = TimeSpan.Zero; var clock = Stopwatch.StartNew();
            void Tick(object? sender, EventArgs e)
            {
                var time = ((System.Windows.Media.RenderingEventArgs)e).RenderingTime; if (time == last) return;
                if (last != TimeSpan.Zero) gaps.Add((time - last).TotalMilliseconds); last = time;
            }
            // Turned as a person turns the wheel: down for two seconds, then up.
            view.ScrollToTop(); Pump(300); var from = view.VerticalOffset; var far = 0d;
            System.Windows.Media.CompositionTarget.Rendering += Tick;
            for (var turn = 0; turn < 40; turn++) { input.Wheel(view, new Point(view.ActualWidth / 2, view.ActualHeight / 2), turn < 20 ? -120 : 120, 100); far = Math.Max(far, view.VerticalOffset); }
            System.Windows.Media.CompositionTarget.Rendering -= Tick;
            var sorted = gaps.Skip(5).Order().ToArray(); var seconds = clock.Elapsed.TotalSeconds - .3;
            return $"{sorted.Length / seconds:0} pictures a second, {100d * sorted.Count(gap => gap > 9) / sorted.Length:0.0}% late, longest {sorted[^1]:0.0} ms ({far - from:0} of {view.ScrollableHeight:0} high)";
        }
        var cards = Enumerable.Range(0, 60).Select(i => new FlashcardItem { Question = $"What is said of lake number {i} in the note?", Answer = $"It is {i * 7} metres deep" }).ToList();
        main.EditorWorkspace.OpenFlashcards(new FlashcardSetDocument { Title = "Lakes", Cards = cards }, true); var window = main.EditorWorkspace.Window!; (window.Width, window.Height) = (1300, 860); Pump(2000);
        var session = window.Sessions.Single(); var editor = (IStudySetEditor)session.Editor;
        var review = new Review([.. cards.Select((card, i) => new ReviewItem(new(new StudyUpdate(i % 2 == 0 ? new(card.Id, new(card.Question, card.Answer, "", "")) : null, new(card.Question, $"It is {i * 7 + 3} metres deep and very cold", "", ""))), _ => () => { }))]);
        ScrollViewer Tall() => ControlTree(session.Content).OfType<ScrollViewer>().Where(v => v.IsVisible && v.ScrollableHeight > 100).MaxBy(v => v.ViewportHeight)!;
        for (var round = 0; round < 3; round++)
        {
            Console.WriteLine($"FIGURES the cards: {Scrolled(Tall())}");
            var clock = Stopwatch.StartNew(); editor.ShowReview(review); session.Content.UpdateLayout(); Console.WriteLine($"FIGURES 60 to review built in {clock.Elapsed.TotalMilliseconds:0} ms"); Pump(600);
            Console.WriteLine($"FIGURES the review: {Scrolled(Tall())}"); var skip = ControlTree(Tall()).OfType<RowCard>().Select(row => ControlTree(row).OfType<Button>().Last(b => b.IsVisible)).ElementAt(1); skip.Focus(); input.Key(skip, Key.Tab); Pump(300);
            Console.WriteLine($"FIGURES with the keyboard's border on a button: {Scrolled(Tall())}"); editor.ShowReview(null); Pump(500);
        }
        StudyRun.Shutdown(); window.Close(); main.Close();
    }
}
