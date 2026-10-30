using System.IO;
using System.Reflection;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using Scriblucent;
using Scriblucent.Animations;
using Scriblucent.Localization;
using Scriblucent.Models;
using Scriblucent.Services;
using Scriblucent.ViewModels;
using WeCantSpell.Hunspell;

internal static partial class Program
{
    /// <summary>
    /// Fast typing ("spamming" keys) in a real editor window: a burst of keys every 10 ms into a
    /// normal note, with spell-check on (most words misspelled) and off. Reports input-to-paint,
    /// long tasks and frames from the page, and with SCRIBLUCENT_PROBE_PROFILE=1 the page's
    /// CPU profile of the spell-check-on burst (inclusive time per function).
    /// </summary>
    private static void ProbeWebEditorTyping()
    {
        var cache = (Dictionary<string, WordList>)typeof(SpellCheckDictionaryService)
            .GetField("LoadedDictionaries", BindingFlags.Static | BindingFlags.NonPublic)!.GetValue(null)!;
        cache["audit-proofing"] = WordList.CreateFromWords(["This", "is", "a", "and", "text", "note"]);
        var settings = new AppSettings
        {
            EnableAutoSave = false, EnableAiFeatures = false, EnableSpellCheck = true, SpellCheckLanguageKey = "audit-proofing",
            UseWebEditor = true, IsEditorFontPanelOpen = true
        };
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
        var report = new List<string>();
        void Line(string text) { report.Add(text); Console.WriteLine(text); }
        var words = new[] { "labas", "rytas", "kaip", "sekasi", "šiandien", "gerai", "ačiū", "puiku", "matau", "rašau" };
        var paragraphCount = int.TryParse(Environment.GetEnvironmentVariable("SCRIBLUCENT_PROBE_PARAGRAPHS"), out var requested) ? requested : 40;
        var paragraphs = Enumerable.Range(0, paragraphCount).Select(i => string.Join(' ', Enumerable.Range(0, 18).Select(w => words[(i + w * 3) % words.Length])));
        var note = vm.AddNoteFromDocument(new NoteDocument { Title = "Typing", Content = string.Join('\n', paragraphs) });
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
            string Cdp(string method, string json) => Wait(core.CallDevToolsProtocolMethodAsync(method, json));
            window.Activate(); editor.WebEditor.Focus(); Pump(1500);
            // SCRIBLUCENT_PROBE_CSS: extra page CSS for experiments (e.g. another squiggle style).
            if (Environment.GetEnvironmentVariable("SCRIBLUCENT_PROBE_CSS") is { Length: > 0 } css)
                Js($"(() => {{ const s = document.createElement('style'); s.textContent = {JsonValue.Create(css)!.ToJsonString()}; document.head.appendChild(s); }})()");
            Line($"squiggles before typing: {Js("document.querySelectorAll('.spell-block > div').length")}");

            void StartProfile() { Cdp("Profiler.enable", "{}"); Cdp("Profiler.setSamplingInterval", "{\"interval\":200}"); Cdp("Profiler.start", "{}"); }
            void PrintProfile()
            {
            var profileResult = JsonNode.Parse(Cdp("Profiler.stop", "{}"))!["profile"]!;
            var nodes = profileResult["nodes"]!.AsArray().Select(node => node!.AsObject()).ToList();
            var samples = profileResult["samples"]!.AsArray().Select(sample => sample!.GetValue<int>()).ToList();
            var msPerHit = profileResult["timeDeltas"]!.AsArray().Sum(delta => delta!.GetValue<double>()) / 1000.0 / Math.Max(1, samples.Count);
            var byId = nodes.ToDictionary(node => node["id"]!.GetValue<int>());
            var parent = new Dictionary<int, int>();
            foreach (var node in nodes)
                foreach (var child in (node["children"] as JsonArray) ?? [])
                    parent[child!.GetValue<int>()] = node["id"]!.GetValue<int>();
            string Name(int id) { var frame = byId[id]["callFrame"]!; return $"{frame["functionName"]} {Path.GetFileName(frame["url"]!.GetValue<string>())}:{frame["lineNumber"]}"; }
            var self = new Dictionary<string, int>();
            var inclusive = new Dictionary<string, int>();
            foreach (var sample in samples)
            {
                self[Name(sample)] = self.GetValueOrDefault(Name(sample)) + 1;
                var seen = new HashSet<string>();
                for (int? id = sample; id is { } current; id = parent.TryGetValue(current, out var up) ? up : null)
                    if (seen.Add(Name(current))) inclusive[Name(current)] = inclusive.GetValueOrDefault(Name(current)) + 1;
            }
            foreach (var (fn, hits) in inclusive.Where(pair => !pair.Key.StartsWith("(idle)", StringComparison.Ordinal)).OrderByDescending(pair => pair.Value).Take(45))
                Line($"  incl {hits * msPerHit,7:F1} ms  self {self.GetValueOrDefault(fn) * msPerHit,7:F1} ms  {fn}");
            }

            void Burst(string name, bool profile)
            {
                Js("(() => { const e = scriblucent.editor(); e.commands.focus(); e.commands.setTextSelection(e.state.doc.child(5).nodeSize + e.state.doc.child(0).nodeSize * 5); })()");
                Pump(300);
                if (profile) StartProfile();
                Wait(core.ExecuteScriptAsync("scriblucent.perf.start()"));
                Pump(100);
                var text = "asdf qwer zxcv tyui ghjk bnm ";
                var typing = System.Diagnostics.Stopwatch.StartNew();
                var keys = int.TryParse(Environment.GetEnvironmentVariable("SCRIBLUCENT_PROBE_KEYS"), out var requestedKeys) ? requestedKeys : 240;
                for (var i = 0; i < keys; i++)
                {
                    var c = text[i % text.Length].ToString();
                    var key = c == " " ? "\" \",\"code\":\"Space\",\"windowsVirtualKeyCode\":32" : $"\"{c}\",\"code\":\"Key{c.ToUpperInvariant()}\",\"windowsVirtualKeyCode\":{(int)char.ToUpperInvariant(c[0])}";
                    Cdp("Input.dispatchKeyEvent", $"{{\"type\":\"keyDown\",\"key\":{key},\"text\":\"{c}\"}}");
                    Cdp("Input.dispatchKeyEvent", $"{{\"type\":\"keyUp\",\"key\":{key}}}");
                    // About 100 keys a second, with a short pause now and then, as when typing fast.
                    if (i % 40 == 39) Pump(250); else Pump(10);
                }
                var elapsed = typing.ElapsedMilliseconds;
                Pump(1200);
                var result = JsonNode.Parse(JsonNode.Parse(Wait(core.ExecuteScriptAsync("JSON.stringify(scriblucent.perf.stop())")))!.GetValue<string>())!.AsObject();
                var frames = result["frames"]!.AsArray().Select(f => f!.GetValue<double>()).OrderBy(f => f).ToList();
                var events = result["events"]!.AsArray().Select(e => e!.AsObject()).Where(e => e["name"]!.GetValue<string>() is "keydown" or "keypress" or "keyup" or "beforeinput" or "input").ToList();
                var tasks = result["longTasks"]!.AsArray().Select(t => t!.GetValue<double>()).ToList();
                double Pct(double p) => frames.Count == 0 ? 0 : frames[(int)Math.Min(frames.Count - 1, Math.Floor(p * frames.Count))];
                Line($"{name}: {keys} keys in {elapsed} ms; input-to-paint >=16 ms: {events.Count} (max {(events.Count == 0 ? 0 : events.Max(e => e["duration"]!.GetValue<double>())):F0} ms), "
                    + $"long tasks {tasks.Count} (total {tasks.Sum():F0} ms, max {(tasks.Count == 0 ? 0 : tasks.Max()):F0} ms), frames p50 {Pct(.5):F1} p90 {Pct(.9):F1} p99 {Pct(.99):F1} max {(frames.Count == 0 ? 0 : frames[^1]):F1} ms; "
                    + $"squiggles {Js("document.querySelectorAll('.spell-block > div').length")}");
                if (profile) PrintProfile();
            }

            void Scroll(string name, bool profile)
            {
                if (profile) StartProfile();
                Wait(core.ExecuteScriptAsync("scriblucent.perf.start()"));
                Pump(100);
                // Wheel notches as a fast scroll down: 60 notches, 25 ms apart.
                for (var i = 0; i < 60; i++)
                {
                    Cdp("Input.dispatchMouseEvent", "{\"type\":\"mouseWheel\",\"x\":400,\"y\":300,\"deltaX\":0,\"deltaY\":120}");
                    Pump(25);
                }
                Pump(800);
                var result = JsonNode.Parse(JsonNode.Parse(Wait(core.ExecuteScriptAsync("JSON.stringify(scriblucent.perf.stop())")))!.GetValue<string>())!.AsObject();
                var frames = result["frames"]!.AsArray().Select(f => f!.GetValue<double>()).OrderBy(f => f).ToList();
                var tasks = result["longTasks"]!.AsArray().Select(t => t!.GetValue<double>()).ToList();
                var scroll = result["scrollResponse"]!.AsArray().Select(t => t!.GetValue<double>()).ToList();
                double Pct(double p) => frames.Count == 0 ? 0 : frames[(int)Math.Min(frames.Count - 1, Math.Floor(p * frames.Count))];
                Line($"{name}: frames {frames.Count} p50 {Pct(.5):F1} p90 {Pct(.9):F1} p99 {Pct(.99):F1} max {(frames.Count == 0 ? 0 : frames[^1]):F1} ms, frames >9 ms {frames.Count(f => f > 9)}, "
                    + $"long tasks {tasks.Count} (max {(tasks.Count == 0 ? 0 : tasks.Max()):F0} ms)"
                    + (scroll.Count > 0 ? $", wheel-to-scroll {scroll.Average():F1} ms avg, {scroll.Max():F1} max" : ""));
                if (profile) PrintProfile();
                Js("document.getElementById('editor').scrollTop = 0"); Pump(500);
            }

            // SCRIBLUCENT_PROBE_ONLY=scroll|typing runs just those scenarios (quicker while iterating);
            // SCRIBLUCENT_PROBE_KEYS sets the burst length (240 by default).
            var only = Environment.GetEnvironmentVariable("SCRIBLUCENT_PROBE_ONLY");
            bool Wanted(string kind) => string.IsNullOrEmpty(only) || only == kind;
            var profileOn = Environment.GetEnvironmentVariable("SCRIBLUCENT_PROBE_PROFILE") == "1";
            var profileScroll = Environment.GetEnvironmentVariable("SCRIBLUCENT_PROBE_PROFILE") == "scroll";
            if (Wanted("scroll")) Scroll("scroll, spell-check on", profileScroll);
            if (Wanted("typing")) Burst("spell-check on", profileOn);
            settings.EnableSpellCheck = false;
            editor.ApplySpellCheckPreference(false);
            Pump(500);
            if (Wanted("scroll")) Scroll("scroll, spell-check off", false);
            if (Wanted("typing")) Burst("spell-check off", false);

            // The find bar open on a common word (about one word in ten), as the user searches.
            editor.GetType().GetMethod("OpenFindBar", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(editor, [false]);
            ((TextBox)editor.FindName("FindQueryBox")).Text = "labas";
            Pump(1200);
            Line($"find: {((TextBlock)editor.FindName("FindStatusText")).Text}, highlights {Js("document.querySelectorAll('.find-layer > div').length")}");
            if (Wanted("scroll")) Scroll("scroll, find highlights", Environment.GetEnvironmentVariable("SCRIBLUCENT_PROBE_PROFILE") == "find");
            editor.WebEditor.Focus(); Pump(200);
            if (Wanted("typing")) Burst("typing, find bar open", false);
            Line($"find after typing: {((TextBlock)editor.FindName("FindStatusText")).Text}, highlights {Js("document.querySelectorAll('.find-layer > div').length")}");
            File.WriteAllLines(Path.Combine(_output, "web-editor-typing.txt"), report);
        }
        finally
        {
            RespondToWorkspaceDialogs(ModernDialogResult.Primary, ModernDialogResult.Primary, ModernDialogResult.Primary);
            WindowCloseCascade.TryCloseOwnedWindows(dashboard);
            dashboard.Close(); Pump(100);
        }
    }
}
