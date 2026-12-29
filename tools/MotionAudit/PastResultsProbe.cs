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
    /// <summary>Past attempts of quizzes and past days of cards, opened and graded by hand (--past-results [--dark] [--lt] [--narrow]); what a model would say is written here.</summary>
    private static void ProbePastResults(string theme, string language, bool narrow)
    {
        var settings = new AppSettings { EnableAiFeatures = true, EnableSpellCheck = false, Theme = theme, Language = language, LastView = "Notes", AiModelKey = (AiModel.Find(Environment.GetEnvironmentVariable("SCRIBLUCENT_AI_MODEL")) ?? AiModel.Faster).Key };
        typeof(AppSettingsService).GetField("_cachedSettings", BindingFlags.Static | BindingFlags.NonPublic)!.SetValue(null, settings);
        var store = Path.Combine(_output, "store"); if (Directory.Exists(store)) Directory.Delete(store, true); Directory.CreateDirectory(store); AppSettingsService.SettingsDirectoryOverride = store; WebEditorHost.MediaDirectoryOverride = Path.Combine(store, "NotesMedia");
        ThemeManager.SetTheme(theme); LoadNativeControlResources(theme); LocalizationService.SetCulture(language); MotionPolicy.Configure(MotionPreference.Full, false);
        var main = new MainWindow(settings) { Width = 1200, Height = 800, Left = 10, Top = 10, WindowStartupLocation = WindowStartupLocation.Manual, ShowInTaskbar = false };
        _app.MainWindow = main; var vm = (MainViewModel)main.DataContext; vm.PersistenceDirectoryOverride = store; main.Show();
        var layer = (FrameworkElement)main.FindName("DashboardLoadingLayer"); WaitLoading(() => vm.IsActiveDashboardReady && layer.Visibility == Visibility.Collapsed, 30000); Pump(600);
        foreach (var each in Enum.GetValues<EditorDocumentKind>()) vm.EnsureEditorStoreLoaded(each);
        Until(() => vm.IsNotesDashboardReady && new[] { EditorDocumentKind.Flashcards, EditorDocumentKind.Quiz, EditorDocumentKind.MindMap }.All(k => vm.LibraryOf(k)!.IsReady), "The libraries did not load.");
        var service = main.EditorWorkspace; var input = new PostedInput(Pump);
        var failed = 0; EditorWorkspaceWindow.SavesByItself = true;
        void Check(bool ok, string what) { if (!ok) failed++; Console.WriteLine((ok ? "PASS " : "FAIL ") + what); }
        bool Soon(Func<bool> met, int ms = 6000) { var wait = Stopwatch.StartNew(); while (!met() && wait.ElapsedMilliseconds < ms) Pump(10); return met(); }
        string Word(string key) => LocalizationService.GetString(key);


        var held = new TaskCompletionSource(); var model = true;
        AnswerMarker.Model = () => model ? AiModel.Faster : null;
        AnswerMarker.Ask = async (ask, _, cancel) =>
        {
            var given = ask.Prompt.Split("Student's answer: \"")[1].Split("\"\n")[0];
            if (given.Contains("lungs")) { await held.Task.WaitAsync(cancel); return new(false, [[.9f, .05f, .05f]]); }
            return new(false, [[.4f, .4f, .2f]]);
        };
        QuizQuestion Choice(string text, string right, string wrong) => new() { Question = text, Type = QuizQuestionType.SingleChoice, Options = [new() { Text = right, IsCorrect = true }, new() { Text = wrong }] };
        QuizQuestion Typed(string text, string answer) => new() { Question = text, Type = QuizQuestionType.PlainText, PlainTextAnswer = answer, PlainTextIgnorePunctuation = true, Explanation = "As the note says." };
        QuizDocument Heart(string title) => new() { Title = title, PassingScorePercent = 60, Questions = [
            Choice("How many chambers does the heart have?", "Four", "Two"), Choice("Where does the left side pump the blood?", "To the whole body", "To the lungs"),
            Typed("What do the valves do?", "They stop blood from flowing back."), Typed("Where does the right side send the blood?", "To the lungs")] };
        string[] answers = ["1", "2", "they keep the blood going the right way", "into the lungs, to get oxygen"];

        EditorWorkspaceWindow window = null!; EditorSession session = null!;
        FrameworkElement Named(string name) => (FrameworkElement)session.Content.FindName(name);
        QuizTaking? Taking() => ((Border)Named("TakingHost")).Child as QuizTaking;
        T Part<T>(string name) where T : FrameworkElement => (T)Taking()!.FindName(name);
        void Click(FrameworkElement on, int settle = 250) => input.Click(on, new Point(on is Button { Content: DockPanel } ? 60 : on.ActualWidth / 2, on.ActualHeight / 2), settle); // a row by its name: buttons may stand on it
        void Picture(Window of, string name) { Pump(350); var encoder = new PngBitmapEncoder { Frames = { BitmapFrame.Create(Snapshot((FrameworkElement)of.Content, 1.25)) } }; using var file = File.Create(Path.Combine(_output, $"{name}-{theme}-{language}.png".ToLowerInvariant())); encoder.Save(file); }
        void Open(ILibraryItem item, Guid id)
        {
            Pump(150); service.OpenItem(item); window = service.Window!; window.ShowInTaskbar = false;
            session = window.Sessions.Single(s => s.Key.Id == id); (window.Width, window.Height) = narrow ? (640, 760) : (1240, 860); Pump(900);
        }
        // A dialog holds the call that opened it: what is done in it runs from a timer.
        void In<T>(Action open, Action<T> act) where T : Window
        {
            var did = false; Exception? thrown = null; var known = _app.Windows.OfType<T>().ToHashSet();
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(120) };
            timer.Tick += (_, _) =>
            {
                if (_app.Windows.OfType<T>().FirstOrDefault(w => w.IsVisible && w.IsLoaded && !known.Contains(w)) is not { } dialog) return;
                timer.Stop(); did = true; (dialog.Left, dialog.Top) = (20, 20); if (narrow) (dialog.Width, dialog.Height) = (560, 640); Pump(600);
                try { act(dialog); } catch (Exception ex) { thrown = ex; } finally { dialog.Close(); }
            };
            timer.Start(); open(); Soon(() => did); timer.Stop(); Pump(400);
            if (thrown is not null) throw new InvalidOperationException("In " + typeof(T).Name + ": " + thrown.Message, thrown);
            Check(did, typeof(T).Name + " opens");
        }
        void Menu(string key) { Click(Named("MoreMenuButton"), 500); Check(ChooseInMenu(input, Word(key)), "the menu offers " + Word(key)); Pump(200); }
        void Take(string[] with)
        {
            Click(Named("StartQuizButton"), 900);
            foreach (var (answer, at) in with.Select((x, i) => (x, i)))
            {
                if (Part<FrameworkElement>("OwnWordsPanel").IsVisible) { var box = Part<TextBox>("OwnWordsBox"); Click(box, 60); box.SelectAll(); input.Type(box, answer, 120); }
                else Click(ControlTree(Part<ItemsControl>("OptionsList")).OfType<Button>().ElementAt(int.Parse(answer) - 1), 100);
                if (at < with.Length - 1) { Click(Part<Button>("NextButton"), 100); Pump(400); }
            }
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(150) };
            timer.Tick += (_, _) => { if (_app.Windows.OfType<ModernMessageDialog>().FirstOrDefault(w => w.IsVisible && w.IsLoaded) is { } asked) { timer.Stop(); input.Key(asked, Key.Enter); } };
            timer.Start(); Click(Part<Button>("NextButton"), 100); timer.Stop(); Soon(() => Taking()!.ShowsResults, 4000);
        }
        QuizDocument Kept(Guid id) => vm.Quizzes.Find(id)!.Document;
        string NotGraded(int number) => string.Format(Word("QuizNotGraded"), number);
        ItemsControl List(Window of) => (ItemsControl)of.FindName("Rows");
        FrameworkElement Holder(Window of, object row) => (FrameworkElement)List(of).ItemContainerGenerator.ContainerFromItem(row);
        string Says(Window of, object row) => string.Join(" | ", ControlTree(Holder(of, row)).OfType<TextBlock>().Where(t => t.IsVisible && t.Text.Length > 0).Select(t => t.Text));
        AttemptRow Attempt(Window of, int at = 0) => List(of).Items.OfType<AttemptRow>().ElementAt(at);
        QuizResultItem[] Answers(Window of) => [.. List(of).Items.OfType<QuizResultItem>()];
        Button On(Window of, object row, string? word = null) => ControlTree(Holder(of, row)).OfType<Button>().First(b => b.IsVisible && (word is null || b.Content as string == Word(word)));
        bool Offers(Window of, object row, string word) => ControlTree(Holder(of, row)).OfType<Button>().Any(b => b.IsVisible && b.Content as string == Word(word));

        // Left while the model still reads the last answer.
        var quiz = Heart("Left at once"); quiz.Attempts = [new() { Date = DateTime.Now.AddDays(-9), CorrectCount = 3, TotalQuestions = 4, EarnedPoints = 3, PassingScorePercent = 60, TimeTaken = TimeSpan.FromSeconds(80) }];
        vm.Quizzes.AddOrUpdate(quiz); Open(vm.Quizzes.Find(quiz.Id)!, quiz.Id); Take(answers); Pump(600);
        Check(Part<TextBlock>("ResultsTitleText").Text == Word("QuizResultsWaiting"), "the last answer is still read"); Click(Named("ExitQuizButton"), 900);
        Check(Soon(() => Kept(quiz.Id).Attempts is [_, { TotalQuestions: 4, CorrectCount: 1, Ungraded: 2, Percentage: 50 }]) && Kept(quiz.Id).Questions.Select(q => q.LastAttemptCorrect).SequenceEqual(new bool?[] { true, false, null, null }), "what nobody graded counts neither way in the library");
        In<QuizAttemptHistoryWindow>(() => Menu("QuizHistory"), past =>
        {
            Check(Attempt(past).Details.EndsWith("1 / 2  ·  " + NotGraded(2)) && !Says(past, Attempt(past)).Contains(Word("QuizFailedResult")) && !Says(past, Attempt(past)).Contains(Word("QuizPassedResult")), "the history says so: " + Says(past, Attempt(past)));
            Check(Says(past, Attempt(past, 1)).Contains(Word("QuizPassedResult")) && !Attempt(past, 1).CanOpen, "an attempt from before is as it was: " + Says(past, Attempt(past, 1))); Picture(past, "attempts");
            var old = Holder(past, Attempt(past, 1)); input.Click(old, new Point(60, old.ActualHeight / 2), 400); Check(Answers(past).Length == 0, "and does not open");
            Check(Offers(past, Attempt(past), "QuizContinueGrading") && !Offers(past, Attempt(past, 1), "QuizContinueGrading"), "Continue grading stands on what is not graded only");
            Click(On(past, Attempt(past)), 500); Check(Answers(past).Take(2).All(a => a.Mark == AnswerMark.Unsure && Offers(past, a, "QuizMarkRight")) && Offers(past, Attempt(past), "QuizContinueGrading"), "only opened, the model does nothing: the person can decide, or have it go on"); Picture(past, "attempt-looked-at");
            Click(On(past, Attempt(past), "QuizContinueGrading"), 500); Check(!Offers(past, Attempt(past), "QuizContinueGrading"), "pressed, it is not offered again");
            Check(Answers(past).Select(a => (a.Index, a.Mark)).SequenceEqual([(3, AnswerMark.Waiting), (2, AnswerMark.Unsure), (1, AnswerMark.Wrong), (0, AnswerMark.Right)]), "opened: what is left to grade, the missed, the right"); Picture(past, "attempt-open");
            Check(!Offers(past, Answers(past)[0], "QuizMarkRight") && Offers(past, Answers(past)[1], "QuizMarkRight") && Offers(past, Answers(past)[1], "QuizMarkNotRight") && !Offers(past, Answers(past)[2], "QuizCountAsRight"), "the person decides what the model could not");
            held.SetResult(); Check(Soon(() => Answers(past)[0].Mark == AnswerMark.Right) && Answers(past)[0].IsByAi && Attempt(past).Details.EndsWith("2 / 3  ·  " + NotGraded(1)), "the model goes on where it was left: " + Attempt(past).Details);
            Check(Says(past, Answers(past)[0]).Contains(Word("QuizMarkedByAi")) && Offers(past, Answers(past)[0], "QuizMarkNotRight"), "and says it was AI");
            Click(On(past, Answers(past)[1], "QuizMarkRight"), 500);
            Check(Answers(past)[1] is { Index: 2, Mark: AnswerMark.Right, IsByAi: false } && Attempt(past).Percentage == "75%" && Says(past, Attempt(past)).Contains(Word("QuizPassedResult")), "Right counts, in its place: " + Says(past, Attempt(past)));
            Check(((AttemptsSummary)List(past).Items[0]).Average == "75%", "and in the average"); Picture(past, "attempt-graded");
            var face = On(past, Attempt(past)); face.Focus(); input.Key(face, Key.Space, 400); Check(Answers(past).Length == 0 && ReferenceEquals(Keyboard.FocusedElement, face), "the space bar closes it, and stays on it"); input.Key(face, Key.Space, 400); Check(Answers(past).Length == 4, "and opens it");
        });
        Check(Soon(() => Kept(quiz.Id).Attempts is [_, { Ungraded: 0, CorrectCount: 3, EarnedPoints: 3 }]) && Kept(quiz.Id).Questions.Select(q => q.LastAttemptCorrect).SequenceEqual(new bool?[] { true, false, true, true }), "the library has it, and the questions know");

        // The same from the dashboard while the quiz is open in a tab, which is then changed and saved.
        Take(answers); Click(Named("ExitQuizButton"), 900); Check(Soon(() => Kept(quiz.Id).Attempts is [_, _, { Ungraded: 1 }]), "taken again, one answer left to the person");
        window.WindowState = WindowState.Minimized; vm.ShowQuizzesCommand.Execute(null); main.Activate(); Soon(() => vm.IsActiveDashboardReady); Pump(900);
        var button = (Button)main.FindName("DashboardFiguresButton");
        In<QuizAttemptHistoryWindow>(() => Click(button, 200), past =>
        {
            Picture(past, "all"); Click(On(past, Attempt(past), "QuizContinueGrading"), 500); Picture(past, "all-open"); Check(Attempt(past).IsOpen && !Offers(past, Attempt(past), "QuizContinueGrading"), "nothing left for the model: the button opens it for the person"); Click(On(past, Answers(past)[0], "QuizMarkNotRight"), 500);
            Check(Attempt(past).Percentage == "50%" && Says(past, Attempt(past)).Contains(Word("QuizFailedResult")), "graded from the dashboard: " + Says(past, Attempt(past)));
        });
        window.WindowState = WindowState.Normal; window.Activate(); Pump(500); var title = (TextBox)Named("TitleTextBox"); Click(title, 100); title.CaretIndex = title.Text.Length; input.Type(title, " again", 200); Check(Soon(() => Kept(quiz.Id).Title.Contains("again"), 9000), "the open tab saves a change of its own");
        Check(Kept(quiz.Id).Attempts is [_, _, { Ungraded: 0, CorrectCount: 2 }] && Kept(quiz.Id).Questions[2].LastAttemptCorrect == false, "and what was graded from the dashboard stays");

        // No model any more.
        held = new(); quiz = Heart("No model"); vm.Quizzes.AddOrUpdate(quiz); Open(vm.Quizzes.Find(quiz.Id)!, quiz.Id); Take(answers); Click(Named("ExitQuizButton"), 900); model = false;
        In<QuizAttemptHistoryWindow>(() => Menu("QuizHistory"), past =>
        {
            Click(On(past, Attempt(past), "QuizContinueGrading"), 500); Check(Answers(past).Take(2).All(a => a.Mark == AnswerMark.Unsure && Offers(past, a, "QuizMarkRight")), "without a model all that is left is the person's to decide");
            Click(On(past, Answers(past)[0], "QuizMarkRight"), 400); Click(On(past, Answers(past)[1], "QuizMarkRight"), 400); Check(Attempt(past).Percentage == "75%", "and can be decided");
        });

        // Graded from the dashboard while its results are still open, where the person then decides too.
        Take(answers); window.WindowState = WindowState.Minimized; main.Activate(); Pump(600);
        In<QuizAttemptHistoryWindow>(() => Click(button, 200), past => { Click(On(past, Attempt(past)), 500); Click(On(past, Answers(past)[1], "QuizCountAsRight"), 400); });
        Check(Soon(() => Kept(quiz.Id).Attempts is [_, { CorrectCount: 2 }]), "graded from the dashboard while its results are open"); window.WindowState = WindowState.Normal; window.Activate(); Pump(500);
        var right = ControlTree(Part<ItemsControl>("ResultsQuestionsList")).OfType<Button>().First(b => b.IsVisible && b.Content as string is { } word && (word == Word("QuizMarkRight") || word == Word("QuizCountAsRight"))); Click(right, 700);
        Check(Soon(() => Kept(quiz.Id).Attempts is [_, { CorrectCount: >= 2, TotalQuestions: 4 } now] && now.CorrectCount == Taking()!.LastAttempt!.CorrectCount), $"and decided there: the same attempt, not another, {Kept(quiz.Id).Attempts.Count}"); Click(Named("ExitQuizButton"), 900);

        // Cards: three days, one card missed and then known, one gone since.
        FlashcardItem Card(string question, string answer) => new() { Question = question, Answer = answer };
        var cards = new[] { Card("How many chambers does the heart have?", "Four"), Card("What do the valves do, and what would happen if one of them did not close all the way?", "They stop blood from flowing back. Some of it would leak back with every beat, and the heart would have to work harder."), Card("What feeds the heart itself?", "The coronary arteries"), Card("Where is the sinus node?", "In the right atrium") };
        var set = new FlashcardSetDocument { Title = "The heart", Cards = [.. cards] }; vm.FlashcardSets.AddOrUpdate(set); var now = DateTimeOffset.Now.Date.AddHours(12);
        void Studied(int ago, Guid card, FlashcardReviewGrade grade) => vm.StudyLog.Add(new DateTimeOffset(now.AddDays(-ago)), set.Id, card, StudiedAs.Repeat, grade);
        Studied(5, cards[0].Id, FlashcardReviewGrade.Good); Studied(1, Guid.NewGuid(), FlashcardReviewGrade.Good); Studied(1, cards[3].Id, FlashcardReviewGrade.Hard);
        Studied(0, cards[0].Id, FlashcardReviewGrade.Easy); Studied(0, cards[1].Id, FlashcardReviewGrade.Again); Studied(0, cards[2].Id, FlashcardReviewGrade.Good); Studied(0, cards[3].Id, FlashcardReviewGrade.Hard); Studied(0, cards[1].Id, FlashcardReviewGrade.Good);
        void CheckDays(Window past, string where)
        {
            var days = List(past).Items.OfType<StudiedDayRow>().ToArray();
            Check(days.Length == 3 && days[0].Day == Word("PremiumToday") && days[0].Studied == LocalizationService.Count("StatisticsCards", 4) && days[0].Missed == string.Format(Word("PastStudyMissed"), 1) && days[1].Studied == LocalizationService.Count("StatisticsCards", 1) && days[1].Missed == "", $"{where}: {string.Join("; ", days.Select(d => $"{d.Day}, {d.Studied}, {d.Missed}"))}");
            Click(On(past, days[0]), 500); var shown = List(past).Items.OfType<StudiedCardRow>().ToArray();
            Check(shown.Select(c => c.Grade).SequenceEqual([FlashcardReviewGrade.Again, FlashcardReviewGrade.Hard, FlashcardReviewGrade.Good, FlashcardReviewGrade.Easy]) && shown[0].Card.Id == cards[1].Id, "the missed first, by the first grade of the day");
            Check(Says(past, shown[3]) == $"{Word("StudyGradeEasy")} | {cards[0].Question} | Four", "question, answer, grade: " + Says(past, shown[3])); Picture(past, "study-" + where);
            Click(On(past, days[0]), 400); Check(!List(past).Items.OfType<StudiedCardRow>().Any(), "and it closes");
        }
        Open(vm.FlashcardSets.Find(set.Id)!, set.Id); In<PastStudyWindow>(() => Menu("PastStudy"), past => CheckDays(past, "menu"));
        In<FlashcardStatisticsWindow>(() => Menu("FlashcardStatistics"), figures =>
        {
            var link = ControlTree(figures).OfType<Button>().Single(b => b.IsVisible && b.Content as string == Word("PastStudy")); Picture(figures, "statistics"); In<PastStudyWindow>(() => Click(link, 200), past => CheckDays(past, "statistics-link"));
        });
        Click(Named("StartStudyModeButton"), 900); In<PastStudyWindow>(() => Menu("PastStudy"), past => Check(List(past).IsVisible, "also while studying")); Click(Named("ExitStudyModeButton"), 700);
        var fresh = new FlashcardSetDocument { Title = "Never studied", Cards = [Card("A", "B")] }; vm.FlashcardSets.AddOrUpdate(fresh); Open(vm.FlashcardSets.Find(fresh.Id)!, fresh.Id);
        In<PastStudyWindow>(() => Menu("PastStudy"), past => { Check(((FrameworkElement)past.FindName("Empty")).IsVisible && !List(past).IsVisible, "nothing studied yet says so"); Picture(past, "study-none"); });

        Console.WriteLine($"{(failed == 0 ? "ALL PASSED" : failed + " FAILED")}: past results, {theme}, {language}");
        Require(failed == 0, $"{failed} checks failed.");
    }
}
