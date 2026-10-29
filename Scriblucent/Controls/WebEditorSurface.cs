using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Scriblucent.Services.WebEditor;

namespace Scriblucent.Controls;

/// <summary>The latest document the page reported, kept in C# so synchronous callers
/// (dirty checks, workspace capture) never wait on the browser.</summary>
internal sealed record WebEditorSnapshot(long Version, string Content, string PlainText, string AiText);

/// <summary>
/// The note text surface: a WebView2 running the TipTap editor page. The page reports a cheap
/// version number on every edit and the full document when idle, on blur and when asked
/// (<see cref="FlushAsync"/>); <see cref="Mirror"/> holds the last full report. Commands from the
/// toolbar are posted to the page, which applies them as undoable editor transactions.
/// </summary>
internal sealed class WebEditorSurface : Grid
{
    private readonly WebView2 _view = new() { Visibility = Visibility.Hidden };
    private readonly Dictionary<int, TaskCompletionSource<JsonObject>> _pending = new();
    private TaskCompletionSource? _ready;
    private Task? _initialization;
    private int _nextRequest;

    internal WebEditorSurface()
    {
        Children.Add(_view);
        System.Windows.Automation.AutomationProperties.SetName(_view, "Note text");
    }

    /// <summary>Version of the page's document after its latest edit (may be newer than
    /// <see cref="Mirror"/> until the next report).</summary>
    internal long Version { get; private set; }

    internal WebEditorSnapshot? Mirror { get; private set; }

    internal bool IsReady => _ready?.Task.IsCompletedSuccessfully == true;

    /// <summary>The browser behind the surface, for probes and diagnostics.</summary>
    internal CoreWebView2? Core => _view.CoreWebView2;

    internal event Action<long>? DocumentChanged;
    internal event Action<JsonObject>? SelectionStateChanged;
    internal event Action<Point, JsonObject>? ContextMenuRequested;
    internal event Action<string>? ShortcutInvoked;
    internal event Action<string>? LinkActivated;
    internal event Action<JsonObject>? MessageReceived;
    internal event Action<WebEditorSnapshot>? SnapshotAccepted;

    internal Task InitializeAsync(Color background) => _initialization ??= InitializeCoreAsync(background);

    private async Task InitializeCoreAsync(Color background)
    {
        _view.DefaultBackgroundColor = System.Drawing.Color.FromArgb(background.A, background.R, background.G, background.B);
        await _view.EnsureCoreWebView2Async(await WebEditorHost.EnvironmentAsync());
        var core = _view.CoreWebView2;
        WebEditorHost.Configure(core);
        core.NavigationStarting += (_, e) =>
        {
            if (!WebEditorHost.IsEditorPage(e.Uri))
            {
                e.Cancel = true;
                LinkActivated?.Invoke(e.Uri);
            }
        };
        core.NewWindowRequested += (_, e) =>
        {
            e.Handled = true;
            LinkActivated?.Invoke(e.Uri);
        };
        core.WebMessageReceived += OnWebMessage;
        _ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        core.Navigate(WebEditorHost.PageUri.ToString());
        await _ready.Task;
        _view.Visibility = Visibility.Visible;
    }

    /// <summary>A background tab's view gives back memory; the active one runs normally.</summary>
    internal void SetActive(bool active)
    {
        if (_view.CoreWebView2 is { } core)
            core.MemoryUsageTargetLevel = active ? CoreWebView2MemoryUsageTargetLevel.Normal : CoreWebView2MemoryUsageTargetLevel.Low;
    }

    internal void SetBackground(Color background)
        => _view.DefaultBackgroundColor = System.Drawing.Color.FromArgb(background.A, background.R, background.G, background.B);

    /// <summary>Replaces the page's document; the load is the new clean baseline.</summary>
    internal async Task LoadAsync(JsonObject doc, JsonObject options)
    {
        var reply = await RequestAsync("load", new JsonObject { ["doc"] = doc, ["options"] = options });
        Accept(reply);
    }

    /// <summary>Asks the page for its current document and waits for it.</summary>
    internal async Task<WebEditorSnapshot> FlushAsync()
    {
        if (!IsReady) return Mirror ?? new WebEditorSnapshot(0, ScribDoc.Serialize(ScribDoc.Empty()), string.Empty, string.Empty);
        Accept(await RequestAsync("flush", new JsonObject()));
        return Mirror!;
    }

    internal void Command(string name, JsonObject? args = null)
        => Post(new JsonObject { ["type"] = "command", ["name"] = name, ["args"] = args ?? new JsonObject() });

    internal void Post(JsonObject message)
    {
        if (IsReady) _view.CoreWebView2.PostWebMessageAsJson(message.ToJsonString());
    }

    internal new void Focus()
    {
        _view.Focus();
        Post(new JsonObject { ["type"] = "focus" });
    }

    private Task<JsonObject> RequestAsync(string type, JsonObject payload)
    {
        var id = ++_nextRequest;
        var reply = new TaskCompletionSource<JsonObject>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = reply;
        payload["type"] = type;
        payload["id"] = id;
        Post(payload);
        return reply.Task;
    }

    private void OnWebMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        JsonObject message;
        try
        {
            if (JsonNode.Parse(e.WebMessageAsJson) is not JsonObject parsed) return;
            message = parsed;
        }
        catch (JsonException)
        {
            return;
        }

        if (ScribDoc.Integer(message["replyTo"]) is { } id && _pending.Remove(id, out var reply))
        {
            reply.TrySetResult(message);
            return;
        }

        switch (ScribDoc.Text(message["type"]))
        {
            case "ready":
                _ready?.TrySetResult();
                break;
            case "changed":
                Version = (long)(ScribDoc.Number(message["version"]) ?? Version);
                DocumentChanged?.Invoke(Version);
                break;
            case "snapshot":
                Accept(message);
                break;
            case "selection" when message["state"] is JsonObject state:
                SelectionStateChanged?.Invoke(state);
                break;
            case "contextmenu":
                var at = _view.PointToScreen(new Point(ScribDoc.Number(message["x"]) ?? 0, ScribDoc.Number(message["y"]) ?? 0));
                ContextMenuRequested?.Invoke(at, message);
                break;
            case "shortcut" when ScribDoc.Text(message["key"]) is { } key:
                ShortcutInvoked?.Invoke(key);
                break;
            case "link" when ScribDoc.Text(message["href"]) is { } href:
                LinkActivated?.Invoke(href);
                break;
            default:
                MessageReceived?.Invoke(message);
                break;
        }
    }

    private void Accept(JsonObject snapshot)
    {
        if (snapshot["doc"] is not JsonObject doc) return;
        var version = (long)(ScribDoc.Number(snapshot["version"]) ?? 0);
        Version = Math.Max(Version, version);
        Mirror = new WebEditorSnapshot(version, ScribDoc.Serialize(doc), ScribDocText.Plain(doc), ScribDocText.Ai(doc));
        SnapshotAccepted?.Invoke(Mirror);
    }
}
