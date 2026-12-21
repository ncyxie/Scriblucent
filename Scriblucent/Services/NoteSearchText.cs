using System.Text;
using System.Text.Json;
using System.Threading;
using System.Windows.Threading;
using Scriblucent.Services.WebEditor;

namespace Scriblucent.Services;

/// <summary>A note's words as search finds them, read without laying the note out. Older notes need
/// WPF to be read, so they are read on a thread WPF can work on.</summary>
internal static class NoteSearchText
{
    /// <summary>Text a block holds in its settings: a callout's title, a formula, a file's name.</summary>
    private static readonly string[] TextAttributes = ["title", "latex", "name"];

    /// <summary>Runs <paramref name="work"/> on a thread of its own that WPF can work on.</summary>
    internal static Task<T> OnWpfThread<T>(Func<T> work)
    {
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { done.SetResult(work()); }
            catch (Exception error) { done.SetException(error); }
            finally { Dispatcher.CurrentDispatcher.InvokeShutdown(); }
        }) { IsBackground = true, Name = "Note search text" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        return done.Task;
    }

    /// <summary>Every word a note shows; blocks end in a line break, so words never join across them.</summary>
    internal static string Read(string? content, string? format)
    {
        if (format != ScribDoc.Format) return NoteContentReader.Plain(content, format) ?? string.Empty;
        try
        {
            using var document = JsonDocument.Parse(content ?? string.Empty);
            var text = new StringBuilder();
            Append(document.RootElement, text);
            return text.ToString();
        }
        catch (JsonException) { return string.Empty; }
    }

    private static void Append(JsonElement node, StringBuilder text)
    {
        if (node.ValueKind != JsonValueKind.Object) return;
        if (node.TryGetProperty("text", out var run) && run.ValueKind == JsonValueKind.String) text.Append(run.GetString());
        if (node.TryGetProperty("attrs", out var attrs) && attrs.ValueKind == JsonValueKind.Object)
            foreach (var name in TextAttributes)
                if (attrs.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String) text.Append(value.GetString()).Append('\n');
        if (node.TryGetProperty("content", out var children) && children.ValueKind == JsonValueKind.Array)
        {
            foreach (var child in children.EnumerateArray()) Append(child, text);
            text.Append('\n');
        }
        else if (node.TryGetProperty("type", out var type) && type.ValueEquals("hardBreak")) text.Append('\n');
    }
}
