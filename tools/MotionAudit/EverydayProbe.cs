using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Scriblucent;
using Scriblucent.Animations;
using Scriblucent.Controls;
using Scriblucent.Localization;
using Scriblucent.Models;
using Scriblucent.Services;
using Scriblucent.Services.WebEditor;
using Scriblucent.ViewModels;
using Scriblucent.Views;

internal static partial class Program
{
    /// <summary>A choice of the open menu, clicked where it stands.</summary>
    private static bool ChooseInMenu(PostedInput input, string words)
    {
        var item = PresentationSource.CurrentSources.OfType<System.Windows.Interop.HwndSource>().Where(source => source.RootVisual is not null)
            .SelectMany(source => ControlTree(source.RootVisual)).OfType<MenuItem>()
            .FirstOrDefault(each => each.IsVisible && (each.Header as string ?? System.Windows.Automation.AutomationProperties.GetName(each)) == words);
        if (item is not null) input.Click(item, new Point(24, item.ActualHeight / 2), 450);
        return item is not null;
    }

    /// <summary>
    /// The app's screens used as a person uses them, with real clicks and keys, and what comes of it on
    /// the screen and on the disk: --everyday --part=settings|trash|dialogs|backup|dashboard|undo|goto|study|quiz|note|spelling-notes|spelling-typed|spelling-settings|spelling-off|spelling-alphabets [--dark] [--lt].
    /// </summary>
    private static void ProbeEveryday(string part, string theme, string language)
    {
        var store = Path.Combine(_output, "store-" + part); if (Directory.Exists(store)) Directory.Delete(store, true); Directory.CreateDirectory(store);
        var genetics = Guid.NewGuid();
        NoteDocument Note(string title, Guid? group = null, bool gone = false) => new()
        {
            Title = title, GroupId = group, Content = ScribDoc.Serialize(ScribDoc.FromPlainText(title + ". " + string.Concat(Enumerable.Repeat("A cell spends most of its time growing. ", 12)))),
            ContentFormat = ScribDoc.Format, IsDeleted = gone, DeletedAt = gone ? DateTime.UtcNow.AddDays(-2) : null
        };
        // --loose=N: that many notes more, outside the groups.
        var loose = int.Parse(Environment.GetCommandLineArgs().FirstOrDefault(a => a.StartsWith("--loose="))?[8..] ?? "0");
        File.WriteAllText(Path.Combine(store, "notes.json"), JsonSerializer.Serialize(new NotesStoreData
        {
            Notes = [.. Enumerable.Range(0, loose).Select(n => Note("Loose " + n)), Note("The cell cycle", genetics), Note("Mendel's laws", genetics), Note("Exam plan"), Note("Reading list"), Note("Old seminar", gone: true), Note("Old lecture", gone: true), Note("Old draft", gone: true), .. part == "first-opening" ? Enumerable.Range(1, 40).Select(n => Note("Old page " + n, gone: true)) : []],
            Groups = [new LibraryGroupData { GroupId = genetics, Name = "Genetics", NameVersion = 1, SortOrder = 0 }]
        }));
        var settings = new AppSettings { Theme = theme, LastView = "Notes", EnableSpellCheck = false, NoteNavigatorPinned = false, Language = language };
        AppSettingsService.SettingsDirectoryOverride = store;
        typeof(AppSettingsService).GetField("_cachedSettings", BindingFlags.NonPublic | BindingFlags.Static)!.SetValue(null, settings);
        ThemeManager.SetTheme(theme); LoadNativeControlResources(theme); LocalizationService.SetCulture(language); MotionPolicy.Configure(MotionPreference.Full, false);

        var failed = 0;
        void Check(bool ok, string what) { if (!ok) failed++; Console.WriteLine((ok ? "PASS " : "FAIL ") + what); }
        bool Soon(Func<bool> met, int ms = 3000) { var wait = Stopwatch.StartNew(); while (!met() && wait.ElapsedMilliseconds < ms) Pump(15); return met(); }
        string Word(string key) => LocalizationService.GetString(key);
        JsonNode Kept() { AppSettingsService.Flush(); return JsonNode.Parse(File.ReadAllText(Path.Combine(store, "settings.json")))!; }
        string Disk() { try { return string.Concat(Directory.GetFiles(store, "*.json", SearchOption.AllDirectories).Where(f => !f.Contains("-history")).Select(File.ReadAllText)); } catch (IOException) { return ""; } }

        var main = new MainWindow(settings) { Width = 1200, Height = 800, Left = 10, Top = 10, WindowStartupLocation = WindowStartupLocation.Manual };
        _app.MainWindow = main; var vm = (MainViewModel)main.DataContext; vm.PersistenceDirectoryOverride = store;
        var input = new PostedInput(Pump);
        // Near its left end: a wide one can reach past what covers it (the narrow sidebar).
        void Click(FrameworkElement on, int settle = 250) { on.BringIntoView(); Pump(60); input.Click(on, new Point(Math.Min(on.ActualWidth / 2, 24), on.ActualHeight / 2), settle); }
        void Press(Key key, int settle = 150) => input.Key((Visual)(Keyboard.FocusedElement as DependencyObject is Visual focused ? focused : main), key, settle);
        void Choose(string words) => Check(ChooseInMenu(input, words), $"the menu offers '{words}'");
        // What a question or a form is answered while the app waits for it.
        T Asked<T>(Action ask, Func<DialogWindow, T> answer)
        {
            T? got = default; var seen = false; Exception? wrong = null;
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(60) };
            timer.Tick += (_, _) =>
            {
                if (_app.Windows.OfType<DialogWindow>().FirstOrDefault(w => w.IsVisible && w.IsLoaded) is not { } dialog) return;
                timer.Stop(); seen = true; Pump(700);
                try { got = answer(dialog); } catch (Exception error) { wrong = error; }
                if (!Soon(() => !dialog.IsVisible, 1500)) { Check(false, "the dialog went away"); dialog.Close(); }
            };
            timer.Start(); ask(); Pump(300); timer.Stop();
            if (wrong is not null) throw new InvalidOperationException("The dialog could not be answered.", wrong);
            Check(seen, "it asked"); return got!;
        }
        try
        {
            main.Show(); main.Activate();
            var layer = (FrameworkElement)main.FindName("DashboardLoadingLayer");
            WaitLoading(() => vm.IsActiveDashboardReady && layer.Visibility == Visibility.Collapsed, 30000); Pump(900);
            foreach (var kind in Enum.GetValues<EditorDocumentKind>()) vm.EnsureEditorStoreLoaded(kind);
            Until(() => new[] { EditorDocumentKind.Flashcards, EditorDocumentKind.Quiz, EditorDocumentKind.MindMap }.All(k => vm.LibraryOf(k)!.IsReady), "The libraries did not load.");
            EditorWorkspaceWindow.SavesByItself = true;
            var service = main.EditorWorkspace;
            var page = (FrameworkElement)main.FindName("NotesDashboardView");
            switch (part)
            {
                case "settings": Settings(); break;
                case "headings": Headings(); break;
                case "dialog-scroll":
                    var labels = Enumerable.Range(1, 120).Select(i => $"Topic {i}").ToArray();
                    var caption = new InsertCaptionDialog(labels[0], "A caption", CaptionNumbering.Arabic, ": ",
                        CaptionPosition.Below, false, labels, [labels[0]], _ => 1, true) { Owner = main };
                    caption.Show(); Pump(500);
                    ScrollBoxes((ComboBox)caption.FindName("LabelComboBox"));
                    Check(caption.ResultLabel == labels[0], "scrolling leaves the caption label intact");
                    caption.Close();
                    var editCard = new EditFlashcardDialog(true, labels) { Owner = main };
                    editCard.Show(); Pump(500);
                    ScrollBoxes((ComboBox)editCard.FindName("CategoryComboBox"));
                    editCard.Close();
                    var document = new FlashcardSetDocument
                    {
                        Title = "Practice",
                        Cards = labels.Select((label, i) => new FlashcardItem { Question = label, Answer = "Answer", SetIndex = i + 1 }).ToList()
                    };
                    var stats = new FlashcardStatisticsWindow(null!, () => document, 1) { Owner = main };
                    stats.Show(); Pump(500);
                    ScrollBoxes((ComboBox)stats.FindName("CardSets"));
                    stats.Close();
                    main.Activate();
                    main.SettingsPanelControl.ShowAnimated(); Pump(1000);
                    ((RadioButton)main.SettingsPanelControl.FindName("FlashcardsTab")).IsChecked = true; Pump(450);
                    ScrollBoxes((ComboBox)main.SettingsPanelControl.FindName("FlashcardAudioVolumeBox"));
                    break;
                case "library-scroll":
                    var planner = main.NoteSchedulePanelControl;
                    var owners = Enumerable.Range(1, 120).Select(i => new CalendarScheduledItemViewModel
                    {
                        Title = $"Notes {i}", Item = new NoteCardViewModel(Note($"Notes {i}")), ScheduledAt = DateTime.Today
                    }).ToList();
                    planner.ShowPlanner(owners, null, null, DateTime.Today, (_, _, _) => { });
                    Pump(1000);
                    ScrollBoxes((ComboBox)planner.FindName("HourComboBox"), (ComboBox)planner.FindName("MinuteComboBox"), (ComboBox)planner.FindName("OwnerPicker"));
                    planner.HideAnimated(); Pump(600);
                    var cards = new FlashcardsPreviewWindow(Enumerable.Range(1, 160).Select(i => new FlashcardItem
                    {
                        Question = $"Question {i}", Answer = "Answer", Category = $"Category {i}", SetIndex = Math.Max(1, i - 80)
                    }), setNames: Enumerable.Range(1, 80).ToDictionary(i => i, i => $"Set {i}"), studyDueCardsOnly: false)
                        { Width = 1100, Height = 800 };
                    cards.Show(); cards.Activate(); Pump(700);
                    ScrollBoxes((ComboBox)cards.FindName("SetSelectorComboBox"));
                    Click((FrameworkElement)cards.FindName("FiltersButton"), 500);
                    ScrollBoxes((ComboBox)cards.FindName("CategoryFilterComboBox"));
                    cards.Close();
                    break;
                case "choices-scroll":
                    var quizOptions = new QuizStartOptionsDialog(null, 57) { Owner = main };
                    quizOptions.Show(); Pump(500);
                    ScrollBoxes((ComboBox)quizOptions.FindName("PassingScoreBox"));
                    quizOptions.Close();
                    var rootNode = new MindMapNode { Text = "Fonts" };
                    var fontMap = new MindMapPreviewWindow(rootNode) { Width = 980, Height = 800 };
                    fontMap.Show(); fontMap.Activate(); Pump(500);
                    RemainingCall(fontMap, "EnsureNodeSelected", rootNode);
                    RemainingCall(fontMap, "SetFontPanelOpen", true); Pump(400);
                    ScrollBoxes((ComboBox)fontMap.FindName("FontSizeBox"), (ComboBox)fontMap.FindName("FontFamilyBox"));
                    fontMap.Close();
                    main.Activate(); Pump(350);
                    Click((FrameworkElement)main.FindName("SidebarSettingsButton"), 1100);
                    var defaults = main.SettingsPanelControl;
                    Click((RadioButton)defaults.FindName("NoteEditorTab"), 400);
                    Click(ControlTree(defaults).OfType<SettingRow>().Single(r => r.Title == Word("DefaultNoteTemplate")), 550);
                    ScrollBoxes((ComboBox)defaults.FindName("DefaultNoteFontSizeBox"), (ComboBox)defaults.FindName("DefaultNoteFontFamilyBox"));
                    Press(Key.Escape, 700);
                    goto case "editor-scroll";
                case "editor-scroll":
                    service.OpenNote(vm.Notes.Items.Single(n => n.Title == "Exam plan"));
                    var activeEditor = (NoteEditorWindow)service.Window!.Sessions.Single().Editor;
                    Until(() => activeEditor.WebEditorDocumentReady, "Note did not open.");
                    Pump(600);
                    ScrollBoxes(activeEditor.FontSizeBox, activeEditor.FontFamilyBox);
                    break;
                case "heading-scroll":
                    Click((FrameworkElement)main.FindName("SidebarSettingsButton"), 1100);
                    var settingsPanel = main.SettingsPanelControl;
                    Click((RadioButton)settingsPanel.FindName("NoteEditorTab"), 400);
                    Click((SettingRow)settingsPanel.FindName("HeadingStylesRow"), 550);
                    ScrollBoxes((ComboBox)settingsPanel.FindName("HeadingSize"), (ComboBox)settingsPanel.FindName("HeadingFont"));
                    break;
                case "trash": Trash(); break;
                case "first-opening": FirstOpening(); break;
                case "typed-at-once": TypedAtOnce(); break;
                case "sidebar": SidebarSlides(); break;
                case "typed-counted": TypedCounted(); break;
                case "map-paste": MapPaste(); break;
                case "dialogs": Dialogs(); break;
                case "backup": Backup(); break;
                case "dashboard": Dashboard(); break;
                case "recent": Recent(); break;
                case "undo": Undo(); break;
                case "goto": GoTo(); break;
                case "study": Study(); break;
                case "study-keys": StudyKeys(); break;
                case "quiz": Quiz(); break;
                case "note": NotePage(); break;
                case "ai-cards" or "ai-quiz" or "ai-map": MadeByAi(part[3..]); break;
                case "ai-computers": Computers(); break;
                case "ai-hover" or "ai-arrive-cards" or "ai-arrive-quiz": Arriving(part.EndsWith("quiz")); break;
                case "ai-arrive-map": ArrivingMap(); break;
                case "ai-runs-on": RunsOn(); break;
                case "spelling-notes" or "spelling-typed" or "spelling-settings" or "spelling-off" or "spelling-alphabets": Spelling(part[9..]); break;
                case "ai-download" or "ai-download-again": FirstDownload(part.EndsWith("again")); break;
                default: throw new ArgumentException("Which part? " + part);
            }

            void ScrollBoxes(params ComboBox[] boxes)
            {
                foreach (var box in boxes)
                {
                    if (Environment.GetCommandLineArgs().Contains("--viewport-only"))
                        VirtualizingPanel.SetCacheLength(box, new VirtualizationCacheLength(0));
                    var selected = box.SelectedIndex;
                    box.BringIntoView();
                    Pump(450);
                    box.Focus();
                    box.IsDropDownOpen = true;
                    Until(() => box.IsDropDownOpen && box.Template.FindName("PART_Popup", box) is Popup { IsOpen: true, Child.IsVisible: true },
                        box.Name + " did not open.");
                    Pump(450);
                    MeasureDropdownScroll(box, input);
                    Press(Key.Escape, 350);
                    Check(!box.IsDropDownOpen && box.SelectedIndex == selected, box.Name + " kept its selection");
                }
            }

            void Headings()
            {
                var note = vm.Notes.Items.Single(n => n.Title == "Exam plan");
                var doc = JsonNode.Parse("""
                    {"type":"doc","content":[
                      {"type":"heading","attrs":{"level":1},"content":[{"type":"text","text":"Biology"}]},
                      {"type":"paragraph","content":[{"type":"text","text":"Body"}]},
                      {"type":"heading","attrs":{"level":2},"content":[{"type":"text","text":"Cells"}]},
                      {"type":"toggle","attrs":{"level":2},"content":[{"type":"toggleTitle","content":[{"type":"text","text":"Cell wall"}]},{"type":"toggleBody","content":[{"type":"paragraph","content":[{"type":"text","text":"Inside"}]}]}]}
                    ]}
                    """)!.AsObject();
                note.Document.Content = ScribDoc.Serialize(doc); note.Document.FontSize = 16;
                service.OpenNote(note);
                var editor = (NoteEditorWindow)service.Window!.Sessions.Single().Editor;
                Until(() => editor.WebEditorDocumentReady, "Note did not open."); Pump(600);
                string Js(string script) => Wait(editor.WebEditor!.Core!.ExecuteScriptAsync(script));
                string Contents() => Js("scriblucent.editor().getJSON()");
                string Look(string selector) => Js($"(()=>{{const s=getComputedStyle(document.querySelector('.note-surface {selector}'));return [s.fontFamily,s.fontSize,s.fontWeight,s.fontStyle,s.textDecorationLine,s.color].join('|')}})()");
                var original = Contents(); var h1 = Look("h1"); var h2 = Look("h2"); var toggle = Look("[data-toggle-title]"); var body = Look("p");
                if (Environment.GetCommandLineArgs().Contains("--narrow")) main.Width = 680;
                var panel = main.SettingsPanelControl;
                T Part<T>(string name) where T : FrameworkElement => (T)panel.FindName(name);
                service.Window!.WindowState = WindowState.Minimized;
                main.Activate(); Pump(400); Click((FrameworkElement)main.FindName("SidebarSettingsButton"), 1100);
                Check(panel.IsVisible, "settings are open");
                Click(Part<RadioButton>("NoteEditorTab"), 400);
                var row = Part<SettingRow>("HeadingStylesRow");
                Check(row.IsVisible, $"heading settings visible, tab={Part<RadioButton>("NoteEditorTab").IsChecked}");
                Click(row, 550);
                var preview = Part<StackPanel>("HeadingPreview");
                Check(row.IsOpen && preview.IsVisible && preview.Children.Count == 7, "the preview has six heading levels and body text");
                void Shot(string name) => SaveControlCapture((FrameworkElement)main.Content, $"headings-{theme}-{language}-{name}");
                Shot("default");
                Click((RadioButton)preview.Children[1]);
                var fonts = Part<ComboBox>("HeadingFont");
                var size = Part<ComboBox>("HeadingSize");
                foreach (var box in new[] { fonts, size })
                {
                    Click(box, 350);
                    Check(box.IsDropDownOpen, box.Name + " opens by click");
                    var popup = (Popup)box.Template.FindName("PART_Popup", box);
                    var viewer = ControlTree(popup.Child).OfType<ScrollViewer>().First();
                    var point = new Point(viewer.ActualWidth / 2, viewer.ActualHeight / 2);
                    input.Move(viewer, point);
                    for (int i = 0; i < 6; i++) input.Wheel(viewer, point, -120, 70);
                    Pump(300);
                    var rowAtPoint = ControlTree(viewer).OfType<ComboBoxItem>().Single(item =>
                        item.TranslatePoint(default, viewer).Y <= point.Y && item.TranslatePoint(default, viewer).Y + item.ActualHeight > point.Y);
                    var expected = rowAtPoint.Content;
                    var label = expected is int ? $"{expected}%" : expected.ToString();
                    Check(ControlTree(rowAtPoint).OfType<TextBlock>().Any(t => t.Text == label), box.Name + " shows the correct recycled label");
                    input.Click(viewer, point, 400);
                    Check(!box.IsDropDownOpen && Equals(box.SelectedItem, expected), box.Name + " selects the row under the pointer after scrolling");
                }
                fonts.SelectedItem = "Georgia";
                Click(size, 300); Press(Key.End); Press(Key.Enter, 350);
                Check(!size.IsDropDownOpen && Look("h2").Contains("48px"), "the size dropdown applies 300% by keyboard");
                Shot("largest");
                size.SelectedItem = 175;
                foreach (var name in new[] { "HeadingBold", "HeadingItalic", "HeadingUnderline" }) Click(Part<ToggleButton>(name));
                Asked(() => Click(Part<Button>("HeadingColor")), dialog =>
                {
                    ((TextBox)dialog.FindName("HexTextBox")).Text = "#4782C5";
                    Click(ControlTree(dialog).OfType<Button>().Single(b => b.IsDefault));
                    return true;
                });
                Pump(450); Shot("custom");
                var chosen = Look("h2");
                Check(chosen.Contains("Georgia") && chosen.Contains("28px|400|italic|underline|rgb(71, 130, 197)") && Look("[data-toggle-title]") == chosen, "open headings and collapsible titles follow all six settings");
                Check(h1 == Look("h1") && body == Look("p") && Contents() == original, "other levels, body text and document unchanged");
                var saved = Kept().Deserialize<AppSettings>()!.Heading(2);
                Check(saved is { FontFamily: "Georgia", SizePercent: 175, Bold: false, Italic: true, Underline: true, Color: "#4782C5" }, $"settings round trip: {saved}");
                var rtf = RichTextWriter.Write(doc, store, "Calibri", 16, 1, 48);
                Check(rtf.Contains("Georgia") && rtf.Contains(@"\fs42\i") && rtf.Contains(@"\ul "), "RTF uses the heading preferences");
                var heading = (Paragraph)ScribDocFlowBuilder.Build(doc, new FontFamily("Calibri"), 16).Blocks.ElementAt(2);
                Check(heading.FontFamily.Source == "Georgia" && heading.FontSize == 28 && heading.FontStyle == FontStyles.Italic, "native previews use the custom heading");
                var readLines = WebEditorLook.ForReading(main, Colors.White, note.Document)["fontLines"]!.AsObject();
                Check(readLines["Georgia"] is not null, "read-only note panels receive line metrics for custom heading fonts");
                Press(Key.Escape, 700); Check(!panel.IsVisible, "closing the panel");
                var other = vm.Notes.Items.Single(n => n.Title == "Reading list");
                other.Document.FontSize = 12;
                other.Document.Content = ScribDoc.Serialize(JsonNode.Parse("""
                    {"type":"doc","content":[{"type":"heading","attrs":{"level":2},"content":[
                      {"type":"text","text":"Plain "},
                      {"type":"text","text":"Small","marks":[{"type":"textStyle","attrs":{"fontSize":"10px","fontFamily":"Arial","color":"#AABBCC"}}]}
                    ]}]}
                    """)!);
                service.Window!.WindowState = WindowState.Normal;
                service.OpenNote(other);
                var next = (NoteEditorWindow)service.Window.Sessions.Last().Editor;
                Until(() => next.WebEditorDocumentReady, "Second note did not open."); Pump(500);
                string Mixed() => Wait(next.WebEditor!.Core!.ExecuteScriptAsync("""
                    [...document.querySelectorAll('.note-surface h2 span')].map(e=>{
                      const s=getComputedStyle(e); return [s.fontFamily,s.fontSize,s.color].join('|')
                    }).join(';')
                    """));
                var mixed = Mixed();
                Check(mixed.Contains("Georgia") && mixed.Contains("21px") && mixed.Contains("Arial") && mixed.Contains("10px|rgb(170, 187, 204)"), $"another note scales from its own size and keeps inline styles: {mixed}");
                service.Window.WindowState = WindowState.Minimized; main.Activate(); Pump(400);
                Click((FrameworkElement)main.FindName("SidebarSettingsButton"), 1000);
                Click(Part<RadioButton>("NoteEditorTab"), 300);
                if (!row.IsOpen) Click(row, 400);
                Check((string?)fonts.SelectedItem == "Georgia" && Part<ToggleButton>("HeadingItalic").IsChecked == true, "reopening the panel keeps the style");
                Click((RadioButton)preview.Children[0]); Click(Part<ToggleButton>("HeadingItalic"));
                Check(Look("h1") != h1, "another level changes independently");
                Click(Part<Button>("HeadingReset"));
                Check(Look("h1") == h1 && Look("h2") == chosen, "resetting one leaves the other alone");
                Click((RadioButton)preview.Children[1]); Click(Part<Button>("HeadingAutoColor"));
                Check(!Look("h2").Contains("rgb(71, 130, 197)") && Look("h2").Contains("Georgia"), "automatic color preserves the font");
                Click(Part<Button>("HeadingsReset")); Pump(250);
                Check(Mixed().Contains("16.2px") && !Mixed().Contains("Georgia"), "the second note also resets its inherited text");
                Check(h2 == Look("h2") && toggle == Look("[data-toggle-title]") && Contents() == original && Kept()["HeadingStyles"]!.AsObject().Count == 0, "reset restores both default styles without editing the note");
            }

            void Settings()
            {
                // Listing the installed fonts can take long: nothing waits for it.
                var fonts = new TaskCompletionSource<List<string>>(TaskCreationOptions.RunContinuationsAsynchronously);
                typeof(SettingsPanel).GetField("_templateFontNamesTask", BindingFlags.Static | BindingFlags.NonPublic)!.SetValue(null, fonts.Task);
                var panel = main.SettingsPanelControl; T Part<T>(string name) where T : FrameworkElement => (T)panel.FindName(name);
                Click((FrameworkElement)main.FindName("SidebarSettingsButton"), 1200);
                Check(panel.IsVisible && Part<FrameworkElement>("PanelMotionHost").Opacity > .99, "the sidebar's button opens settings");
                foreach (var name in new[] { "NoteEditor", "AiTools", "Workspace", "Flashcards", "Activity", "Data", "Appearance" })
                {
                    Click(Part<RadioButton>(name + "Tab"), 350);
                    var shown = Part<Grid>("Sections").Children.OfType<FrameworkElement>().Where(s => s.IsVisible).Select(s => s.Name).ToArray();
                    Check(shown.SequenceEqual([name + "Section"]) && Part<ScrollViewer>("SettingsScrollViewer").VerticalOffset == 0, $"the {name} tab shows its own page from its top ({string.Join(",", shown)})");
                }
                Part<RadioButton>("AppearanceTab").Focus(); Press(Key.Right); Press(Key.Space, 300);
                Check(Part<RadioButton>("NoteEditorTab").IsChecked == true, "the keyboard goes through the tabs");

                var lists = Part<CheckBox>("AutoFormatListsCheckBox"); var was = lists.IsChecked; Click(lists);
                Check(lists.IsChecked != was && Kept()["AutoFormatLists"]!.GetValue<bool>() == lists.IsChecked, "a switch is kept at once");
                lists.Focus(); Press(Key.Space); Check(lists.IsChecked == was, "and the space key turns it back");
                var font = Part<ComboBox>("DefaultNoteFontFamilyBox"); font.SelectedItem = "Georgia";
                fonts.SetResult([.. Enumerable.Range(0, 96).Select(n => "Installed font " + n)]);
                Check(Soon(() => font.Items.Count >= 96) && font.SelectedItem as string == "Georgia" && Kept()["PreferredFontFamily"]?.GetValue<string>() == "Georgia", "the installed fonts come later and leave the saved choice alone");

                Click(Part<RadioButton>("WorkspaceTab"), 350);
                var recent = Part<ComboBox>("RecentItemsLimitBox"); Click(recent, 400); Check(recent.IsDropDownOpen, "a click opens a dropdown");
                // By the keyboard: after a posted click into the list it keeps the mouse, as with a real one it does not.
                Press(Key.Home); Press(Key.Down); Press(Key.Enter, 400);
                Check(!recent.IsDropDownOpen && vm.Notes.Recent.Count <= 10 && Kept()["RecentItemsLimit"]!.GetValue<int>() == 10, "a choice in it is used and kept");
                var week = Part<ComboBox>("CalendarWeekStartBox");
                foreach (var day in new[] { DayOfWeek.Sunday, DayOfWeek.Monday, DayOfWeek.Saturday })
                {
                    week.SelectedValue = day.ToString(); Pump(80);
                    var calendar = ControlTree(page).OfType<CalendarPlannerView>().First();
                    Check(calendar.CalendarControl.FirstDayOfWeek == day && ((Calendar)calendar.FindName("MoveCalendar")).FirstDayOfWeek == day && Kept()["CalendarFirstDayOfWeek"]!.GetValue<int>() == (int)day, $"weeks begin on {day} everywhere");
                }

                Click(Part<RadioButton>("AppearanceTab"), 350);
                var words = Part<ComboBox>("LanguageBox"); var own = words.SelectedValue; words.SelectedValue = Word("PremiumToday") == "Today" ? "lt" : "en"; Pump(500);
                Check(vm.SelectedLanguage != language && ControlTree(Part<FrameworkElement>("AppearanceSection")).OfType<SettingRow>().Any(r => r.Title == Word("Language")), "the language changes while settings are open");
                string[] Agenda() => [.. ControlTree(ControlTree(page).OfType<CalendarPlannerView>().First()).OfType<TextBlock>().Select(t => t.Text)];
                var headings = new[] { "PremiumToday", "CalendarUpcoming" }; var said = headings.Select(Word).ToArray();
                Check(said.All(Agenda().Contains), $"and so do the calendar's headings ({string.Join(", ", said)})");
                words.SelectedValue = own; Pump(500);
                Check(headings.Select(Word).All(Agenda().Contains) && !said.Any(Agenda().Contains), "and back");

                main.Height = 480; Pump(300); var viewer = Part<ScrollViewer>("SettingsScrollViewer");
                Click(Part<RadioButton>("WorkspaceTab"), 350); var languages = ControlTree(Part<FrameworkElement>("WorkspaceSection")).OfType<SettingRow>().First(r => r.Details is not null);
                Click(ControlTree(languages).OfType<ButtonBase>().First(b => b.IsVisible), 500); Check(languages.IsOpen && viewer.ScrollableHeight > 40, "the dictionaries open under their row");
                input.Move(viewer, new Point(30, 40)); input.Wheel(viewer, new Point(30, 40), -240, 700);
                Check(viewer.VerticalOffset > 40, $"in a low window the page scrolls ({viewer.VerticalOffset:0})"); main.Height = 800; Pump(300);
                Press(Key.Escape, 700); Check(!panel.IsVisible, "Escape closes settings");
                panel.ShowAnimated(); Pump(1100); Click(ControlTree(panel).OfType<Button>().First(b => b.Style == panel.FindResource("OverlayCloseIconButtonStyle")), 700); Check(!panel.IsVisible, "so does its X");
                panel.ShowAnimated(); Pump(1100); input.Click(panel, new Point(20, panel.ActualHeight / 2), 700); Check(!panel.IsVisible, "and a click beside it");

                var about = main.AboutPanelControl; Click(ControlTree(main).OfType<Button>().First(b => b.IsVisible && b.ToolTip as string == Word("About")), 1200); Check(about.IsVisible, "the sidebar's button opens About");
                var links = ControlTree(about).OfType<Button>().Where(b => b.IsVisible && b.Tag is string).ToArray();
                Check(links.Length == 9 && links.All(b => ((string)b.Tag).StartsWith("https://github.com/") && b.ActualHeight >= 30 && b.ToolTip is string { Length: > 0 }), $"six people and three pages to open ({links.Length})");
                Check(((ScrollViewer)about.FindName("AboutContentScroll")).ScrollableHeight == 0, "all of it is in sight");
                Press(Key.Escape, 700); Check(!about.IsVisible, "Escape closes About");
                about.ShowAnimated(); Pump(1100); Click((Button)about.FindName("AboutCloseButton"), 700); Check(!about.IsVisible, "so does its X");
                about.ShowAnimated(); Pump(1100); input.Click(about, new Point(20, about.ActualHeight / 2), 700); Check(!about.IsVisible, "and a click beside it");
            }

            // Typed from the first moment a window is there: no letter is lost, and no field's edge shows before the card.
            // Typed in a note with real keys: the statistics count it, and Settings shows it at once.
            void TypedCounted()
            {
                service.OpenNote(vm.Notes.Items.Single(n => n.Title == "Exam plan")); var window = service.Window!; var editor = (NoteEditorWindow)window.Sessions.Single().Editor;
                Until(() => editor.WebEditorDocumentReady, "The note did not open."); Pump(900); editor.WebEditor!.Focus(); var core = editor.WebEditor!.Core!;
                Wait(core.ExecuteScriptAsync("scriblucent.editor().commands.focus('end')"));
                (long, long) Counted() { var now = AppSettingsService.Load(); return (now.TotalCharactersTyped, now.TotalWordsTyped); }
                void Key(string key, string? text) { foreach (var type in new[] { "keyDown", "keyUp" }) Wait(core.CallDevToolsProtocolMethodAsync("Input.dispatchKeyEvent", JsonSerializer.Serialize(type == "keyDown" && text is not null ? (object)new { type, key, text } : new { type, key }))); }
                foreach (var letter in "Ąžuolas auga ") Key(letter.ToString(), letter.ToString()); Key("Enter", "\r"); Pump(400);
                var written = Wait(core.ExecuteScriptAsync("scriblucent.editor().state.doc.textContent.includes('Ąžuolas auga')")); Check(written == "true", "the words are in the note");
                Check(Counted() == (13, 2), $"13 characters and 2 words are counted: {Counted()}");
                main.Activate(); Click((FrameworkElement)main.FindName("SidebarSettingsButton"), 1200); var shown = vm.ActivityStats.ToDictionary(p => p.Key, p => p.Value);
                Check(shown.Values.Contains("13"), $"the statistics say so: {string.Join(", ", shown.Select(p => p.Key + " " + p.Value))}"); Pump(200);
                AppSettingsService.Save(AppSettingsService.Load()); Check(Kept()["TotalCharactersTyped"]!.GetValue<long>() == 13, "and the next save of the settings keeps it");
            }

            // Ctrl+V in a map: what was copied last, branches or text. The clipboard is pretended: the real one is the person's.
            void MapPaste()
            {
                var root = new MindMapNode { Text = "Body" }; root.Children.Add(new MindMapNode { Text = "Heart" }); root.Children[0].Children.Add(new MindMapNode { Text = "Valves" });
                service.OpenMindMap(new MindMapDocument { Title = "Body", Root = root }); var window = service.Window!; window.Width = 1300; window.Height = 860; Pump(1500);
                var tab = window.Sessions.Single(); var canvas = (Canvas)tab.Content.FindName("MapCanvas"); var (text, number) = ("", 1u);
                var (realText, realNumber) = (MindMapPreviewWindow.ClipboardText, MindMapPreviewWindow.ClipboardNumber);
                (MindMapPreviewWindow.ClipboardText, MindMapPreviewWindow.ClipboardNumber) = (() => text, () => number);
                try
                {
                    MindMapNode Node(string name) => canvas.Children.OfType<Border>().Select(b => b.Tag).OfType<MindMapNode>().First(n => n.Text == name);
                    string Shape(MindMapNode of) => of.Text + (of.Children.Count > 0 ? $"({string.Join(", ", of.Children.Select(Shape))})" : "");
                    void On(string name, Key key) { Click(canvas.Children.OfType<Border>().First(b => (b.Tag as MindMapNode)?.Text == name), 300); input.Modifiers = ModifierKeys.Control; Press(key, 400); input.Modifiers = ModifierKeys.None; }
                    text = "# Lungs\n- Left\n  - Two lobes\n- Right"; number++;
                    On("Body", Key.V); Check(Shape(Node("Body")) == "Body(Heart(Valves), Lungs(Left(Two lobes), Right))", $"text copied anywhere is pasted as branches: {Shape(Node("Body"))}"); SaveControlCapture((FrameworkElement)window.Content, $"map-paste-{theme}");
                    On("Heart", Key.C); On("Right", Key.V); Check(Shape(Node("Right")) == "Right(Heart(Valves))", $"branches copied after it are pasted instead: {Shape(Node("Right"))}");
                    text = "Three lobes"; number++; On("Lungs", Key.V); Check(Shape(Node("Lungs")).EndsWith(", Three lobes)"), $"and text copied after them again: {Shape(Node("Lungs"))}");
                    text = ""; number++; On("Left", Key.V); Check(Shape(Node("Left")) == "Left(Two lobes, Heart(Valves))", $"a picture copied since leaves the branches: {Shape(Node("Left"))}");
                    var had = Shape(Node("Body")); On("Body", Key.Z); Check(Shape(Node("Body")) != had, "Ctrl+Z takes a paste back");
                    text = string.Join("\n", Enumerable.Range(0, 60).Select(i => $"## Part {i}\n- one {i}\n- two {i}\n- three {i}\n- four {i}")); number++;
                    var clock = Stopwatch.StartNew(); On("Body", Key.V); Check(Node("Part 59").Children.Count == 4, $"300 lines are pasted in {clock.ElapsedMilliseconds - 760} ms");
                }
                finally { (MindMapPreviewWindow.ClipboardText, MindMapPreviewWindow.ClipboardNumber) = (realText, realNumber); }
            }

            void TypedAtOnce()
            {
                foreach (var (name, make, field) in new (string, Func<DialogWindow>, string)[]
                {
                    ("Ctrl+K", null!, "SearchBox"), ("a name", () => new SimpleInputDialog("Rename", "Name", "Old name", "Rename"), "InputBox"),
                    ("several names", () => new BulkRenameDialog([.. vm.Notes.Items.Select(n => new RenameTarget(n.Document.Id, n.Title))]), "NameBox"),
                    ("a table", () => new InsertTableDialog(3, 3), "RowsBox"), ("a link", () => new InsertHyperlinkDialog("here", [.. vm.Notes.Items]), "UrlTextBox"),
                    ("words", () => new SpellCheckWordsDialog(["mitosis"]), "SearchBox"),
                    ("a new card", () => new EditFlashcardDialog(true), "QuestionTextBox"), ("a card edited", () => new EditFlashcardDialog { Question = "Old " }, "QuestionTextBox")
                })
                {
                    var clock = Stopwatch.StartNew(); long seen = 0, keyboard = 0, arrived = 0; var sent = 0; var early = 0d; var got = "";
                    var ticker = new DispatcherTimer(DispatcherPriority.Send) { Interval = TimeSpan.FromMilliseconds(5) };
                    void Look(object? s, EventArgs e)
                    {
                        if (_app.Windows.OfType<DialogWindow>().FirstOrDefault(w => w.IsVisible) is not { } dialog) return;
                        if (seen == 0) { seen = clock.ElapsedMilliseconds; if (name == "several names") Console.WriteLine($"  (rings on {AdornerLayer.GetAdornerLayer((Visual)dialog.Content)?.GetType().Name})"); }
                        var box = (TextBox)dialog.FindName(field); if (box.IsKeyboardFocused && keyboard == 0) keyboard = clock.ElapsedMilliseconds;
                        var card = ControlTree(dialog).OfType<FrameworkElement>().FirstOrDefault(p => p.Name == "PanelMotionHost"); var shown = card?.Opacity ?? 0;
                        if (arrived == 0 && shown > .99) arrived = clock.ElapsedMilliseconds;
                        // What stands over the card: the field's edge, as strongly as it is seen, against the card's own strength.
                        var over = AdornerLayer.GetAdornerLayer((Visual)dialog.Content) is { } layer ? layer.Opacity * (layer.GetAdorners(box)?.Concat(ControlTree(dialog).OfType<Adorner>()).Max(a => a.Opacity) ?? ControlTree(layer).OfType<Adorner>().Select(a => a.Opacity).DefaultIfEmpty(0).Max()) : 0;
                        early = Math.Max(early, over - shown);
                        if (sent < 8 && clock.ElapsedMilliseconds > seen + 60 * sent) input.Type(dialog, "12345678"[sent++..sent], 0);
                        if (clock.ElapsedMilliseconds < seen + 1400) return;
                        ticker.Stop(); got = box.Text; dialog.Close();
                    }
                    ticker.Tick += Look; ticker.Start();
                    if (make is null) PageSearchDialog.ChooseDocument(vm, main, out _); else { var dialog = make(); dialog.Owner = main; dialog.ShowDialog(); }
                    Check(got == (name == "a card edited" ? "Old " : "") + "12345678", $"{name}: typed at once, all of it arrives ('{got}'; keyboard {keyboard - seen} ms after the window, the card there after {arrived - seen})");
                    Check(early < .1, $"{name}: no edge before the card ({early:0.00})"); Pump(400);
                }
                // A name and Enter before the card has come: taken, and the app is there again.
                var quick = new SimpleInputDialog("Rename", "Name", "Old name", "Rename") { Owner = main }; var typed = new DispatcherTimer(DispatcherPriority.Send) { Interval = TimeSpan.FromMilliseconds(5) }; var close = 0;
                typed.Tick += (_, _) => { if (close > 0) { if (++close > 600) { typed.Stop(); quick.Close(); } return; } if (!quick.IsVisible) return; close = 1; input.Type(quick, "New", 0); input.Key(quick, Key.Enter, 0); };
                typed.Start(); var taken = quick.ShowDialog(); typed.Stop(); Pump(500);
                Check(taken == true && quick.InputText == "New" && close < 600, $"a name and Enter at once are taken ({taken}, '{quick.InputText}')");
                Click(ControlTree(main).OfType<ButtonBase>().First(b => b.IsVisible && b.ToolTip as string == Word("Trash")), 1200); Check(main.TrashPanelControl.IsVisible, "and the window behind answers again");
                Press(Key.Escape, 700);
                // A button pressed while the question still arrives, let go once it is there.
                var question = new ModernMessageDialog("Take apart", "Keep the notes?", ModernDialogTone.Question, "Delete", "Cancel", "Keep") { Owner = main }; var since = new Stopwatch(); var held = false;
                var hand = new DispatcherTimer(DispatcherPriority.Send) { Interval = TimeSpan.FromMilliseconds(5) };
                hand.Tick += (_, _) =>
                {
                    if (!question.IsVisible) return; since.Start(); var keep = (Button)question.FindName("SecondaryButton");
                    if (!held && since.ElapsedMilliseconds > 30) { held = true; input.Move(keep, new Point(keep.ActualWidth / 2, keep.ActualHeight / 2), 1, 0); input.Down(0); }
                    if (since.ElapsedMilliseconds < 1200) return;
                    hand.Stop(); input.Move(keep, new Point(keep.ActualWidth / 2, keep.ActualHeight / 2), 1, 0); input.Up(0); Pump(500); if (question.IsVisible) question.Close();
                };
                hand.Start(); question.ShowDialog(); Check(question.SelectedChoice == ModernDialogResult.Secondary, $"a button pressed as a question arrives is not lost ({question.SelectedChoice})");
            }

            // The cards stand still while the sidebar slides: wherever the page is scrolled and however many
            // there are, none is let go and made again on the way. --wide=N: in a window this wide, where each
            // also keeps its place in its row.
            void SidebarSlides()
            {
                var page = (FrameworkElement)main.FindName("NotesDashboardView"); var viewer = (ScrollViewer)page.FindName("DashboardScrollViewer"); var grid = (FrameworkElement)page.FindName("UngroupedItemsControl");
                var wide = int.Parse(Environment.GetCommandLineArgs().FirstOrDefault(a => a.StartsWith("--wide="))?[7..] ?? "0"); if (wide > 0) { main.Width = wide; Pump(1200); }
                string Row() => $"{((DashboardVirtualizedCardGrid)grid).ColumnsIn(grid.ActualWidth)} in a row, {ControlTree(grid).OfType<LibraryCard>().First(c => c.IsVisible).ActualWidth:0} wide";
                Dictionary<object, int> Places()
                {
                    var at = ControlTree(grid).OfType<LibraryCard>().Where(c => c.IsVisible).Select(c => (c.DataContext, Point: c.TranslatePoint(new Point(), grid))).ToList();
                    var left = at.Select(c => Math.Round(c.Point.X)).Distinct().Order().ToList(); return at.ToDictionary(c => c.DataContext, c => (int)Math.Round(c.Point.Y) * 100 + left.IndexOf(Math.Round(c.Point.X)));
                }
                var moved = 0; var worst = 0; var where = ""; var slides = 0; var busy = 0d; var began = 0L;
                void Begin(object? s, DispatcherHookEventArgs e) => began = Stopwatch.GetTimestamp();
                void End(object? s, DispatcherHookEventArgs e) => busy += Stopwatch.GetElapsedTime(began).TotalMilliseconds;
                for (var at = 0d; at <= viewer.ScrollableHeight + 1 && at < 900; at += 150)
                {
                    viewer.ScrollToVerticalOffset(at); Pump(250);
                    foreach (var _ in new[] { 1, 2 })
                    {
                        var cards = ControlTree(grid).OfType<LibraryCard>().Where(c => c.IsVisible).ToList(); var lost = 0;
                        void Flips(object s, DependencyPropertyChangedEventArgs e) { if (e.NewValue is false) lost++; }
                        foreach (var card in cards) card.IsVisibleChanged += Flips;
                        var (from, row) = (Places(), Row());
                        main.Dispatcher.Hooks.OperationStarted += Begin; main.Dispatcher.Hooks.OperationCompleted += End; var before = busy;
                        vm.ToggleSidebarCommand.Execute(null);
                        if (wide > 0 && at == 0) { Pump(110); SaveLocalControlCapture(main, $"sidebar-{(vm.IsSidebarExpanded ? "opening" : "folding")}"); Pump(310); SaveLocalControlCapture(main, $"sidebar-{(vm.IsSidebarExpanded ? "open" : "folded")}"); }
                        else Pump(420);
                        main.Dispatcher.Hooks.OperationStarted -= Begin; main.Dispatcher.Hooks.OperationCompleted -= End;
                        foreach (var card in cards) card.IsVisibleChanged -= Flips;
                        var to = Places(); var changed = from.Count(c => to.TryGetValue(c.Key, out var now) && now != c.Value); moved += changed;
                        if (at == 0) Console.WriteLine($"  sidebar {(vm.IsSidebarExpanded ? "opened" : "folded")}, calendar {(((Scriblucent.Views.Dashboards.DashboardPage)page).CalendarAtSide ? "beside" : "above")}: {row} -> {Row()}; {changed} of {from.Count} cards changed places");
                        slides++; Console.WriteLine($"  scrolled {at:0}: {cards.Count} cards, let go {lost} times, {busy - before:0} ms of work");
                        if (lost - cards.Count > worst) { worst = lost - cards.Count; where = $"scrolled {at:0}: {lost} times for {cards.Count} cards"; }
                    }
                }
                // Clicked faster than it slides: it ends where the last click says, and everything stands as after a calm slide.
                viewer.ScrollToVerticalOffset(0); Pump(300); var column = (ColumnDefinition)main.FindName("SidebarColumn"); var strip = ControlTree(page).OfType<RecentRow>().Single();
                string Stands() => $"sidebar {column.ActualWidth:0}, {Row()}, recent {((FrameworkElement)strip.Children[0]).ActualWidth:0.0} wide, " + string.Join(" ", ControlTree(page).OfType<LibraryCard>().Where(c => c.IsVisible).Select(c => c.TranslatePoint(new Point(c.ActualWidth, 0), page)).Select(at => $"{at.X:0},{at.Y:0}"));
                var calm = new Dictionary<bool, string>(); foreach (var _ in new[] { 1, 2 }) { vm.ToggleSidebarCommand.Execute(null); Pump(900); calm[vm.IsSidebarExpanded] = Stands(); }
                foreach (var (told, waits) in new (string, int[])[] { ("two clicks at once", [0, 0]), ("three at once", [0, 0, 0]), ("nine quick ones", [90, 60, 120, 30, 90, 15, 200, 70, 0]), ("ten at an even pace", [110, 110, 110, 110, 110, 110, 110, 110, 110, 0]) })
                {
                    foreach (var wait in waits) { vm.ToggleSidebarCommand.Execute(null); if (wait > 0) Pump(wait); }
                    Pump(900); var now = Stands(); var held = ControlTree(page).OfType<FrameworkElement>().Count(e => e.CacheMode is not null && (e is LibraryCard || strip.IsAncestorOf(e)));
                    Check(now == calm[vm.IsSidebarExpanded] && held == 0 && !main.IsSidebarSliding, $"the sidebar after {told}: as after a calm slide ({held} still held)" + (now == calm[vm.IsSidebarExpanded] ? "" : $"\n    {now}\n    {calm[vm.IsSidebarExpanded]}"));
                }
                if (wide > 0) Check(moved == 0, $"every card keeps its place in its row ({moved} changed)");
                Check(slides >= 4 && worst == 0, $"no card is let go and made again while the sidebar slides ({slides} slides, {busy / Math.Max(1, slides):0} ms of work each{(worst > 0 ? "; worst with " + where : "")})");
            }

            // Opened for the first time since the start, a panel is whole from its first picture.
            void FirstOpening()
            {
                foreach (var (name, button, panel) in new (string, string, FrameworkElement)[] { ("trash", "Trash", main.TrashPanelControl), ("settings", "Settings", main.SettingsPanelControl), ("trash again", "Trash", main.TrashPanelControl), ("settings again", "Settings", main.SettingsPanelControl) })
                {
                    var host = (FrameworkElement)panel.FindName("PanelMotionHost"); var clock = new Stopwatch(); var seen = new List<string>(); var last = "";
                    string Told() => string.Join(" | ", ControlTree(host).OfType<FrameworkElement>().Where(e => e.IsVisible).Select(e => e switch
                    {
                        TextBlock { Text.Length: > 0 } t => t.Text, CheckBox c => c.IsChecked == true ? "[on]" : "[off]",
                        RadioButton { Content: null } => "(a button with no words)", ListBox l => $"(list of {l.Items.Count}, {l.ActualHeight:0} high)", _ => ""
                    }).Where(t => t.Length > 0));
                    void Frame(object? s, EventArgs e)
                    {
                        if (!panel.IsVisible || host.Opacity < .05) return; if (seen.Count == 0) { Console.WriteLine($"{name} shows {clock.ElapsedMilliseconds} ms after the click"); clock.Restart(); }
                        var told = Told(); if (told == last) return; last = told; seen.Add(told);
                        Console.WriteLine($"{name}, {clock.ElapsedMilliseconds} ms after it shows: {told}");
                        var n = seen.Count; Dispatcher.CurrentDispatcher.BeginInvoke(() => SaveLocalControlCapture(host, $"{name}-{n}"));
                    }
                    CompositionTarget.Rendering += Frame; clock.Start(); Click(ControlTree(main).OfType<ButtonBase>().First(b => b.IsVisible && b.ToolTip as string == Word(button)), 1500); CompositionTarget.Rendering -= Frame;
                    Check(seen.Count == 1, $"{name} is whole from its first picture ({seen.Count} different ones)");
                    Press(Key.Escape, 700);
                }
                // A dashboard with nothing on it: its page comes in once, and nothing holds the drawing up until then.
                foreach (var map in vm.MindMaps.Items.ToList()) vm.MindMaps.Delete(map); Pump(400);
                foreach (var time in new[] { "first", "second" })
                {
                    var empty = (FrameworkElement)((FrameworkElement)main.FindName("MindMapsDashboardView")).FindName("EmptyDashboardPanel"); var glyph = (FrameworkElement)empty.FindName("GlyphChip");
                    var clock = Stopwatch.StartNew(); long whole = 0; var most = 0d; var vanished = 0; var work = 0;
                    void Glance(object? s, EventArgs e)
                    {
                        var strength = 1d; if (!empty.IsVisible) strength = 0; else for (DependencyObject? at = glyph; at is UIElement part && at != main; at = VisualTreeHelper.GetParent(at)) strength *= part.Opacity;
                        most = Math.Max(most, strength); if (most > .3 && strength < .1) { vanished++; most = 0; } if (strength > .99 && whole == 0) whole = clock.ElapsedMilliseconds;
                    }
                    void Worked(object? s, DispatcherHookEventArgs e) => work++;
                    var look = new DispatcherTimer(DispatcherPriority.Send) { Interval = TimeSpan.FromMilliseconds(8) }; look.Tick += Glance; main.Dispatcher.Hooks.OperationStarted += Worked; look.Start();
                    vm.ShowMindMapsCommand.Execute(null); Pump(1600); look.Stop(); main.Dispatcher.Hooks.OperationStarted -= Worked;
                    Check(whole > 0 && vanished == 0, $"an empty dashboard's page comes in once, the {time} time (whole after {whole} ms, gone again {vanished} times)");
                    Check(work < 5000, $"and nothing is asked over and over meanwhile ({work} pieces of work)");
                    vm.ShowNotesCommand.Execute(null); Pump(900);
                }
                // Opened while the last kind is still being read.
                vm.EmptyTrash(); var ready = typeof(Scriblucent.Library.DocumentLibrary<QuizDocument, QuizViewModel>).GetProperty("IsReady")!; ready.SetValue(vm.Quizzes, false);
                var trash = main.TrashPanelControl; var nothing = (FrameworkElement)trash.FindName("EmptyStateHost"); trash.ShowAnimated(); Pump(1200);
                Check(!nothing.IsVisible && !((FrameworkElement)trash.FindName("TrashedItemsListBox")).IsVisible, "not called empty while something is still being read");
                ready.SetValue(vm.Quizzes, true); typeof(MainViewModel).GetMethod("NoteRead", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(vm, null); Pump(500);
                Check(nothing.IsVisible, "and said once all of it is read"); Press(Key.Escape, 700);
            }

            void Trash()
            {
                var panel = main.TrashPanelControl; var list = (ListBox)panel.FindName("TrashedItemsListBox"); panel.DataContext = vm;
                panel.ShowAnimated(); Pump(1200); Check(list.Items.Count == 3, $"three things are in the trash ({list.Items.Count})");
                FrameworkElement Row(int n) => (FrameworkElement)list.ItemContainerGenerator.ContainerFromIndex(n);
                Button Do(FrameworkElement row, int n) => ControlTree(row).OfType<Button>().Where(b => b.IsVisible).ElementAt(n);
                Click((RadioButton)panel.FindName("FilterQuizzesRadio"), 400); Check(list.Items.Count == 0 && ((FrameworkElement)panel.FindName("EmptyStateHost")).IsVisible, "a tab shows only its kind");
                Click((RadioButton)panel.FindName("FilterNotesRadio"), 400); Check(list.Items.Count == 3, "notes are under theirs");
                var search = (TextBox)panel.FindName("TrashSearchBox"); Click(search); input.Type(search, "lecture", 300); Check(list.Items.Count == 1, "searching finds one");
                Press(Key.Escape, 400); Check(panel.IsVisible && search.Text.Length == 0 && list.Items.Count == 3, "Escape clears the search first");
                Click(Do(Row(0), 0), 600); Check(list.Items.Count == 2 && vm.Notes.Items.Count == 5, "Restore puts it back on the dashboard");
                Asked(() => Click(Do(Row(0), 1), 100), d => { Press(Key.Enter, 500); return true; });
                Check(list.Items.Count == 2, "Enter on the red question calls it off");
                Asked(() => Click(Do(Row(0), 1), 100), d => { Click((Button)d.FindName("PrimaryButton"), 500); return true; });
                Check(Soon(() => list.Items.Count == 1), "its red button deletes for good");
                input.Modifiers = ModifierKeys.Control; Click(Row(0)); input.Modifiers = ModifierKeys.None;
                Check(((FrameworkElement)panel.FindName("TrashSelectionDock")).IsVisible, "Ctrl and a click choose"); Press(Key.Escape, 400); Check(panel.IsVisible, "Escape gives up choosing first");
                Asked(() => Click((Button)panel.FindName("EmptyTrashButton"), 100), d => { Click((Button)d.FindName("PrimaryButton"), 500); return true; });
                Check(Soon(() => vm.TrashItemCount == 0) && !((Button)panel.FindName("EmptyTrashButton")).IsEnabled, "Empty Trash empties it");
                Press(Key.Escape, 700); Check(!panel.IsVisible, "Escape closes the trash");

                var note = vm.Notes.Items.First(n => n.Title == "Exam plan"); var plan = main.NoteSchedulePanelControl; MainWindow.ShowItemSchedule(plan, vm, note); Pump(1200);
                var what = (TextBox)plan.FindName("ScheduleNoteTextBox"); Click(what); input.Type(what, "Read chapter two", 100);
                ((DatePicker)plan.FindName("ScheduleDatePicker")).SelectedDate = DateTime.Today.AddDays(3); Click((Button)plan.FindName("StageReminderButton"));
                Check(plan.ScheduleItems.Count == 1 && what.Text.Length == 0, "a reminder is added to the list");
                Click(ControlTree((FrameworkElement)plan.FindName("ScheduleItemsControl")).OfType<Button>().First(b => b.IsVisible)); Check(what.Text == "Read chapter two", "a click on it opens it to change");
                Click(what); Press(Key.End); input.Type(what, " again", 100); Click(ControlTree(plan).OfType<Button>().First(b => b.Content as string == Word("Save")), 800);
                Check(!plan.IsVisible && note.Document.Schedules.Single() is { Note: "Read chapter two again" } kept && kept.ScheduledAt.Date == DateTime.Today.AddDays(3), "Save keeps the change");
                Check(vm.CalendarPlanner.LaterRows.Any(r => r.Item.Title == "Exam plan"), "and the calendar shows it");
            }

            void Backup()
            {
                T Done<T>(Task<T> task) { Soon(() => task.IsCompleted, 20000); return task.GetAwaiter().GetResult(); }
                Directory.CreateDirectory(Path.Combine(store, "NotesMedia")); var random = new Random(5); var dots = new byte[60000]; random.NextBytes(dots); File.WriteAllBytes(Path.Combine(store, "NotesMedia", "photo.png"), dots);
                vm.Quizzes.AddOrUpdate(new QuizDocument { Title = "Cells", Questions = [new() { Question = "What does a cell do?" }] });
                var file = Path.Combine(_output, "backup.zip"); Done(vm.BackUpAsync(file).ContinueWith(t => { t.GetAwaiter().GetResult(); return true; }));
                var whole = File.ReadAllBytes(file); string Files() => string.Join(",", Directory.GetFileSystemEntries(store).Select(Path.GetFileName).Order());
                var before = Files(); var info = LibraryBackup.Read(file);
                bool Restore(BackupDamage damage, bool goOn, string picture)
                {
                    var goes = false;
                    Asked(() => goes = SettingsPanel.ConfirmRestore(main, info, damage), d => { SaveControlCapture((FrameworkElement)d.Content, $"backup-{picture}-{theme}-{language}"); Check(Says(d, damage.IsAny ? "BackupDamagedTitle" : "BackupRestoreTitle"), $"{picture}: the title fits"); if (goOn) Click(ControlTree(d).OfType<Button>().Single(b => b.IsVisible && b.Content as string == Word("BackupRestoreRest")), 500); else Press(Key.Escape, 500); return true; });
                    return goes;
                }
                bool Says(DialogWindow d, string key) => ControlTree(d).OfType<TextBlock>().Any(t => t.IsVisible && t.Text == Word(key));

                var damage = Done(vm.UnpackBackupAsync(file)); Check(!damage.IsAny && !Restore(damage, false, "whole"), "a whole one is asked about as before");
                string Unpacked() => string.Join(",", Directory.EnumerateFiles(Path.Combine(store, "Restoring"), "*", SearchOption.AllDirectories).Order().Select(f => Path.GetRelativePath(store, f) + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(f)))));
                var right = Unpacked(); vm.DropRestore(); Check(Files() == before, "called off, nothing of it is left");
                var (told, refused, harmless, unsaid) = (0, 0, 0, 0);
                for (var i = 0; i < 40; i++)
                {
                    var bytes = (byte[])whole.Clone(); bytes[random.Next(bytes.Length)] ^= 0x15; File.WriteAllBytes(file, bytes);
                    try { if (Done(vm.UnpackBackupAsync(file)).IsAny) told++; else if (Unpacked() == right) harmless++; else unsaid++; } catch (NotABackupException) { refused++; }
                }
                Check(unsaid == 0, $"one wrong byte, 40 times: told {told}, refused {refused}, harmless {harmless} (every file came out right), unsaid {unsaid}"); vm.DropRestore();
                var hurt = (byte[])whole.Clone(); hurt[hurt.AsSpan().IndexOf(dots.AsSpan(0, 64)) + 30000] ^= 1; File.WriteAllBytes(file, hurt);
                damage = Done(vm.UnpackBackupAsync(file)); Check(damage.Damaged.Single() is { Key: "BackupPictures", Value: 1 } && Restore(damage, true, "damaged"), "a damaged picture is named, and the rest can be restored"); vm.DropRestore();
                Check(Restore(new(["QuizzesDashboard"], new Dictionary<string, int> { ["NotesDashboard"] = 2, ["BackupPictures"] = 1, ["BackupOther"] = 3 }), true, "much"), "much damage fits too");
                Check(Files() == before, "and nothing is left beside the library");
            }

