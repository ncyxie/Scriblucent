using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using Scriblucent;
using Scriblucent.Animations;
using Scriblucent.Localization;
using Scriblucent.Models;
using Scriblucent.Services;
using Scriblucent.Services.Import;
using Scriblucent.Services.WebEditor;
using Scriblucent.ViewModels;

internal static partial class Program
{
    /// <summary>A website that answers from memory: pictures, a missing one, and a page where a picture should be.</summary>
    private sealed class PretendWebsite(IReadOnlyDictionary<string, byte[]> pictures) : HttpMessageHandler
    {
        internal int Asked;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellation)
        {
            Interlocked.Increment(ref Asked);
            await Task.Delay(60, cancellation);
            if (!pictures.TryGetValue(Path.GetFileName(request.RequestUri!.AbsolutePath), out var bytes)) return new(HttpStatusCode.NotFound);
            var answer = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) };
            if (request.RequestUri.AbsolutePath.EndsWith("page.png", StringComparison.Ordinal)) answer.Content.Headers.ContentType = new("text/html");
            return answer;
        }
    }

    private const string FixtureSvg = """
        <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 320 160"><defs><linearGradient id="g"><stop offset="0" stop-color="#4a62b8"/><stop offset="1" stop-color="#f0a868"/></linearGradient>
        <marker id="m" viewBox="0 0 10 10" refX="9" refY="5" markerWidth="7" markerHeight="7" orient="auto"><path d="M0 0L10 5L0 10z"/></marker></defs>
        <rect width="320" height="160" rx="12" fill="#fff"/><rect x="20" y="50" width="90" height="60" rx="8" fill="url(#g)"/><rect x="210" y="50" width="90" height="60" rx="8" fill="#eef0fe" stroke="#435cec"/>
        <line x1="112" y1="80" x2="206" y2="80" stroke="#222" stroke-width="2" marker-end="url(#m)"/><text x="65" y="85" text-anchor="middle" fill="#fff" font-family="Segoe UI" font-size="14">Šaltinis</text>
        <foreignObject x="210" y="68" width="90" height="30"><div xmlns="http://www.w3.org/1999/xhtml" style="text-align:center;font:14px Segoe UI">Tikslas</div></foreignObject></svg>
        """;

    /// <summary>
    /// Pictures that used to be left out: an SVG through the picture button, a drop and an import, and
    /// pictures a pasted page or an imported note only points at. Each must be in the note as a sharp
    /// picture of its own and show without the website.
    /// </summary>
    private static void ProbePicturesArrive()
    {
        var theme = Environment.GetCommandLineArgs().Contains("--dark") ? "Dark" : "Light";
        var settings = new AppSettings { EnableAiFeatures = false, EnableSpellCheck = false, Theme = theme };
        typeof(AppSettingsService).GetField("_cachedSettings", BindingFlags.Static | BindingFlags.NonPublic)!.SetValue(null, settings);
        ThemeManager.SetTheme(theme); LoadNativeControlResources(theme); LocalizationService.SetCulture(Environment.GetCommandLineArgs().Contains("--lt") ? "lt" : "en"); MotionPolicy.Configure(MotionPreference.Full, false);
        var store = Path.Combine(_output, "store-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(store); WebEditorHost.MediaDirectoryOverride = Path.Combine(store, "NotesMedia");
        var vm = new MainViewModel(settings, loadPersistedContent: false, applyThemeAndCulture: false) { PersistenceDirectoryOverride = store };
        Require(vm.Notes.TrySave(), "Could not initialize the isolated note store."); vm.EnsureEditorStoreLoaded(EditorDocumentKind.Note); Until(() => vm.Notes.IsReady, "The dashboard did not get ready.");
        var dashboard = new Window { DataContext = vm, Content = new TextBlock { Text = "Pictures probe" }, Width = 800, Height = 700, ShowInTaskbar = false };
        _app.MainWindow = dashboard; dashboard.Show();
        var svg = Encoding.UTF8.GetBytes(FixtureSvg);
        var website = new PretendWebsite(new Dictionary<string, byte[]> { ["photo.png"] = FixturePng(System.Windows.Media.Colors.SeaGreen), ["drawing.svg"] = svg, ["page.png"] = "<html>Sign in</html>"u8.ToArray() });
        var client = OnlinePictures.Client; OnlinePictures.Client = new HttpClient(website);
        var service = new EditorWorkspaceService(dashboard, vm); var failures = 0;
        void Check(bool good, string text) { if (!good) failures++; Console.WriteLine((good ? "PASS " : "FAIL ") + text); }
        T Done<T>(Task<T> task) { Until(() => task.IsCompleted, "The work did not finish.", 30000); return task.GetAwaiter().GetResult(); }
        try
        {
            // Drawing: the first one opens the hidden page, the next ones use it.
            var clock = Stopwatch.StartNew(); var first = Done(NotePictures.ReadAsync(svg)); var cold = clock.ElapsedMilliseconds;
            clock.Restart(); for (var i = 0; i < 5; i++) Done(NotePictures.ReadAsync(svg)); Console.WriteLine($"SVG drawn in {cold} ms, the next ones {clock.ElapsedMilliseconds / 5} ms each, {first.Bytes.Length / 1024} KB");
            Check(first is { Width: 320, Height: 160 } && NoteImageLoader.TryGetNaturalSize(first.Bytes, out var wide, out var high) && (wide, high) == (2000, 1000), "an SVG keeps its size and is drawn sharp, 2000 pixels wide");
            File.WriteAllBytes(Path.Combine(_output, "svg-drawn.png"), first.Bytes);
            var bad = new[] { "<svg", "<svg xmlns='http://www.w3.org/2000/svg'><g></svg>", "<svg xmlns='http://www.w3.org/2000/svg'><script>while(true){}</script><image href='file:///C:/Windows/win.ini' width='9' height='9'/><rect width='9' height='9'/></svg>" }
                .Select(text => Done(Task.Run(() => NotePictures.Read(Encoding.UTF8.GetBytes(text))))).ToArray();
            Check(bad[0] is null && bad[1] is null && bad[2] is not null, "a damaged SVG is refused, and one with a script and a file from the computer is only drawn");

            service.OpenNote(vm.Notes.AddFromFile(new NoteDocument { Title = "Pictures", Content = ScribDoc.Serialize(ScribDoc.Empty()), ContentFormat = ScribDoc.Format }));
            var window = service.Window!; window.Width = 1000; window.Height = 900;
            var editor = (NoteEditorWindow)window.Sessions.Single().Editor; Until(() => editor.WebEditorDocumentReady, "The note did not open.");
            var core = editor.WebEditor!.Core!;
            string Js(string script) => Wait(core.ExecuteScriptAsync(script));
            int Showing() => int.Parse(Js("[...document.images].filter(i=>i.complete&&i.naturalWidth>0&&i.closest('.note-picture')).length"));
            var file = Path.Combine(store, "Schema.svg"); File.WriteAllBytes(file, svg);
            typeof(NoteEditorWindow).GetMethod("OnWebFilesDropped", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(editor, [new[] { file }, null]);
            Until(() => Showing() == 1, "The dropped SVG did not show.");
            Check(Js("document.querySelectorAll('.note-attachment').length") == "0", "a dropped SVG is a picture, not a file");

            void Paste(string html)
            {
                using var kept = new KeptClipboard(); var data = new DataObject(); data.SetText("pasted"); data.SetData(DataFormats.Html, "Version:0.9\r\n" + html); Clipboard.SetDataObject(data, true);
                typeof(NoteEditorWindow).GetMethod("PasteIntoWebEditor", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(editor, [EditorPasteMode.KeepFormatting]);
                Pump(400);
            }
            Js("scriblucent.editor().commands.focus('end')");
            Paste("<p>From a website:</p><p><img src=\"https://pictures.example/photo.png\"></p><p><img src=\"https://pictures.example/drawing.svg\"></p><p><img src=\"https://pictures.example/photo.png\"></p>");
            Until(() => Showing() == 4, "The pasted online pictures did not show: " + Showing());
            Check(website.Asked == 2 && !Js("JSON.stringify(scriblucent.editor().getJSON())").Contains("pictures.example"), "pasted online pictures are saved in the note, the same one asked for once");
            using (var answer = new Timer(_ => _app.Dispatcher.BeginInvoke(() => RespondToWorkspaceDialogs(ModernDialogResult.Primary)), null, 600, 600))
            {
                Paste("<p>End</p><p><img src=\"https://pictures.example/gone.png\"></p><p><img src=\"https://pictures.example/page.png\"></p>");
                Until(() => Js("document.body.innerText.includes('End')") == "true", "The text beside missing pictures did not paste."); Pump(900);
            }
            Check(Showing() == 4, "a picture that is gone, or a page in its place, leaves the rest of the paste");
            Js("document.querySelector('#editor').scrollTop=0"); Pump(500); CaptureWindow(window, "pictures-arrive-note.png");
            window.Close(); RespondToWorkspaceDialogs(ModernDialogResult.Primary, ModernDialogResult.Primary); Pump(300);

            // Importing, with and without the online ones.
            var root = Path.Combine(_output, "vault-" + Guid.NewGuid().ToString("N")[..8]); Directory.CreateDirectory(Path.Combine(root, ".obsidian"));
            File.WriteAllBytes(Path.Combine(root, "schema.svg"), svg);
            File.WriteAllText(Path.Combine(root, "Trip.md"), "The plan:\n\n![[schema.svg|240]]\n\n![Photo](https://pictures.example/photo.png)\n\n![Drawing](https://pictures.example/drawing.svg)\n\n![Lost](https://pictures.example/gone.png)\n");
            File.WriteAllText(Path.Combine(root, "Other.md"), "![Photo](https://pictures.example/photo.png)\n");
            var dialog = new Scriblucent.Views.NoteImportDialog(vm) { Owner = dashboard }; dialog.Show(); Pump(500);
            ((RadioButton)dialog.FindName("VaultMode")).IsChecked = true; Pump(500);
            var vaults = (System.Collections.ObjectModel.ObservableCollection<ObsidianVaultInfo>)typeof(Scriblucent.Views.NoteImportDialog).GetField("_vaults", BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(dialog)!;
            website.Asked = 0;
            vaults.Insert(0, new ObsidianVaultInfo(root, "Fixture vault", DateTime.Now)); ((ListBox)dialog.FindName("VaultList")).SelectedIndex = 0;
            var tick = (CheckBox)dialog.FindName("SaveOnline"); var report = (TextBlock)dialog.FindName("ReportText"); var online = LocalizationService.GetString("NoteImportSimplified_remote-picture");
            Until(() => tick.IsVisible, "The offer to save online pictures did not show."); Pump(400);
            Check(tick.IsChecked != true && website.Asked == 0 && tick.Content is string offer && offer.Contains('3') && report.Text.Contains(online), "the preview offers to save 3 online pictures and asks no website for anything");
            CaptureWindow(dialog, "pictures-arrive-offer.png");
            tick.IsChecked = true; Pump(300);
            Check(!report.Text.Contains(online), "ticked, they are no longer said to become links"); CaptureWindow(dialog, "pictures-arrive-ticked.png");
            var before = vm.Notes.Items.Count;
            typeof(Scriblucent.Views.NoteImportDialog).GetMethod("Primary_Click", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(dialog, [dialog, new RoutedEventArgs()]);
            Until(() => vm.Notes.Items.Count > before, "The import did not finish.", 30000); Pump(500); CaptureWindow(dialog, "pictures-arrive-done.png");
            JsonObject Note(string title) => ScribDoc.Parse(vm.Notes.Items.Single(n => n.Document.Title == title).Document.Content);
            var sizes = ScribDocImages.Nodes(Note("Trip")).Select(n => (Math.Round(ScribDoc.Number(n["attrs"]!["width"])!.Value), Math.Round(ScribDoc.Number(n["attrs"]!["height"])!.Value))).ToList();
            Check(sizes.SequenceEqual([(240, 120), (400, 225), (320, 160)]) && ScribDocImages.Nodes(Note("Other")).Count() == 1, "an imported SVG and the online pictures are in their notes: " + string.Join(" ", sizes));
            Check(Note("Trip").ToJsonString().Contains("https://pictures.example/gone.png") && report.Text.Contains(online), "one that could not be downloaded stays a link, and the report says so");
            dialog.Close(); Pump(200);
            Require(failures == 0, failures + " checks failed.");
        }
        finally
        {
            OnlinePictures.Client = client;
            RespondToWorkspaceDialogs(ModernDialogResult.Primary, ModernDialogResult.Primary); service.Window?.Close(); Pump(200);
            WindowCloseCascade.TryCloseOwnedWindows(dashboard); dashboard.Close(); Pump(100); WebEditorHost.MediaDirectoryOverride = null;
        }
    }
}
