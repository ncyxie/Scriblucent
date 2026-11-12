using System.IO;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Input;
using Microsoft.Web.WebView2.Core;
using Scriblucent.Animations;
using Scriblucent.Controls;
using Scriblucent.Localization;
using Scriblucent.Models;
using Scriblucent.Services;
using Scriblucent.Services.WebEditor;

namespace Scriblucent.Views;

/// <summary>Disposable preview. Only the requested file can be read by this page.</summary>
public partial class NoteAttachmentPreview : Window
{
    private readonly NoteFileAttachment _file;
    private readonly JsonObject _options;
    private readonly OverlayDialogAnimator _animator;
    private bool _closing;
    private readonly IDisposable _lease;
    public NoteAttachmentPreview(NoteFileAttachment file, JsonObject options)
    {
        _file = file; _options = options;
        InitializeComponent(); FileTitle.Text = file.Name; Title = file.Name;
        _lease = NoteMediaStore.Retain(WebEditorHost.MediaDirectory, file.DataFilePath);
        _animator = ((OverlayDialogShell)Content).BindAnimator(this);
        WindowThemeService.Register(this);
        Loaded += (_, _) => { OverlayDialogBoundsHelper.Apply(this); PreviewBody.Height = Math.Clamp(ActualHeight - 230, 150, 480); _animator.BeginOpen(() => _ = InitializeAsync()); };
        Closed += (_, _) => { _closing = true; Preview.Dispose(); _lease.Dispose(); };
    }
    private async Task InitializeAsync()
    {
        try
        {
            await Preview.EnsureCoreWebView2Async(await WebEditorHost.EnvironmentAsync());
            if (_closing) return;
            var core = Preview.CoreWebView2;
            core.Settings.AreDefaultContextMenusEnabled = false; core.Settings.AreDevToolsEnabled = false;
            core.Settings.AreBrowserAcceleratorKeysEnabled = false; core.Settings.IsStatusBarEnabled = false;
            core.Settings.IsZoomControlEnabled = false; core.Settings.IsPinchZoomEnabled = false;
            core.SetVirtualHostNameToFolderMapping(WebEditorHost.EditorHostName, WebEditorHost.BundleDirectory, CoreWebView2HostResourceAccessKind.DenyCors);
            core.AddWebResourceRequestedFilter($"https://{WebEditorHost.MediaHostName}/*", CoreWebView2WebResourceContext.All);
            var directory = WebEditorHost.MediaDirectory;
            core.WebResourceRequested += (_, e) =>
            {
                if (_closing) return;
                try
                {
                    var requested = Uri.UnescapeDataString(new Uri(e.Request.Uri).AbsolutePath.TrimStart('/'));
                    var path = requested == _file.DataFilePath ? NoteMediaStore.Resolve(directory, requested) : null;
                    if (path is null || !File.Exists(path)) { e.Response = core.Environment.CreateWebResourceResponse(null, 404, "Not Found", ""); return; }
                    var range = e.Request.Headers.Contains("Range") ? e.Request.Headers.GetHeader("Range") : null;
                    var response = AttachmentResponse.Open(path, _file.Mime, range);
                    e.Response = core.Environment.CreateWebResourceResponse(response.Body, response.Status, response.Status == 206 ? "Partial Content" : response.Status == 416 ? "Range Not Satisfiable" : "OK", response.Headers);
                }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException)
                { e.Response = core.Environment.CreateWebResourceResponse(null, 404, "File unavailable", ""); CrashLog.Append("NotePreviewFile", error); }
            };
            core.NewWindowRequested += (_, e) => e.Handled = true;
            core.NavigationStarting += (_, e) => { if (e.Uri != "https://editor.scriblucent/preview.html") e.Cancel = true; };
            core.WebMessageReceived += (_, e) =>
            {
                if (e.TryGetWebMessageAsString() == "ready")
                {
                    core.PostWebMessageAsJson(new JsonObject { ["src"] = $"https://media.scriblucent/{Uri.EscapeDataString(_file.DataFilePath)}", ["mime"] = _file.Mime, ["options"] = _options.DeepClone() }.ToJsonString());
                }
                else if (e.TryGetWebMessageAsString() == "styled") { LoadingText.Visibility = Visibility.Collapsed; Preview.Visibility = Visibility.Visible; }
                else if (e.TryGetWebMessageAsString() == "close") Finish();
            };
            core.Navigate("https://editor.scriblucent/preview.html");
        }
        catch (Exception error) when (error is not OutOfMemoryException)
        { if (!_closing) { LoadingText.Text = LocalizationService.GetString("NoteAttachmentUnavailable"); CrashLog.Append("NotePreview", error); } }
    }
    private void Close_Click(object sender, RoutedEventArgs e) => Finish();
    protected override void OnKeyDown(KeyEventArgs e) { base.OnKeyDown(e); if (e.Key == Key.Escape) { e.Handled = true; Finish(); } }
    private void Finish() { if (_closing) return; _closing = true; _animator.BeginClose(() => Close()); }
}
