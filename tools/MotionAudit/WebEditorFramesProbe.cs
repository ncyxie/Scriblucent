using System.IO;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Threading;
using Scriblucent.Controls;
using Scriblucent.Services.WebEditor;

internal static partial class Program
{
    /// <summary>
    /// The web editor's go/no-go measurement: a ~100k-character note (plain, or with lists,
    /// marks and tables via SCRIBLUCENT_RICH_DOC=1), driven with real key and wheel input through
    /// the DevTools protocol. Reports the browser's input-to-next-paint durations (Event Timing,
    /// which only reports events of 16 ms or more), long tasks, frame intervals and the delay
    /// from a wheel notch to the first scroll movement.
    /// </summary>
    private static void ProbeWebEditorFrames()
    {
        var rich = Environment.GetEnvironmentVariable("SCRIBLUCENT_RICH_DOC") == "1";
        var window = new Window { Width = 1100, Height = 820, Title = "Web editor frames", WindowStartupLocation = WindowStartupLocation.CenterScreen };
        var surface = new WebEditorSurface();
        window.Content = surface;
        window.Show(); window.Activate(); Pump(200);
        var report = new List<string>();
        void Line(string text) { report.Add(text); Console.WriteLine(text); }
        try
        {
            Wait(surface.InitializeAsync(System.Windows.Media.Colors.White));
            var doc = BuildProbeDocument(rich);
            var loadClock = System.Diagnostics.Stopwatch.StartNew();
            Wait(surface.LoadAsync(doc, new JsonObject { ["fontFamily"] = "Calibri", ["fontSize"] = 14 }));
            Line($"document: {ScribDocText.Plain(doc).Length} characters ({(rich ? "rich" : "plain")}), load {loadClock.ElapsedMilliseconds} ms");
            Pump(1500);
            var core = surface.Core!;
            string Cdp(string method, string json) => Wait(core.CallDevToolsProtocolMethodAsync(method, json));
            void Key(string key, string code, int vk, int modifiers = 0, string? text = null)
            {
                var textPart = text is null ? "" : $",\"text\":\"{text}\"";
                Cdp("Input.dispatchKeyEvent", $"{{\"type\":\"{(text is null ? "rawKeyDown" : "keyDown")}\",\"modifiers\":{modifiers},\"key\":\"{key}\",\"code\":\"{code}\",\"windowsVirtualKeyCode\":{vk}{textPart}}}");
                Cdp("Input.dispatchKeyEvent", $"{{\"type\":\"keyUp\",\"modifiers\":{modifiers},\"key\":\"{key}\",\"code\":\"{code}\",\"windowsVirtualKeyCode\":{vk}}}");
            }
            void Wheel(int notches, int spacingMs)
            {
                for (var i = 0; i < notches; i++)
                {
                    Cdp("Input.dispatchMouseEvent", "{\"type\":\"mouseWheel\",\"x\":500,\"y\":400,\"deltaX\":0,\"deltaY\":120}");
                    Pump(spacingMs);
                }
            }
            // Click into the text so the editor has focus and a caret.
            Cdp("Input.dispatchMouseEvent", "{\"type\":\"mousePressed\",\"x\":300,\"y\":60,\"button\":\"left\",\"clickCount\":1}");
            Cdp("Input.dispatchMouseEvent", "{\"type\":\"mouseReleased\",\"x\":300,\"y\":60,\"button\":\"left\",\"clickCount\":1}");
            Pump(300);

            void Scenario(string name, Action action, int settleMs)
            {
                Wait(core.ExecuteScriptAsync("scriblucent.perf.start()"));
                Pump(100);
                action();
                Pump(settleMs);
                var json = Wait(core.ExecuteScriptAsync("JSON.stringify(scriblucent.perf.stop())"));
                var result = JsonNode.Parse(JsonNode.Parse(json)!.GetValue<string>())!.AsObject();
                var frames = result["frames"]!.AsArray().Select(f => f!.GetValue<double>()).ToList();
                var events = result["events"]!.AsArray().Select(e => e!.AsObject()).ToList();
                var tasks = result["longTasks"]!.AsArray().Select(t => t!.GetValue<double>()).ToList();
                var scroll = result["scrollResponse"]!.AsArray().Select(t => t!.GetValue<double>()).ToList();
                frames.Sort();
                double Pct(double p) => frames.Count == 0 ? 0 : frames[(int)Math.Min(frames.Count - 1, Math.Floor(p * frames.Count))];
                var slowEvents = events.Where(e => e["name"]!.GetValue<string>() is "keydown" or "keypress" or "keyup" or "wheel" or "pointerdown").ToList();
                Line($"{name}: input-to-paint >=16 ms: {slowEvents.Count} (max {(slowEvents.Count == 0 ? 0 : slowEvents.Max(e => e["duration"]!.GetValue<double>())):F0} ms), "
                    + $"long tasks {tasks.Count} (max {(tasks.Count == 0 ? 0 : tasks.Max()):F0} ms), frames {frames.Count} p50 {Pct(.5):F1} p90 {Pct(.9):F1} max {(frames.Count == 0 ? 0 : frames[^1]):F1} ms, "
                    + $"frames >9 ms {frames.Count(f => f > 9)}"
                    + (scroll.Count > 0 ? $", wheel-to-scroll {scroll.Average():F1} ms avg, {scroll.Max():F1} max" : ""));
            }

            Scenario("select all", () => Key("a", "KeyA", 65, modifiers: 2), 800);
            Scenario("collapse (click)", () =>
            {
                Cdp("Input.dispatchMouseEvent", "{\"type\":\"mousePressed\",\"x\":300,\"y\":60,\"button\":\"left\",\"clickCount\":1}");
                Cdp("Input.dispatchMouseEvent", "{\"type\":\"mouseReleased\",\"x\":300,\"y\":60,\"button\":\"left\",\"clickCount\":1}");
            }, 600);
            Scenario("type 30 characters", () =>
            {
                for (var i = 0; i < 30; i++) { Key("x", "KeyX", 88, text: "x"); Pump(35); }
            }, 600);
            Scenario("backspace x10", () =>
            {
                for (var i = 0; i < 10; i++) { Key("Backspace", "Backspace", 8); Pump(35); }
            }, 600);
            Scenario("wheel scroll 20 notches", () => Wheel(20, 40), 800);
            Scenario("select all", () => Key("a", "KeyA", 65, modifiers: 2), 800);
            Scenario("wheel scroll with all selected", () => Wheel(20, 40), 800);
            Scenario("shift+down x5 with all selected", () =>
            {
                for (var i = 0; i < 5; i++) { Key("ArrowDown", "ArrowDown", 40, modifiers: 8); Pump(60); }
            }, 600);
            Scenario("select all, type over it", () => { Key("a", "KeyA", 65, modifiers: 2); Pump(200); Key("y", "KeyY", 89, text: "y"); }, 800);
            Scenario("undo", () => Key("z", "KeyZ", 90, modifiers: 2), 1500);
            var flushClock = System.Diagnostics.Stopwatch.StartNew();
            var snapshot = Wait(surface.FlushAsync());
            Line($"flush (save snapshot): {flushClock.ElapsedMilliseconds} ms, {snapshot.Content.Length} JSON characters, version {snapshot.Version}");
            File.WriteAllLines(Path.Combine(_output, "web-editor-frames.txt"), report);
        }
        finally { window.Close(); Pump(50); }
    }

