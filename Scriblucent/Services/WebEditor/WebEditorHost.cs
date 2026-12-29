using System.IO;
using Microsoft.Web.WebView2.Core;
using Scriblucent.ViewModels;
using System.Windows.Media.Imaging;
using Scriblucent.Services;

namespace Scriblucent.Services.WebEditor;

/// <summary>
/// The shared WebView2 environment behind every web editor. One browser process group serves
/// all editor tabs, its profile lives under the user's local app data (the install folder is
/// read-only), and the editor page and note pictures are served from local folders under
/// private host names, so nothing is fetched from the network.
/// </summary>
internal static class WebEditorHost
{
    internal const string EditorHostName = "editor.scriblucent";
    internal const string MediaHostName = "media.scriblucent";
    /// <summary>With the page's own age, so an updated app never opens the one the browser kept.</summary>
    internal static readonly Uri PageUri = new($"https://{EditorHostName}/index.html?{File.GetLastWriteTimeUtc(Path.Combine(AppContext.BaseDirectory, "EditorWeb", "index.html")).Ticks}");

    private static Task<CoreWebView2Environment>? _environment;

    internal static string BundleDirectory => Path.Combine(AppContext.BaseDirectory, "EditorWeb");

    internal static string? ProfileDirectoryOverride { get; set; }
    internal static string? MediaDirectoryOverride { get; set; }
    internal static string MediaDirectory => MediaDirectoryOverride ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Scriblucent", "NotesMedia");
    private static readonly SemaphoreSlim ImageDecoders = new(2);
    internal static string ProfileDirectory => ProfileDirectoryOverride ??
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Scriblucent", "WebView2");

    /// <summary>Created once and reused; starting it early hides the browser's startup cost.</summary>
    internal static Task<CoreWebView2Environment> EnvironmentAsync()
    {
        if (_environment is { IsFaulted: true } or { IsCanceled: true }) _environment = null;
        return _environment ??= CreateEnvironmentAsync();
    }

    internal static void Warm() => _ = WarmEnvironmentAsync();

    private static async Task WarmEnvironmentAsync()
    {
        try { await EnvironmentAsync(); }
        catch (Exception error) { CrashLog.Append("WebEditorEnvironment", error); }
    }

    internal static bool IsEnvironmentStarted => _environment is not null;

    /// <summary>Forgets a failed environment so the next editor creates a new one.</summary>
    internal static void ResetEnvironment() => _environment = null;

    internal static bool IsRuntimeAvailable()
    {
        try { return !string.IsNullOrEmpty(CoreWebView2Environment.GetAvailableBrowserVersionString()); }
        catch (Exception error) when (error is WebView2RuntimeNotFoundException or System.Runtime.InteropServices.COMException or DllNotFoundException or BadImageFormatException)
        { return false; }
    }

    internal static void BrowserFailed(CoreWebView2Environment environment)
    {
        if (_environment is not { IsCompletedSuccessfully: true } current || !ReferenceEquals(current.Result, environment)) return;
        _environment = null;
        System.Windows.Application.Current?.Dispatcher.BeginInvoke(Controls.WebEditorSpare.Discard);
    }

    private static async Task<CoreWebView2Environment> CreateEnvironmentAsync()
    {
        Directory.CreateDirectory(ProfileDirectory);
        // Browser spellcheck is off in the page (spellcheck="false"): the editor draws its own
        // squiggles from the app's Hunspell dictionaries.
        var options = new CoreWebView2EnvironmentOptions { AreBrowserExtensionsEnabled = false };
        var environment = await CoreWebView2Environment.CreateAsync(null, ProfileDirectory, options);
        environment.BrowserProcessExited += (_, _) => BrowserFailed(environment);
        return environment;
    }

