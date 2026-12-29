using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using System.Windows.Media;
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
    /// <summary>Flashcards studied by typing the answers, by hand (--typed-cards [--dark] [--lt] [--narrow]); what a model would say is written here, --model asks the one on this computer.
    /// --frames times the turning and the next card on the real screen, with typing off and on in turn.</summary>
    private static void ProbeTypedCards(string theme, string language, bool narrow, bool model, bool frames)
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

        var held = new TaskCompletionSource(); int asked = 0, loaded = 0;
        if (!model)
        {
            AnswerMarker.Model = () => AiModel.Faster;
            AnswerMarker.Load = _ => { loaded++; return Task.CompletedTask; };
            AnswerMarker.Ask = async (ask, _, cancel) =>
            {
                asked++;
                var given = ask.Prompt.Split("Student's answer: \"")[1].Split("\"\n")[0];
                if (given.Contains("lungs")) await held.Task.WaitAsync(cancel);
                float[] belief = given.Contains("pump the blood") || given.Contains("lungs") ? [.9f, .05f, .05f] : given.Contains("sets the rhythm") ? [.1f, .8f, .1f] : given.Contains("right way") ? [.4f, .4f, .2f] : [.02f, .03f, .95f];
                return new(false, [belief]);
            };
        }
        FlashcardItem Card(string question, string answer) => new() { Question = question, Answer = answer, SetIndex = 1 };
        var set = new FlashcardSetDocument { Title = "The heart cards", SourceNoteId = heart.Document.Id, Cards = [
            Card("Why is the wall of the left ventricle the thickest?", "It pushes the blood the furthest."), Card("Where is the sinus node, and what does it do?", "In the right atrium. It sets the rhythm."),
            Card("What causes a heart attack?", "A blocked coronary artery"), Card("What do the valves do?", "They stop blood from flowing back."),
            Card("What feeds the heart itself?", "The coronary arteries"), Card("Where does the right side send the blood?", "To the lungs, where the blood takes up oxygen."),
            Card("What does the left side do?", "It pumps blood rich in oxygen to the whole body."), Card("How fast does it beat at rest?", "About 70 times a minute.")] };
        vm.FlashcardSets.AddOrUpdate(set); Pump(150); service.OpenItem(vm.FlashcardSets.Find(set.Id)!); var window = service.Window!; window.ShowInTaskbar = false;
        var session = window.Sessions.Single(s => s.Key.Id == set.Id); (window.Width, window.Height) = narrow ? (640, 700) : (1240, 860); Pump(900);
        T Named<T>(string name) where T : FrameworkElement => (T)session.Content.FindName(name);
        void Click(FrameworkElement on, int settle = 250) => input.Click(on, new Point(on.ActualWidth / 2, on.ActualHeight / 2), settle);
        void Picture(string name, int wait = 350) { if (wait > 0) Pump(wait); var encoder = new PngBitmapEncoder { Frames = { BitmapFrame.Create(Snapshot((FrameworkElement)window.Content, 1.25)) } }; using var file = File.Create(Path.Combine(_output, $"{name}-{theme}-{language}{(narrow ? "-narrow" : "")}.png")); encoder.Save(file); }
        TextBox box = Named<TextBox>("StudyTypedBox"); FrameworkElement view = Named<FrameworkElement>("StudyModeViewBorder"), field = Named<FrameworkElement>("StudyTypedField"), result = Named<FrameworkElement>("StudyTypedResult"), grades = Named<FrameworkElement>("StudyModeGrades"), card = Named<FrameworkElement>("StudyModeCard");
        Button turn = Named<Button>("StudyModeTurnButton"), types = Named<Button>("TypeAnswersButton");
        var names = new[] { "Again", "Hard", "Good", "Easy" };
        string Outlined() => string.Join(",", names.Where(n => EditorChromeContext.GetIsActive(Named<Button>($"StudyMode{n}Button"))));
        string Says() => Named<TextBlock>("StudyTypedVerdictText").Text; bool ByAi() => Named<TextBlock>("StudyTypedByAi").IsVisible;
        FlashcardsPreviewWindow.FlashcardPreviewItem Shown() => (FlashcardsPreviewWindow.FlashcardPreviewItem)card.DataContext;
        string Hints() => string.Join(" ", ControlTree(Named<StackPanel>("StudyModeKeyHint")).OfType<TextBlock>().Select(t => t.Text));
        void Enter() => input.Key((Visual)Keyboard.FocusedElement, Key.Enter, 40);
        bool Turned() => Soon(() => grades.IsVisible, 3000);
        void Write(string text) { if (!box.IsKeyboardFocused) box.Focus(); input.Type(box, text, 80); }
        bool Next(FlashcardsPreviewWindow.FlashcardPreviewItem before) => Soon(() => !ReferenceEquals(Shown(), before) && turn.IsVisible && turn.IsHitTestVisible, 3000);

        if (frames)
        {
            var translate = (TranslateTransform)card.RenderTransform; var scale = Named<FlashcardFlipHost>("StudyModeFlipHost"); var gaps = new Dictionary<string, List<double>>();
            List<double> Watch(Func<bool> moving, Action start)
            {
                var found = new List<double>(); var clock = Stopwatch.StartNew(); double last = -1; var at = TimeSpan.MinValue;
                void Tick(object? _, EventArgs args)
                {
                    var drawn = ((RenderingEventArgs)args).RenderingTime; if (drawn == at) return; at = drawn;
                    var now = clock.Elapsed.TotalMilliseconds; if (!moving()) { last = -1; return; }
                    if (last >= 0) found.Add(now - last); last = now;
                }
                CompositionTarget.Rendering += Tick; start(); Pump(900); CompositionTarget.Rendering -= Tick; return found;
            }
            window.Activate(); Click(Named<Button>("StartStudyModeButton"), 900); input.Key(view, Key.Space, 900); input.Key(view, Key.D1, 900);
            for (var round = 0; round < 12; round++)
                foreach (var on in round % 2 == 0 ? new[] { false, true } : new[] { true, false })
                {
                    if (AppSettingsService.Load().FlashcardTypeAnswers != on) Click(types, 500);
                    if (on) Write("into the lungs");
                    void Add(string what, List<double> more) { var key = $"{what}, typing {(on ? "on" : "off")}"; if (!gaps.TryGetValue(key, out var all)) gaps[key] = all = []; all.AddRange(more); }
                    Add("turn", Watch(() => scale.IsAnimating, () => input.Key((Visual)Keyboard.FocusedElement, on ? Key.Enter : Key.Space)));
                    Add("next card", Watch(() => card.Opacity < 1 || translate.X != 0, () => input.Key(view, Key.D1)));
                }
            foreach (var (what, all) in gaps.OrderBy(g => g.Key)) { all.Sort(); Console.WriteLine($"{what,-22} pictures {all.Count}, middle {all[all.Count / 2]:0.0} ms, 95 of 100 under {all[(int)(all.Count * .95)]:0.0}, longest {all[^1]:0.0}, over 9 ms {all.Count(g => g > 9) * 100d / all.Count:0}%"); }
            return;
        }

        // Off, studying is as it was.
        Click(Named<Button>("StartStudyModeButton"), 900); var first = Shown();
        Check(types.IsVisible && !box.IsVisible && !EditorChromeContext.GetIsActive(types) && view.IsKeyboardFocused, "typing is off at first, and the card has the keyboard"); Picture("off");
        var height = card.ActualHeight; input.Key(view, Key.Enter); Pump(700); Check(turn.IsVisible, "Enter does nothing while it is off"); input.Key(view, Key.Space); Check(Turned() && Outlined() == "" && !result.IsVisible, "Space turns the card, nothing is outlined"); input.Key(view, Key.Space); Soon(() => turn.IsVisible);

        // On: the box, and the keyboard in it.
        Click(types, 400); Check(field.IsVisible && box.IsKeyboardFocused && EditorChromeContext.GetIsActive(types) && AppSettingsService.Load().FlashcardTypeAnswers, "switched on: a box with the keyboard in it"); Picture("empty");
        Check((string)turn.Content == Word("StudyShowAnswer"), "with nothing typed the button shows the answer"); Check(Hints() == $"{Word("KeyEnter")} {Word("StudyKeyTurns")}", $"and the keys say so: {Hints()}");
        void Answer(string text, AnswerMark mark, string says, string outline, bool byAi, string picture)
        {
            var at = Shown(); Write(text); Check(box.Text == text && turn.IsVisible && (string)turn.Content == Word("StudyCheck"), $"typed as it is, spaces too: {box.Text}");
            if (picture == "right") Picture("typed"); Enter(); Check(Turned(), "Enter turns the card"); if (model) Soon(() => Says() != Word("QuizResultsWaiting"), 60000); Pump(60);
            Console.WriteLine($"  {text} -> {Says()} [{Outlined()}] {Hints()}");
            if (!model) Check(Named<AnswerMarkBadge>("StudyTypedMark").Mark == mark && Says() == Word(says) && Outlined() == outline && ByAi() == byAi && Named<TextBlock>("StudyTypedText").Text == text, $"{mark}: {Says()}, outlined: {Outlined()}");
            Check(view.IsKeyboardFocused && !field.IsVisible && ReferenceEquals(Shown(), at), "the keys go to the card"); if (picture != "") Picture(picture);
        }
        Answer("because it has to pump the blood further", AnswerMark.Right, "StudyMarkSame", "Good", true, "right"); if (!model) Check(loaded == 1 && asked == 1, "the model is loaded from the first letter, and asked once");
        var was = Shown(); Enter(); Soon(() => !ReferenceEquals(Shown(), was)); Check(card.Opacity < .5 && !grades.IsVisible, $"the next card comes in, not the last one again: {card.Opacity:0.00}"); if (!narrow) foreach (var ms in new[] { 60, 60, 60, 60 }) { Pump(ms); Picture($"between-{(int)(card.Opacity * 100)}-{Guid.NewGuid().ToString()[..3]}", 0); }
        Check(Next(was) && was.LastReviewedAt is not null && was.IsKnown, "Enter takes the outlined grade"); Check(box.Text == "" && box.IsKeyboardFocused && field.IsVisible && Outlined() == "", "the next card has an empty box with the keyboard");
        Answer("it sets the rhythm", AnswerMark.Half, "StudyMarkHalf", "Hard", true, "half"); was = Shown(); input.Key(view, Key.D3); Check(Next(was) && was.IsKnown && box.Text == "", "another grade can be given, and its number is not typed into the next box");
        Answer("eating too much sugar in one day", AnswerMark.Wrong, "StudyMarkOther", "Again", true, "wrong"); was = Shown(); Enter(); Check(Next(was) && was.IsUnknown, "Enter takes Again");
        Answer("they keep the blood going the right way", AnswerMark.Unsure, "StudyMarkUnsure", "", false, "unsure"); was = Shown(); if (Outlined() == "") { Enter(); Pump(700); Check(ReferenceEquals(Shown(), was) && grades.IsVisible, "with nothing outlined Enter gives no grade"); } Click(Named<Button>("StudyModeGoodButton"), 100); Check(Next(was), "a click grades");
        var askedBefore = asked; Answer("the coronary arteries!", AnswerMark.Right, "StudyMarkWords", "Good", false, "words"); Check(model || asked == askedBefore, "the same words need no AI"); was = Shown(); Enter(); Next(was);
        if (model) { Answer("į plaučius, kur kraujas prisipildo deguonies", AnswerMark.Unsure, "StudyMarkUnsure", "", false, "other-language"); StudyRun.Shutdown(); }
        else
        {
            // Another language is left to the person, unasked.
            askedBefore = asked; Answer("į kairįjį skilvelį, nes ten kraujas prisipildo deguonies", AnswerMark.Unsure, "StudyMarkUnsure", "", false, "other-language"); Check(asked == askedBefore, "in another language than the card the model is not asked");
            // Turned back, and the mark that comes too late.
            input.Key(view, Key.Space); Check(Soon(() => turn.IsVisible, 3000) && field.IsVisible && box.IsKeyboardFocused && box.Text.StartsWith("į kair"), "turned back, what was typed can be changed");
            box.SelectAll(); Write("into the lungs, for oxygen"); Enter(); Check(Turned() && Says() == Word("QuizResultsWaiting") && Outlined() == "", "while it is compared it says so"); Picture("checking");
            Enter(); Pump(300); Check(grades.IsVisible, "Enter waits for the mark"); input.Key(view, Key.Space); Soon(() => turn.IsVisible, 3000); held.SetResult(); Pump(500); Check(field.IsVisible && !result.IsVisible && Outlined() == "", "a mark that comes late does not cover the box");
            Enter(); Check(Turned() && Soon(() => Outlined() == "Good"), "and it is compared anew"); was = Shown(); input.Key(view, Key.D3); Next(was);
            // Nothing typed; a click; long words; off again.
            Enter(); Check(Turned() && !result.IsVisible && Outlined() == "", "with nothing typed Enter just turns the card"); Picture("nothing"); was = Shown(); input.Key(view, Key.D1); Next(was);
            Click(field, 80); var text = string.Concat(Enumerable.Repeat("a long answer that goes on and on ", 9)).Trim(); Write(text); Picture("long-typed"); Check(field.ActualHeight <= 71 && Math.Abs(card.ActualHeight - height) < .5, $"a long answer keeps the box in its place: {field.ActualHeight:0}"); Click(turn, 100); Check(Turned(), "a click on Check turns it"); Picture("long");
            Click(types, 400); Check(!result.IsVisible && Outlined() == "" && grades.IsVisible && view.IsKeyboardFocused, "switched off, the card goes on as before"); input.Key(view, Key.D3); Pump(900);
            using (AiFeatureGate.PushEnabled(false))
            {
                AnswerMarker.Model = () => AiFeatureGate.IsEnabled ? AiModel.Faster : null; Click(types, 400); Write("something in my own words"); Enter(); Turned(); Pump(100);
                Check(Says() == Word("StudyMarkYours") && Outlined() == "" && !ByAi(), $"without AI: {Says()}"); Picture("without-ai");
            }
            input.Key(view, Key.D1); Pump(900); Click(Named<Button>("ExitStudyModeButton"), 700); Check(!types.IsVisible && Named<FrameworkElement>("FlashcardsGridViewBorder").IsVisible, "Exit leaves");
        }
        Console.WriteLine($"{(failed == 0 ? "ALL PASSED" : failed + " FAILED")}: typed cards, {theme}, {language}");
        Require(failed == 0, $"{failed} checks failed.");
    }
}
