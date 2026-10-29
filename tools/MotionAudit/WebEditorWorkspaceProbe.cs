using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using Scriblucent;
using Scriblucent.Animations;
using Scriblucent.Controls;
using Scriblucent.Localization;
using Scriblucent.Models;
using Scriblucent.Services;
using Scriblucent.Services.WebEditor;
using Scriblucent.ViewModels;

internal static partial class Program
{
    /// <summary>
    /// The web editor inside the real tabbed workspace: typing through real input, saving,
    /// history, card previews, tab switches with unsaved text (the view must survive being
    /// unparented), an immediate tab switch after typing (no lost keystrokes), reopening, and
    /// legacy notes that must stay exactly as stored.
    /// </summary>
    private static void ProbeWebEditorWorkspace()
    {
        var settings = new AppSettings { EnableAutoSave = false, EnableAiFeatures = false, EnableSpellCheck = false, UseWebEditor = true };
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
        var checks = new List<string>();
        void Pass(string text) { checks.Add("PASS " + text); Console.WriteLine("PASS " + text); }

        var alpha = vm.AddNoteFromDocument(new NoteDocument { Title = "Alpha", Content = "Alpha text." });
        var beta = vm.AddNoteFromDocument(new NoteDocument { Title = "Beta", Content = "" });
        var untouched = vm.AddNoteFromDocument(new NoteDocument { Title = "Untouched", Content = "Plain {legacy} note." });
        var richLegacy = vm.AddNoteFromDocument(new NoteDocument { Title = "Rich legacy", Content = RichLegacyContent() });
        Require(vm.TrySaveNotes(), "Could not save the fixture notes.");

        (EditorSession Session, NoteEditorWindow Editor, WebEditorSurface Surface) Open(NoteCardViewModel note)
        {
            service.OpenNote(note);
            var window = service.Window!;
            window.ShowInTaskbar = false;
            var session = window.Sessions.Single(s => s.Key.Id == note.Document.Id);
            var editor = (NoteEditorWindow)session.Editor;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            while ((editor.WebEditor is not { IsReady: true, Mirror: not null }) && clock.ElapsedMilliseconds < 15000) Pump(25);
            Require(editor.WebEditor is { IsReady: true, Mirror: not null }, $"The web editor did not load {note.Document.Title}.");
            Pump(200);
            return (session, editor, editor.WebEditor!);
        }
        void Type(WebEditorSurface surface, string text)
        {
            surface.Focus(); Pump(60);
            var core = surface.Core!;
            Wait(core.CallDevToolsProtocolMethodAsync("Input.dispatchKeyEvent", "{\"type\":\"rawKeyDown\",\"modifiers\":2,\"key\":\"End\",\"code\":\"End\",\"windowsVirtualKeyCode\":35}"));
            Wait(core.CallDevToolsProtocolMethodAsync("Input.dispatchKeyEvent", "{\"type\":\"keyUp\",\"modifiers\":2,\"key\":\"End\",\"code\":\"End\",\"windowsVirtualKeyCode\":35}"));
            Wait(core.CallDevToolsProtocolMethodAsync("Input.insertText", $"{{\"text\":\"{text}\"}}"));
        }
        string Stored(NoteCardViewModel note) => ScribDoc.IsScribDoc(note.Document) ? ScribDocText.Plain(ScribDoc.Parse(note.Document.Content)) : note.Document.Content;

        try
        {
            var a = Open(alpha);
            Require(a.Editor.UsesWebEditor && a.Surface.Mirror!.PlainText == "Alpha text.", "A plain-text note did not open in the web editor unchanged.");
            Pass("plain-text note opens in the web editor");
            Type(a.Surface, " More");
            Pump(150);
            Require(a.Session.Editor.WorkspaceDirty, "Typing in the page did not mark the note edited.");
            Require(service.Window!.SaveSession(a.Session, false), "Saving the web editor note failed.");
            Require(alpha.Document.ContentFormat == ScribDoc.Format && Stored(alpha) == "Alpha text. More",
                $"The saved note is wrong: format {alpha.Document.ContentFormat}, text '{Stored(alpha)}'.");
            Require(alpha.Document.EditHistory.LastOrDefault() is { Content: "Alpha text.", Format: null }, "The legacy original was not kept in the edit history.");
            Require(alpha.Document.CardPreview?.Text.Contains("More") == true, "The card preview does not show the edited text.");
            Require(!a.Session.Editor.WorkspaceDirty, "The note stayed edited after saving.");
            Pass("typing, save, history entry and card preview");

            var b = Open(beta);
            Type(b.Surface, "Beta words");
            Pump(150);
            service.Window!.FocusDocument(a.Session.Key); Pump(400);
            Require(a.Surface.IsReady && a.Surface.Core is not null, "The first tab's editor did not survive a tab switch.");
            Type(a.Surface, " Again");
            // Switch away straight after typing: the save must still carry every keystroke.
            service.Window!.FocusDocument(b.Session.Key);
            Require(service.Window!.SaveSession(a.Session, false), "Saving the inactive tab failed.");
            Require(Stored(alpha) == "Alpha text. More Again", $"Keystrokes typed just before a tab switch were lost: '{Stored(alpha)}'.");
            Pass("tab switch keeps the editor alive; no keystrokes lost");
            Pump(300);
            Require(b.Surface.IsReady && b.Surface.Mirror is not null, "The second tab's editor did not survive the switches.");
            Require(service.Window!.SaveSession(b.Session, false) && Stored(beta) == "Beta words", $"The second note saved wrong: '{Stored(beta)}'.");
            Pass("second tab keeps unsaved text across switches");

            var u = Open(untouched);
            Require(u.Surface.Mirror!.PlainText == "Plain {legacy} note.", "A legacy note starting with a brace was misread.");
            Require(service.Window!.SaveSession(u.Session, false), "Saving the untouched note failed.");
            Require(untouched.Document.ContentFormat is null && untouched.Document.Content == "Plain {legacy} note."
                && untouched.Document.EditHistory.Count == 0, "Opening and saving without edits converted the legacy note.");
            Pass("an untouched legacy note stays as stored");

            service.OpenNote(richLegacy); Pump(800);
            var rich = (NoteEditorWindow)service.Window!.Sessions.Single(s => s.Key.Id == richLegacy.Document.Id).Editor;
            Require(!rich.UsesWebEditor, "A rich RichTextBox note opened in the web editor before the converter exists.");
            Pass("rich legacy notes keep the RichTextBox editor for now");

            Require(WindowCloseCascade.TryCloseOwnedWindows(dashboard), "The workspace did not close.");
            Pump(200);
            var reopened = Open(alpha);
            Require(reopened.Surface.Mirror!.PlainText == "Alpha text. More Again", "Reopening the saved note changed its text.");
            Require(service.Window!.SaveSession(reopened.Session, false) && alpha.Document.EditHistory.Count == 2,
                "Reopening and saving without edits added a history entry or changed the note.");
            Pass("reopen and save without edits leaves the note unchanged");

            // Real desktop pixels (WPF captures cannot see the browser surface), both themes,
            // the web editor and the RichTextBox editor on the same text.
            var sample = "Weekly plan\nFinish the chapter on memory and spacing.\nReview flashcards before lunch, then rewrite the summary in plain words.\n\nQuestions: why does retrieval beat rereading?";
            var webNote = vm.AddNoteFromDocument(new NoteDocument { Title = "Look check", Content = sample });
            var oldNote = vm.AddNoteFromDocument(new NoteDocument { Title = "Look check (RichTextBox)", Content = sample });
            foreach (var theme in new[] { "Light", "Dark" })
            {
                ThemeManager.SetTheme(theme); Pump(300);
                var web = Open(webNote);
                service.Window!.WindowState = WindowState.Normal; service.Window.Width = 1100; service.Window.Height = 760;
                service.Window.Topmost = true; service.Window.Activate(); Pump(900);
                CaptureScreen(service.Window, $"web-editor-{theme}.png");
                settings.UseWebEditor = false;
                service.OpenNote(oldNote); Pump(1200);
                CaptureScreen(service.Window, $"richtextbox-editor-{theme}.png");
                settings.UseWebEditor = true;
                WindowCloseCascade.TryCloseOwnedWindows(dashboard); Pump(200);
            }
            Pass("screen captures written");

            // Open cost and memory with ten note tabs (each tab has its own view).
            long WebViewMemoryMb() => System.Diagnostics.Process.GetProcessesByName("msedgewebview2")
                .Sum(process => { try { return process.PrivateMemorySize64; } catch { return 0; } }) / (1024 * 1024);
            var before = WebViewMemoryMb();
            var openTimes = new List<long>();
            for (var i = 0; i < 10; i++)
            {
                var note = vm.AddNoteFromDocument(new NoteDocument { Title = $"Tab {i + 1}", Content = sample });
                var clock = System.Diagnostics.Stopwatch.StartNew();
                Open(note);
                openTimes.Add(clock.ElapsedMilliseconds - 200);
            }
            Pump(1500);
            var line = $"ten tabs: open {string.Join(", ", openTimes)} ms; WebView2 private memory {before} MB before, {WebViewMemoryMb()} MB after";
            checks.Add(line); Console.WriteLine(line);
        }
        finally
        {
            WindowCloseCascade.TryCloseOwnedWindows(dashboard);
            dashboard.Close(); Pump(100);
            File.WriteAllLines(Path.Combine(_output, "web-editor-workspace.txt"), checks);
        }
    }

