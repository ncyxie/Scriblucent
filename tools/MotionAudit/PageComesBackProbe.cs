using System.IO;
using System.Reflection;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Web.WebView2.Core;
using Scriblucent.Animations;
using Scriblucent.Controls;
using Scriblucent.Localization;
using Scriblucent.Models;
using Scriblucent.Services;
using Scriblucent.ViewModels;

internal static partial class Program
{
    /// <summary>
    /// A note's page is there every time it comes back: notes opened, left while they load, switched
    /// between at uneven moments, and the window made larger while another note is in front. After
    /// each step the page in sight must know that it is seen, have its room's size and draw frames.
    /// </summary>
    private static void ProbePageComesBack(int rounds, int seed, bool all, bool covered, string? storm)
    {
        var settings = new AppSettings { EnableAiFeatures = false, EnableSpellCheck = false };
        typeof(AppSettingsService).GetField("_cachedSettings", BindingFlags.Static | BindingFlags.NonPublic)!.SetValue(null, settings);
        LoadNativeControlResources("Light"); LocalizationService.SetCulture("en");
        MotionPolicy.Configure(MotionPreference.Full, false);
        var store = Path.Combine(_output, "store");
        Directory.CreateDirectory(store);
        var vm = new MainViewModel(settings, loadPersistedContent: false, applyThemeAndCulture: false) { PersistenceDirectoryOverride = store };
        Require(vm.TrySaveNotes(), "Could not initialize the isolated note store.");
        vm.EnsureEditorStoreLoaded(EditorDocumentKind.Note);
        var startup = System.Diagnostics.Stopwatch.StartNew();
        while (!vm.IsNotesDashboardReady && startup.ElapsedMilliseconds < 5000) Pump(25);
        var dashboard = new Window { DataContext = vm, Content = new TextBlock { Text = "Dashboard" }, Width = 800, Height = 600, ShowActivated = false, ShowInTaskbar = false };
        _app.MainWindow = dashboard;
        dashboard.Show(); Pump(50);
        var service = new EditorWorkspaceService(dashboard, vm);
        var notes = Enumerable.Range(0, 5).Select(i => vm.AddNoteFromDocument(new NoteDocument { Title = $"Note {i}", Content = i == 0 ? "" : string.Join("\n", Enumerable.Repeat($"Line of note {i}.", i * 40)) })).ToArray();
        Require(vm.TrySaveNotes(), "Could not save the fixture notes.");

        if (all)
        {
            vm.EnsureEditorStoreLoaded(EditorDocumentKind.Flashcards);
            service.OpenFlashcards(new FlashcardSetDocument { Title = "Cards", SourceNoteId = notes[1].Document.Id, Cards = [new() { Question = "Line of what?", Answer = "Line of note 1" }, new() { Question = "Something else", Answer = "Nothing here" }] });
            Pump(800);
        }
        // Another window over it: the browser stops drawing pages it finds covered.
        var above = new Window { Width = 1400, Height = 950, WindowStartupLocation = WindowStartupLocation.CenterScreen, ShowActivated = false, ShowInTaskbar = false, Topmost = true, Content = new TextBlock { Text = "Scriblucent test, closes by itself", Margin = new Thickness(30) } };
        var random = new Random(seed);
        var trail = new List<string>();
        var (bad, looked) = (0, 0);
        CoreWebView2Controller? Controller(SteadyWebView2 view)
        {
            for (var type = (Type?)view.GetType(); type is not null; type = type.BaseType)
                foreach (var field in type.GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                    if (field.Name == "m_webview2Base" && field.GetValue(view) is { } inner)
                        return (CoreWebView2Controller?)inner.GetType().GetProperty("CoreWebView2Controller", BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!.GetValue(inner);
            return null;
        }
        string? Trouble(NoteCardViewModel note, int within = 1600)
        {
            string? trouble = "not looked at";
            for (var clock = System.Diagnostics.Stopwatch.StartNew(); clock.ElapsedMilliseconds < within && (trouble = Look(note)) is not null;) Pump(60);
            return trouble;
        }
        string? Look(NoteCardViewModel note)
        {
            var editor = (Scriblucent.NoteEditorWindow)service.Window!.Sessions.Single(s => s.Key.Id == note.Document.Id).Editor;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            while (!editor.WebEditorDocumentReady && clock.ElapsedMilliseconds < 15000) Pump(20);
            if (!editor.WebEditorDocumentReady) return "never loaded";
            var surface = editor.WebEditor!;
            var view = surface.Children.OfType<SteadyWebView2>().Single();
            var core = surface.Core!;
            // From the outside too: what stands in the window, and whether the mouse arrives in the page.
            var picture = WindowPicture.Take(view.Handle);
            var shows = note == notes[0] || picture is not null && !WindowPicture.IsBlank(picture);
            Wait(core.ExecuteScriptAsync("window.__moved = 0; window.__watch ||= addEventListener('pointermove', () => window.__moved++, true) || true"));
            var render = PageWindow(view.Handle);
            for (var i = 0; i < 3; i++) { PageWindowNative.PostMessageW(render, 0x0200, 0, (IntPtr)((60 + 5 * i) << 16 | 200 + 5 * i)); Pump(8); }
            Wait(core.ExecuteScriptAsync("window.__drawn = 0; requestAnimationFrame(() => requestAnimationFrame(() => window.__drawn = 1))"));
            Pump(50);
            var state = JsonNode.Parse(Wait(core.ExecuteScriptAsync("({ w: innerWidth, h: innerHeight, seen: document.visibilityState, drawn: window.__drawn, moved: window.__moved })")))!;
            var control = Controller(view)!;
            var scale = System.Windows.Media.VisualTreeHelper.GetDpi(view).DpiScaleX;
            string All() => $"page {state.ToJsonString()} room {view.ActualWidth:0.#}x{view.ActualHeight:0.#} browser {control.Bounds.Width / scale:0.#}x{control.Bounds.Height / scale:0.#} visible {control.IsVisible}/{view.IsVisible} picture {(picture is null ? "none" : shows ? "drawn" : "BLANK")}";
            var right = Math.Abs((double)state["w"]! - view.ActualWidth) < 2 && Math.Abs((double)state["h"]! - view.ActualHeight) < 2;
            return right && (string)state["seen"]! == "visible" && (int)state["drawn"]! == 1 && (int)state["moved"]! > 0 && shows && control.IsVisible ? null : All();
        }

        try
        {
            if (storm == "open")
            {
                // Whatever is opened comes to the front, however hurried what went before it was.
                foreach (var kind in Enum.GetValues<EditorDocumentKind>()) vm.EnsureEditorStoreLoaded(kind);
                Pump(500);
                var hidden = new List<string>();
                AppDomain.CurrentDomain.FirstChanceException += (_, e) =>
                { if (e.Exception is InvalidCastException or InvalidOperationException or NullReferenceException or ArgumentException) lock (hidden) hidden.Add(e.Exception.GetType().Name + " " + new System.Diagnostics.StackTrace(1).ToString().Split('\n').Where(l => l.Contains("Scriblucent")).Take(4).Aggregate("", (a, b) => a + b.Trim() + " < ")); };
                _app.DispatcherUnhandledException += (_, e) => { Console.WriteLine("UNHANDLED " + e.Exception); e.Handled = true; };
                service.OpenNote(notes[1]); Pump(1200); service.Window!.ShowInTaskbar = false;
                service.OpenFlashcards(new FlashcardSetDocument { Title = "Cards", Cards = [new() { Question = "Q", Answer = "A" }] });
                service.OpenQuiz(new QuizDocument { Title = "Quiz" }); service.OpenMindMap(new MindMapDocument { Title = "Map", Root = new MindMapNode { Text = "Map" } });
                Pump(1500);
                object?[] Items() => [.. vm.Notes, .. vm.FlashcardSets.Items, .. vm.Quizzes.Items, .. vm.MindMaps.Items];
                var tabs = (TabControl)service.Window!.FindName("EditorTabs");
                var clock = System.Diagnostics.Stopwatch.StartNew();
                while (clock.Elapsed.TotalSeconds < rounds)
                {
                    trail.Clear();
                    for (var step = random.Next(1, 5); step > 0; step--)
                    {
                        var window = service.Window!;
                        switch (random.Next(6))
                        {
                            case 0: window.HandleEditorShortcut("ctrl+tab"); trail.Add("ctrl+tab"); break;
                            case 1 when window.Sessions.Count() > 3: window.CloseDocument(window.Sessions.ElementAt(random.Next(window.Sessions.Count())).Key); trail.Add("close"); break;
                            case 2: tabs.SelectedIndex = random.Next(tabs.Items.Count); trail.Add("tab"); break;
                            default: var any = Items(); service.OpenItem(any[random.Next(any.Length)], random.Next(4) == 0); trail.Add("open"); break;
                        }
                        Pump(random.Next(3) == 0 ? 0 : random.Next(0, 250));
                    }
                    var before = service.Window!.Sessions.Select(s => s.Key).ToHashSet();
                    EditorDocumentKey? wanted = null; string what;
                    if (random.Next(2) == 0 && before.Count < 14)
                    {
                        var kind = Enum.GetValues<EditorDocumentKind>()[random.Next(4)]; service.Create(kind); what = "new " + kind;
                    }
                    else
                    {
                        var every = Items(); var item = every[random.Next(every.Length)]; service.OpenItem(item); what = "opened " + item!.GetType().Name;
                        wanted = item switch { NoteCardViewModel n => new(EditorDocumentKind.Note, n.Document.Id), Scriblucent.Library.ILibraryItem d => new(d.Kind, d.Document.Id), _ => null };
                    }
                    Pump(random.Next(0, 500) + 60);
                    wanted ??= service.Window.Sessions.Select(s => s.Key).FirstOrDefault(k => !before.Contains(k));
                    looked++;
                    var front = service.Window.Sessions.Where(s => s.Content.IsVisible).Select(s => s.Key).ToArray();
                    if (front.Length == 1 && front[0] == wanted) continue;
                    bad++; Console.WriteLine($"FAIL {what}: in front {string.Join("/", front)}, wanted {wanted} | {string.Join(", ", trail)}");
                }
                foreach (var each in hidden.GroupBy(h => h).OrderByDescending(g => g.Count()).Take(12)) Console.WriteLine($"HIDDEN {each.Count()} x {each.Key}");
                Console.WriteLine($"{(bad == 0 ? "PASS" : "FAIL")} {looked - bad} of {looked} openings came to the front (seed {seed})");
                return;
            }
            if (storm is not null)
            {
                // Two loaded notes, switched between at uneven, short moments; or one page alone, hidden and shown.
                foreach (var note in notes.Skip(1).Take(2)) { service.OpenNote(note); service.Window!.ShowInTaskbar = false; Pump(1500); if (Trouble(note) is { } early)
                    {
                        bad++; looked++;
                        Console.WriteLine($"FAIL just opened, {note.Document.Title}: {early}");
                        Pump(3000); Console.WriteLine("     3 s later: " + (Trouble(note) ?? "fine"));
                        service.Window.Width += 20; Pump(200); Console.WriteLine("     after a resize: " + (Trouble(note) ?? "fine"));
                    }
                }
                var editor = (Scriblucent.NoteEditorWindow)service.Window!.Sessions.Single(s => s.Key.Id == notes[2].Document.Id).Editor;
                var view = editor.WebEditor!.Children.OfType<SteadyWebView2>().Single();
                var clock = System.Diagnostics.Stopwatch.StartNew();
                for (var round = 0; clock.Elapsed.TotalSeconds < rounds; round++)
                {
                    trail.Clear();
                    for (var step = random.Next(1, 5); step > 0; step--)
                    {
                        var (away, back) = (random.Next(3) == 0 ? 0 : random.Next(0, 160), random.Next(3) == 0 ? 0 : random.Next(0, 160));
                        trail.Add($"away {away} back {back}");
                        if (storm == "tabs") { service.OpenNote(notes[1]); Pump(away); service.OpenNote(notes[2]); }
                        else
                        {
                            if (storm == "memory") editor.WebEditor!.SetActive(false);
                            view.Visibility = Visibility.Hidden; Pump(away); view.Visibility = Visibility.Visible;
                            if (storm == "memory") editor.WebEditor!.SetActive(true);
                        }
                        Pump(back);
                    }
                    looked++;
                    if (Trouble(notes[2], 900) is not { } trouble) continue;
                    bad++;
                    Console.WriteLine($"FAIL storm {storm} look {round}: {trouble} | {string.Join(", ", trail)}");
                    service.Window.Width += round % 2 == 0 ? 20 : -20; Pump(200);
                    Console.WriteLine("     after a resize: " + (Trouble(notes[2]) ?? "fine"));
                }
            }
            for (var round = 0; storm is null && round < rounds; round++)
            {
                var steps = random.Next(1, 5);
                NoteCardViewModel last = notes[0];
                for (var step = 0; step < steps; step++)
                {
                    last = notes[random.Next(notes.Length)];
                    var open = service.Window?.Sessions.Any(s => s.Key.Id == last.Document.Id) == true;
                    if (open && random.Next(4) == 0) { service.Window!.CloseDocument(service.Window.Sessions.Single(s => s.Key.Id == last.Document.Id).Key); trail.Add($"close {last.Document.Title}"); Pump(random.Next(0, 60)); }
                    service.OpenNote(last);
                    if (service.Window is { } window)
                    {
                        window.ShowInTaskbar = false;
                        if (random.Next(5) == 0) { window.Width = random.Next(900, 1300); trail.Add($"width {window.Width}"); }
                    }
                    var wait = random.Next(3) switch { 0 => random.Next(0, 20), 1 => random.Next(20, 150), _ => random.Next(150, 700) };
                    if (covered && random.Next(3) == 0)
                    {
                        if (above.IsVisible) above.Hide(); else above.Show();
                        trail.Add(above.IsVisible ? "covered" : "uncovered"); Pump(random.Next(0, 900));
                    }
                    if (all && service.Window is { } around)
                        switch (random.Next(8))
                        {
                            case 0: around.PagesShortcut("ctrl+\\"); trail.Add("pages"); break;
                            case 1:
                                WindowMotion.Cover(around); trail.Add("dialog"); Pump(random.Next(0, 200));
                                if (random.Next(2) == 0) { last = notes[random.Next(notes.Length)]; service.OpenNote(last); trail.Add("behind it " + last.Document.Title); Pump(random.Next(0, 200)); }
                                WindowMotion.Uncover(around); break;
                            case 2 or 3:
                                var set = around.Sessions.Single(s => s.Key.Kind == EditorDocumentKind.Flashcards);
                                around.FocusDocument(set.Key); Pump(random.Next(0, 300));
                                var editor = (Scriblucent.Views.FlashcardsPreviewWindow)set.Editor;
                                var panel = (NotePanel)editor.GetType().GetProperty("Note", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(editor)!;
                                panel.Toggle(new("first", places => places.Find("Line of what?", "Line of note 1"), null, _ => { }));
                                trail.Add("note beside cards"); Pump(random.Next(0, 900));
                                service.OpenNote(last); break;
                        }
                    trail.Add($"{(open ? "show" : "open")} {last.Document.Title} +{wait}"); Pump(wait);
                }
                if (above.IsVisible) { above.Hide(); trail.Add("uncovered"); }
                looked++;
                if (Trouble(last) is not { } trouble) continue;
                bad++;
                Console.WriteLine($"{(trouble.Contains("visible True/True") ? "FAIL SHOWN BUT DEAD" : "FAIL hidden")} round {round} {last.Document.Title}: {trouble}");
                Console.WriteLine("     before: " + string.Join(", ", trail.TakeLast(9)));
                service.Window!.Width += 20; Pump(300);
                Console.WriteLine("     after a resize: " + (Trouble(last) ?? "fine"));
                WindowMotion.Cover(service.Window); Pump(150); WindowMotion.Uncover(service.Window); Pump(100);
                Console.WriteLine("     after a dialog: " + (Trouble(last) ?? "fine"));
            }
            Console.WriteLine($"{(bad == 0 ? "PASS" : "FAIL")} {looked - bad} of {looked} looks found the page there (seed {seed})");
        }
        finally { above.Close(); service.Window?.Close(); Pump(200); dashboard.Close(); }
    }

    private static IntPtr PageWindow(IntPtr host)
    {
        var found = IntPtr.Zero;
        PageWindowNative.EnumChildWindows(host, (window, _) =>
        {
            var name = new System.Text.StringBuilder(64); PageWindowNative.GetClassNameW(window, name, 64);
            if (name.ToString() == "Chrome_RenderWidgetHostHWND") found = window;
            return found == IntPtr.Zero;
        }, IntPtr.Zero);
        return found;
    }
}

internal static class PageWindowNative
{
    internal delegate bool Each(IntPtr window, IntPtr value);
    [System.Runtime.InteropServices.DllImport("user32.dll")] internal static extern bool EnumChildWindows(IntPtr parent, Each each, IntPtr value);
    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)] internal static extern int GetClassNameW(IntPtr window, System.Text.StringBuilder name, int most);
    [System.Runtime.InteropServices.DllImport("user32.dll")] internal static extern bool PostMessageW(IntPtr window, int message, IntPtr w, IntPtr l);
}