            void Dialogs()
            {
                bool? Name(Func<DialogWindow, bool> answer, out string text, string first = "Genetics", Func<string, bool>? valid = null)
                {
                    bool? result = null; var form = new SimpleInputDialog(Word("RenameGroup"), Word("RenameGroupPrompt"), first, Word("Rename"), valid, "Write a name") { Owner = main };
                    Asked(() => result = form.ShowDialog(), answer); text = form.InputText; return result;
                }
                var info = new ItemInfoDialog("Cells", [("Type", "Note")], [("Id", "1"), ("Characters", "812")]) { Owner = main };
                Asked(() => info.ShowDialog(), d =>
                {
                    var row = ControlTree(d).OfType<SettingRow>().Single(r => r.Details is not null); var low = d.ActualHeight; double Shown() => ((FrameworkElement)row.Details!).IsVisible ? ((FrameworkElement)row.Details!).ActualHeight : 0;
                    input.Click(row, new Point(30, 23), 700); Check(row.IsOpen && Shown() > 60, $"a click on the words Advanced details opens them ({Shown():0})"); if (row.IsOpen) input.Click(row, new Point(30, 23), 700);
                    Click(ControlTree(row).OfType<ButtonBase>().First(b => b.IsVisible), 700); Check(row.IsOpen && Shown() > 60, $"so does the arrow ({Shown():0})"); Press(Key.Escape, 600); return true;
                });
                TextBox Field(DialogWindow d) => ControlTree(d).OfType<TextBox>().First(t => t.IsVisible);
                Check(Name(d => { var field = Field(d); Check(field.IsKeyboardFocusWithin && field.SelectedText == "Genetics", "a name is ready to be typed over"); input.Type(field, "Cells", 100); Press(Key.Enter, 500); return true; }, out var typed) == true && typed == "Cells", $"Enter renames ({typed})");
                Check(Name(d => { input.Type(Field(d), "Other", 100); Press(Key.Escape, 500); return true; }, out _) == false, "Escape calls it off");
                Check(Name(d =>
                {
                    var button = ControlTree(d).OfType<Button>().First(b => b.IsDefault); var before = button.TranslatePoint(new Point(), d).Y;
                    Press(Key.Back, 100); Press(Key.Enter, 500); Check(d.IsVisible && button.TranslatePoint(new Point(), d).Y > before, "nothing written: it says so and makes room for it");
                    input.Type(Field(d), "Named", 100); Press(Key.Enter, 500); return true;
                }, out typed, valid: text => !string.IsNullOrWhiteSpace(text)) == true && typed == "Named", "then a name is taken");

                ModernDialogResult Ask(ModernDialogTone tone, Func<DialogWindow, bool> answer)
                { var got = ModernDialogResult.Cancel; Asked(() => got = ModernDialog.Show(main, "Title", "A few words.", tone, "Yes", Word("Cancel"), "Other"), answer); return got; }
                Check(Ask(ModernDialogTone.Question, d => { Press(Key.Enter, 500); return true; }) == ModernDialogResult.Primary, "Enter answers a question with its main button");
                Check(Ask(ModernDialogTone.Danger, d => { Press(Key.Enter, 500); return true; }) == ModernDialogResult.Cancel, "and calls off a dangerous one");
                Check(Ask(ModernDialogTone.Question, d => { Press(Key.Escape, 500); return true; }) == ModernDialogResult.Cancel, "Escape calls off");
                Check(Ask(ModernDialogTone.Question, d => { Press(Key.Tab); Press(Key.Tab); Press(Key.Enter, 500); return true; }) != ModernDialogResult.Primary, "Tab goes to the other buttons");
                Check(Ask(ModernDialogTone.Question, d => { Click((Button)d.FindName("SecondaryButton"), 500); return true; }) == ModernDialogResult.Secondary, "the middle one is its own answer");

                var options = new QuizStartOptionsDialog(0, 60, false, false, false, false) { Owner = main }; bool? done = null;
                Asked(() => done = options.ShowDialog(), d => { Click((CheckBox)d.FindName("ShuffleQuestionsCheckBox")); Click((CheckBox)d.FindName("ExamModeCheckBox")); Click((CheckBox)d.FindName("ShowAnswersCheckBox")); SaveControlCapture((FrameworkElement)d.Content, $"quiz-options-{theme}"); Click(ControlTree(d).OfType<Button>().First(b => b.IsDefault), 500); return true; });
                Check(done == true && options.ShuffleQuestions && options.ExamMode && options.ShowAnswers && options.PassingScorePercent == 60, "quiz options are switches, and are taken");

                var many = new BulkRenameDialog([.. vm.Notes.Items.Select(n => new RenameTarget(n.Document.Id, n.Title))]) { Owner = main };
                Asked(() => done = many.ShowDialog(), d => { ((ComboBox)d.FindName("ModeBox")).SelectedIndex = (int)BulkRenameMode.Affixes; Pump(300); var prefix = (TextBox)d.FindName("PrefixBox"); Click(prefix); input.Type(prefix, "New ", 700); Click((Button)d.FindName("ApplyButton"), 500); return true; });
                Check(done == true, "renaming many");

                var table = new InsertTableDialog(3, 3) { Owner = main }; Asked(() => done = table.ShowDialog(), d => { Press(Key.Enter, 500); return true; }); Check(done == true, "Enter inserts a table");
            }