    private static JsonObject BuildProbeDocument(bool rich)
    {
        var words = new[] { "qwerty", "zxcvb", "plorkt", "wumblex", "snarfo", "glimbat", "trezzle", "vonkip", "drumpel", "fazzoq" };
        string Sentence(int i, int count) => string.Join(' ', Enumerable.Range(0, count).Select(w => words[(i + w * 3) % words.Length]));
        JsonObject Text(string text, params string[] marks)
        {
            var node = new JsonObject { ["type"] = "text", ["text"] = text };
            if (marks.Length > 0) node["marks"] = new JsonArray(marks.Select(m => (JsonNode)new JsonObject { ["type"] = m }).ToArray());
            return node;
        }
        JsonObject Para(params JsonNode[] content) => new() { ["type"] = "paragraph", ["content"] = new JsonArray(content) };
        var blocks = new List<JsonNode>();
        for (var i = 0; i < 1000; i++)
        {
            if (!rich) { blocks.Add(Para(Text(Sentence(i, 14)))); continue; }
            if (i % 40 == 10)
            {
                var items = Enumerable.Range(0, 4).Select(k => (JsonNode)new JsonObject
                {
                    ["type"] = "listItem", ["content"] = new JsonArray(Para(Text(Sentence(i + k, 8))))
                }).ToArray();
                blocks.Add(new JsonObject { ["type"] = "bulletList", ["content"] = new JsonArray(items) });
                i += 3;
            }
            else if (i % 40 == 25)
            {
                var rows = Enumerable.Range(0, 3).Select(r => (JsonNode)new JsonObject
                {
                    ["type"] = "tableRow",
                    ["content"] = new JsonArray(Enumerable.Range(0, 2).Select(c => (JsonNode)new JsonObject
                    {
                        ["type"] = "tableCell", ["content"] = new JsonArray(Para(Text(Sentence(i + r + c, 5))))
                    }).ToArray())
                }).ToArray();
                blocks.Add(new JsonObject { ["type"] = "table", ["content"] = new JsonArray(rows) });
                i += 2;
            }
            else
            {
                blocks.Add(Para(Text(Sentence(i, 5) + " "), Text(Sentence(i + 1, 2), "bold"), Text(" " + Sentence(i + 2, 3) + " "),
                    Text(Sentence(i + 3, 2), "italic"), Text(" " + Sentence(i + 4, 2))));
            }
        }
        return ScribDoc.Doc(blocks.ToArray());
    }

    /// <summary>Waits for a task while keeping the dispatcher (and WebView2 callbacks) running.</summary>
    private static T Wait<T>(Task<T> task)
    {
        var frame = new DispatcherFrame();
        task.ContinueWith(_ => frame.Continue = false, TaskScheduler.FromCurrentSynchronizationContext());
        if (!task.IsCompleted) Dispatcher.PushFrame(frame);
        return task.GetAwaiter().GetResult();
    }

    private static void Wait(Task task) => Wait(task.ContinueWith(t => { t.GetAwaiter().GetResult(); return 0; }, TaskScheduler.FromCurrentSynchronizationContext()));
}