    /// <summary>Desktop pixels of a window (it must be on top), saved as a PNG.</summary>
    private static void CaptureScreen(Window window, string name)
    {
        var source = PresentationSource.FromVisual(window)!;
        var scale = source.CompositionTarget!.TransformToDevice;
        int x = (int)(window.Left * scale.M11), y = (int)(window.Top * scale.M22);
        int width = (int)(window.ActualWidth * scale.M11), height = (int)(window.ActualHeight * scale.M22);
        var screen = ScreenGrabNative.GetDC(IntPtr.Zero);
        var memory = ScreenGrabNative.CreateCompatibleDC(screen);
        var info = new ScreenGrabNative.BitmapInfo { Size = 40, Width = width, Height = -height, Planes = 1, Bits = 32 };
        var bitmap = ScreenGrabNative.CreateDIBSection(screen, ref info, 0, out var bits, IntPtr.Zero, 0);
        var previous = ScreenGrabNative.SelectObject(memory, bitmap);
        try
        {
            ScreenGrabNative.BitBlt(memory, 0, 0, width, height, screen, x, y, 0x00CC0020);
            var pixels = new byte[width * height * 4];
            System.Runtime.InteropServices.Marshal.Copy(bits, pixels, 0, pixels.Length);
            for (var i = 3; i < pixels.Length; i += 4) pixels[i] = 255;
            var image = System.Windows.Media.Imaging.BitmapSource.Create(width, height, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null, pixels, width * 4);
            var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
            encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(image));
            using var file = File.Create(Path.Combine(_output, name));
            encoder.Save(file);
        }
        finally
        {
            ScreenGrabNative.SelectObject(memory, previous); ScreenGrabNative.DeleteObject(bitmap);
            ScreenGrabNative.DeleteDC(memory); ScreenGrabNative.ReleaseDC(IntPtr.Zero, screen);
        }
    }

    private static string RichLegacyContent()
    {
        var document = new System.Windows.Documents.FlowDocument(new System.Windows.Documents.Paragraph(new System.Windows.Documents.Bold(new System.Windows.Documents.Run("Bold legacy"))));
        using var stream = new MemoryStream();
        new System.Windows.Documents.TextRange(document.ContentStart, document.ContentEnd).Save(stream, DataFormats.XamlPackage);
        return Convert.ToBase64String(stream.ToArray());
    }
}