            void Dashboard()
            {
                var cards = ControlTree(page).OfType<CollectionSelectionFrame>().Where(f => f.IsVisible).ToArray(); Check(cards.Length > 0, "cards are shown");
                CardActions Actions(FrameworkElement on) => ControlTree(on).OfType<CardActions>().First(a => !a.StartsWithMore);
                var group = (FrameworkElement)page.FindName("GroupsItemsControl"); var heading = ControlTree(group).OfType<CardActions>().First(a => a.StartsWithMore);
                // A favourite from the card itself.
                var card = cards.First(c => c.TranslatePoint(new Point(), main).Y > group.TranslatePoint(new Point(), main).Y); var model = (NoteCardViewModel)card.DataContext;
                Check(Actions(card).Children.OfType<Button>().First().Opacity == 0, "a card's star is away"); input.Move(card, new Point(60, 60)); Pump(400);
                var star = Actions(card).Children.OfType<Button>().First(b => b.IsVisible); Check(star.Opacity > .95, "and comes with the pointer");
                Click(star, 500); Check(model.IsPinned, "a click on it makes a favourite and opens nothing"); Check(service.Window is null, "no editor opened");
                input.Leave(); Pump(500);
                // The month opens under the week, or the calendar stands beside in a wide window.
                var shape = (Button)page.FindName("CalendarShapeButton"); var tall = ((FrameworkElement)page.FindName("CalendarSectionBody")).ActualHeight; Click(shape, 900);
                Check(((FrameworkElement)page.FindName("CalendarSectionBody")).ActualHeight > tall + 100, "Month shows the whole month"); Click(shape, 900);
                // Its heading's menu hides it, Sections brings it back.
                var calendar = (SectionHeading)page.FindName("CalendarHeading"); input.Move(calendar, new Point(60, 18)); Pump(300);
                Click(ControlTree(calendar).OfType<CardActions>().First().Children.OfType<Button>().First(), 450); Choose(Word("HideSection")); Pump(600);
                Check(!vm.IsCalendarSectionVisible && !calendar.IsVisible, "Hide takes the calendar away"); Click((Button)main.FindName("DashboardSectionsButton"), 450); Choose(Word("CalendarSection")); Pump(600);
                Check(vm.IsCalendarSectionVisible, "Sections brings it back"); Press(Key.Escape, 300);
                // Sorting is a menu.
                var before = vm.ActiveSortButtonText; Click((Button)main.FindName("SortNotesButton"), 450);
                var others = PresentationSource.CurrentSources.OfType<System.Windows.Interop.HwndSource>().Where(s => s.RootVisual is not null).SelectMany(s => ControlTree(s.RootVisual)).OfType<MenuItem>().Where(i => i.IsVisible && i.IsEnabled).ToArray();
                Check(others.Length > 3, $"Sort offers its orders ({others.Length})"); if (others.Length > 1) Click(others[^1], 600); Check(vm.ActiveSortButtonText != before, $"another order is used ({vm.ActiveSortButtonText})");
                // Folding a group.
                var fold = ControlTree(group).OfType<SectionHeading>().First(); Click(ControlTree(fold).OfType<Button>().First(), 600); Check(!fold.IsExpanded, "its arrow folds a group"); Click(ControlTree(fold).OfType<Button>().First(), 600); Check(fold.IsExpanded, "and another opens it");
                // Searching.
                var search = (TextBox)main.FindName("TopSearchTextBox"); Click((Button)main.FindName("TopSearchButton"), 500); search.Focus(); input.Type(search, "Mendel", 900);
                Check(vm.Notes.Groups.Count == 1 && vm.Notes.Groups[0].Items.Count == 1 && !vm.Notes.View.Cast<object>().Any(), "searching leaves what was found"); search.Clear(); Pump(700);
                // A new note in a group, from its "+".
                heading = ControlTree(group).OfType<CardActions>().First(a => a.StartsWithMore); input.Move(heading, new Point(10, 10)); Pump(400); var ids = vm.Notes.Items.Select(n => n.Document.Id).ToHashSet();
                Click(heading.Children.OfType<Button>().Last(), 1500); Check(Soon(() => vm.Notes.Items.Count == ids.Count + 1, 6000), "+ on a group makes a note");
                Check(vm.Notes.Items.FirstOrDefault(n => !ids.Contains(n.Document.Id))?.Document.GroupId == genetics, "in that group"); Check(service.Window is not null, "and opens it");
            }

