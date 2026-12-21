using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Scriblucent;
using Scriblucent.Models;
using Scriblucent.Services;
using Scriblucent.Services.WebEditor;
using Scriblucent.ViewModels;

internal static partial class Program
{
    /// <summary>
    /// Memory over a long session: the real window on a large library, round after round of what
    /// people do (every dashboard, scrolling, searching, opening and closing notes with pictures).
    /// Memory must settle after the first rounds, browser pages must go when their notes close,
    /// and the whole must stay under a ceiling.
    /// </summary>
    private static void ProbeMemory(string? source, int rounds)
    {
        var report = new List<string>();
        void Mark(string line) { report.Add(line); Console.WriteLine(line); File.WriteAllLines(Path.Combine(_output, "memory.txt"), report); }
        var store = Path.Combine(_output, "store");
        if (Directory.Exists(store)) Directory.Delete(store, true);
        if (source is null) WriteMemoryLibrary(store);
        else CopyLibrary(source, store);

        AppSettingsService.SettingsDirectoryOverride = store;
        var settings = new AppSettings { Theme = "Light", LastView = "Notes", EnableAutoSave = false, EnableAiFeatures = false, EnableSpellCheck = false };
        typeof(AppSettingsService).GetField("_cachedSettings", BindingFlags.NonPublic | BindingFlags.Static)!.SetValue(null, settings);
        WebEditorHost.MediaDirectoryOverride = Path.Combine(store, "NotesMedia");
        LoadNativeControlResources(settings.Theme);
        var window = new MainWindow(settings) { Width = 1280, Height = 900, ShowInTaskbar = false };
        _app.MainWindow = window;
        var vm = (MainViewModel)window.DataContext; vm.PersistenceDirectoryOverride = store;
        var samples = new List<MemorySample>();
        try
        {
            var start = Stopwatch.StartNew();
            window.Show(); window.Activate();
            WaitLoading(() => vm.IsActiveDashboardReady, 60000);
            Mark($"INFO {vm.Notes.Count} pages ready in {start.ElapsedMilliseconds} ms");
            // Card previews and, on a library's first start, the texts' search index are made in the background.
            Pump(8000);
            var loaded = MeasureMemory(); Mark($"INFO after start: {loaded}");

            var notes = vm.Notes.ToList();
            // A card knows its pictures once shown; the note's own text says so from the start.
            var withPictures = notes.Where(n => n.Document.Images is { Count: > 0 } || n.Document.Text.Read()?.Contains("\"type\":\"image\"", StringComparison.Ordinal) == true).Take(20).ToList();
            var longest = notes.OrderByDescending(n => NoteLength(n)).Take(Math.Max(3, rounds)).ToList();
            var ordinary = notes.Skip(notes.Count / 3).Except(withPictures).Except(longest).ToList();
            Require(withPictures.Count > 0 && ordinary.Count > 0, "The library needs notes with pictures and ordinary notes.");
            Mark($"INFO notes opened each round: a long one (longest {longest[0].Document.Content.Length / 1000} K characters), one of {withPictures.Count} with pictures, an ordinary one");
            string[] words = ["the", "note", "and", "ab"];
            var page = (FrameworkElement)window.FindName("NotesDashboardView");

            Mark("round   .NET MB   app private WS MB   app commit MB   card pictures MB   browser MB   browser processes");
            for (var round = 1; round <= rounds; round++)
            {
                foreach (var show in new[] { vm.ShowFlashcardsCommand, vm.ShowMindMapsCommand, vm.ShowQuizzesCommand, vm.ShowNotesCommand })
                { show.Execute(null); WaitLoading(() => vm.IsActiveDashboardReady, 30000); Pump(400); }

                var viewer = (ScrollViewer)page.FindName("DashboardScrollViewer");
                // Different places each round, as a long session reaches card after card.
                for (var step = 1; step <= 8; step++) { viewer.ScrollToVerticalOffset(viewer.ScrollableHeight * ((step + round * 0.37) % 8) / 8); Pump(120); }
                viewer.ScrollToTop(); Pump(300);

                var word = words[round % words.Length];
                vm.SearchQuery = word;
                WaitLoading(() => LargeField<string?>(vm, "_textMatchesQuery") == word, 20000); Pump(500);
                vm.SearchQuery = string.Empty; Pump(400);

                var service = window.EditorWorkspace;
                foreach (var note in new[] { longest[round % longest.Count], withPictures[round % withPictures.Count], ordinary[round * 37 % ordinary.Count] })
                {
                    service.OpenNote(note);
                    var tabs = service.Window!; tabs.ShowInTaskbar = false;
                    var editor = (NoteEditorWindow)tabs.Sessions.Single(s => s.Key.Id == note.Document.Id).Editor;
                    WaitLoading(() => editor.WebEditorDocumentReady, 30000); Pump(600);
                }
                var workspace = service.Window!;
                Require(workspace.PreflightWorkspaceClose(), "The notes could not be closed.");
                workspace.CloseAfterPreflight(); Pump(1500);

                var sample = MeasureMemory(); samples.Add(sample);
                Mark($"{round,5} {sample.Managed,9:F1} {sample.PrivateSet,19:F1} {sample.Commit,15:F1} {sample.CardPictures,18:F1} {sample.Browser,12:F1} {sample.BrowserProcesses,19}");
            }

            // The first rounds fill caches (card pictures, editor code, the spare editor page); after
            // them, memory must stay level: rising over every later round means something is kept.
            // Medians of five rounds, as single rounds swing by tens of MB (the browser's caches, the
            // pooled buffers of the last long note opened).
            var settled = samples.Skip(Math.Min(5, rounds / 3)).ToList();
            static double Median(IEnumerable<double> values) { var sorted = values.Order().ToList(); return sorted[sorted.Count / 2]; }
            double Rise(Func<MemorySample, double> value) => Median(settled.TakeLast(5).Select(value)) - Median(settled.Take(5).Select(value));
            Mark($"INFO after warm-up, rounds {rounds - settled.Count + 1}-{rounds}: .NET {Rise(s => s.Managed):+0.0;-0.0} MB, app {Rise(s => s.PrivateSet):+0.0;-0.0} MB, app commit {Rise(s => s.Commit):+0.0;-0.0} MB, browser {Rise(s => s.Browser):+0.0;-0.0} MB");
            Check(Rise(s => s.Managed) < 8, ".NET memory stays level after warm-up", ".NET memory kept rising after warm-up");
            Check(Rise(s => s.Commit) < 60, "the app's own memory stays level after warm-up", "the app's own memory kept rising after warm-up");
            Check(Rise(s => s.Browser) < 60, "closed notes give their browser memory back", "browser memory kept rising as notes opened and closed");
            Check(settled.Max(s => s.BrowserProcesses) <= settled[0].BrowserProcesses, "no browser process is left behind by a closed note", "browser processes piled up as notes opened and closed");
            // About twice what normal use reaches (measured 2026-12-21: ~330 MB here, ~480 MB on a
            // 10,776-page library): a gross mistake, such as note texts held in memory again, fails at once.
            var ceiling = source is null ? 600 : 900;
            Check(samples.Max(s => s.PrivateSet + s.Browser) < ceiling, $"the whole app stays under {ceiling} MB as Task Manager counts it", $"the whole app went past {ceiling} MB as Task Manager counts it");
        }
        finally
        {
            CloseLoadingWindow(window);
            WebEditorHost.MediaDirectoryOverride = null;
        }

        void Check(bool passed, string pass, string fail) => Mark(passed ? "PASS " + pass : "FAIL " + fail);
        static long NoteLength(NoteCardViewModel note) => note.Document.Text.File is { } file && note.Document.Text.Folder is { } folder
            ? new FileInfo(Path.Combine(folder, file)).Length : note.Document.Text.Inside?.Length ?? 0;
    }