internal static class ScreenGrabNative
{
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    internal struct BitmapInfo { public int Size, Width, Height; public short Planes, Bits; public int Compression, ImageSize, XPels, YPels, Used, Important; }
    [System.Runtime.InteropServices.DllImport("user32.dll")] internal static extern IntPtr GetDC(IntPtr window);
    [System.Runtime.InteropServices.DllImport("user32.dll")] internal static extern int ReleaseDC(IntPtr window, IntPtr dc);
    [System.Runtime.InteropServices.DllImport("gdi32.dll")] internal static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [System.Runtime.InteropServices.DllImport("gdi32.dll")] internal static extern bool DeleteDC(IntPtr dc);
    [System.Runtime.InteropServices.DllImport("gdi32.dll")] internal static extern bool DeleteObject(IntPtr value);
    [System.Runtime.InteropServices.DllImport("gdi32.dll")] internal static extern IntPtr SelectObject(IntPtr dc, IntPtr value);
    [System.Runtime.InteropServices.DllImport("gdi32.dll")] internal static extern IntPtr CreateDIBSection(IntPtr dc, ref BitmapInfo info,
        uint usage, out IntPtr bits, IntPtr section, uint offset);
    [System.Runtime.InteropServices.DllImport("gdi32.dll")] internal static extern bool BitBlt(IntPtr destination, int x, int y,
        int width, int height, IntPtr source, int sourceX, int sourceY, uint operation);
}
