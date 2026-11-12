using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using Scriblucent.Controls;
using Scriblucent.Models;

namespace Scriblucent.Services.WebEditor;

internal readonly record struct NotePage(double Width, double Height, bool Landscape = false)
{
    internal const double Margin = 60;
    internal double ContentWidth => (Landscape ? Height : Width) - 2 * Margin;
    internal double ContentHeight => (Landscape ? Width : Height) - 2 * Margin;
    internal static NotePage Pdf(string paper, bool landscape) => paper == "Letter" ? new(816, 1056, landscape) : new(210 * 96 / 25.4, 297 * 96 / 25.4, landscape);
    internal static string RegionalPaper()
    {
        const uint paperSize = 0x100A, number = 0x20000000;
        return GetLocaleInfoEx(null, paperSize | number, out var paper, 2) != 0 && paper == 1 ? "Letter" : "A4";
    }
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int GetLocaleInfoEx(string? name, uint type, out uint data, int count);
}

internal sealed class NoteOutputSnapshot : IDisposable
{
    internal NoteDocument Note { get; }
    internal JsonObject Options { get; }
    internal JsonArray? PictureLayout { get; }
    internal string MediaDirectory { get; }
    private readonly List<IDisposable> _leases = [];
    internal NoteOutputSnapshot(NoteDocument note, JsonObject options, string mediaDirectory, JsonArray? pictureLayout = null)
    {
        PictureLayout = pictureLayout?.DeepClone().AsArray();
        Note = EditorHosting.Clone(note); Options = (JsonObject)options.DeepClone(); MediaDirectory = mediaDirectory;
        if (Note.ContentFormat == ScribDoc.Format)
        {
            var doc = ScribDoc.Parse(Note.Content);
            var refs = ScribDocImages.Attachments(doc, mediaDirectory);
            foreach (var image in refs) image.Data = Note.Images.FirstOrDefault(i => i.Id == image.Id)?.Data ?? "";
            Note.Images = refs;
            var files = ScribDocFiles.Attachments(doc);
            foreach (var file in files) file.Data = Note.Attachments.FirstOrDefault(f => f.Id == file.Id)?.Data;
            Note.Attachments = files;
            var fontLines = Options["fontLines"] as JsonObject;
            if (fontLines is null) Options["fontLines"] = fontLines = new JsonObject();
            void Fonts(JsonObject node)
            {
                foreach (var mark in (node["marks"] as JsonArray ?? []).OfType<JsonObject>())
                    if (ScribDoc.Text(mark["attrs"]?["fontFamily"]) is { Length: > 0 } family && !fontLines.ContainsKey(family))
                    {
                        try { fontLines[family] = new FontFamily(family).LineSpacing; }
                        catch (ArgumentException) { }
                    }
                foreach (var child in (node["content"] as JsonArray ?? []).OfType<JsonObject>()) Fonts(child);
            }
            Fonts(doc);
        }
        foreach (var file in Note.Images.Concat(Note.EditHistory.SelectMany(h => h.Images ?? [])).Select(i => i.DataFilePath).Where(f => !string.IsNullOrEmpty(f)).Distinct(StringComparer.OrdinalIgnoreCase))
            _leases.Add(NoteMediaStore.Retain(mediaDirectory, file));
        foreach (var file in ScribDocFiles.All(Note).Select(f => f.DataFilePath).Where(f => !string.IsNullOrEmpty(f)).Distinct(StringComparer.OrdinalIgnoreCase))
            _leases.Add(NoteMediaStore.Retain(mediaDirectory, file));
    }
    public void Dispose() { foreach (var lease in _leases) lease.Dispose(); _leases.Clear(); }
}

/// <summary>A short-lived browser projection; output never touches the editing view.</summary>
internal sealed class NoteOutput : IDisposable
{
    private readonly WebEditorParkingHost _host;
    internal WebEditorSurface Surface { get; } = new();
    internal int MissingPictures { get; private set; }
    private bool _disposed;
    private NoteOutput(NotePage page)
    {
        _host = new WebEditorParkingHost("Scriblucent note output", page.ContentWidth, page.ContentHeight);
        _host.Root.Children.Add(Surface);
    }
    internal static async Task<NoteOutput> PrepareAsync(NoteOutputSnapshot snapshot, NotePage page, bool title, CancellationToken token)
    {
        var output = new NoteOutput(page);
        using var cancel = token.Register(() => output.Surface.Dispatcher.BeginInvoke(output.Dispose));
        try
        {
            token.ThrowIfCancellationRequested();
            await output.Surface.InitializeAsync(Colors.White).WaitAsync(token);
            var options = (JsonObject)snapshot.Options.DeepClone();
            options["zoom"] = 1; options["wordWrap"] = true; options["spellCheck"] = false; options["imageDpi"] = 300;
            options["reducedMotion"] = true; options["pointerLight"] = false; options["verticalScrollbar"] = false; options["horizontalScrollbar"] = false;
            options["theme"] = new JsonObject
            {
                ["background"] = "white",
                ["foreground"] = "black",
                ["text-secondary"] = "#4a4a4a",
                ["table-border"] = "#929292",
                ["table-header"] = "#f2f3f6",
                ["code-background"] = "#f2f3f6",
                ["link"] = "#435cec",
                ["padding-x"] = "0px",
                ["padding-y"] = "0px"
            };
            await output.Surface.LoadAsync(ScribDoc.Parse(snapshot.Note.Content), options).WaitAsync(token);
            var ready = await output.Surface.RequestAsync(HostMessage.PrepareOutput, new JsonObject { ["width"] = page.ContentWidth, ["height"] = page.ContentHeight, ["title"] = snapshot.Note.Title, ["showTitle"] = title }, 45000);
            token.ThrowIfCancellationRequested();
            if (ScribDoc.Text(ready["type"]) != "outputReady") throw new InvalidDataException(ScribDoc.Text(ready["error"]) ?? "The output page could not be prepared.");
            output.MissingPictures = ScribDoc.Integer(ready["missing"]) ?? 0;
            return output;
        }
        catch { output.Dispose(); token.ThrowIfCancellationRequested(); throw; }
    }
    internal CoreWebView2PrintSettings Settings(NotePage page)
    {
        var settings = Surface.Core!.Environment.CreatePrintSettings();
        settings.PageWidth = page.Width / 96; settings.PageHeight = page.Height / 96;
        settings.Orientation = page.Landscape ? CoreWebView2PrintOrientation.Landscape : CoreWebView2PrintOrientation.Portrait;
        settings.MarginTop = settings.MarginBottom = settings.MarginLeft = settings.MarginRight = NotePage.Margin / 96;
        settings.ShouldPrintBackgrounds = true; settings.ShouldPrintHeaderAndFooter = false;
        return settings;
    }
    internal async Task SavePdfAsync(string path, NotePage page, CancellationToken token)
    {
        var stage = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        using var cancel = token.Register(() => Surface.Dispatcher.BeginInvoke(Dispose));
        try
        {
            token.ThrowIfCancellationRequested();
            if (!await Surface.Core!.PrintToPdfAsync(stage, Settings(page))) throw new IOException("PDF export did not complete.");
            token.ThrowIfCancellationRequested(); File.Move(stage, path, true);
        }
        catch { token.ThrowIfCancellationRequested(); throw; }
        finally { if (File.Exists(stage)) File.Delete(stage); }
    }
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try { Surface.Dispose(); }
        finally { _host.Dispose(); }
    }
}
