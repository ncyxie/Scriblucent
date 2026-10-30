using System.IO;
using Microsoft.Web.WebView2.Core;
using Scriblucent.ViewModels;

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
    internal static string ProfileDirectory => ProfileDirectoryOverride ??
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Scriblucent", "WebView2");

    /// <summary>Created once and reused; starting it early hides the browser's startup cost.</summary>
    internal static Task<CoreWebView2Environment> EnvironmentAsync() => _environment ??= CreateEnvironmentAsync();

    internal static void Warm() => _ = EnvironmentAsync();

    internal static bool IsEnvironmentStarted => _environment is not null;

    /// <summary>Forgets a failed environment so the next editor creates a new one.</summary>
    internal static void ResetEnvironment() => _environment = null;

    internal static bool IsRuntimeAvailable()
    {
        try { return !string.IsNullOrEmpty(CoreWebView2Environment.GetAvailableBrowserVersionString()); }
        catch (Exception error) when (error is WebView2RuntimeNotFoundException or System.Runtime.InteropServices.COMException or DllNotFoundException or BadImageFormatException)
        { return false; }
    }

    private static Task<CoreWebView2Environment> CreateEnvironmentAsync()
    {
        Directory.CreateDirectory(ProfileDirectory);
        // Browser spellcheck is off in the page (spellcheck="false"): the editor draws its own
        // squiggles from the app's Hunspell dictionaries.
        var options = new CoreWebView2EnvironmentOptions { AreBrowserExtensionsEnabled = false };
        return CoreWebView2Environment.CreateAsync(null, ProfileDirectory, options);
    }

    /// <summary>Locks a new editor view down to an editing surface: no browser menus, keys,
    /// zoom gestures, autofill or navigation away from the editor page.</summary>
    internal static void Configure(CoreWebView2 core)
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
        Directory.CreateDirectory(MainViewModel.NotesMediaDirectory);
        core.SetVirtualHostNameToFolderMapping(MediaHostName, MainViewModel.NotesMediaDirectory, CoreWebView2HostResourceAccessKind.Allow);
    }

    internal static bool IsEditorPage(string? uri)
        => Uri.TryCreate(uri, UriKind.Absolute, out var parsed)
            && parsed.Scheme == Uri.UriSchemeHttps && parsed.Host == EditorHostName;
}
