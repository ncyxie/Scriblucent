using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using Scriblucent.Models;

namespace Scriblucent.Services.WebEditor;

internal static class PortableRichText
{
    internal static Task<string> CreateAsync(JsonObject doc, NoteDocument note, string directory, JsonArray? layout = null, double lineSpacing = 1, JsonObject? captions = null)
    {
        var completion = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var culture = CultureInfo.CurrentCulture; var uiCulture = CultureInfo.CurrentUICulture;
        var thread = new Thread(() =>
        {
            try
            {
                CultureInfo.CurrentCulture = culture; CultureInfo.CurrentUICulture = uiCulture;
                var flow = ScribDocFlowBuilder.BuildPortable(doc, directory, new FontFamily(note.FontFamily), note.FontSize,
                    lineSpacing, note.IndentSize ?? 48, layout, captions);
                using var stream = new MemoryStream();
                new TextRange(flow.ContentStart, flow.ContentEnd).Save(stream, DataFormats.Rtf);
                completion.SetResult(Encoding.ASCII.GetString(stream.ToArray()));
            }
            catch (Exception error) { completion.SetException(error); }
        })
        { IsBackground = true, Name = "Scriblucent rich text output" };
        thread.SetApartmentState(ApartmentState.STA); thread.Start(); return completion.Task;
    }
    internal static void Write(string path, string rtf, CancellationToken token = default)
    {
        var stage = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try { token.ThrowIfCancellationRequested(); File.WriteAllText(stage, rtf, Encoding.ASCII); token.ThrowIfCancellationRequested(); File.Move(stage, path, true); }
        finally { if (File.Exists(stage)) File.Delete(stage); }
    }
}
