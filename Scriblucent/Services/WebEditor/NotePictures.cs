using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;
using Scriblucent.Controls;

namespace Scriblucent.Services.WebEditor;

/// <summary>A picture as a note keeps it, and the size it has by itself.</summary>
internal sealed record NotePicture(byte[] Bytes, double Width, double Height);

/// <summary>
/// The one way in for a note's pictures, wherever they come from. Everything that shows, prints or
/// exports a note reads bitmaps, so an SVG is drawn as one here, once.
/// </summary>
internal static class NotePictures
{
    private const int LargestSvg = 20 * 1024 * 1024;

    /// <exception cref="InvalidDataException">It is not a picture.</exception>
    internal static async Task<NotePicture> ReadAsync(byte[] bytes)
    {
        if (Svg(bytes) is { } svg) return await SvgPage.DrawAsync(svg);
        var result = await NoteImageLoader.TryLoadFromBytesAsync(bytes, NoteImageLoader.DefaultInsertMaxWidthDip, 1);
        return result is { Ok: true, Result: { } load } ? new(bytes, load.NaturalPixelWidth, load.NaturalPixelHeight) : throw new InvalidDataException(result.Error);
    }

    /// <summary>The same for work off the UI thread, or null for what is not a picture.</summary>
    internal static NotePicture? Read(byte[] bytes)
    {
        if (Svg(bytes) is not { } svg)
            return NoteImageLoader.TryGetNaturalSize(bytes, out var width, out var height) ? new(bytes, width, height) : null;
        if (Application.Current?.Dispatcher is not { HasShutdownStarted: false } ui || ui.CheckAccess()) return null;
        try { return ui.InvokeAsync(() => SvgPage.DrawAsync(svg)).Task.Unwrap().GetAwaiter().GetResult(); }
        catch (Exception error) when (error is not OutOfMemoryException) { CrashLog.Append("SvgPicture", error); return null; }
    }

    /// <summary>The text of an SVG, unpacked if it is an .svgz; null for any other file.</summary>
    internal static byte[]? Svg(byte[] bytes)
    {
        if (bytes.AsSpan().StartsWith(new byte[] { 0x1F, 0x8B }))
            try
            {
                using var unpacked = new MemoryStream();
                using var packed = new GZipStream(new MemoryStream(bytes), CompressionMode.Decompress);
                var part = new byte[81920];
                for (int read; (read = packed.Read(part)) > 0 && unpacked.Length <= LargestSvg;) unpacked.Write(part, 0, read);
                bytes = unpacked.ToArray();
            }
            catch (InvalidDataException) { return null; }
        if (bytes.Length is 0 or > LargestSvg) return null;
        var start = Encoding.UTF8.GetString(bytes, 0, Math.Min(bytes.Length, 4096)).TrimStart('\uFEFF', ' ', '\t', '\r', '\n');
        return start.StartsWith('<') && start.Contains("<svg", StringComparison.OrdinalIgnoreCase) ? bytes : null;
    }

    /// <summary>The editor's page out of sight, which draws SVGs. It stays a while for the next one.</summary>
    private static class SvgPage
    {
        private static WebEditorParkingHost? _host;
        private static WebEditorSurface? _surface;
        private static DispatcherTimer? _rest;
        private static int _drawing;

        internal static async Task<NotePicture> DrawAsync(byte[] svg)
        {
            _drawing++;
            _rest?.Stop();
            try
            {
                if (_surface is null)
                {
                    _host = new WebEditorParkingHost("Scriblucent picture", 64, 64);
                    _host.Root.Children.Add(_surface = new WebEditorSurface());
                }
                var surface = _surface;
                await surface.InitializeAsync(Colors.White);
                var drawn = await surface.RequestAsync(HostMessage.DrawSvg, new JsonObject { ["svg"] = Convert.ToBase64String(svg) });
                if (ScribDoc.Text(drawn["data"]) is not { Length: > 0 } data) throw new InvalidDataException(ScribDoc.Text(drawn["error"]) ?? "The SVG could not be drawn.");
                return new(await Task.Run(() => Convert.FromBase64String(data)), ScribDoc.Number(drawn["width"]) ?? 0, ScribDoc.Number(drawn["height"]) ?? 0);
            }
            // A page that stopped answering is not kept for the next picture.
            catch (Exception error) when (error is not InvalidDataException) { Close(); throw; }
            finally
            {
                if (--_drawing == 0 && _surface is not null)
                {
                    if (_rest is null) { _rest = new DispatcherTimer { Interval = TimeSpan.FromSeconds(20) }; _rest.Tick += (_, _) => Close(); }
                    _rest.Start();
                }
            }
        }

        private static void Close()
        {
            _rest?.Stop();
            _surface?.Dispose();
            _host?.Dispose();
            (_surface, _host) = (null, null);
        }
    }
}
