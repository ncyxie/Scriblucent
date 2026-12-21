using System.Text;
using System.Text.Json;
using System.Threading;
using System.Windows.Threading;
using Scriblucent.Services.WebEditor;

namespace Scriblucent.Services;

/// <summary>Reads notes' whole text for search on a thread of its own, so the window never lays a
/// note out to search it. Older notes need WPF to be read, so the thread is one WPF can work on.</summary>
internal static class NoteSearchText
{
    /// <summary>Text a block holds in its settings: a callout's title, a formula, a file's name.</summary>
    private static readonly string[] TextAttributes = ["title", "latex", "name"];

    internal static Task<string[]> ReadAsync(IReadOnlyList<(string? Content, string? Format)> notes)
    {
        var done = new TaskCompletionSource<string[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        var thread = new Thread(() =>
        {
            try { done.SetResult([.. notes.Select(note => Read(note.Content, note.Format))]); }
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
