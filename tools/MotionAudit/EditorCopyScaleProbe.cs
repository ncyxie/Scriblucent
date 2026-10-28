using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using Scriblucent;
using Scriblucent.Animations;
using Scriblucent.Models;
using Scriblucent.Services;

internal static partial class Program
{
    /// <summary>
    /// Copy, counter and plain-text export over a large select-all must resolve the indent width once,
    /// not once per line, and must produce exactly the text the per-line path produced.
    /// </summary>
    private static void ProbeEditorCopyScale()
    {
        AppSettingsService.SettingsDirectoryOverride = Path.Combine(_output, "settings");
        var settings = new AppSettings { EnableAutoSave = false, EnableAiFeatures = false, EnableSpellCheck = false };
        typeof(AppSettingsService).GetField("_cachedSettings", BindingFlags.Static | BindingFlags.NonPublic)!.SetValue(null, settings);
        LoadNativeControlResources("Light"); ThemeManager.SetTheme("Light"); MotionPolicy.Configure(MotionPreference.Off, false);
        var editor = new NoteEditorWindow { Width = 980, Height = 760, ShowInTaskbar = false };
        const BindingFlags Flags = BindingFlags.Instance | BindingFlags.NonPublic;
        object? Call(string method, params object?[] args) => typeof(NoteEditorWindow).GetMethod(method, Flags)!.Invoke(editor, args);
        try
        {
            editor.LoadFromDocument(new NoteDocument { Title = "Copy scale", Content = "" }); editor.Show(); Pump(250);
            var box = (RichTextBox)editor.FindName("ContentTextBox");
            foreach (var lineCount in new[] { 100, 400 })
            {
                box.Document.Blocks.Clear();
                for (var i = 0; i < lineCount; i++)
                {
                    // Tabs, editor-width space indents, plain spaces and mixed sizes so the selection is not uniform.
                    var indent = (i % 4) switch { 0 => "", 1 => "\t", 2 => "        ", _ => "  \t " };
                    var paragraph = new Paragraph(new Run($"{indent}Line {i} with some ordinary words to copy"));
                    if (i % 7 == 0) paragraph.FontSize = 18;
                    box.Document.Blocks.Add(paragraph);
                }
                box.SelectAll(); Pump(30);
                var text = box.Selection.Text;
                var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');

                // Pre-fix behaviour: no batch, so each line resolves the selection typography itself.
                var legacy = Stopwatch.StartNew();
                var legacyExport = string.Join("\r\n", lines.Select(line =>
                    (string)Call("NormalizeLeadingIndentationForPlainTextExport", line, null)!));
                var legacyCounter = string.Join('\n', lines.Select(line => (string)Call("RemoveLeadingIndentationForCounter", line)!));
                legacy.Stop();

                var batched = Stopwatch.StartNew();
                var exportArgs = new object?[] { text, null };
                var batch = Call("BeginIndentBatch")!;
                string batchedExport;
                try { batchedExport = (string)Call("NormalizeIndentationForPlainTextExport", exportArgs)!; }
                finally { ((IDisposable)batch).Dispose(); }
                var batchedCounter = (string)Call("RemoveIndentationForCounter", string.Join('\n', lines))!;
                batched.Stop();

                var copy = Stopwatch.StartNew();
                var copyArgs = new object?[] { box.Selection, null };
                var clipboard = (string)Call("GetClipboardPlainText", copyArgs)!;
                copy.Stop();

                Console.WriteLine($"{lineCount} lines: per-line {legacy.ElapsedMilliseconds} ms, batched {batched.ElapsedMilliseconds} ms, " +
                    $"full copy text {copy.ElapsedMilliseconds} ms ({clipboard.Length} chars)");
                Require(legacyExport == batchedExport, $"Batched plain-text export changed the output ({lineCount} lines).");
                Require(legacyCounter == batchedCounter, $"Batched counter text changed the output ({lineCount} lines).");
                Require(typeof(NoteEditorWindow).GetField("_batchIndentSpaceCount", Flags)!.GetValue(editor) is null,
                    "Indent batch leaked past its operation.");
            }
        }
        // Close without the unsaved-changes prompt, like the other editor probes.
        finally { editor.DisposeWorkspaceEditor(); Pump(30); }
    }
}
