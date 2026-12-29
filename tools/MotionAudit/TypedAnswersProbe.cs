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
    /// <summary>A quiz with typed answers, taken by hand (--typed-answers [--dark] [--lt] [--narrow]); what a model would say is written here, --model asks the one on this computer. --each: every answer checked before the next question.</summary>
    private static void ProbeTypedAnswers(string theme, string language, bool narrow, bool model, bool oneByOne)
    {
        var settings = new AppSettings { EnableAiFeatures = true, EnableSpellCheck = false, Theme = theme, Language = language, LastView = "Notes", AiModelKey = (AiModel.Find(Environment.GetEnvironmentVariable("SCRIBLUCENT_AI_MODEL")) ?? AiModel.Faster).Key };
        typeof(AppSettingsService).GetField("_cachedSettings", BindingFlags.Static | BindingFlags.NonPublic)!.SetValue(null, settings);
        var store = Path.Combine(_output, "store"); if (Directory.Exists(store)) Directory.Delete(store, true); Directory.CreateDirectory(store); AppSettingsService.SettingsDirectoryOverride = store; WebEditorHost.MediaDirectoryOverride = Path.Combine(store, "NotesMedia");
        ThemeManager.SetTheme(theme); LoadNativeControlResources(theme); LocalizationService.SetCulture(language); MotionPolicy.Configure(MotionPreference.Full, false); StudyRun.NextSeed = () => 7;
        var main = new MainWindow(settings) { Width = 1200, Height = 800, Left = 10, Top = 10, WindowStartupLocation = WindowStartupLocation.Manual, ShowInTaskbar = false };
        _app.MainWindow = main; var vm = (MainViewModel)main.DataContext; vm.PersistenceDirectoryOverride = store; main.Show();
        var layer = (FrameworkElement)main.FindName("DashboardLoadingLayer"); WaitLoading(() => vm.IsActiveDashboardReady && layer.Visibility == Visibility.Collapsed, 30000); Pump(600);
        foreach (var each in Enum.GetValues<EditorDocumentKind>()) vm.EnsureEditorStoreLoaded(each);
        Until(() => vm.Notes.IsReady && new[] { EditorDocumentKind.Flashcards, EditorDocumentKind.Quiz, EditorDocumentKind.MindMap }.All(k => vm.LibraryOf(k)!.IsReady), "The libraries did not load.");
        var service = main.EditorWorkspace; var input = new PostedInput(Pump);
        var failed = 0;
        void Check(bool ok, string what) { if (!ok) failed++; Console.WriteLine((ok ? "PASS " : "FAIL ") + what); }
        bool Soon(Func<bool> met, int ms = 6000) { var wait = Stopwatch.StartNew(); while (!met() && wait.ElapsedMilliseconds < ms) Pump(10); return met(); }
        string Word(string key) => LocalizationService.GetString(key);
        string Written(string markdown) => ScribDoc.Serialize(MarkdownScribDoc.Convert(markdown, new PlainContext()).Doc);

        var heart = vm.Notes.AddFromFile(new NoteDocument { Title = "The heart", Content = Written(HeartNote.Replace("60 to 100", "about 70")), ContentFormat = ScribDoc.Format, LastModified = DateTime.Now.AddHours(-1) });
        Require(vm.Notes.TrySave(), "fixture");

        // What the model would say, by what was typed; with --model it is asked itself.
        var held = new TaskCompletionSource();
        if (!model)
        {
            AnswerMarker.Model = () => AiModel.Faster;
            AnswerMarker.Ask = async (ask, _, cancel) =>
            {
                var given = ask.Prompt.Split("Student's answer: \"")[1].Split("\"\n")[0];
                if (given.Contains("lungs")) await held.Task.WaitAsync(cancel);
                float[] belief = given.Contains("pump the blood") ? [.9f, .05f, .05f] : given.Contains("sets the rhythm") ? [.1f, .8f, .1f] : given.Contains("right way") ? [.4f, .4f, .2f] : given.Contains("lungs") ? [.8f, .1f, .1f] : [.02f, .03f, .95f];
                return new(false, [belief]);
            };
        }
        QuizQuestion Choice(string text, string right, string wrong) => new() { Question = text, Type = QuizQuestionType.SingleChoice, Options = [new() { Text = right, IsCorrect = true }, new() { Text = wrong }] };
        QuizQuestion Typed(string text, string answer) => new() { Question = text, Type = QuizQuestionType.PlainText, PlainTextAnswer = answer, PlainTextIgnorePunctuation = true, Explanation = "As the note says." };
        QuizDocument Heart(string title) => new() { Title = title, SourceNoteId = heart.Document.Id, PassingScorePercent = 60, Questions = [
            Choice("How many chambers does the heart have?", "Four", "Two"), Choice("Where does the right side pump the blood?", "To the lungs", "To the whole body"),
            Typed("Why is the wall of the left ventricle the thickest?", "It pushes the blood the furthest."), Typed("What feeds the heart itself?", "The coronary arteries"),
            Typed("Where is the sinus node, and what does it do?", "In the right atrium. It sets the rhythm."), Typed("What do the valves do?", "They stop blood from flowing back."),
            Typed("What causes a heart attack?", "A blocked coronary artery"), Typed("Where does the right side send the blood?", "To the lungs")] };
        string[] answers = ["1", "2", "because it has to pump the blood further", "the coronary arteries!", "it sets the rhythm", "they keep the blood going the right way", "eating too much sugar in one day", "into the lungs, to get oxygen"];

        EditorWorkspaceWindow window = null!; EditorSession session = null!;
        FrameworkElement Named(string name) => (FrameworkElement)session.Content.FindName(name);
        QuizTaking? Taking() => ((Border)Named("TakingHost")).Child as QuizTaking;
        T Part<T>(string name) where T : FrameworkElement => (T)Taking()!.FindName(name);
        void Click(FrameworkElement on, int settle = 250) => input.Click(on, new Point(on.ActualWidth / 2, on.ActualHeight / 2), settle);
        var frames = 0; void Picture(string name) { Pump(350); Frame(name); }
        void Frame(string name) { var encoder = new PngBitmapEncoder { Frames = { BitmapFrame.Create(Snapshot((FrameworkElement)window.Content, 1.25)) } }; using var file = File.Create(Path.Combine(_output, $"{name}-{theme}-{language}{(narrow ? "-narrow" : "")}.png")); encoder.Save(file); }
        void Open(QuizDocument quiz)
        {
            vm.Quizzes.AddOrUpdate(quiz); Pump(150); service.OpenItem(vm.Quizzes.Find(quiz.Id)!); window = service.Window!; window.ShowInTaskbar = false;
            session = window.Sessions.Single(s => s.Key.Id == quiz.Id); (window.Width, window.Height) = narrow ? (640, 760) : (1240, 860); Pump(900);
        }
        QuizDocument Kept(QuizDocument quiz) => vm.Quizzes.Find(quiz.Id)!.Document;
        int Current() => (int)typeof(QuizTaking).GetField("_current", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(Taking())!;
        // What an empty answer says: "in your own words" only where AI can compare them.
        var hint = ""; string PageHint() => FieldHint.GetText(ControlTree(session.Content).OfType<TextBox>().First(b => b.Name == "PlainTextPracticeTextBox" && b.IsVisible)) ?? "";
        void Answer(string with)
        {
            if (Part<FrameworkElement>("OwnWordsPanel").IsVisible) { if (hint == "") Picture("hint"); hint = FieldHint.GetText(Part<TextBox>("OwnWordsBox")) ?? ""; }
            if (Part<FrameworkElement>("OwnWordsPanel").IsVisible) { var box = Part<TextBox>("OwnWordsBox"); Click(box, 60); box.SelectAll(); input.Type(box, with, 120); }
            else Click(ControlTree(Part<ItemsControl>("OptionsList")).OfType<Button>().ElementAt(int.Parse(with) - 1), 100);
        }
        void HandIn()
        {
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
            timer.Tick += (_, _) => { if (_app.Windows.OfType<ModernMessageDialog>().FirstOrDefault(w => w.IsVisible && w.IsLoaded) is { } asked) { timer.Stop(); input.Key(asked, Key.Enter); } };
            timer.Start(); Click(Part<Button>("NextButton"), 100); timer.Stop();
        }
        void Take(string[] with) { foreach (var (answer, at) in with.Select((x, i) => (x, i))) { Answer(answer); if (at < with.Length - 1) { Click(Part<Button>("NextButton"), 100); Soon(() => Current() == at + 1); Pump(260); } } }
        List<(string Title, int[] Numbers)> Sections() => [.. Part<ItemsControl>("ResultsQuestionsList").Items.OfType<QuizResultSection>().Select(s => (s.Title, s.Rows.Select(r => r.Index + 1).ToArray()))];
        string Shown() => string.Join("  ", Sections().Select(s => $"{s.Title} {string.Join(",", s.Numbers)}"));
        string Expect(params (string Key, int[] Numbers)[] sections) => string.Join("  ", sections.Select(s => $"{Word(s.Key)} {string.Join(",", s.Numbers)}"));
        string Score() => Part<TextBlock>("ResultsScoreText").Text; string Title() => Part<TextBlock>("ResultsTitleText").Text;
        void See(int number) { RemainingCall(Taking()!, "ShowResult", number - 1); Pump(300); }
        Button Action(int number, string word) { See(number); return ControlTree(Part<ItemsControl>("ResultsQuestionsList")).OfType<Button>().First(b => b.IsVisible && b.DataContext is QuizResultItem row && row.Index == number - 1 && b.Content as string == Word(word)); }
        bool Offers(int number, string word) { See(number); return ControlTree(Part<ItemsControl>("ResultsQuestionsList")).OfType<Button>().Any(b => b.IsVisible && b.DataContext is QuizResultItem row && row.Index == number - 1 && b.Content as string == Word(word)); }
        double Percent() => Taking()!.LastAttempt!.Percentage;

        if (oneByOne)
        {
            var one = Heart("Answer by answer"); one.ShowAnswers = true; one.Questions[0].Explanation = "Two atria above and two ventricles below."; one.Questions[1].Explanation = "The left side pumps it to the whole body.";
            one.Questions.Insert(2, new() { Question = "Which of these are chambers?", Type = QuizQuestionType.MultipleChoice, Explanation = "The aorta is a blood vessel.", Options = [new() { Text = "Left atrium", IsCorrect = true }, new() { Text = "Aorta" }, new() { Text = "Right ventricle", IsCorrect = true }, new() { Text = "Lung" }] });
            Open(one); Click(Named("StartQuizButton"), 900);
            Button Next() => Part<Button>("NextButton"); string Says() => (string)Next().Content; string Verdict() => Part<Border>("VerdictBox").IsVisible ? Part<TextBlock>("VerdictText").Text : "-";
            string Numbers() => string.Join(" ", ((ItemsControl)Taking()!.FindName("QuestionNavItemsControl")).Items.OfType<QuizNavItem>().Select(n => n.State));
            string Marks() => string.Join(" ", Part<ItemsControl>("OptionsList").Items.OfType<QuizTakingOption>().Select(o => o.Mark));
            void On() { var at = Current(); Click(Next(), 100); Check(Soon(() => Current() == at + 1), $"on to question {at + 2}"); Pump(400); Check(Verdict() == "-", "nothing is told of it before it is answered"); }
            double Y() => Next().TranslatePoint(new Point(), Taking()!).Y;

            Check(Says() == Word("QuizNextButton"), "a question left open can be passed by"); Answer("1"); Check(Says() == Word("StudyCheck"), "an answer is checked first"); var stood = Y();
            Click(Next(), 500); Check(Verdict() == Word("QuizCorrect") && Marks() == "Right None", $"right: {Verdict()}, {Marks()}"); Check(Math.Abs(Y() - stood) < .5 && Says() == Word("QuizNextButton"), "the button stays under the pointer, to go on with"); Picture("each-right");
            Answer("2"); Check(Marks() == "Right None", "a checked answer stays"); On();
            input.Key(Taking()!, Key.D2, 150); input.Key(Taking()!, Key.Enter, 500); Check(Verdict() == Word("QuizIncorrect") && Marks() == "Right Wrong", $"wrong, by the keyboard: {Verdict()}, {Marks()}"); Picture("each-wrong");
            Check(Numbers().StartsWith("Right Wrong None"), $"the numbers tell it at once: {Numbers()}");
            Click(Part<Button>("VerdictShowInNote"), 1800); Check(service.Window is not null && EditorChromeContext.GetIsActive(Part<Button>("VerdictShowInNote")), "the note opens beside it"); Picture("each-note");
            input.Key(Taking()!, Key.Enter, 900); Check(Current() == 2 && !EditorChromeContext.GetIsActive(Part<Button>("VerdictShowInNote")), "Enter goes on, and the note closes before the next question");
            Answer("1"); Answer("2"); Click(Next(), 500); Check(Verdict() == Word("QuizIncorrect") && Marks() == "Right Wrong None None", $"where several hold, the one missed has no tick: {Marks()}"); Picture("each-several"); On();

            Answer(answers[2]); Click(Next(), 900); Check(Verdict() == Word("QuizCorrect") && Part<TextBlock>("VerdictByAi").IsVisible && Part<TextBox>("OwnWordsBox").IsReadOnly, $"one's own words are compared at once: {Verdict()}"); Picture("each-typed");
            Click(Part<Button>("VerdictCountAsWrong"), 300); Check(Verdict() == Word("QuizIncorrect") && !Part<TextBlock>("VerdictByAi").IsVisible, "the person has the last word"); Click(Part<Button>("VerdictCountAsRight"), 300); Check(Verdict() == Word("QuizCorrect"), "both ways"); On();
            On(); // left open
            Answer(answers[4]); input.Key(Part<TextBox>("OwnWordsBox"), Key.Enter, 900); Check(Verdict() == Word("QuizPartlyCorrect"), $"half of it: {Verdict()}"); On();
            Answer(answers[5]); Click(Next(), 900); Check(Verdict() == Word("StudyMarkUnsure") && Part<Button>("VerdictCountAsRight").IsVisible && Part<Button>("VerdictCountAsWrong").IsVisible, $"not sure: {Verdict()}"); Picture("each-unsure");
            Click(Part<Button>("VerdictCountAsRight"), 300); On(); Answer(answers[6]); Click(Next(), 900); Check(Verdict() == Word("QuizIncorrect"), $"something else: {Verdict()}"); On();
            Answer(answers[7]); Click(Next(), 500); Check(Verdict() == Word("QuizResultsWaiting") && !Part<Button>("VerdictCountAsRight").IsVisible, $"while it is compared: {Verdict()}"); Picture("each-waiting"); held.SetResult(); Check(Soon(() => Verdict() == Word("QuizCorrect"), 2000), $"and then its mark: {Verdict()}");

            // Left and gone on with.
            var had = Numbers(); Click(Named("ExitQuizButton"), 900); Check(Kept(one).ProgressSession is { CheckedQuestionIds.Count: 8, SaidRightByQuestionId.Count: 2 }, "what was checked is kept");
            var goOn = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) }; goOn.Tick += (_, _) => { if (_app.Windows.OfType<ModernMessageDialog>().FirstOrDefault(w => w.IsVisible && w.IsLoaded) is { } asked) { goOn.Stop(); input.Key(asked, Key.Enter); } };
            goOn.Start(); Click(Named("StartQuizButton"), 1500); goOn.Stop(); Check(Taking() is not null && Current() == 8 && Verdict() == Word("QuizCorrect") && Numbers() == had, $"and is as it was: {Numbers()}");
            Check(Part<Button>("VerdictShowInNote").IsVisible, "with its note");
            // The one left open is answered last; then nothing is asked before the results.
            RemainingCall(Taking()!, "GoTo", 4); Pump(700); Check(Verdict() == "-" && Says() == Word("QuizNextButton"), "the one left open is still open"); Answer(answers[3]); Click(Next(), 600); Check(Verdict() == Word("QuizCorrect") && !Part<TextBlock>("VerdictRight").IsVisible, "the same words need no comparing");
            RemainingCall(Taking()!, "GoTo", 8); Pump(700); var asks = false;
            var askedToo = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) }; askedToo.Tick += (_, _) => { if (_app.Windows.OfType<ModernMessageDialog>().FirstOrDefault(w => w.IsVisible && w.IsLoaded) is { } asked) { asks = true; askedToo.Stop(); input.Key(asked, Key.Enter); } };
            askedToo.Start(); Click(Next(), 600); askedToo.Stop(); Check(Soon(() => Taking()!.ShowsResults, 3000) && !asks, "all seen: straight to the results"); Pump(1500); Picture("each-end");
            Check(Shown() == Expect(("QuizResultsHalf", [6]), ("QuizResultsWrong", [2, 3, 8]), ("QuizResultsRight", [1, 4, 5, 7, 9])), $"the results say the same: {Shown()}");
            Click(Part<Button>("RetryWrongButton"), 1200); Check(!Taking()!.ShowsResults && Verdict() == "-" && Numbers() == "None None None None", $"practising the missed starts clean: {Numbers()}"); Answer("1"); Check(Says() == Word("StudyCheck"), "and checks each too"); Click(Named("ExitQuizButton"), 900);
            Console.WriteLine(failed == 0 ? "ALL PASS" : $"{failed} FAILED"); foreach (Window open in _app.Windows.Cast<Window>().ToList()) open.Close();
            if (failed > 0) throw new InvalidOperationException($"{failed} checks failed."); return;
        }

        var quiz = Heart("The heart quiz"); Open(quiz); Check(PageHint() == Word("QuizOwnWordsHint"), $"on the page an empty answer says own words count ('{PageHint()}')");
        var asked1 = (QuizPreviewWindow.QuizPreviewQuestion)ControlTree(session.Content).OfType<TextBox>().First(b => b.Name == "PlainTextPracticeTextBox" && b.IsVisible).DataContext; var saved1 = asked1.PlainTextAnswer;
        asked1.PlainTextMatchCase = true; Pump(60); var strict = PageHint(); asked1.PlainTextMatchCase = false; asked1.PlainTextAnswer = ""; Pump(60); var none = PageHint(); asked1.PlainTextAnswer = saved1; Pump(60);
        Check(strict == Word("QuizPlainTextPracticePlaceholder") && none == strict && PageHint() == Word("QuizOwnWordsHint"), $"it follows the question as it is edited ('{strict}', '{none}', '{PageHint()}')");
        Click(Named("StartQuizButton"), 900); var clock = Stopwatch.StartNew(); Take(answers); Check(hint == Word("QuizOwnWordsHint"), $"and so it does in the quiz ('{hint}')");
        if (model)
        {
            HandIn(); Check(Soon(() => Taking()!.ShowsResults, 4000), "it ends with its results"); clock.Restart(); Pump(200); Picture("real-first");
            Check(Soon(() => Title() != Word("QuizResultsWaiting"), 60000), $"every answer is compared {clock.Elapsed.TotalSeconds:0.0} s after"); Pump(1800); Picture("real");
            Console.WriteLine($"  {Shown()}   {Score()}   {Percent():0}%");
            var marks = Part<ItemsControl>("ResultsQuestionsList").Items.OfType<QuizResultItem>().ToDictionary(r => r.Index + 1, r => r.Mark);
            Check(marks[3] == AnswerMark.Right && marks[4] == AnswerMark.Right && marks[8] == AnswerMark.Right, "right in one's own words is right"); Check(marks[7] == AnswerMark.Wrong && marks[2] == AnswerMark.Wrong, "wrong stays wrong");
            Check(marks[5] is AnswerMark.Half or AnswerMark.Unsure or AnswerMark.Right, $"half an answer: {marks[5]}; and the valves: {marks[6]}");
            StudyRun.Shutdown();
        }
        else
        {
            Picture("last-question"); HandIn(); Check(Soon(() => Taking()!.ShowsResults, 4000), "it ends with its results"); Pump(1500);
            Check(Title() == Word("QuizResultsWaiting") && Shown() == Expect(("QuizResultsWaiting", [8]), ("QuizResultsUnsure", [6]), ("QuizResultsHalf", [5]), ("QuizResultsWrong", [2, 7]), ("QuizResultsRight", [1, 3, 4])), $"what is still compared says so: {Title()} | {Shown()}");
            Picture("checking"); Check(Soon(() => Kept(quiz).Attempts.Count == 1), "the attempt is kept at once");
            held.SetResult(); Check(Soon(() => Title() == Word("QuizResultsUnsure")), $"once it is compared, what is left decides: {Title()}"); Pump(2500);
            Check(Shown() == Expect(("QuizResultsUnsure", [6]), ("QuizResultsHalf", [5]), ("QuizResultsWrong", [2, 7]), ("QuizResultsRight", [1, 3, 4, 8])), $"and its place: {Shown()}");
            Check(Percent() == 4.5 / 7 * 100 && Score().Contains("4½") && Score().Contains(string.Format(Word("QuizToCheckFormat"), 1)), $"the score: {Score()}, {Percent():0.##}%");
            bool ByAi(int number) { See(number); return ControlTree(Part<ItemsControl>("ResultsQuestionsList")).OfType<TextBlock>().Any(t => t.IsVisible && t.Name == "ByAiTag" && t.DataContext is QuizResultItem row && row.Index == number - 1); }
            string Notice(int count) => string.Format(Word("QuizMarkedByAiFormat"), count);
            Check(ByAi(3) && ByAi(5) && ByAi(7) && ByAi(8) && !ByAi(6) && !ByAi(4) && !ByAi(2) && Part<TextBlock>("ResultsDetailText").Text.EndsWith(Notice(4)), $"it says what AI marked: {Part<TextBlock>("ResultsDetailText").Text.Split('\n')[^1]}"); See(5);
            Picture("results");
            Check(Offers(6, "QuizMarkRight") && Offers(6, "QuizMarkNotRight") && Offers(3, "QuizMarkNotRight") && Offers(5, "QuizCountAsRight") && Offers(7, "QuizCountAsRight") && !Offers(2, "QuizCountAsRight") && !Offers(4, "QuizMarkNotRight"), "the person has the last word on typed answers only");
            var numbers = Part<ItemsControl>("QuestionNavItemsControl").Items.OfType<QuizNavItem>().Select(n => n.State).ToArray();
            Check(numbers.SequenceEqual([QuizNumberState.Right, QuizNumberState.Wrong, QuizNumberState.Right, QuizNumberState.Right, QuizNumberState.Partly, QuizNumberState.Answered, QuizNumberState.Wrong, QuizNumberState.Right]), "the numbers at the side say the same");
            var right = Action(6, "QuizMarkRight"); Click(right, 0); if (!narrow) foreach (var ms in new[] { 60, 60, 80 }) { Pump(ms); Frame($"glide-{ms}-{++frames}"); } Pump(700); Check(Shown() == Expect(("QuizResultsHalf", [5]), ("QuizResultsWrong", [2, 7]), ("QuizResultsRight", [1, 3, 4, 6, 8])) && Score().Contains("5½"), $"Right: {Shown()} | {Score()}"); Picture("decided");
            Check(Soon(() => Kept(quiz).Attempts is [{ CorrectCount: 5, EarnedPoints: 5.5 }]) && Kept(quiz).Questions[5].LastAttemptCorrect == true, "the same attempt is corrected in the library, not another added");
            Click(Action(7, "QuizCountAsRight"), 700); Check(Score().Contains("6½") && Taking()!.LastAttempt!.CorrectCount == 6, $"Count as right: {Score()}");
            Check(!ByAi(7) && Part<TextBlock>("ResultsDetailText").Text.EndsWith(Notice(3)), "what the person says is no longer the AI's");
            Click(Action(7, "QuizMarkNotRight"), 700);
            Check(Score().Contains("5½") && Shown() == Expect(("QuizResultsHalf", [5]), ("QuizResultsWrong", [2, 7]), ("QuizResultsRight", [1, 3, 4, 6, 8])), $"and taken back: {Score()}"); Picture("end");
            Check(Soon(() => Kept(quiz).Questions.Select(q => q.LastAttemptCorrect).SequenceEqual(new bool?[] { true, false, true, true, false, true, false, true })), "the questions know which were missed");
            Click(Part<Button>("RetryWrongButton"), 900); Check(!Taking()!.ShowsResults && Part<TextBlock>("ProgressText").Text == string.Format(Word("QuizQuestionProgressFormat"), 1, 3), $"the missed and the partly right are asked again: {Part<TextBlock>("ProgressText").Text}");
            Click(Named("ExitQuizButton"), 900); Check(Taking() is null, "Exit leaves");

            // Left half-way and gone on with: what was typed before is compared too.
            held = new(); held.SetResult(); quiz = Heart("Half-way"); Open(quiz); Click(Named("StartQuizButton"), 900); Take(answers[..4]); Click(Named("ExitQuizButton"), 900);
            var resume = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) }; resume.Tick += (_, _) => { if (_app.Windows.OfType<ModernMessageDialog>().FirstOrDefault(w => w.IsVisible && w.IsLoaded) is { } asked) { resume.Stop(); input.Key(asked, Key.Enter); } };
            resume.Start(); Click(Named("StartQuizButton"), 900); resume.Stop(); Check(Taking() is not null && Current() == 3, "it goes on where it was left"); RemainingCall(Taking()!, "ShowResults"); Pump(2500);
            Check(Sections().Last().Numbers.SequenceEqual([1, 3, 4]), $"the time running out marks the same way: {Shown()}"); Click(Named("ExitQuizButton"), 900);

            // An exam, and no AI: as before, but the person can say it was right.
            using (AiFeatureGate.PushEnabled(false))
            {
                AnswerMarker.Model = () => AiFeatureGate.IsEnabled ? AiModel.Faster : null; quiz = Heart("Without AI"); quiz.ExamMode = true; Open(quiz); var onPage = PageHint(); Click(Named("StartQuizButton"), 900); Take(answers); HandIn(); Pump(3000);
                Check(onPage == Word("QuizPlainTextPracticePlaceholder") && hint == onPage, $"without AI it only says where to type ('{onPage}', '{hint}')");
                Check(Shown() == Expect(("QuizResultsWrong", [2, 3, 5, 6, 7, 8]), ("QuizResultsRight", [1, 4])) && Offers(3, "QuizCountAsRight"), $"without AI only the same words are right: {Shown()}"); Picture("without-ai");
                Click(Action(3, "QuizCountAsRight"), 700); Check(Taking()!.LastAttempt!.CorrectCount == 3, "and the person can count one as right"); Click(Named("ExitQuizButton"), 900);
            }

            // Checked on the page itself.
            quiz = Heart("On the page"); quiz.Questions = [.. quiz.Questions.Skip(2)]; Open(quiz); var boxes = ControlTree(session.Content).OfType<TextBox>().Where(b => b.Name == "PlainTextPracticeTextBox" && b.IsVisible).ToList();
            foreach (var (box, at) in boxes.Select((x, i) => (x, i))) box.Text = answers[2 + at]; Pump(200); Click(Named("CheckAnswersButton"), 900);
            var said = ControlTree(session.Content).OfType<TextBlock>().Where(t => t.IsVisible).Select(t => t.Text).ToList(); Picture("page");
            Check(boxes.Count >= 4 && said.Count(t => t == Word("QuizCorrect")) >= 2 && said.Contains(Word("QuizResultsHalf")) && said.Contains(Word("QuizResultsUnsure")), $"the page's own check says the same: {((TextBlock)Named("AnsweredCountTextBlock")).Text}");
        }
        Console.WriteLine($"{(failed == 0 ? "ALL PASSED" : failed + " FAILED")}: typed answers, {theme}, {language}");
        Require(failed == 0, $"{failed} checks failed.");
    }
}