            // To the trash without a question, and back by the message's Undo, on every dashboard.
            void Undo()
            {
                var notice = (TrashedNotice)main.FindName("TrashedNotice"); var undo = (Button)notice.FindName("UndoButton"); string Told() => ((TextBlock)notice.FindName("What")).Text;
                bool Asks() => _app.Windows.OfType<ModernMessageDialog>().Any(w => w.IsVisible);
                foreach (var title in new[] { "Alpha", "Beta" })
                {
                    vm.FlashcardSets.CommitFromEditor(new FlashcardSetDocument { Title = title, Cards = [new FlashcardItem { Question = "Q", Answer = "A" }] });
                    vm.Quizzes.CommitFromEditor(new QuizDocument { Title = title }); vm.MindMaps.CommitFromEditor(new MindMapDocument { Title = title, Root = new MindMapNode { Text = title } });
                }
                foreach (var (name, show) in new (string, System.Windows.Input.ICommand)[] { ("Notes", vm.ShowNotesCommand), ("Flashcards", vm.ShowFlashcardsCommand), ("Quizzes", vm.ShowQuizzesCommand), ("MindMaps", vm.ShowMindMapsCommand) })
                {
                    show.Execute(null); WaitLoading(() => vm.ActiveDashboard == name && vm.IsActiveDashboardReady && layer.Visibility == Visibility.Collapsed, 30000); Pump(900);
                    var kind = vm.ActiveKind; int Held() => vm.LibraryOf(kind)?.Items.Count ?? vm.Notes.Items.Count;
                    CollectionSelectionFrame[] Cards() => ControlTree((FrameworkElement)main.Content).OfType<CollectionSelectionFrame>().Where(f => f.IsVisible && f.IsHitTestVisible && f.ActualHeight > 100).GroupBy(f => f.DataContext).Select(g => g.Last()).ToArray();
                    var held = Held(); var card = Cards()[^1]; var called = card.SelectionLabel;
                    card.Focus(); Press(Key.Delete, 1200);
                    Check(!Asks() && Held() == held - 1 && notice.IsVisible && Told() == called, $"{name}: Delete asks nothing, and says what went ('{Told()}')"); SaveControlCapture((FrameworkElement)main.Content, $"undo-{name}-{theme}");
                    Click(undo, 1200); Check(Held() == held && !notice.IsVisible, "  its Undo brings it back, and the message goes");
                    // Several, with the selection's own bar in sight.
                    foreach (var each in Cards().TakeLast(2)) { input.Modifiers = ModifierKeys.Control; input.Key(each, Key.Space, 200); input.Modifiers = ModifierKeys.None; if (!vm.DashboardSelection.Contains(IdOf(each))) vm.DashboardSelection.Toggle(IdOf(each)); }
                    Pump(500); Check(vm.DashboardSelection.Count == 2, $"  two chosen ({vm.DashboardSelection.Count})"); Cards()[^1].Focus(); Press(Key.Delete, 1500);
                    Check(!Asks() && Held() == held - 2 && notice.IsVisible && Told().StartsWith("2 "), $"  two at once ('{Told()}')"); Click(undo, 1500); Check(Held() == held, "  both come back"); vm.DashboardSelection.End(); Pump(400);
                    // Something else done: the message no longer has anything to take back.
                    Cards()[^1].Focus(); Press(Key.Delete, 1200); var gone = notice.IsVisible; vm.LibraryOf(kind).Undo(); Pump(600); Check(gone && !notice.IsVisible && Held() == held, "  Ctrl+Z's own way back takes the message along");
                }
                // By itself after a while, but not from under the pointer.
                ((Scriblucent.Library.IDocumentLibrary)vm.MindMaps).RequestDelete(vm.MindMaps.Items[0]); Until(() => notice.IsVisible && notice.Opacity > .99, "nothing told"); input.Move(undo, Middle(undo)); Pump((int)TrashedNotice.Stays.TotalMilliseconds + 600);
                Check(notice.IsVisible, "pointed at, it stays"); input.Move((FrameworkElement)main.Content, new Point(400, 300)); Check(Soon(() => !notice.IsVisible, (int)TrashedNotice.Stays.TotalMilliseconds + 1500), "left alone, it goes by itself");
                static Point Middle(FrameworkElement on) => new(on.ActualWidth / 2, on.ActualHeight / 2);
                static Guid IdOf(CollectionSelectionFrame on) => on.DataContext is NoteCardViewModel note ? note.Document.Id : ((Scriblucent.Library.ILibraryItem)on.DataContext).Document.Id;
            }

