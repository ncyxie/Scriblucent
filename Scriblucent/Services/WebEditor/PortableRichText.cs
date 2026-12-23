using System.IO;
using System.Text;
using System.Text.Json.Nodes;
using Scriblucent.Models;

namespace Scriblucent.Services.WebEditor;

internal static class PortableRichText
{
    /// <summary>The note as RTF, written away from the window's thread.</summary>
    internal static Task<string> CreateAsync(JsonObject doc, NoteDocument note, string directory, JsonArray? layout = null, double lineSpacing = 1, JsonObject? captions = null)
        => Task.Run(() => RichTextWriter.Write(ScribDocPortable.Project(doc, layout, captions), directory, note.FontFamily, note.FontSize, lineSpacing, note.IndentSize ?? 48));

    internal static void Write(string path, string rtf, CancellationToken token = default)
    {
        var stage = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try { token.ThrowIfCancellationRequested(); File.WriteAllText(stage, rtf, Encoding.ASCII); token.ThrowIfCancellationRequested(); File.Move(stage, path, true); }
        finally { if (File.Exists(stage)) File.Delete(stage); }
    }
}