    private readonly record struct MemorySample(double Managed, double PrivateSet, double Commit, double CardPictures, double Browser, int BrowserProcesses)
    {
        public override string ToString() => $".NET {Managed:F0} MB, app {PrivateSet:F0} MB (commit {Commit:F0} MB, card pictures {CardPictures:F0} MB), browser {Browser:F0} MB in {BrowserProcesses} processes; as Task Manager counts it {PrivateSet + Browser:F0} MB";
    }

    /// <summary>As Task Manager counts it (private working set), after full collections as the app's own
    /// would run: the app and the browser processes it started. Then the .NET objects kept, after the
    /// thorough collection that also lets go of the runtime's idle pooled buffers (parsing a long note
    /// leaves 8 MB ones on the threads that did it, released by the runtime when idle).</summary>
    private static MemorySample MeasureMemory()
    {
        for (var i = 0; i < 3; i++) { GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, true, true); GC.WaitForPendingFinalizers(); Pump(200); }
        var self = Environment.ProcessId;
        var (privateSet, commit) = ProcessMemory(self);
        double browser = 0; var count = 0;
        foreach (var child in Descendants(self))
        {
            var (set, _) = ProcessMemory(child);
            browser += set; count++;
        }
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, true, true); GC.WaitForPendingFinalizers();
        var managed = GC.GetTotalMemory(false) / 1048576.0;
        return new(managed, privateSet, commit, CardPictureBytes() / 1048576.0, browser, count);
    }

    /// <summary>The pixels of the card pictures kept for scrolling (<see cref="Scriblucent.Rendering.SkiaCardTileCache"/>).</summary>
    private static long CardPictureBytes()
    {
        var cache = (System.Collections.IDictionary)typeof(Scriblucent.Rendering.SkiaCardTileCache).GetField("Cache", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;
        long bytes = 0;
        foreach (System.Collections.DictionaryEntry entry in cache)
            if (entry.Value!.GetType().GetField("Source")!.GetValue(entry.Value) is BitmapSource picture) bytes += (long)picture.PixelWidth * picture.PixelHeight * 4;
        return bytes;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessMemoryCounters
    {
        public uint Size, PageFaultCount;
        public nuint PeakWorkingSet, WorkingSet, PeakPagedPool, PagedPool, PeakNonPagedPool, NonPagedPool, Pagefile, PeakPagefile, Private, PrivateWorkingSet;
        public ulong SharedCommit;
    }
    [DllImport("kernel32.dll", SetLastError = true)] private static extern nint OpenProcess(uint access, bool inherit, int id);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(nint handle);
    [DllImport("kernel32.dll", EntryPoint = "K32GetProcessMemoryInfo")] private static extern bool GetProcessMemoryInfo(nint process, ref ProcessMemoryCounters counters, uint size);
    private static (double PrivateSet, double Commit) ProcessMemory(int id)
    {
        var process = OpenProcess(0x1000 | 0x0010, false, id);
        if (process == 0) return (0, 0);
        try
        {
            var counters = new ProcessMemoryCounters { Size = (uint)Marshal.SizeOf<ProcessMemoryCounters>() };
            return GetProcessMemoryInfo(process, ref counters, counters.Size) ? (counters.PrivateWorkingSet / 1048576.0, counters.Private / 1048576.0) : (0, 0);
        }
        finally { CloseHandle(process); }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct ProcessEntry
    {
        public uint Size, Usage, Id; public nint HeapId; public uint ModuleId, Threads, Parent; public int Priority; public uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string Name;
    }
    [DllImport("kernel32.dll", SetLastError = true)] private static extern nint CreateToolhelp32Snapshot(uint flags, uint id);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool Process32FirstW(nint snapshot, ref ProcessEntry entry);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool Process32NextW(nint snapshot, ref ProcessEntry entry);
    private static List<int> Descendants(int root)
    {
        var parents = new List<(int Id, int Parent)>();
        var snapshot = CreateToolhelp32Snapshot(0x2, 0);
        try
        {
            var entry = new ProcessEntry { Size = (uint)Marshal.SizeOf<ProcessEntry>() };
            for (var more = Process32FirstW(snapshot, ref entry); more; more = Process32NextW(snapshot, ref entry)) parents.Add(((int)entry.Id, (int)entry.Parent));
        }
        finally { CloseHandle(snapshot); }
        var found = new List<int>(); var queue = new Queue<int>([root]);
        while (queue.TryDequeue(out var id))
            foreach (var (child, _) in parents.Where(p => p.Parent == id && p.Id != root)) { found.Add(child); queue.Enqueue(child); }
        return found;
    }

    private static void CopyLibrary(string source, string store)
    {
        // A copy, never the library itself: the run saves into it.
        foreach (var file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(source, file);
            var top = relative.Split(Path.DirectorySeparatorChar)[0];
            if (top is "WebView2" or "Logs" || relative.StartsWith("notes.before-", StringComparison.Ordinal) || relative == "settings.json") continue;
            var target = Path.Combine(store, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }
    }

    /// <summary>2,500 pages as a converted library holds them: texts in their files, three very long
    /// notes, fifteen with pictures, and the rest of ordinary length.</summary>
    private static void WriteMemoryLibrary(string store)
    {
        var texts = Path.Combine(store, NoteTextStore.TextFolderName);
        var media = Path.Combine(store, "NotesMedia");
        Directory.CreateDirectory(texts); Directory.CreateDirectory(media);
        var random = new Random(11);
        string[] vocabulary = ["the", "note", "and", "plan", "žodis", "mokykla", "chapter", "idea", "summary", "lecture", "question", "answer",
            "abstract", "method", "result", "draft", "šaltinis", "review", "example", "table", "picture", "detail", "garden", "river"];
        string Sentence() => string.Join(' ', Enumerable.Range(0, 8 + random.Next(10)).Select(_ => vocabulary[random.Next(vocabulary.Length)])) + ".";
        JsonObject Paragraph(int length) { var text = new StringBuilder(); while (text.Length < length) text.Append(Sentence()).Append(' '); return ScribDoc.Paragraph(text.ToString().TrimEnd()); }
        byte[] Picture(int seed)
        {
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                dc.DrawRectangle(new SolidColorBrush(Color.FromRgb((byte)(40 + seed * 13), (byte)(90 + seed * 7), 200)), null, new Rect(0, 0, 1600, 1000));
                dc.DrawEllipse(Brushes.White, null, new Point(300 + seed * 60, 500), 260, 220);
            }
            var bitmap = new RenderTargetBitmap(1600, 1000, 96, 96, PixelFormats.Pbgra32); bitmap.Render(visual);
            var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var bytes = new MemoryStream(); encoder.Save(bytes); return bytes.ToArray();
        }
        var notes = new List<NoteDocument>();
        for (var i = 0; i < 2500; i++)
        {
            var blocks = new List<JsonObject>();
            var length = i < 3 ? 600_000 : i % 50 == 0 ? 40_000 : 800 + random.Next(4000);
            while (blocks.Sum(b => (ScribDoc.Text(b["content"]?[0]?["text"])?.Length ?? 0)) < length) blocks.Add(Paragraph(400 + random.Next(600)));
            if (i is >= 3 and < 18)
                for (var p = 0; p < 4; p++)
                {
                    var id = Guid.NewGuid();
                    var file = NoteMediaStore.Put(media, id, Picture(i + p));
                    blocks.Insert(Math.Min(1 + p * 2, blocks.Count), new JsonObject { ["type"] = "paragraph", ["content"] = new JsonArray(new JsonObject { ["type"] = "image",
                        ["attrs"] = ScribDocImages.Attributes(new NoteImageAttachment { Id = id, Width = 320, Height = 200, WrapMode = NoteImageWrapMode.Inline }, file) }) });
                }
            var note = new NoteDocument { Title = $"Page {i:D4}", ContentFormat = ScribDoc.Format, LastModified = new DateTime(2026, 1, 1).AddMinutes(i) };
            note.Text = new NoteText(ScribDoc.Serialize(ScribDoc.Doc([.. blocks])));
            note.Text.MoveOut(texts);
            notes.Add(note);
        }
        File.WriteAllText(Path.Combine(store, "notes.json"), JsonSerializer.Serialize(new NotesStoreData { Notes = notes }));
    }
}