            // Ctrl+K: any document, by its name or by what is in it.
            void GoTo()
            {
                var set = new FlashcardSetDocument { Title = "Cell words", Cards = [new FlashcardItem { Question = "Powerhouse?", Answer = "Mitochondrion" }] }; vm.FlashcardSets.CommitFromEditor(set);
                var quiz = new QuizDocument { Title = "Cell quiz" }; vm.Quizzes.CommitFromEditor(quiz); var map = new MindMapDocument { Title = "Cell map", Root = new MindMapNode { Text = "Cell" } }; vm.MindMaps.CommitFromEditor(map); Pump(500);
                void CtrlK(FrameworkElement on, Func<PageSearchDialog, bool> then) => Asked(() => { input.Modifiers = ModifierKeys.Control; input.Key(on, Key.K, 0); input.Modifiers = ModifierKeys.None; Pump(300); }, d => { input.Modifiers = ModifierKeys.None; return then((PageSearchDialog)d); });
                static ListBox List(PageSearchDialog d) => (ListBox)d.FindName("Places"); static TextBox Box(PageSearchDialog d) => (TextBox)d.FindName("SearchBox");
                static string Listed(PageSearchDialog d) => string.Join(", ", List(d).Items.OfType<PageMoveDestination>().Select(p => p.Title));
                bool Open(Guid id) => service.Window?.Sessions.Any(s => s.Key.Id == id) == true; Guid? Front() => (typeof(EditorWorkspaceWindow).GetField("_activeSession", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(service.Window) as EditorSession)?.Key.Id;
                CtrlK(main, d =>
                {
                    Check(Box(d).IsKeyboardFocused && List(d).Items.Count == vm.Notes.Items.Count + 3, $"Ctrl+K lists everything there is ({List(d).Items.Count})"); SaveControlCapture((FrameworkElement)d.Content, $"goto-{theme}");
                    input.Type(Box(d), "cell", 500); Check(Listed(d).Contains("Cell map") && Listed(d).Contains("Cell quiz") && Listed(d).Contains("Cell words") && Listed(d).Contains("The cell cycle"), "of every kind: " + Listed(d)); SaveControlCapture((FrameworkElement)d.Content, $"goto-typed-{theme}");
                    Press(Key.Escape, 500); return true;
                });
                Check(service.Window is null, "Escape opens nothing");
                CtrlK(main, d => { input.Type(Box(d), "mitochondrion", 900); Check(Listed(d) == "Cell words", "found by what is in it: " + Listed(d)); Check(((PageMoveDestination)List(d).Items[0]!).Path.EndsWith(Word("GoToFoundInside")), "and said so"); Press(Key.Enter, 600); return true; });
                Pump(1500); Check(Open(set.Id) && Front() == set.Id, "Enter opens it"); main.Activate(); Pump(400);
                CtrlK(main, d => { input.Type(Box(d), "cell", 500); Press(Key.Down); var second = (PageMoveDestination)List(d).SelectedItem; Check(List(d).SelectedIndex == 1, "the arrows go through them"); Press(Key.Up); input.Type(Box(d), " quiz", 500);
                    input.Modifiers = ModifierKeys.Control; Press(Key.Enter, 600); input.Modifiers = ModifierKeys.None; return true; });
                Pump(1500); Check(Open(quiz.Id) && Front() == set.Id, "Ctrl+Enter opens it behind");
                // From the editors' window, by a click; and nothing found is said.
                service.Window!.Activate(); Pump(500);
                CtrlK((FrameworkElement)service.Window!.Content, d => { Check(ReferenceEquals(d.Owner, service.Window), "Ctrl+K in the editors' window asks over it"); input.Type(Box(d), "zzzz", 900); Check(((TextBlock)d.FindName("NothingFound")).IsVisible && List(d).Items.Count == 0, "nothing found is said");
                    Box(d).Clear(); input.Type(Box(d), "cell map", 500); Click((FrameworkElement)List(d).ItemContainerGenerator.ContainerFromIndex(0), 600); return true; });
                Pump(1500); Check(Front() == map.Id, $"a click opens it in front ({service.Window.Sessions.FirstOrDefault(s => s.Key.Id == Front())?.Editor.WorkspaceTitle}; open: {string.Join(", ", service.Window.Sessions.Select(s => s.Editor.WorkspaceTitle))})");
                // Under a panel that covers the dashboard, nothing.
                main.Activate(); Click((FrameworkElement)main.FindName("SidebarSettingsButton"), 1200); input.Modifiers = ModifierKeys.Control; input.Key(main, Key.K, 700); input.Modifiers = ModifierKeys.None;
                Check(!_app.Windows.OfType<PageSearchDialog>().Any(), "settings open, Ctrl+K does nothing");
            }

            void Recent()
            {
                var card = ControlTree((FrameworkElement)page.FindName("RecentStrip")).OfType<Button>().ElementAt(1); var note = (NoteCardViewModel)card.DataContext;
                Check(service.Window is null, "no editor is open"); Click(card, 1500);
                Check(Soon(() => service.Window?.Sessions.Count == 1), "a click on a recent card opens one document");
                Check(service.Window?.Sessions.SingleOrDefault()?.Key.Id == note.Document.Id, $"the one clicked ({note.Title})");
            }

            void Study()
            {
                var set = new FlashcardSetDocument { Title = "Cells", Cards = [.. Enumerable.Range(1, 8).Select(n => new FlashcardItem { Question = "Question " + n, Answer = "Answer " + n })] };
                bool? saved = null; vm.FlashcardSets.CommitFromEditor(set, r => saved = r); vm.FlashcardSets.FinishSaving(TimeSpan.FromSeconds(10)); Require(saved == true, "fixture");
                service.OpenFlashcards(set); var window = service.Window!; Pump(1200); var session = window.Sessions.Single(); var content = session.Content; var editor = (FlashcardsPreviewWindow)session.Editor;
                T Part<T>(string name) where T : FrameworkElement => (T)content.FindName(name);
                bool Turned() => (bool)typeof(FlashcardsPreviewWindow).GetProperty("IsStudyCardTurned", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(editor)!;
                int Graded(FlashcardReviewGrade grade) => ((Dictionary<FlashcardReviewGrade, int>)typeof(FlashcardsPreviewWindow).GetField("_sessionGradeCounts", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(editor)!).GetValueOrDefault(grade);
                string Where() => (Keyboard.FocusedElement as FrameworkElement) is { } on ? on.GetType().Name + " " + on.Name : "nothing";
                Click(Part<Button>("StartStudyModeButton"), 1200); Check(Part<FrameworkElement>("StudyModeCard").IsVisible, "Study begins"); Console.WriteLine("  the keyboard is on " + Where());
                var grades = new[] { FlashcardReviewGrade.Again, FlashcardReviewGrade.Hard, FlashcardReviewGrade.Good, FlashcardReviewGrade.Easy };
                for (var n = 0; n < 4; n++)
                {
                    Press(Key.Space, 900); Check(Turned(), $"Space turns card {n + 1}"); if (!Turned()) Click(Part<Button>("StudyModeTurnButton"), 900);
                    var before = Graded(grades[n]); Press(Key.D1 + n, 1200); Check(Graded(grades[n]) == before + 1 && !Turned(), $"the key {n + 1} grades it and brings the next");
                    if (Turned()) Click(Part<Button>("StudyModeGoodButton"), 1200);
                }
                foreach (var (by, turn) in new (string, Action)[] { ("the button", () => Click(Part<Button>("StudyModeTurnButton"), 900)), ("a click on the card", () => input.Click(Part<FrameworkElement>("StudyModeCard"), new Point(60, 90), 900)) })
                {
                    turn(); Check(Turned(), "turned by " + by); Console.WriteLine("  the keyboard is on " + Where());
                    var before = Graded(FlashcardReviewGrade.Easy); Press(Key.NumPad4, 1200); Check(Graded(FlashcardReviewGrade.Easy) == before + 1, "then the number pad's 4 grades it");
                }
                Click(Part<Button>("StudyModeTurnButton"), 900); var good = Graded(FlashcardReviewGrade.Good); Click(Part<Button>("StudyModeGoodButton"), 1200); Check(Graded(FlashcardReviewGrade.Good) == good + 1, "the button Good grades too");
                // Every answer is kept, a line each.
                var given = grades.Sum(Graded); vm.StudyLog.Finish(TimeSpan.FromSeconds(5)); var lines = File.ReadAllLines(Path.Combine(store, StudyLog.FileName));
                Check(lines.Length == given && lines.All(line => line.Contains(set.Id.ToString("N"))), $"every answer is written down ({lines.Length} of {given})");
                Check(vm.StudyLog.Answers(set.Id) is { } answers && answers.Count == given && answers.Count(answer => !answer.Known) == Graded(FlashcardReviewGrade.Again) && answers.Count(answer => answer.Kind == StudiedAs.First) == answers.Select(answer => answer.Card).Distinct().Count(), "each card's first answer is told from the later ones");
                var look = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) }; var looked = false;
                look.Tick += (_, _) =>
                {
                    if (_app.Windows.OfType<FlashcardStatisticsWindow>().FirstOrDefault(w => w.IsLoaded) is not { } d) return;
                    look.Stop(); looked = true; Pump(900);
                    var words = string.Join(" / ", ControlTree((Visual)d.Content).OfType<TextBlock>().Where(t => t.IsVisible).Select(t => t.Text));
                    Check(words.Contains(Word("StatisticsLately")) && words.Contains(LocalizationService.Count("StudyStreak", 1)), "Statistics shows it: " + words[..Math.Min(170, words.Length)]);
                    SaveControlCapture((FrameworkElement)d.Content, $"statistics-studied-{theme}"); d.Close();
                };
                look.Start(); typeof(FlashcardsPreviewWindow).GetMethod("OpenStatistics", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(editor, null); look.Stop(); Check(looked, "Statistics opened");
            }

            // The keys while studying and in a quiz, wherever the last click left the keyboard.
            void StudyKeys()
            {
                var set = new FlashcardSetDocument { Title = "Cells", Cards = [.. Enumerable.Range(1, 8).Select(n => new FlashcardItem { Question = "Question " + n, Answer = "Answer " + n })] };
                vm.FlashcardSets.CommitFromEditor(set, _ => { }); vm.FlashcardSets.FinishSaving(TimeSpan.FromSeconds(10));
                service.OpenFlashcards(set); var window = service.Window!; window.Activate(); Pump(1000);
                var session = window.Sessions.Single(); var content = session.Content; var editor = (FlashcardsPreviewWindow)session.Editor;
                T Part<T>(string name) where T : FrameworkElement => (T)content.FindName(name);
                bool Turned() => (bool)typeof(FlashcardsPreviewWindow).GetProperty("IsStudyCardTurned", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(editor)!;
                string Where() => Keyboard.FocusedElement is FrameworkElement on ? on.GetType().Name + " " + on.Name : "nothing";
                void Menu(string key) { Click(Part<Button>("MoreMenuButton"), 500); Choose(Word(key)); Pump(700); }
                void Tab(int n) => input.Click(ControlTree(window).OfType<TabItem>().ElementAt(n), new Point(40, 12), 800);
                void Keys(string after)
                {
                    var on = Where(); if (Turned()) Click(Part<Button>("StudyModeAgainButton"), 700);
                    Press(Key.Space, 600); var turned = Turned(); if (!turned) Click(Part<Button>("StudyModeTurnButton"), 600);
                    Press(Key.D1, 700); var graded = !Turned(); if (!graded) Click(Part<Button>("StudyModeAgainButton"), 700);
                    Check(turned && graded, $"{after}: Space turns and 1 grades (the keyboard on {on})");
                }
                Click(Part<Button>("StartStudyModeButton"), 1000); Keys("begun");
                Click(Part<Button>("MoreMenuButton"), 500); Press(Key.Down, 200); Press(Key.Space, 400); Check(!Turned() || Where().StartsWith("MenuItem"), "keys in an open menu are the menu's"); Press(Key.Escape, 500); Keys("a menu closed");
                Menu("FlashcardCramStart"); Press(Key.Escape, 400); Keys("practice switched on");
                Press(Key.F11, 900); Keys("full screen"); Press(Key.F11, 900); Keys("and back");
                Tab(0); Keys("its tab clicked");
                Click(Part<DocumentBar>("Bar").TitleBox, 300); var title = Part<DocumentBar>("Bar").TitleBox.Text; Press(Key.Space, 300); Check(!Turned(), "Space in the title is the title's");
                input.Click(Part<FrameworkElement>("StudyModeCard"), new Point(300, 40), 700); Keys("the title, then the card clicked");
                service.OpenNote(vm.Notes.Items.First()); Pump(1800); Tab(0); Keys("another tab and back");
                Click(Part<Button>("ExitStudyModeButton"), 700); Click(Part<Button>("MoreMenuButton"), 500); var begun = false;
                // Statistics is a window the app waits in: its own button is pressed from a timer.
                var press = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
                press.Tick += (_, _) =>
                {
                    if (_app.Windows.OfType<FlashcardStatisticsWindow>().FirstOrDefault(w => w.IsLoaded) is not { } figures) return;
                    press.Stop(); Pump(900);
                    if (ControlTree(figures).OfType<Button>().FirstOrDefault(b => b.IsVisible && ControlTree(b).OfType<IconLabel>().Any(l => l.Text == Word("StudyModeStart"))) is { } study) { begun = true; input.Click(study, new Point(24, study.ActualHeight / 2), 300); }
                    else figures.Close();
                };
                press.Start(); Choose(Word("FlashcardStatistics")); Pump(1200); press.Stop();
                Check(begun, "Statistics offers to study"); Keys("begun from Statistics");

                QuizQuestion Question(string text) => new() { Question = text, Type = QuizQuestionType.SingleChoice, Options = [new() { Text = "Right", IsCorrect = true }, new() { Text = "Wrong" }] };
                var quiz = new QuizDocument { Title = "Cells", Questions = [Question("First?"), Question("Second?"), Question("Third?")] };
                vm.Quizzes.CommitFromEditor(quiz, _ => { }); vm.Quizzes.FinishSaving(TimeSpan.FromSeconds(10)); service.OpenQuiz(quiz); Pump(900);
                content = window.Sessions.Single(x => x.Key.Id == quiz.Id).Content; Click(Part<Button>("StartQuizButton"), 900);
                var taking = (QuizTaking)Part<Border>("TakingHost").Child;
                int Question_() => (int)typeof(QuizTaking).GetField("_current", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(taking)!;
                bool Chosen(int n) => ((ItemsControl)taking.FindName("OptionsList")).Items.OfType<QuizTakingOption>().ElementAt(n).IsSelected;
                Click(ControlTree((FrameworkElement)taking.FindName("OptionsList")).OfType<Button>().First(), 300); Press(Key.D2, 300); Check(Chosen(1), $"a quiz: 2 chooses after a click on the first answer (the keyboard on {Where()})");
                Press(Key.Enter, 700); Check(Question_() == 1, "and Enter goes on");
                Tab(2); Press(Key.D1, 300); Check(Chosen(0), $"its tab clicked, 1 chooses (the keyboard on {Where()})"); Press(Key.Enter, 700); Check(Question_() == 2, "and Enter goes on");
            }

            void Quiz()
            {
                QuizQuestion Question(string text) => new() { Question = text, Type = QuizQuestionType.SingleChoice, Options = [new() { Text = "Right", IsCorrect = true }, new() { Text = "Wrong" }] };
                var quiz = new QuizDocument { Title = "Cells", Questions = [Question("First?"), Question("Second?"), Question("Third?")] };
                bool? saved = null; vm.Quizzes.CommitFromEditor(quiz, r => saved = r); vm.Quizzes.FinishSaving(TimeSpan.FromSeconds(10)); Require(saved == true, "fixture");
                service.OpenQuiz(quiz); var window = service.Window!; Pump(900); var session = window.Sessions.Single(); var content = session.Content; var editor = (QuizPreviewWindow)session.Editor;
                T Part<T>(string name) where T : FrameworkElement => (T)content.FindName(name);
                QuizTaking? Taking() => Part<Border>("TakingHost").Child as QuizTaking;
                void Pick(int n) => Click(ControlTree((FrameworkElement)Taking()!.FindName("OptionsList")).OfType<Button>().ElementAt(n), 350);
                Check(!editor.IsEditMode, "a quiz with questions opens to be answered"); Click(Part<Button>("StartQuizButton"), 900); Check(Taking() is not null, "Start begins it in the tab");
                Pick(0); Press(Key.Right, 400); Click((Button)Taking()!.FindName("NextButton"), 400); Click(Part<Button>("ExitQuizButton"), 900);
                Check(Taking() is null && Part<Button>("StartQuizButton").IsVisible, "Exit goes back to the questions");
                Check(Soon(() => vm.Quizzes.Items.Single().Document.ProgressSession is not null, 4000), "what was answered is kept");
                Asked(() => Click(Part<Button>("StartQuizButton"), 100), d => { Press(Key.Enter, 600); return true; }); Pump(900);
                Check(Taking() is { } on && on.CaptureProgress() is { } progress && JsonSerializer.Serialize(progress).Length > 20, "Enter goes on with it");
                for (var n = 0; n < 6 && Taking() is { ShowsResults: false }; n++)
                {
                    var next = (Button)Taking()!.FindName("NextButton"); if (n > 0) Pick(n % 2);
                    var finishing = next.Content is not string text || text != Word("Next");
                    if (_app.Windows.OfType<DialogWindow>().Any()) break;
                    var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(200) }; timer.Tick += (_, _) => { if (_app.Windows.OfType<ModernMessageDialog>().FirstOrDefault(w => w.IsVisible && w.IsLoaded) is { } ask) { timer.Stop(); Pump(500); Click((Button)ask.FindName("PrimaryButton"), 400); } };
                    timer.Start(); Click(next, 700); timer.Stop();
                }
                Check(Soon(() => Taking()?.ShowsResults == true, 2000), "it ends with its results"); Pump(2500);
                Check(vm.Quizzes.Items.Single().Document.Attempts.Count == 1 || Soon(() => vm.Quizzes.Items.Single().Document.Attempts.Count == 1, 4000), "the attempt is recorded");
                Click(Part<Button>("ExitQuizButton"), 900); Check(Taking() is null, "Exit leaves the results without asking");

                quiz = vm.Quizzes.Items.Single().Document; Click(Part<Button>("ModeToggleButton"), 700); Check(editor.IsEditMode, "Edit edits");
                var title = Part<TextBox>("TitleTextBox"); Click(title); Press(Key.End); input.Type(title, " 1", 100); Press(Key.Enter, 300); Check(title.Text == "Cells 1" && editor.IsEditMode && Taking() is null, "keys in a field stay in the field");
                Check(Soon(() => Disk().Contains("Cells 1"), 6000), "and are saved");
            }

            // A set made from a messy note by the real model on this computer (the smaller one).
            void MadeByAi(string what)
            {
                var lab = File.ReadAllText($"Scriblucent.Tests/TestData/Study/{what}.txt").Replace("\r", "").Split("\n=====\n"); Scriblucent.Services.AI.StudyRun.NextSeed = () => uint.Parse(lab[0]);
                var note = vm.Notes.Items.Single(n => n.Title == "Exam plan"); note.Document.Content = ScribDoc.Serialize(ScribDoc.FromPlainText(lab[1]));
                service.OpenNote(note); var window = service.Window!; window.Width = 1300; window.Height = 860;
                var noteTab = window.Sessions.Single(); var written = (NoteEditorWindow)noteTab.Editor; Until(() => written.WebEditorDocumentReady, "The note did not open."); Pump(900);
                var convert = (Button)noteTab.Content.FindName("ConvertMenuButton"); string Label() => ((IconLabel)noteTab.Content.FindName("ConvertLabel")).Text;
                // Pictures hold the window up, so there are none while its smoothness is measured (real screen only).
                var measures = Environment.GetEnvironmentVariable("SCRIBLUCENT_MEASURE") == "1";
                void Shot(string name) { if (measures) return; Pump(80); SaveControlCapture((FrameworkElement)window.Content, $"{part}-{name}-{theme}-{language}"); }
                var model = Scriblucent.Services.AI.AiModel.Find(Environment.GetEnvironmentVariable("SCRIBLUCENT_AI_MODEL")) ?? Scriblucent.Services.AI.AiModel.Faster;
                Check(Label() == Word("Convert"), "the note offers Convert"); Click(convert, 500); Shot("menu");
                if (Scriblucent.Services.AI.AiModel.Find(AppSettingsService.Load().AiModelKey) is null) AppSettingsService.Save(Set(AppSettingsService.Load(), s => s.AiModelKey = model.Key));
                static AppSettings Set(AppSettings all, Action<AppSettings> change) { change(all); return all; }
                // A graphics card that is not in this computer: another does it, and the line says so.
                var absent = Environment.GetEnvironmentVariable("SCRIBLUCENT_AI_RUNS_ON"); if (absent is not null) AppSettingsService.Save(Set(AppSettingsService.Load(), s => s.AiRunsOn = absent));
                // How long the window does not answer, from the click to the last card.
                var beat = Stopwatch.StartNew(); double longest = 0; var beats = new DispatcherTimer(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(5) }; var pauses = new List<string>(); Stopwatch? all = null; IStudySetEditor editor = null!;
                beats.Tick += (_, _) => { var gap = beat.Elapsed.TotalMilliseconds; beat.Restart(); longest = Math.Max(longest, gap); if (gap > 30) pauses.Add($"{gap:0} at {all!.Elapsed.TotalSeconds:0.0}s/{Count()}"); };
                Choose(Word(what switch { "cards" => "InfoTypeFlashcards", "quiz" => "InfoTypeQuiz", _ => "InfoTypeMindMap" }));
                Check(Soon(() => window.Sessions.Count == 2), "the set opens at once"); var tab = window.Sessions.Last(); editor = (IStudySetEditor)tab.Editor; var line = editor.Line; all = Stopwatch.StartNew(); Pump(700); beat.Restart(); beats.Start();
                Scriblucent.Services.AI.StudyRun Run() => (Scriblucent.Services.AI.StudyRun)typeof(AiLine).GetField("_run", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(line)!;
                // Every picture shown in the half second after something came, while nothing else moves.
                var arrivals = new List<double>(); var between = new List<double>(); var waits = new List<string>(); var times = 0; var came = double.MinValue; var shownAt = TimeSpan.Zero; var steady = Stopwatch.StartNew();
                void Arrived() { if (tab.Content.IsVisible) { came = steady.Elapsed.TotalMilliseconds; times++; waits.Add("|"); } }
                var parts = tab.Content.FindName("MapCanvas") as Canvas; var cardsOf = tab.Content.FindName("FlashcardsItemsControl") ?? tab.Content.FindName("QuestionsItemsControl"); var moved0 = false;
                // Something in sight is on its way in.
                bool Moving()
                {
                    static bool On(FrameworkElement? x) => x is { Opacity: > .001 and < .999 };
                    if (parts is not null) { var view = (ScrollViewer)tab.Content.FindName("MapScrollViewer"); return parts.Children.OfType<Border>().Any(b => On(b) && Canvas.GetTop(b) < view.VerticalOffset + view.ViewportHeight); }
                    var list = (ItemsControl)cardsOf!; return Enumerable.Range(0, list.Items.Count).Any(i => On(list.ItemContainerGenerator.ContainerFromIndex(i) as FrameworkElement));
                }
                void Picture(object? sender, EventArgs e)
                {
                    var time = ((RenderingEventArgs)e).RenderingTime; if (time == shownAt) return; var gap = (time - shownAt).TotalMilliseconds; shownAt = time;
                    var since = steady.Elapsed.TotalMilliseconds - came; var moving = Moving(); (moving, moved0) = (moving && moved0, moving); if (times == 0 || !moving) { if (tab.Content.IsVisible && shownAt != TimeSpan.Zero && gap < 1000) between.Add(gap); return; } arrivals.Add(gap); if (gap > 9) waits.Add($"{gap:0}@{since:0}");
                }
                if (measures) { Run().ItemsCame += _ => Arrived(); Run().BranchCame += _ => Arrived(); CompositionTarget.Rendering += Picture; }
                string Says() => ((TextBlock)typeof(SetLine).GetField("_what", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(line)!).Text;
                Button Of(string field) => (Button)typeof(AiLine).GetField(field, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(line)!;
                int Count() => editor switch { FlashcardsPreviewWindow cards => cards.ToDocument().Cards.Count, QuizPreviewWindow quiz => quiz.ToDocument().Questions.Count, MindMapPreviewWindow map => map.ToDocument(captureLayout: false).Root.Children.Count, _ => 0 };
                Check(tab.Content.IsVisible && line.IsVisible && Math.Abs(line.ActualHeight - 44) < .5, $"in front, with its line ({line.ActualHeight:0} high): '{Says()}'"); Check(Of("_stop").IsVisible && !Of("_again").IsVisible && !Of("_close").IsVisible, "which offers only Stop");
                Shot("begun"); Check(!Disk().Contains(line.Set.ToString()), "an empty set is not saved");
                Until(() => Count() > 0 || !Run().IsRunning, "Nothing came.", 60000); var first = all.Elapsed.TotalSeconds; Pump(350);
                var more = ((TextBlock)typeof(SetLine).GetField("_more", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(line)!).Text;
                Check(absent is null ? more == "" : more == string.Format(Word("AiOtherCardFormat"), absent, Scriblucent.Services.AI.AiComputer.Cards[0].Name), $"about the graphics card it says '{more}'");
                FrameworkElement? Stands() => editor is MindMapPreviewWindow ? ((Canvas)tab.Content.FindName("MapCanvas")).Children.OfType<Border>().First(b => (b.Tag as MindMapNode)?.Text == ((MindMapPreviewWindow)editor).ToDocument(captureLayout: false).Root.Children[0].Text)
                    : ((ItemsControl)tab.Content.FindName(editor is FlashcardsPreviewWindow ? "FlashcardsItemsControl" : "QuestionsItemsControl")).ItemContainerGenerator.ContainerFromIndex(0) as FrameworkElement;
                Point At() => Stands()?.TranslatePoint(new Point(), tab.Content) ?? new Point(-1, -1);
                // Pictures shown a second while the list is scrolled, and the longest wait for one.
                string Scrolling()
                {
                    var view = ControlTree(tab.Content).OfType<ScrollViewer>().Where(v => v.IsVisible && v.ScrollableHeight > 100).MaxBy(v => v.ViewportHeight); if (view is null) return "nothing to scroll";
                    var gaps = new List<double>(); var last = TimeSpan.Zero; var clock = Stopwatch.StartNew(); var from = view.VerticalOffset;
                    void Tick(object? sender, EventArgs e)
                    {
                        var time = ((RenderingEventArgs)e).RenderingTime; if (time == last) return;
                        if (last != TimeSpan.Zero) gaps.Add((time - last).TotalMilliseconds); last = time;
                        view.ScrollToVerticalOffset(view.ScrollableHeight * (.5 - .5 * Math.Cos(clock.Elapsed.TotalSeconds * Math.PI)));
                    }
                    CompositionTarget.Rendering += Tick; Pump(3000); CompositionTarget.Rendering -= Tick; view.ScrollToVerticalOffset(from); Pump(200);
                    var sorted = gaps.Order().ToArray(); return $"{gaps.Count / 3d:0} a second, middle {sorted[sorted.Length / 2]:0.0} ms, 95 of 100 under {sorted[(int)(sorted.Length * .95)]:0.0}, longest {sorted[^1]:0}";
                }
                var whileMaking = "";
                Pump(400); var at = At(); var moved = 0d; var seen = Count(); var backwards = false; Shot("first");
                // Meanwhile, the note.
                window.FocusDocument(noteTab.Key); Pump(500); if (Run().IsRunning) { Check(Label().Contains(editor.CountText.Split(' ')[0]) && Label() != Word("Convert"), $"the note tells how far it is: '{Label()}'"); Shot("note-meanwhile"); }
                Click(convert, 600); Check(tab.Content.IsVisible, "its button leads to the set");
                while (Run().IsRunning && all.Elapsed.TotalSeconds < 120) { Pump(60); if (measures && whileMaking == "" && Count() >= 10) { beats.Stop(); CompositionTarget.Rendering -= Picture; whileMaking = Scrolling(); beat.Restart(); beats.Start(); } var now = Count(); backwards |= now < seen; seen = now; moved = Math.Max(moved, (At() - at).Length); }
                beats.Stop(); Pump(500);
                Console.WriteLine($"FIGURES first after {first:0.0} s, all {Count()} after {all.Elapsed.TotalSeconds:0.0} s, longest pause of the window {longest:0} ms, over 30 ms (when, how many there were): {string.Join(", ", pauses)}");
                CompositionTarget.Rendering -= Picture;
                if (arrivals.Count > 0) { arrivals.Sort(); Console.WriteLine($"ARRIVING, {arrivals.Count} pictures: middle {arrivals[arrivals.Count / 2]:0.0} ms, 95 of 100 under {arrivals[(int)(arrivals.Count * .95)]:0.0}, over 12.5 ms {arrivals.Count(g => g > 12.5)}; standing still {between.Count}: middle {between.Order().ElementAtOrDefault(between.Count / 2):0.0}, over 9 ms {between.Count(g => g > 9) * 100 / Math.Max(1, between.Count)} of 100, over 12.5 {between.Count(g => g > 12.5) * 100 / Math.Max(1, between.Count)} of 100; waits over 9 ms, how long at how many ms after each came: {string.Join(" ", waits)}"); }
                if (measures) { Console.WriteLine($"SCROLLING while it works: {whileMaking}"); Console.WriteLine($"SCROLLING afterwards: {Scrolling()}"); }
                Check(!backwards && Count() > 3, $"they only grew, to {Count()}"); Check(moved < 1, $"the first never moved ({moved:0.0})"); Check(Says() == editor.CountText && Of("_again").IsVisible && Of("_close").IsVisible && !Of("_stop").IsVisible, $"done: '{Says()}', Make again and Close"); Shot("done");
                if (tab.Content.FindName("MapScrollViewer") is ScrollViewer map) { map.ScrollToVerticalOffset(70); Pump(500); Shot("scrolled"); map.ScrollToTop(); Pump(300); }
                window.FocusDocument(noteTab.Key); Pump(500); Check(Label() == Word("Convert") && convert.IsEnabled, $"seen already, so the note offers Convert again ('{Label()}')"); window.FocusDocument(tab.Key); Pump(500);
                Check(Soon(() => Disk().Contains(line.Set.ToString()), 9000) && Disk().Contains(model.FullName), "it is saved by itself, with what made it");
                var full = Count(); var undone = editor.Undone; var undo = (Button)undone.FindName("UndoButton");
                if (editor is not MindMapPreviewWindow)
                {
                    if (editor is FlashcardsPreviewWindow cards) Check(ControlTree(Stands()!).OfType<TextBlock>().Any(t => t.IsVisible && t.Text == cards.ToDocument().Cards[0].Answer), "the answer stands under the question");
                    else Check(ControlTree(Stands()!).OfType<QuizOptionMark>().Count(m => m.State == QuizOptionState.Right) >= 1 || ((QuizPreviewWindow)editor).ToDocument().Questions[0].Type == QuizQuestionType.PlainText, "the right answer is marked");
                    string FirstOne() => editor is FlashcardsPreviewWindow c ? c.ToDocument().Cards[0].Question : ((QuizPreviewWindow)editor).ToDocument().Questions[0].Question;
                    var gone = FirstOne(); input.Move(Stands()!, new Point(60, 60)); Pump(400); var bin = ControlTree(Stands()!).OfType<CardActions>().First(a => a.IsVisible).Children.OfType<Button>().First(b => Equals(b.ToolTip, Word(editor is QuizPreviewWindow ? "DeleteQuestion" : "Delete")));
                    Shot("pointed"); Click(bin, 700); Check(Count() == full - 1 && FirstOne() != gone && undone.IsVisible, "the bin deletes at once and says so"); Shot("deleted");
                    Click(undo, 700); Check(Count() == full && FirstOne() == gone && !undone.IsVisible, "Undo puts it back where it was");
                }
                var before = Disk().Length; Click(Of("_again"), 900); Check(Run().IsRunning && Count() < full && undone.IsVisible, "Make again begins anew, and the old ones can be brought back"); Shot("again");
                Until(() => Count() > 0 || !Run().IsRunning, "Nothing came.", 60000); Pump(300); if (undone.IsVisible) { Click(undo, 900); Check(Count() == full && !Run().IsRunning, $"Bring back does ({Count()} of {full})"); } else Check(false, "the way back stays while it works"); Shot("brought-back");
                Click(Of("_again"), 900); Until(() => Count() > 0 || !Run().IsRunning, "Nothing came.", 60000); Pump(200); Click(Of("_stop"), 700); var kept = Count(); Check(!Run().IsRunning && kept > 0 && Says() == string.Format(Word("AiStoppedFormat"), editor.CountText), $"Stop keeps what came: '{Says()}'"); Shot("stopped");
                Pump(2500); Check(Count() == kept, "and nothing more comes"); Click(Of("_close"), 900); Check(!line.IsVisible || line.ActualHeight < 1, "the line closes"); Shot("closed");
                if (editor is FlashcardsPreviewWindow closed) Check(!ControlTree(Stands()!).OfType<TextBlock>().Any(t => t.IsVisible && t.Text == closed.ToDocument().Cards[0].Answer), "and hides the answers");
                if (editor is QuizPreviewWindow) Check(!ControlTree(Stands()!).OfType<QuizOptionMark>().Any(m => m.State == QuizOptionState.Right), "and hides the answers");
                Check(Soon(() => Disk().Contains("\"AiReviewNoticeDismissed\":true") || Disk().Contains("\"AiReviewNoticeDismissed\": true"), 6000), "and stays closed");
            }

            // How what AI makes comes into sight, without the model.
            void Arriving(bool quiz)
            {
                if (quiz) service.OpenQuiz(new QuizDocument { Title = "Breathing" }); else service.OpenFlashcards(new FlashcardSetDocument { Title = "Breathing" });
                var window = service.Window!; window.Width = 1300; window.Height = 860; Pump(1500);
                var tab = window.Sessions.Single(); var editor = (IStudySetEditor)tab.Editor; var list = (FilledItemsControl)tab.Content.FindName(quiz ? "QuestionsItemsControl" : "FlashcardsItemsControl");
                void Shot(string name) { typeof(AiLine).GetMethod("Tell", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(editor.Line, null); Pump(80); SaveControlCapture((FrameworkElement)window.Content, $"{part}-{name}-{theme}-{language}"); }
                if (quiz) editor.PutAway();
                editor.ShowComing(true); editor.Line.Show(true, animate: false); Pump(900);
                Scriblucent.Services.AI.StudyItem Item(int i) => new($"What does part {i} of the breathing system do?", "It warms the air", "The nose warms the air.", "") { Kind = "ONE", Right = ["It warms the air"], Wrong = ["It cools the air", "It digests food", "It pumps blood"] };
                var view = ControlTree(list).OfType<ScrollViewer>().First(); var right = new List<double>();
                if (part == "ai-hover")
                {
                    // Replacing the last placeholder in a row can deliver MouseEnter before Loaded.
                    // Keep the pointer inside it until the new card has finished arriving.
                    foreach (var (width, mode) in new[] { (1300, MotionPreference.Full), (930, MotionPreference.Full), (930, MotionPreference.Reduced) })
                    {
                        editor.PutAway(); window.Width = width; MotionPolicy.Configure(mode, false); Pump(600);
                        FrameworkElement Slot(int i) => (FrameworkElement)list.ItemContainerGenerator.ContainerFromIndex(i);
                        for (int i = 0; i < 6; i++)
                        {
                            var slot = Slot(i);
                            input.Move(slot, new Point(slot.ActualWidth / 2, slot.ActualHeight / 2), 6);
                            editor.AddMade([Item(i)]); Pump(500);
                            var frame = ControlTree(Slot(i)).OfType<CollectionSelectionFrame>().Single();
                            var lift = UiMotion.ChannelTranslate(frame.CardVisual, MotionChannel.Interaction);
                            var expected = mode == MotionPreference.Full ? UiMotion.CardHoverLiftY : 0;
                            Check(frame.IsMouseOver && Math.Abs(lift.Y - expected) < .1, $"{width} {mode} card {i + 1} under pointer={frame.IsMouseOver}, lift={lift.Y:0.0}");
                            input.Move(view, new Point(view.ActualWidth / 2, -24));
                            Check(Soon(() => !frame.IsMouseOver && !NativeSurfaceMotion.IsRunning(frame, MotionChannel.Interaction))
                                && Math.Abs(lift.Y) < .1, $"card {i + 1} after leaving: under pointer={frame.IsMouseOver}, lift={lift.Y:0.0}");
                            if (i == 0)
                            {
                                // Enter from below and skim the strip vacated by the rising card.
                                var bottom = frame.TranslatePoint(new Point(frame.ActualWidth / 2, frame.ActualHeight), view);
                                var gap = bottom + new Vector(0, 2);
                                input.Move(view, gap);
                                int leaves = 0;
                                void Left(object sender, MouseEventArgs e) => leaves++;
                                frame.MouseLeave += Left;
                                input.Move(view, bottom + new Vector(-60, -2));
                                input.Move(view, bottom + new Vector(60, -2), 20);
                                Pump(400);
                                frame.MouseLeave -= Left;
                                Check(frame.IsMouseOver && leaves == 0 && Math.Abs(lift.Y - expected) < .1,
                                    $"{width} {mode} bottom edge holds hover, exits={leaves}, lift={lift.Y:0.0}");
                                input.Move(view, gap);
                                Check(Soon(() => !frame.IsMouseOver && !NativeSurfaceMotion.IsRunning(frame, MotionChannel.Interaction))
                                    && Math.Abs(lift.Y) < .1, "the gap below releases hover");
                            }
                        }
                    }
                    return;
                }
                Shot("begun");
                double? Seen(int i) => list.ItemContainerGenerator.ContainerFromIndex(i) is FrameworkElement c ? c.Opacity : null;
                bool InSight(int i) => list.ItemContainerGenerator.ContainerFromIndex(i) is FrameworkElement c && c.TranslatePoint(new Point(), view) is { Y: > -1 } at && at.Y < view.ViewportHeight - 20;
                for (var i = 0; i < 12; i++)
                {
                    var card = new List<double>(); var next = new List<double>();
                    void Tick(object? s, EventArgs e) { if (Seen(i) is { } now) card.Add(now); if (Seen(i + 1) is { } after) next.Add(after); }
                    CompositionTarget.Rendering += Tick; editor.AddMade([Item(i)]); if (i == 1) { Pump(110); SaveControlCapture((FrameworkElement)window.Content, $"{part}-coming-{theme}-{language}"); } Pump(500); CompositionTarget.Rendering -= Tick;
                    if (InSight(i)) Check(card.Count > 4 && card[0] < .2 && card[^1] > .99 && card.Zip(card.Skip(1)).All(p => p.Second >= p.First - .01), $"{i} comes into sight ({card.FirstOrDefault():0.00} to {card.LastOrDefault():0.00}, {card.Count(o => o is > .02 and < .98)} steps)");
                    if (InSight(i + 1)) Check(next[^1] > .99 && next.Min() < .2, $"and the next place after it (from {next.Min():0.00})");
                    var first = (FrameworkElement)list.ItemContainerGenerator.ContainerFromIndex(0); right.Add(first.TranslatePoint(new Point(quiz ? first.ActualWidth / 2 : first.ActualWidth, 0), tab.Content).X);
                }
                Check(right.Max() - right.Min() < .5, $"the scroll bar pushes nothing ({right.Min():0.0} to {right.Max():0.0})"); Shot("many");
                if (tab.Content.FindName("FilterCountText") is TextBlock count) Check(count.IsVisible && count.Text.Contains("12") && Math.Abs(count.TranslatePoint(new Point(count.ActualWidth, 0), tab.Content).X - tab.Content.ActualWidth + 48) < 1, $"the count stands at the right, where the cards end ('{count.Text}')");
                view.ScrollToVerticalOffset(90); Pump(700); Shot("scrolled"); view.ScrollToTop(); Pump(500);
                // Several at once, one after another.
                editor.PutAway(); Pump(600); editor.AddMade([Item(20), Item(21), Item(22)]); Pump(130); SaveControlCapture((FrameworkElement)window.Content, $"{part}-three-{theme}-{language}"); Pump(600);
                Check(Enumerable.Range(0, 4).All(i => Seen(i) is null or > .99), "three at once end up standing");
                // Behind another tab.
                service.OpenNote(vm.Notes.Items.First()); Pump(1200); Check(!list.IsVisible, "another tab is in front"); editor.AddMade([Item(30)]); Pump(300);
                var back = new List<double>(); void Looked(object? s, EventArgs e) { for (var i = 0; i < 5; i++) if (list.IsVisible && Seen(i) is { } now) back.Add(now); }
                CompositionTarget.Rendering += Looked; window.FocusDocument(tab.Key); Pump(700); CompositionTarget.Rendering -= Looked;
                Check(back.Count > 0 && back.Min() > .99, $"what came meanwhile stands there already ({(back.Count > 0 ? back.Min() : -1):0.00})");
                if (quiz)
                {
                    // Every kind of question, its answer open, then edited: what it says is in the boxes, not beside them too.
                    editor.PutAway(); Pump(600);
                    editor.AddMade([.. new[] { "TYPE", "ONE", "SEVERAL", "TRUE" }.Select((kind, i) => Item(40 + i) with { Kind = kind })]); Pump(700);
                    int Said(string format) => ControlTree(list).OfType<TextBlock>().Count(t => t.IsVisible && t.Text.StartsWith(Word(format).Split('{')[0]));
                    (int Answers, int Explanations) Says() { view.ScrollToTop(); Pump(400); return (Said("QuizCorrectAnswerFormat"), Said("QuizExplanationFormat")); }
                    var open = Says(); Check(open is { Answers: 1, Explanations: > 1 }, $"to look through, answers and explanations are said {open}"); Shot("kinds");
                    Click((FrameworkElement)tab.Content.FindName("ModeToggleButton"), 900); var edited = Says(); Shot("kinds-edited"); Check(edited is { Answers: 0, Explanations: 0 }, $"while editing they are in the boxes alone {edited}");
                    Click((FrameworkElement)tab.Content.FindName("ModeToggleButton"), 900); Check(Says() == open, "and said again after it");
                }
                editor.ShowComing(false); editor.Line.Show(false, animate: true); Pump(900); Shot("closed"); view.ScrollToVerticalOffset(60); Pump(600); Shot("closed-scrolled");
            }

            void ArrivingMap()
            {
                service.OpenMindMap(new MindMapDocument { Title = "Breathing" }); var window = service.Window!; window.Width = 1300; window.Height = 860; Pump(1500);
                var tab = window.Sessions.Single(); var editor = (IStudySetEditor)tab.Editor; var canvas = (Canvas)tab.Content.FindName("MapCanvas"); editor.Line.Show(true, animate: false); Pump(900);
                Scriblucent.Services.AI.MapBranch Branch(string name, int ideas) => new(name, [.. Enumerable.Range(0, ideas).Select(i => new Scriblucent.Services.AI.MapIdea($"{name} {i}", []))]);
                // The least any part with this name showed, and how many steps it took.
                (double Least, double Last, int Steps) Watch(string name, Action add)
                {
                    var seen = new List<double>(); void Tick(object? s, EventArgs e) { if (canvas.IsVisible && canvas.Children.OfType<Border>().LastOrDefault(b => (b.Tag as MindMapNode)?.Text.StartsWith(name) == true) is { } b) seen.Add(b.Opacity); }
                    CompositionTarget.Rendering += Tick; add(); Pump(900); CompositionTarget.Rendering -= Tick; return (seen.Min(), seen[^1], seen.Count(o => o is > .02 and < .98));
                }
                var first = Watch("Nose", () => editor.AddMade(Branch("Nose", 5))); Check(first is { Least: < .1, Last: > .99, Steps: > 2 }, $"a branch comes into sight ({first})");
                var below = Watch("Lungs", () => { editor.AddMade(Branch("Throat", 12)); editor.AddMade(Branch("Lungs", 3)); }); Check(below.Least > .99, $"one out of sight just stands there ({below})");
                var hand = new List<double>(); void Look(object? s, EventArgs e) => hand.Add(canvas.Children.OfType<Border>().Where(b => b.Tag is MindMapNode).Min(b => b.Opacity)); var had = canvas.Children.OfType<Border>().Count(b => b.Tag is MindMapNode);
                Click((Button)tab.Content.FindName("AddNodeMenuButton"), 500); CompositionTarget.Rendering += Look; Asked(() => Choose(Word("MindMapAddChild")), d => { input.Type(ControlTree(d).OfType<TextBox>().First(t => t.IsVisible), "Diaphragm", 300); Press(Key.Enter, 900); return true; }); Pump(500); CompositionTarget.Rendering -= Look;
                Check(canvas.Children.OfType<Border>().Count(b => b.Tag is MindMapNode) == had + 1 && hand.Min() < .1 && hand[^1] > .99, $"one added by hand comes in too ({hand.Min():0.00} to {hand[^1]:0.00})");
                service.OpenNote(vm.Notes.Items.First()); Pump(1200); editor.PutAway(); editor.AddMade(Branch("Heart", 4)); Pump(200); var back = Watch("Heart", () => window.FocusDocument(tab.Key)); Check(back.Least > .99, $"what came meanwhile stands there already ({back})");
            }

            // The smaller model fetched for real, 2.7 GB into SCRIBLUCENT_PROBE_MODELS (never where a person's models are):
            // stopped, begun again and killed half-way; "again" goes on with what is there and makes cards. The worker opens a model
            // only from its own folders, so the variable names <the probe's folder>/Assets/Models. Delete the model afterwards.
            // HTTPS_PROXY can lead it through a relay that breaks the connection.
            void FirstDownload(bool again)
            {
                var folder = Environment.GetEnvironmentVariable("SCRIBLUCENT_PROBE_MODELS") ?? throw new InvalidOperationException("SCRIBLUCENT_PROBE_MODELS names the folder to fetch into.");
                if (Path.GetFullPath(folder).Equals(Path.GetFullPath(Scriblucent.Services.AI.AiModelFiles.Folder), StringComparison.OrdinalIgnoreCase)) throw new InvalidOperationException("Not into the real folder.");
                Scriblucent.Services.AI.AiModelFiles.Folder = folder; var model = Scriblucent.Services.AI.AiModel.Faster; var whole = Path.Combine(folder, model.FileName); var partial = whole + ".download";
                long Have() => new FileInfo(partial) is { Exists: true } file ? file.Length : 0;
                var panel = main.SettingsPanelControl; RadioButton Row(DependencyObject inside) => ControlTree(ControlTree(inside).OfType<AiModelPicker>().Single()).OfType<RadioButton>().ElementAt(1);
                Button Files() => ControlTree(Row(panel)).OfType<Button>().Single(b => b.IsVisible); string Shown() => string.Join(" ", ControlTree(Row(panel)).OfType<TextBlock>().Where(t => t.IsVisible).Select(t => t.Text));
                void Settings() { main.Activate(); Click((FrameworkElement)main.FindName("SidebarSettingsButton"), 1200); Click((RadioButton)panel.FindName("AiToolsTab"), 500); }
                if (!again)
                {
                    Settings(); Check(Shown().Contains(Word("Download")), $"the settings offer it: '{Shown()}'"); Click(Files());
                    Until(() => Have() > 60_000_000, "Nothing came.", 60000); Pump(200); Check(Shown().Contains('%') && Shown().Contains(Word("Cancel")), $"it tells how far it is: '{Shown()}'"); SaveControlCapture((FrameworkElement)main.Content, $"download-settings-{theme}-{language}");
                    Click(Files()); Check(Soon(() => !File.Exists(partial)) && Shown().Contains(Word("Download")), $"Cancel leaves nothing behind: '{Shown()}'");
                }
                var had = Have(); Console.WriteLine($"AT THE START {had / 1e6:0} MB");
                var lab = File.ReadAllText("Scriblucent.Tests/TestData/Study/cards.txt").Replace("\r", "").Split("\n=====\n"); Scriblucent.Services.AI.StudyRun.NextSeed = () => uint.Parse(lab[0]);
                var note = vm.Notes.Items.Single(n => n.Title == "Exam plan"); note.Document.Content = ScribDoc.Serialize(ScribDoc.FromPlainText(lab[1]));
                service.OpenNote(note); var window = service.Window!; window.Width = 1300; window.Height = 860; var noteTab = window.Sessions.Single(); Until(() => ((NoteEditorWindow)noteTab.Editor).WebEditorDocumentReady, "The note did not open."); Pump(900);
                Click((Button)noteTab.Content.FindName("ConvertMenuButton"), 500);
                Asked(() => Choose(Word("InfoTypeFlashcards")), d => { Click(Row(d)); var go = (Button)d.FindName("ContinueButton"); Check((string)go.Content == Word("AiModelDownloadAndContinue"), $"it asks which model: '{go.Content}'"); SaveControlCapture((FrameworkElement)d.Content, $"download-ask-{theme}-{language}"); Click(go); return true; });
                Check(Soon(() => window.Sessions.Count == 2), "the set opens at once"); var tab = window.Sessions.Last(); var editor = (FlashcardsPreviewWindow)tab.Editor; var line = ((IStudySetEditor)editor).Line;
                T Of<T>(string field) => (T)(field == "_run" ? typeof(AiLine) : typeof(SetLine)).GetField(field, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(line)!; string Says() => Of<TextBlock>("_what").Text + " | " + Of<TextBlock>("_more").Text;
                var clock = Stopwatch.StartNew(); var said = ""; var most = 0; var back = false; var least = 101; var still = clock.Elapsed; var size = had; var wait = TimeSpan.Zero; var shot = false;
                while (Of<Scriblucent.Services.AI.StudyRun>("_run") is { IsRunning: true } run && clock.Elapsed.TotalMinutes < 12)
                {
                    Pump(100);
                    if (Have() != size) { size = Have(); if (clock.Elapsed - still is var stood && stood > wait) wait = stood; if (clock.Elapsed - still > TimeSpan.FromSeconds(3)) Console.WriteLine($"  {clock.Elapsed.TotalSeconds:0} s: stood for {(clock.Elapsed - still).TotalSeconds:0} s at {size / 1e6:0} MB"); still = clock.Elapsed; }
                    if (run.Percent is { } now) { back |= now < most; most = Math.Max(most, now); least = Math.Min(least, now); if (now >= 20 && !shot) { shot = true; SaveControlCapture((FrameworkElement)window.Content, $"download-line{(again ? "-again" : "")}-{theme}-{language}"); } }
                    if (run.State.ToString() != said) Console.WriteLine($"  {clock.Elapsed.TotalSeconds:0} s: {said = run.State.ToString()}, '{Says()}'");
                    if (!again && size > model.Size / 2) { Check(!back, $"it only went up, to {most} %"); Console.WriteLine($"KILLED at {size / 1e6:0} MB after {clock.Elapsed.TotalSeconds:0} s, {failed} FAILED"); Console.Out.Flush(); Process.GetCurrentProcess().Kill(); }
                }
                Pump(400); Console.WriteLine($"  {clock.Elapsed.TotalSeconds:0} s: '{Says()}'");
                if (!again) Check(false, "it got half-way"); Check(had > model.Size / 2 && least >= had * 100 / model.Size, $"it went on from {had / 1e6:0} MB, at {least} %"); Check(!back, "it only went up");
                Check(File.Exists(whole) && !File.Exists(partial) && Wait(Scriblucent.Services.AI.AiModelFiles.IsWholeAsync(whole, model, default)), "every byte is right"); Check(editor.ToDocument().Cards.Count > 3, $"cards came by themselves: {editor.ToDocument().Cards.Count}"); SaveControlCapture((FrameworkElement)window.Content, $"download-cards-{theme}-{language}");
                window.WindowState = WindowState.Minimized; Settings(); Check(Shown().Contains(Word("Delete")), $"the settings know it: '{Shown()}'");
            }

            // Where AI runs, chosen in the settings: of two cards, one of them gone, and of none.
            void RunsOn()
            {
                Scriblucent.Services.AI.AiComputer.Memory = 32L << 30; Scriblucent.Services.AI.AiComputer.Cards = [new("NVIDIA GeForce RTX 4070 Laptop GPU", 8L << 30), new("AMD Radeon(TM) Graphics", 1L << 29)];
                var panel = main.SettingsPanelControl; var box = (ComboBox)panel.FindName("AiRunsOnBox");
                void Open() { Click((FrameworkElement)main.FindName("SidebarSettingsButton"), 1200); Click((RadioButton)panel.FindName("AiToolsTab"), 500); }
                void Pick(string shown) { Click(box, 500); var to = box.Items.OfType<ComboBoxItem>().ToList().FindIndex(i => (string)i.Content == shown); while (box.Items.OfType<ComboBoxItem>().ToList().FindIndex(i => i.IsHighlighted) is var at && at != to) Press(at < to ? Key.Down : Key.Up, 120); if (shown == Word("AiRunsOnProcessor")) SaveControlCapture((FrameworkElement)((System.Windows.Controls.Primitives.Popup)box.Template.FindName("PART_Popup", box)).Child, $"runs-on-list-{theme}-{language}"); Press(Key.Enter, 500); }
                string Auto() => $"{Word("Automatic")} ({Scriblucent.Services.AI.AiComputer.Cards[0].Name})"; string Shown() => (string)((ComboBoxItem)box.SelectedItem).Content; int Suits() => ControlTree(panel).OfType<TextBlock>().Count(t => t.IsVisible && t.Text == Word("AiModelSuits")); string Saved() => Kept()["AiRunsOn"]!.GetValue<string>();
                void Shoot(string name) => SaveControlCapture((FrameworkElement)main.Content, $"{name}-{theme}-{language}");
                Open(); Check(box.IsVisible && Shown() == Auto() && box.Items.Count == 4 && Suits() == 2, $"it is automatic at first, and offers {box.Items.Count}: {string.Join(", ", box.Items.OfType<ComboBoxItem>().Select(i => i.Content))}"); Shoot("runs-on");
                Pick(Word("AiRunsOnProcessor")); Check(Saved() == "Processor" && Suits() == 0, "on the processor no model runs well"); Shoot("runs-on-processor");
                Pick("AMD Radeon(TM) Graphics"); Check(Saved() == "AMD Radeon(TM) Graphics" && Suits() == 0, "nor on the small card");
                Pick("NVIDIA GeForce RTX 4070 Laptop GPU"); Check(Saved() == "NVIDIA GeForce RTX 4070 Laptop GPU" && Suits() == 2, "on the large one both do"); Shoot("runs-on-long"); Press(Key.Escape, 900);
                Scriblucent.Services.AI.AiComputer.Cards = [new("AMD Radeon(TM) Graphics", 1L << 29)]; Open(); Check(Shown() == Auto() && Saved() != "", $"a card taken out leaves it automatic, and is remembered: {Shown()}"); Press(Key.Escape, 900);
                Scriblucent.Services.AI.AiComputer.Cards = []; Open(); Check(!box.IsVisible, "with nothing to choose there is no choice");
            }

            // What other computers are offered; no model is here, and none is fetched.
            void Computers()
            {
                Scriblucent.Services.AI.AiModelFiles.Folder = Path.Combine(store, "Models");
                static void Be(double memory, double graphics) => (Scriblucent.Services.AI.AiComputer.Memory, Scriblucent.Services.AI.AiComputer.Cards) = ((long)(memory * (1L << 30)), graphics == 0 ? [] : [new("Radeon", (long)(graphics * (1L << 30)))]);
                var note = vm.Notes.Items.Single(n => n.Title == "Exam plan"); note.Document.Content = ScribDoc.Serialize(ScribDoc.FromPlainText(File.ReadAllText("Scriblucent.Tests/TestData/Study/cards.txt").Replace("\r", "").Split("\n=====\n")[1]));
                service.OpenNote(note); var window = service.Window!; var tab = window.Sessions.Single(); Until(() => ((NoteEditorWindow)tab.Editor).WebEditorDocumentReady, "The note did not open."); Pump(900);
                var convert = (Button)tab.Content.FindName("ConvertMenuButton");
                T Converting<T>(Func<DialogWindow, T> answer) { Click(convert, 500); return Asked(() => Choose(Word("InfoTypeFlashcards")), answer); }
                RadioButton[] Models(DependencyObject inside) => [.. ControlTree(ControlTree(inside).OfType<AiModelPicker>().Single()).OfType<RadioButton>()];
                bool Says(DependencyObject inside, string key) => ControlTree(inside).OfType<TextBlock>().Any(t => t.IsVisible && t.Text.Contains(Word(key)));
                foreach (var (memory, graphics, best, faster) in new[] { (32, 7.98, 2, 2), (16, 6, 1, 2), (16, 0, 1, 1), (8, 0, 0, 1) })
                {
                    Be(memory, graphics);
                    Converting(d =>
                    {
                        var rows = Models(d); int Grade(RadioButton row) => Says(row, "AiModelTooWeakHere") ? 0 : Says(row, "AiModelSlowHere") ? 1 : Says(row, "AiModelSuits") ? 2 : -1;
                        Check((Grade(rows[0]), Grade(rows[1])) == (best, faster) && rows.All(r => Says(r, "AiModelSuits") == (Grade(r) == 2)), $"{memory} GB and a {graphics} GB card: {Grade(rows[0])}, {Grade(rows[1])}");
                        Check(rows[best == 2 ? 0 : 1].IsChecked == true && rows[0].IsEnabled == best > 0, "the fitting one is picked"); SaveControlCapture((FrameworkElement)d.Content, $"computers-{memory}-{graphics:0}-{theme}-{language}");
                        if (best == 0) { Click(rows[0]); Check(rows[0].IsChecked != true, "what does not run cannot be picked"); }
                        Press(Key.Escape, 500); return true;
                    });
                }
                Be(6, 1);
                Converting(d => { Check(Says(d, "AiTooWeakTitle") && d is ModernMessageDialog, "a weak computer is told so"); SaveControlCapture((FrameworkElement)d.Content, $"computers-weak-{theme}-{language}"); Click((Button)d.FindName("PrimaryButton"), 500); return true; });
                Check(!convert.IsVisible && !Kept()["EnableAiFeatures"]!.GetValue<bool>() && window.Sessions.Count == 1, "Convert is gone, and nothing was made");
                window.WindowState = WindowState.Minimized; main.Activate(); Pump(600);
                var panel = main.SettingsPanelControl; Click((FrameworkElement)main.FindName("SidebarSettingsButton"), 1200); Click((RadioButton)panel.FindName("AiToolsTab"), 500);
                var onOff = (CheckBox)panel.FindName("EnableAiFeaturesCheckBox"); Check(onOff.IsChecked == false, "the settings show it off"); Click(onOff, 900);
                var offered = Models(panel); Check(offered.All(r => !r.IsEnabled && !ControlTree(r).OfType<Button>().Any(b => b.IsVisible)), "turned on again, no download is offered"); Shoot("computers-settings");
                Check(!Directory.Exists(Scriblucent.Services.AI.AiModelFiles.Folder), "nothing was fetched");
                void Shoot(string name) => SaveControlCapture((FrameworkElement)main.Content, $"{name}-{theme}-{language}");
            }

            // Each note checked in its own languages. SCRIBLUCENT_DICTIONARIES holds LibreOffice's en_US, lt, de_DE_frami and es_ES.
            void Spelling(string step)
            {
                var shelf = Environment.GetEnvironmentVariable("SCRIBLUCENT_DICTIONARIES") ?? throw new ArgumentException("SCRIBLUCENT_DICTIONARIES is not set.");
                SpellCheckDictionaryService.Folder = Path.Combine(store, "Dictionaries"); SpellCheckDictionaryService.DownloadClient = new(new DictionaryShelf(shelf));
                NoteEditorWindow.SwitchSpellCheck(true);
                const string english = "The heart pumps blood through the whole body.\nIt has four chambers and beats about seventy times every minute.\nThe lungs give the bloood its oxygen.", lithuanian = "Širdis varinėja kraują po visą kūną.\nJi turi keturias kameras ir per minutę suplaka apie septyniasdešimt kartų.\nPlaučiai praturtina krauują deguonimi.";
                (NoteEditorWindow Editor, FrameworkElement Content) Open(string title, string? text)
                {
                    var note = vm.Notes.Items.Single(n => n.Title == title); if (text is not null) note.Document.Content = ScribDoc.Serialize(ScribDoc.FromPlainText(text));
                    service.OpenNote(note); service.Window!.Width = 1000; service.Window.Height = 760; var tab = service.Window.Sessions.Single(s => s.Key.Id == note.Document.Id); var editor = (NoteEditorWindow)tab.Editor;
                    Until(() => editor.WebEditorDocumentReady, "The note did not open."); return (editor, tab.Content);
                }
                string Says(FrameworkElement of) => ((TextBlock)of.FindName("SpellCheckLanguageChooserText")).Text;
                string Marked(NoteEditorWindow of) => string.Join(" ", JsonNode.Parse(JsonNode.Parse(Wait(of.WebEditor!.Core!.ExecuteScriptAsync("JSON.stringify(scriblucent.misspelled())")))!.GetValue<string>())!.AsArray());
                void Expect(string what, (NoteEditorWindow Editor, FrameworkElement Content) of, string says, string marked, int ms = 9000) { Soon(() => Says(of.Content) == says && Marked(of.Editor) == marked, ms); Check(Says(of.Content) == says && Marked(of.Editor) == marked, $"{what}: '{Says(of.Content)}', marked '{Marked(of.Editor)}'"); }
                string Name(string key) => SpellCheckDictionaryService.GetFullLanguageLabel(key); string None(string native) => string.Format(Word("SpellCheckNoDictionaryFormat"), native); string Has() => string.Join(" ", SpellCheckDictionaryService.Downloaded());
                void Menu(FrameworkElement of) => Click((Button)of.FindName("SpellCheckLanguageChooserButton"), 600);
                ContextMenu Shown() => PresentationSource.CurrentSources.OfType<System.Windows.Interop.HwndSource>().Select(s => s.RootVisual).OfType<DependencyObject>().SelectMany(ControlTree).OfType<ContextMenu>().Single(m => m.IsOpen);
                void Shot(FrameworkElement of, NoteEditorWindow editor, string name)
                {
                    var web = editor.WebEditor!; var whole = (FrameworkElement)service.Window!.Content; Pump(400); SaveControlCapture(whole, $"spelling-{name}-{theme}-{language}");
                    File.WriteAllBytes(Path.Combine(_output, $"spelling-{name}-page-{theme}-{language}.png"), Convert.FromBase64String(JsonNode.Parse(Wait(web.Core!.CallDevToolsProtocolMethodAsync("Page.captureScreenshot", "{}")))!["data"]!.GetValue<string>()));
                    var at = web.TranslatePoint(new Point(), whole); Console.WriteLine($"PLACE {name} {at.X:0} {at.Y:0} {web.ActualWidth:0} {web.ActualHeight:0}");
                }

                if (step == "settings") { InSettings(); return; }
                if (step == "typed") { Typed(); return; }
                if (step == "off") { Off(); return; }
                if (step == "alphabets") { Alphabets(); return; }
                var one = Open("Exam plan", english);
                Check(Soon(() => Says(one.Content) == string.Format(Word("SpellCheckDownloadingFormat"), "English (US)"), 6000), $"a missing dictionary is fetched, and the note says so: '{Says(one.Content)}'"); Shot(one.Content, one.Editor, "fetching");
                Expect("an English note", one, Name("en_US"), "bloood");
                var other = Open("Reading list", lithuanian); Expect("a Lithuanian one beside it", other, Name("lt_LT"), "krauują"); Check(Has() == "en_US lt_LT", "both dictionaries are here: " + Has()); Shot(other.Content, other.Editor, "one");
                var both = Open("The cell cycle", "apple - obuolys\nwater - vanduo\nhouse - namas\nbook - knyga\nbread - duona\nwindow - langgas\nbridge - tiltas\nschhool - mokykla\nmilk - pienas");
                Expect("a list of words in two languages", both, "English (US), Lietuvių", "langgas schhool"); Shot(both.Content, both.Editor, "two");

                Menu(both.Content); SaveControlCapture(Shown(), $"spelling-menu-{theme}-{language}"); Check(Shown().Items.OfType<MenuItem>().Count(i => i.IsCheckable && i.IsChecked) == 3, "the menu ticks Automatic and both"); Choose(Name("en_US")); Pump(500);
                Expect("with English unticked", both, Name("lt_LT"), "apple water house book bread window langgas bridge schhool milk"); Check(Soon(() => Disk().Contains("\"SpellCheckLanguages\""), 6000), "the choice is kept with the note");
                Expect("and the English note is as it was", one, Name("en_US"), "bloood");
                Menu(both.Content); Check(Shown().Items.OfType<MenuItem>().First().IsChecked == false, "Automatic is off for this note"); Choose(Word("Automatic")); Expect("Automatic again", both, "English (US), Lietuvių", "langgas schhool");
                Check(Soon(() => !Disk().Contains("\"SpellCheckLanguages\""), 6000), "and nothing is kept");

                void Typed()
                {
                    var written = Open("Mendel's laws", ""); written.Editor.WebEditor!.Focus(); Pump(400);
                    void Type(string text) { foreach (var word in text.Split(' ')) { Wait(written.Editor.WebEditor!.Core!.CallDevToolsProtocolMethodAsync("Input.insertText", JsonSerializer.Serialize(new { text = word + " " }))); Pump(200); } }
                    Check(Says(written.Content) == Word("Automatic") && Marked(written.Editor) == "", $"an empty note says '{Says(written.Content)}'");
                    Type("The lungz give the blood its oxygen and take the rest away"); Expect("written in English", written, Name("en_US"), "lungz");
                    Wait(written.Editor.WebEditor!.Core!.ExecuteScriptAsync("scriblucent.editor().commands.selectAll()")); Type("Plaučiai praturtina kraują deguonimi ir pašalina anglies dvideginnį"); Expect("written over in Lithuanian", written, Name("lt_LT"), "dvideginnį");

                    SpellCheckDictionaryService.DownloadClient = new(new DictionaryShelf());
                    var german = Open("Exam plan", null); german.Editor.WebEditor!.Focus(); Wait(german.Editor.WebEditor!.Core!.ExecuteScriptAsync("scriblucent.editor().commands.selectAll()"));
                    Wait(german.Editor.WebEditor!.Core!.CallDevToolsProtocolMethodAsync("Input.insertText", JsonSerializer.Serialize(new { text = "Das Herz pumpt das Blut durch den ganzen Körper und schlägt ungefähr siebzig Mal in jeder Minute." })));
                    Expect("a German note without the network", german, None("Deutsch"), "", 14000); Shot(german.Content, german.Editor, "none");
                    Wait(german.Editor.WebEditor!.Core!.ExecuteScriptAsync("scriblucent.editor().commands.selectAll()")); Wait(german.Editor.WebEditor!.Core!.CallDevToolsProtocolMethodAsync("Input.insertText", JsonSerializer.Serialize(new { text = "Hjärtat pumpar blodet genom hela kroppen och slår ungefär sjuttio gånger varje minut." })));
                    Expect("a Swedish note", german, None("Svenska"), "");
                }

                // Switched off, nothing is checked and nothing downloaded, also when it happens in the middle.
                void Off()
                {
                    NoteEditorWindow.SwitchSpellCheck(false); var off = Word("SpellCheckLanguageChooserOff");
                    var quiet = Open("Exam plan", english); Pump(2500); Expect("off, a note", quiet, off, ""); Check(!Directory.Exists(SpellCheckDictionaryService.Folder), "and nothing was downloaded");
                    Menu(quiet.Content); Check(!Shown().Items.OfType<MenuItem>().Any(i => i.IsCheckable || i.HasItems), "its menu offers no language"); SaveControlCapture(Shown(), $"spelling-menu-off-{theme}-{language}");
                    Choose(Word("SpellCheck")); Press(Key.Escape, 300); Expect("switched on there", quiet, Name("en_US"), "bloood");
                    var held = (IReadOnlyList<WeCantSpell.Hunspell.WordList>)typeof(NoteEditorWindow).GetField("_spellDictionaries", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(quiet.Editor)!; Check(held.Count == 1, "it holds its dictionary");
                    // The Lithuanian text is put in and the switch turned off while its dictionary comes.
                    Wait(quiet.Editor.WebEditor!.Core!.ExecuteScriptAsync("scriblucent.editor().commands.selectAll()")); Wait(quiet.Editor.WebEditor!.Core!.CallDevToolsProtocolMethodAsync("Input.insertText", JsonSerializer.Serialize(new { text = lithuanian.Replace('\n', ' ') })));
                    Check(Soon(() => SpellCheckDictionaryService.IsDownloading("lt"), 4000), "its dictionary is on the way"); NoteEditorWindow.SwitchSpellCheck(false); Pump(3000); Check(Has() == "en_US" && Directory.GetDirectories(SpellCheckDictionaryService.Folder).Length == 1, "switched off in the middle, it stops and leaves nothing behind: " + Has()); Expect("and it is quiet", quiet, off, "");
                    held = (IReadOnlyList<WeCantSpell.Hunspell.WordList>)typeof(NoteEditorWindow).GetField("_spellDictionaries", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(quiet.Editor)!; Check(held.Count == 0, "and holds no dictionary");
                    NoteEditorWindow.SwitchSpellCheck(true); Expect("on again", quiet, Name("lt_LT"), "krauują");
                }

                // A dictionary judges only words in its own letters: others are never marked, and hide nothing.
                void Alphabets()
                {
                    var words = Open("Exam plan", "The heart pumps bloood through the whole body.\nIn Chinese it is 心脏, in Japanese 心臓, in Korean 심장, in Hindi हृदय.\nIn Thai it is หัวใจ, in Arabic قلب, in Greek καρδιά and in Russian сердце."); Expect("words in other alphabets", words, Name("en_US"), "bloood"); Shot(words.Content, words.Editor, "alphabets");
                    var list = Open("The cell cycle", "apple - 苹果\nwatter - 水\nhouse - 房子\nbook - 书本\nbread - 面包\nwindow - 窗户\nbridge是桥梁\nschhool是学校"); Expect("a list of English and Chinese words", list, Name("en_US"), "watter schhool"); Shot(list.Content, list.Editor, "chinese");
                    Expect("a Chinese note", Open("Reading list", "心脏把血液输送到全身。它有四个腔室，每分钟大约跳动七十次。\n肺为血液提供氧气，并带走二氧化碳。"), None(SpellCheckDictionaryService.NativeName("zh-Hans")), ""); Check(Has() == "en_US", "only English was fetched: " + Has());
                    var czech = Open("Mendel's laws", "Srdce pumpuje krev do celého těla.\nMá čtyři komory a bije asi sedmdesátkrát za minutu.\nPlíce dodávají krvi kyslíkk."); Expect("a Czech note", czech, Name("cs_CZ"), "kyslíkk"); Shot(czech.Content, czech.Editor, "czech");
                }

                void InSettings()
                {
                    Expect("an English note", Open("Exam plan", english), Name("en_US"), "bloood"); Expect("a Lithuanian one", Open("Reading list", lithuanian), Name("lt_LT"), "krauują");
                    service.Window!.WindowState = WindowState.Minimized; main.Activate(); Pump(400);
                    var panel = main.SettingsPanelControl; Click((FrameworkElement)main.FindName("SidebarSettingsButton"), 1200); Click((RadioButton)panel.FindName("WorkspaceTab"), 500);
                    SaveControlCapture((FrameworkElement)main.Content, $"spelling-settings-{theme}-{language}"); var row = ControlTree(panel).OfType<SettingRow>().Single(r => r.Title == Word("SpellCheckLanguages"));
                    Click(ControlTree(row).OfType<System.Windows.Controls.Primitives.ButtonBase>().First(b => b.IsVisible), 700); ((FrameworkElement)panel.FindName("SpellCheckLanguagesList")).BringIntoView(); Pump(400); SaveControlCapture((FrameworkElement)main.Content, $"spelling-settings-open-{theme}-{language}");
                    var list = (ItemsControl)panel.FindName("SpellCheckLanguagesList"); var second = (FrameworkElement)list.ItemContainerGenerator.ContainerFromIndex(1);
                    Click(ControlTree(second).OfType<Button>().Single(), 600); Check(Has() == "en_US", "Lithuanian is deleted: " + Has()); Press(Key.Escape, 700);
                    service.Window.WindowState = WindowState.Normal; Pump(500); var after = Open("Reading list", null); Expect("its note is no longer checked, and it does not come back by itself", after, None("Lietuvių"), ""); Pump(1500); Check(Has() == "en_US", "still deleted");
                    Menu(after.Content); var more = Shown().Items.OfType<MenuItem>().Single(i => i.HasItems); Click(more, 700); var card = (FrameworkElement)((System.Windows.Controls.Primitives.Popup)more.Template.FindName("PART_Popup", more)).Child; SaveControlCapture(card, $"spelling-languages-{theme}-{language}"); Check(card.ActualHeight < 480 && ControlTree(card).OfType<ScrollViewer>().First() is { ScrollableHeight: > 200 }, $"the languages fit a small screen and scroll ({card.ActualHeight:0})"); var scroller = ControlTree(card).OfType<ScrollViewer>().First(); Press(Key.Right, 200); for (var i = 0; i < 14; i++) Press(Key.Down, 30); Check(more.IsSubmenuOpen && scroller.VerticalOffset > 100, $"the arrows scroll it ({scroller.VerticalOffset:0})"); SaveControlCapture(card, $"spelling-languages-end-{theme}-{language}"); Press(Key.Escape, 300); Press(Key.Escape, 500); Menu(after.Content); Click(Shown().Items.OfType<MenuItem>().Single(i => i.HasItems), 700); Choose(Name("lt_LT")); Expect("picked in the note, it comes", after, Name("lt_LT"), "krauują");
                    Menu(after.Content); Choose(Word("SpellCheck")); Press(Key.Escape, 400); Expect("switched off", after, Word("SpellCheckLanguageChooserOff"), "");
                }
            }

            void NotePage()
            {
                var note = vm.Notes.Items.Single(n => n.Title == "Exam plan"); service.OpenNote(note); var window = service.Window!; window.Width = 1300; window.Height = 800;
                var editor = (NoteEditorWindow)window.Sessions.Single().Editor; Until(() => editor.WebEditorDocumentReady, "The note did not open."); Pump(900);
                var content = window.Sessions.Single().Content; string Js(string script) => Wait(editor.WebEditor!.Core!.ExecuteScriptAsync(script)); double Width() => double.Parse(Js("document.querySelector('.note-surface p').getBoundingClientRect().width"), System.Globalization.CultureInfo.InvariantCulture);
                double Left() => double.Parse(Js("document.querySelector('.note-surface p').getBoundingClientRect().left"), System.Globalization.CultureInfo.InvariantCulture);
                double Page() => double.Parse(Js("document.getElementById('editor').clientWidth"), System.Globalization.CultureInfo.InvariantCulture);
                var column = Width(); Check(column < Page() - 200 && Math.Abs(Left() - (Page() - column) / 2) < 12, $"a note is a column in the middle ({column:0} of {Page():0})");
                Click((Button)content.FindName("MoreMenuButton"), 450); Choose(Word("NoteFullWidth")); Pump(500); Press(Key.Escape, 300);
                Check(Width() > column + 200, $"Full width fills the page ({Width():0})"); Check(Soon(() => Disk().Contains("\"IsFullWidth\":true") || Disk().Contains("\"IsFullWidth\": true"), 6000), "and is remembered with the note");
                Click((Button)content.FindName("MoreMenuButton"), 450); Choose(Word("NoteFullWidth")); Pump(500); Press(Key.Escape, 300); Check(Math.Abs(Width() - column) < 2, "and back");
                foreach (var width in new[] { 900d, 640 })
                {
                    window.Width = width; Pump(700);
                    Check(Js("document.getElementById('editor').scrollWidth <= document.getElementById('editor').clientWidth + 1") == "true", $"at {width:0} nothing is cut at the side (text {Width():0} of {Page():0})");
                    var bar = ControlTree(content).OfType<DocumentBar>().Single(); var past = ControlTree(bar).OfType<Button>().Where(b => b.IsVisible && b.ActualWidth > 0 && b.TranslatePoint(new Point(b.ActualWidth, 0), bar).X > bar.ActualWidth + 1).Select(b => b.Name).ToArray();
                    Check(past.Length == 0, $"and every button of the bar is in sight ({string.Join(",", past)})"); SaveControlCapture((FrameworkElement)window.Content, $"note-{width:0}-{theme}");
                }
            }
        }
        finally { foreach (Window window in _app.Windows.Cast<Window>().ToList()) window.Close(); }
        Console.WriteLine(failed == 0 ? "ALL PASS" : $"{failed} FAILED"); if (failed > 0) throw new InvalidOperationException($"{failed} checks failed in {part}.");
    }
}