    /// <summary>Locks a new editor view down to an editing surface: no browser menus, keys,
    /// zoom gestures, autofill or navigation away from the editor page.</summary>
    internal static void Configure(CoreWebView2 core, Func<bool>? isDisposed = null)
    {
        var settings = core.Settings;
        settings.AreDefaultContextMenusEnabled = false;
        settings.AreBrowserAcceleratorKeysEnabled = false;
        settings.IsStatusBarEnabled = false;
        settings.IsZoomControlEnabled = false;
        settings.IsPinchZoomEnabled = false;
        settings.IsSwipeNavigationEnabled = false;
        settings.IsGeneralAutofillEnabled = false;
        settings.IsPasswordAutosaveEnabled = false;
        settings.IsBuiltInErrorPageEnabled = false;
#if DEBUG
        settings.AreDevToolsEnabled = true;
#else
        settings.AreDevToolsEnabled = false;
#endif
        core.SetVirtualHostNameToFolderMapping(EditorHostName, BundleDirectory, CoreWebView2HostResourceAccessKind.DenyCors);
        Directory.CreateDirectory(MediaDirectory);
        var mediaDirectory = MediaDirectory;
        core.AddWebResourceRequestedFilter($"https://{MediaHostName}/*", CoreWebView2WebResourceContext.Image);
        core.WebResourceRequested += async (_, e) =>
        {
            if (isDisposed?.Invoke() == true) return;
            using var deferral = e.GetDeferral();
            try
            {
                var uri = new Uri(e.Request.Uri);
                var file = Uri.UnescapeDataString(uri.AbsolutePath.TrimStart('/'));
                var path = NoteMediaStore.Resolve(mediaDirectory, file);
                if (path is null || !File.Exists(path))
                { e.Response = core.Environment.CreateWebResourceResponse(null, 404, "Not Found", "Cache-Control: no-store\r\n"); return; }
                var width = int.TryParse(uri.Query.TrimStart('?'), out var requested) ? Math.Clamp(requested, 32, 8192) : 1024;
                await ImageDecoders.WaitAsync();
                if (isDisposed?.Invoke()==true) { ImageDecoders.Release(); return; }
                (MemoryStream Stream, string ContentType) picture;
                try { picture = await Task.Run(() => PictureResponse(path, width)); }
                finally { ImageDecoders.Release(); }
                if (isDisposed?.Invoke() == true) { picture.Stream.Dispose(); return; }
                e.Response = core.Environment.CreateWebResourceResponse(picture.Stream, 200, "OK",
                    $"Content-Type: {picture.ContentType}\r\nCache-Control: private, max-age=31536000, immutable\r\nAccess-Control-Allow-Origin: https://editor.scriblucent\r\n");
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                if (isDisposed?.Invoke() == true) return;
                e.Response = core.Environment.CreateWebResourceResponse(null, 404, "Picture unavailable", "Cache-Control: no-store\r\n");
                CrashLog.Append("WebPictureDecode", error);
            }
        };
    }

    /// <summary>
    /// A picture at the width the page asked for. A PNG or JPEG shown at or below its own size is
    /// sent as stored, without decoding. A larger one is resized; a JPEG then stays a JPEG
    /// (quality 95, a quarter of the PNG's size and far quicker to encode), a PNG stays lossless.
    /// GIF, BMP, WebP and rotated JPEGs are always decoded, so they look as the old editor showed
    /// them: the browser would animate a GIF and apply a rotation tag the old editor ignored.
    /// </summary>
    internal static (MemoryStream Stream, string ContentType) PictureResponse(string path, int width)
    {
        var bytes = File.ReadAllBytes(path);
        var png = bytes.AsSpan().StartsWith(new byte[] { 0x89, 0x50, 0x4E, 0x47 });
        var jpeg = bytes.AsSpan().StartsWith(new byte[] { 0xFF, 0xD8, 0xFF });
        if (png || jpeg)
        {
            var frame = BitmapDecoder.Create(new MemoryStream(bytes, writable: false), BitmapCreateOptions.DelayCreation, BitmapCacheOption.None).Frames[0];
            if (frame.PixelWidth <= width && (png || !Rotated(frame)))
                return (new MemoryStream(bytes, writable: false), png ? "image/png" : "image/jpeg");
        }
        if (!NoteImageLoader.TryCreateDisplaySource(bytes, width / NoteImageLoader.DefaultDecodeHeadroom, 1, out var display, out _, out var error) || display is null)
            throw new InvalidDataException(error);
        BitmapEncoder encoder = jpeg ? new JpegBitmapEncoder { QualityLevel = 95 } : new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(display));
        var stream = new MemoryStream();
        encoder.Save(stream);
        stream.Position = 0;
        return (stream, jpeg ? "image/jpeg" : "image/png");
    }

    private static bool Rotated(BitmapFrame frame)
    {
        try { return frame.Metadata is BitmapMetadata metadata && metadata.GetQuery("/app1/ifd/{ushort=274}") is ushort orientation && orientation != 1; }
        catch (Exception error) when (error is NotSupportedException or InvalidOperationException or ArgumentException) { return true; }
    }

    internal static bool IsEditorPage(string? uri)
        => Uri.TryCreate(uri, UriKind.Absolute, out var parsed)
            && parsed.Scheme == Uri.UriSchemeHttps && parsed.Host == EditorHostName;
}
