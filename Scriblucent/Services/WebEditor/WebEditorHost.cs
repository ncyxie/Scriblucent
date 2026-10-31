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
    internal static readonly Uri PageUri = new($"https://{EditorHostName}/index.html");

    private static Task<CoreWebView2Environment>? _environment;

    internal static string BundleDirectory => Path.Combine(AppContext.BaseDirectory, "EditorWeb");

    internal static string? ProfileDirectoryOverride { get; set; }
    internal static string? MediaDirectoryOverride { get; set; }
    internal static string MediaDirectory => MediaDirectoryOverride ?? MainViewModel.NotesMediaDirectory;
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
                MemoryStream stream;
                try
                {
                    stream = await Task.Run(() =>
                    {
                        if (!NoteImageLoader.TryLoadFromFile(path, width / NoteImageLoader.DefaultDecodeHeadroom, 1, out var image, out var error) || image is null)
                            throw new InvalidDataException(error);
                        var png = new MemoryStream(); var encoder = new PngBitmapEncoder();
                        encoder.Frames.Add(BitmapFrame.Create(image.DisplaySource)); encoder.Save(png); png.Position = 0; return png;
                    });
                }
                finally { ImageDecoders.Release(); }
                if (isDisposed?.Invoke() == true) { stream.Dispose(); return; }
                e.Response = core.Environment.CreateWebResourceResponse(stream, 200, "OK",
                    "Content-Type: image/png\r\nCache-Control: private, max-age=31536000, immutable\r\nAccess-Control-Allow-Origin: https://editor.scriblucent\r\n");
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                if (isDisposed?.Invoke() == true) return;
                e.Response = core.Environment.CreateWebResourceResponse(null, 404, "Picture unavailable", "Cache-Control: no-store\r\n");
                CrashLog.Append("WebPictureDecode", error);
            }
        };
    }

    internal static bool IsEditorPage(string? uri)
        => Uri.TryCreate(uri, UriKind.Absolute, out var parsed)
            && parsed.Scheme == Uri.UriSchemeHttps && parsed.Host == EditorHostName;
}
