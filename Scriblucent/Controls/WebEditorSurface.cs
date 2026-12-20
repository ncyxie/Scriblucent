using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.Wpf;
using Scriblucent.Services.WebEditor;
using Scriblucent.Services;
using Scriblucent.Animations;

namespace Scriblucent.Controls;

/// <summary>The latest document the page reported, kept in C# so synchronous callers
/// (dirty checks, workspace capture) never wait on the browser.</summary>
internal sealed record WebEditorSnapshot(long Version, string Content, bool HasFiles, JsonArray? PictureLayout = null)
{
    // Asked for rarely, while a report arrives after every pause in typing.
    internal string PlainText => ScribDocText.Plain(ScribDoc.Parse(Content));
    internal string AiText => ScribDocText.Ai(ScribDoc.Parse(Content));
}

/// <summary>
/// The note text surface: a WebView2 running the TipTap editor page. The page reports a cheap
/// version number on every edit and the full document when idle, on blur and when asked
/// (<see cref="FlushAsync"/>); <see cref="Mirror"/> holds the last full report. Commands from the
/// toolbar are posted to the page, which applies them as undoable editor transactions.
/// </summary>
internal sealed class WebEditorSurface : Grid, IDisposable, IWindowMotionParticipant
{
    private readonly Dictionary<string,IDisposable> _mediaLeases = new(StringComparer.OrdinalIgnoreCase);
    private bool _disposed;
    private bool _failed;
    internal void RetainMedia(string file)
    {
        if (!_disposed && !_mediaLeases.ContainsKey(file)) _mediaLeases[file]=NoteMediaStore.Retain(WebEditorHost.MediaDirectory,file);
    }
    internal void RetainMedia(JsonObject doc) => RetainMedia(ScribDocFiles.FileNames(doc));
    internal void RetainMedia(IEnumerable<string> files)
    { foreach (var file in files) RetainMedia(file); }
    public void Dispose()
    {
        if (_disposed) return; _disposed=true; DocumentGeneration++;
        CompositionTarget.Rendering -= AwaitWindowFrame;
        _ready?.TrySetCanceled();
        try { _view.Dispose(); }
        finally {
            foreach (var lease in _mediaLeases.Values) lease.Dispose(); _mediaLeases.Clear();
            foreach (var pending in _pending.Values) pending.TrySetException(new ObjectDisposedException(nameof(WebEditorSurface)));
            _pending.Clear(); _queued.Clear();
        }
    }
    private WebView2 _view = new SteadyWebView2 { Visibility = Visibility.Hidden };
    // The profile is still held by a browser that is shutting down (a just-closed instance).
    private const int ProfileBusyHResult = unchecked((int)0x800700AA);
    private const int ProfileBusyAttempts = 8;
    private readonly Dictionary<int, TaskCompletionSource<PageReport>> _pending = new();
    // Messages posted before the page is ready (a toolbar click during startup) wait here.
    private readonly List<string> _queued = new();
    private TaskCompletionSource? _ready;
    private Task? _initialization;
    private int _nextRequest;

    /// <summary>A message from the page, with the note in it read and written in its stored form.</summary>
    private sealed record PageReport(JsonObject Message, WebEditorSnapshot? Snapshot, IReadOnlyList<string> Files);
    // The last long report still being read: later ones wait, so they arrive in the page's order.
    private Task _longReports = Task.CompletedTask;

    /// <summary>The note being opened is long: its window does not wait for it, and work on its
    /// text leaves the window's thread.</summary>
    internal bool IsLongDocument
    {
        get;
        set
        {
            field = value;
            // A page that shows a note already keeps it until the next one is drawn.
            if (value && Mirror is null) (_inSight, _view.Margin) = (false, OutOfSight);
            else if (!value)
            {
                ShowsStart = _startShown = KeepsCommands = false;
                PutInSight();
            }
        }
    }

    // The view is a native child window: WPF cannot fade, clip or zoom it with its window, and it
    // draws on its own schedule; nor can WPF draw over it or into a picture of its window. While
    // the window enters or leaves, or a dialog covers it, a picture of the page stands in.
    private Image? _still;
    private bool _enteringAsPicture;
    private bool _frozen;
    private bool _widthFrozen;
    // Until the page has drawn once the view is a near-black rectangle, for a second or two while
    // a long note loads. Such a note gets ready beside the window's visible area, at its real size,
    // and moves into place once drawn. Hidden instead, the browser would not draw at all.
    private static readonly Thickness OutOfSight = new(20000, 0, -20000, 0);
    private bool _inSight = true;
    private bool _sightAwaitsMotion;
    // The page shows the first blocks of the note that the next load brings whole.
    private bool _startShown;
    /// <summary>The page shows the start of its note, and keeps commands until it has the rest.</summary>
    internal bool KeepsCommands { get; private set; }
    // Set once the page has its document, so a picture shows the note.
    private TaskCompletionSource _documentShown = new(TaskCreationOptions.RunContinuationsAsynchronously);

    private void ShowStill(BitmapSource picture)
    {
        _still = new Image { Source = picture, Stretch = Stretch.Fill };
        // Drawn pixel for pixel, so it is as sharp as the live page that replaces it.
        RenderOptions.SetBitmapScalingMode(_still, BitmapScalingMode.NearestNeighbor);
        // A click while the window is still entering brings the live editor at once.
        _still.PreviewMouseDown += (_, _) => EnterLive();
        Children.Add(_still);
    }

    /// <summary>
    /// While the room around the frozen page changes (a panel opening beside it), its picture keeps
    /// the size it was taken at, at the top left: the page gains or loses room at its edge instead of
    /// stretching, and reflows once, when it is live again.
    /// </summary>
    internal void AnchorStill()
    {
        if (_still is null || ActualWidth <= 0 || ActualHeight <= 0) return;
        _still.Width = ActualWidth;
        _still.Height = ActualHeight;
        _still.HorizontalAlignment = HorizontalAlignment.Left;
        _still.VerticalAlignment = VerticalAlignment.Top;
    }

    private void RemoveStill()
    {
        if (_still is null) return;
        Children.Remove(_still);
        _still = null;
    }

    private async Task BringIntoSightAsync()
    {
        var generation = DocumentGeneration;
        // A tab opened in the background draws nothing until it is first shown, however late that is.
        try { await RequestAsync(HostMessage.Painted, new JsonObject(), Timeout.Infinite); }
        catch (Exception error) when (error is OperationCanceledException or IOException or ObjectDisposedException) { }
        // Under a dialog it is hidden and what it drew is gone: it draws again when the dialog closes.
        if (_disposed || _frozen || generation != DocumentGeneration) return;
        // Placed while its window zooms in, the view would stand beside the note's card and would not fade with it.
        _sightAwaitsMotion = _widthFrozen;
        if (!_sightAwaitsMotion) PutInSight();
    }

    private void PutInSight()
    {
        _sightAwaitsMotion = false;
        if (_inSight) return;
        _inSight = true;
        _view.Margin = default;
    }

    async Task IWindowMotionParticipant.BeforeRevealAsync()
    {
        // A long note that does not show its first blocks early is never there in time.
        if (_disposed || _failed || _still is not null || IsLongDocument && !ShowsStart) return;
        try
        {
            await _documentShown.Task.WaitAsync(TimeSpan.FromMilliseconds(150));
            // The window is still off the screen, so the view may show now: no frame of it can appear alone.
            if (_awaitingWindowFrame)
            {
                CompositionTarget.Rendering -= AwaitWindowFrame;
                _awaitingWindowFrame = false;
                UpdateViewVisibility();
            }
            if (_disposed || !_view.IsVisible || _view.Handle == IntPtr.Zero) return;
            await RequestAsync(HostMessage.Painted, new JsonObject(), 320);
            if (_disposed || _still is not null || WindowPicture.Take(_view.Handle) is not { } picture || WindowPicture.IsBlank(picture)) return;
            ShowStill(picture);
            _enteringAsPicture = true;
            UpdateViewVisibility();
        }
        catch (Exception error) when (error is TimeoutException or OperationCanceledException or IOException or ObjectDisposedException) { }
    }

    void IWindowMotionParticipant.MotionStarting()
    {
        // The page keeps its final width, so the zoom does not re-wrap its lines on every frame,
        // whether they show or wait beneath the entrance picture.
        if (_disposed || _view.ActualWidth <= 0) return;
        _widthFrozen = true;
        Post(new JsonObject { ["type"] = HostMessage.FreezeWidth, ["width"] = _view.ActualWidth });
    }

    void IWindowMotionParticipant.MotionFinished()
    {
        if (_enteringAsPicture) EnterLive();
        if (!_widthFrozen) return;
        _widthFrozen = false;
        Post(new JsonObject { ["type"] = HostMessage.FreezeWidth, ["width"] = null });
        if (_sightAwaitsMotion) PutInSight();
    }

    private void EnterLive()
    {
        if (!_enteringAsPicture) return;
        _enteringAsPicture = false;
        ShowLive();
    }

    /// <summary>The live view takes over from its picture, which stays beneath it for two frames
    /// so the view's first frame never shows anything else.</summary>
    private void ShowLive()
    {
        UpdateViewVisibility();
        // A picture taken since, for another entrance, close or dialog, stays.
        AfterTwoFrames(() => { if (!_frozen && !_enteringAsPicture) RemoveStill(); });
    }

    /// <summary>Runs <paramref name="action"/> once WPF has drawn two more frames, so whatever it
    /// drew before is on the screen.</summary>
    private Task AfterTwoFrames(Action action)
    {
        var done = new TaskCompletionSource();
        var frames = 0;
        void Frame(object? sender, EventArgs e)
        {
            if (++frames < 2 && !_disposed) return;
            CompositionTarget.Rendering -= Frame;
            action();
            done.TrySetResult();
        }
        CompositionTarget.Rendering += Frame;
        return done.Task;
    }

    Task IWindowMotionParticipant.FreezeAsync()
    {
        if (_disposed || _failed || _frozen) return Task.CompletedTask;
        if (!_inSight)
        {
            // Nothing to take a picture of yet; the note comes into sight after the dialog.
            _frozen = true;
            UpdateViewVisibility();
            return Task.CompletedTask;
        }
        if (_view.Handle == IntPtr.Zero || !_view.IsVisible && !_enteringAsPicture) return Task.CompletedTask;
        _frozen = true;
        // During the entrance its picture already stands in.
        if (_enteringAsPicture) return Task.CompletedTask;
        // Windows draws the view's current content (about 12 ms); asking the browser takes 45-60 ms,
        // which would hold the close or dialog back.
        RemoveStill();
        if (WindowPicture.Take(_view.Handle) is not { } picture)
        {
            // Without a picture the area shows the note's background, still better than a hard rectangle.
            UpdateViewVisibility();
            return Task.CompletedTask;
        }
        // The view gives way once its picture is drawn beneath it, never leaving the area empty for a frame.
        ShowStill(picture);
        return AfterTwoFrames(() => { if (_frozen) UpdateViewVisibility(); });
    }

    void IWindowMotionParticipant.Thaw()
    {
        if (!_frozen) return;
        _frozen = false;
        _enteringAsPicture = false;
        ShowLive();
        if (!_inSight && _documentShown.Task.IsCompleted) _ = BringIntoSightAsync();
    }

    // The view is a native child window: a newly shown window would display it a frame or two
    // before drawing anything around it. It waits until its window has drawn with it.
    private bool _awaitingWindowFrame;
    private int _windowFrames;

    private void UpdateViewVisibility()
    {
        if (!_disposed) _view.Visibility = IsReady && !_awaitingWindowFrame && !_enteringAsPicture && !_frozen ? Visibility.Visible : Visibility.Hidden;
    }

    private void OnSourceChanged(object sender, SourceChangedEventArgs e)
    {
        if (_disposed || e.NewSource is null || WebEditorSpare.IsParking(e.NewSource.RootVisual)) return;
        if (!_awaitingWindowFrame) CompositionTarget.Rendering += AwaitWindowFrame;
        _awaitingWindowFrame = true;
        _windowFrames = 0;
        UpdateViewVisibility();
    }

    private void AwaitWindowFrame(object? sender, EventArgs e)
    {
        // Rendering runs before each frame: by the second one the window has drawn the editor's surroundings.
        if (!_disposed && (!IsVisible || ActualWidth <= 0 || ++_windowFrames < 2)) return;
        CompositionTarget.Rendering -= AwaitWindowFrame;
        _awaitingWindowFrame = false;
        UpdateViewVisibility();
    }

    internal WebEditorSurface()
    {
        Children.Add(_view);
        PresentationSource.AddSourceChangedHandler(this, OnSourceChanged);
        System.Windows.Automation.AutomationProperties.SetName(_view, "Note text");
    }

    /// <summary>Version of the page's document after its latest edit (may be newer than
    /// <see cref="Mirror"/> until the next report).</summary>
    internal long Version { get; private set; }
    internal int DocumentGeneration { get; private set; }

    internal WebEditorSnapshot? Mirror { get; private set; }

    internal bool IsReady => !_disposed && !_failed && _ready?.Task.IsCompletedSuccessfully == true;
    internal bool IsBrowserInitialized => !_disposed && !_failed && _initialization?.IsCompletedSuccessfully == true;
    internal bool IsDisposed => _disposed;

    /// <summary>The browser behind the surface, for probes and diagnostics.</summary>
    internal CoreWebView2? Core => _disposed ? null : _view.CoreWebView2;

    internal event Action<long>? DocumentChanged;
    internal event Action<string[], int?>? FilesDropped;
    internal event Action<JsonObject>? SelectionStateChanged;
    /// <summary>A context menu request at a point in the surface's own coordinates (DIPs).</summary>
    internal event Action<Point, JsonObject>? ContextMenuRequested;
    internal event Action<int, int, int>? CountsReceived;
    internal event Action<string>? ShortcutInvoked;
    internal event Action<string>? LinkActivated;
    internal event Action<JsonObject>? MessageReceived;
    internal event Action<WebEditorSnapshot>? SnapshotAccepted;
    internal event Action<bool>? Failed;

    internal Task InitializeAsync(Color background)
    {
        ObjectDisposedException.ThrowIf(_disposed,this);
        return _initialization ??= InitializeCoreAsync(background);
    }

    private async Task InitializeCoreAsync(Color background)
    {
        for (var attempt = 1; ; attempt++)
        {
            _view.DefaultBackgroundColor = System.Drawing.Color.FromArgb(background.A, background.R, background.G, background.B);
            try
            {
                await _view.EnsureCoreWebView2Async(await WebEditorHost.EnvironmentAsync());
                ObjectDisposedException.ThrowIf(_disposed,this);
                break;
            }
            catch (System.Runtime.InteropServices.COMException error) when (error.HResult == ProfileBusyHResult && attempt < ProfileBusyAttempts)
            {
                // A failed view cannot be initialized again: start over with a new one.
                WebEditorHost.ResetEnvironment();
                Children.Remove(_view);
                _view.Dispose();
                _view = new SteadyWebView2 { Visibility = Visibility.Hidden };
                Children.Add(_view);
                await Task.Delay(400);
            }
        }
        var core = _view.CoreWebView2;
        var environment = core.Environment;
        WebEditorHost.Configure(core, () => _disposed || _failed);
        core.ProcessFailed += (_, e) =>
        {
            if (e.ProcessFailedKind == CoreWebView2ProcessFailedKind.BrowserProcessExited)
                WebEditorHost.BrowserFailed(environment);
            if (e.ProcessFailedKind is CoreWebView2ProcessFailedKind.BrowserProcessExited
                or CoreWebView2ProcessFailedKind.RenderProcessExited or CoreWebView2ProcessFailedKind.RenderProcessUnresponsive)
                ReportFailure(e.ProcessFailedKind == CoreWebView2ProcessFailedKind.RenderProcessUnresponsive);
        };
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
        foreach (var message in _queued) core.PostWebMessageAsJson(message);
        _queued.Clear();
        UpdateViewVisibility();
    }

    /// <summary>A background tab's view gives back memory; the active one runs normally.</summary>
    internal void SetActive(bool active)
    {
        if (_disposed || _failed) return;
        if (_view.CoreWebView2 is { } core)
            core.MemoryUsageTargetLevel = active ? CoreWebView2MemoryUsageTargetLevel.Normal : CoreWebView2MemoryUsageTargetLevel.Low;
    }

    internal void SetBackground(Color background)
    {
        if (!_disposed) _view.DefaultBackgroundColor = System.Drawing.Color.FromArgb(background.A, background.R, background.G, background.B);
    }

    /// <summary>The note's first blocks will be shown before the rest is loaded.</summary>
    internal bool ShowsStart { get; set; }

    /// <summary>Shows a long note's first blocks, to read while <see cref="LoadAsync"/> brings it whole.</summary>
    internal void ShowStart(JsonObject start, JsonObject options)
    {
        BeginDocument();
        _startShown = KeepsCommands = true;
        Post(new JsonObject { ["type"] = HostMessage.LoadStart, ["documentGeneration"] = DocumentGeneration, ["doc"] = start, ["options"] = options });
        _documentShown.TrySetResult();
        if (!_inSight) _ = BringIntoSightAsync();
    }

    private void BeginDocument()
    {
        DocumentGeneration++;
        KeepsCommands = false;
        // Commands queued for the previous document must not reach this one.
        _queued.Clear();
        Version = 0;
        Mirror = null;
        if (_documentShown.Task.IsCompleted) _documentShown = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }

    /// <summary>Replaces the page's document; the load is the new clean baseline.</summary>
    internal async Task<WebEditorSnapshot> LoadAsync(JsonObject doc, JsonObject options, JsonArray? picturePositions = null, bool hasFiles = true)
    {
        if (!_startShown) BeginDocument();
        _startShown = false;
        var generation = DocumentGeneration;
        var payload = new JsonObject { ["doc"] = doc, ["options"] = options, ["picturePositions"] = picturePositions };
        if (hasFiles && IsLongDocument)
        {
            var files = await Task.Run(() => ScribDocFiles.FileNames(doc));
            if (generation != DocumentGeneration) throw new OperationCanceledException("The editor document changed during the request.");
            RetainMedia(files);
        }
        else if (hasFiles) RetainMedia(doc);
        var reply = await ReportAsync(HostMessage.Load, payload);
        if (ScribDoc.Text(reply.Message["type"]) == PageMessage.Invalid) throw new System.IO.InvalidDataException("The editor rejected the stored document.");
        Accept(reply);
        _documentShown.TrySetResult();
        if (!_inSight) _ = BringIntoSightAsync();
        return Mirror!;
    }

    /// <summary>Asks the page for its current document and waits for it.</summary>
    internal async Task<WebEditorSnapshot> FlushAsync()
    {
        if (!IsReady) throw new InvalidOperationException("The editor is not ready to save.");
        var reply = await ReportAsync(HostMessage.Flush, new JsonObject());
        if (reply.Snapshot is null) throw new System.IO.InvalidDataException("The editor returned no document.");
        Accept(reply);
        return Mirror!;
    }

    internal void Command(string name, JsonObject? args = null)
        => Post(new JsonObject { ["type"] = HostMessage.Command, ["name"] = name, ["args"] = args ?? new JsonObject() });

    internal void Post(JsonObject message)
    {
        if (!_disposed && !_failed) Post(message.ToJsonString());
    }

    private void Post(string message)
    {
        if (_disposed || _failed) return;
        if (!IsReady) _queued.Add(message);
        else if (message.Length > ScribDoc.LongLength) _view.CoreWebView2.PostWebMessageAsString(message);
        else _view.CoreWebView2.PostWebMessageAsJson(message);
    }

    internal new void Focus()
    {
        if (_disposed) return;
        _view.Focus();
        Post(new JsonObject { ["type"] = HostMessage.Focus });
    }

    /// <summary>Posts a message and waits for the page's reply to it.</summary>
    internal async Task<JsonObject> RequestAsync(string type, JsonObject payload, int timeoutMs = 15000)
        => (await ReportAsync(type, payload, timeoutMs)).Message;

    private async Task<PageReport> ReportAsync(string type, JsonObject payload, int timeoutMs = 15000)
    {
        ObjectDisposedException.ThrowIf(_disposed,this);
        if (_failed) throw new System.IO.IOException("The note editor is unavailable.");
        var id = ++_nextRequest;
        var generation = DocumentGeneration;
        var reply = new TaskCompletionSource<PageReport>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = reply;
        payload["type"] = type;
        payload["id"] = id;
        payload["documentGeneration"] = generation;
        try
        {
            if (type == HostMessage.Load && IsLongDocument)
            {
                var text = await Task.Run(() => payload.ToJsonString());
                if (generation != DocumentGeneration) throw new OperationCanceledException("The editor document changed during the request.");
                Post(text);
            }
            else Post(payload);
            NoteEditorWindow.OpeningStage?.Invoke($"{type} request sent");
            var message = await reply.Task.WaitAsync(TimeSpan.FromMilliseconds(timeoutMs));
            NoteEditorWindow.OpeningStage?.Invoke($"{type} reply continuation");
            if (generation != DocumentGeneration) throw new OperationCanceledException("The editor document changed during the request.");
            return message;
        }
        finally { _pending.Remove(id); }
    }

    private void OnWebMessage(object? sender, CoreWebView2WebMessageReceivedEventArgs e)
    {
        if (_disposed || _failed || !WebEditorHost.IsEditorPage(e.Source)) return;
        var text = e.WebMessageAsJson;
        if (text.Length > ScribDoc.LongLength) ReceiveLong(text);
        else if (Read(text) is { } report) Receive(report, e);
    }

    /// <summary>The whole text of a long note is read away from the window's thread: on it, every
    /// pause in typing would stop the window while the note is checked and written out.</summary>
    private async void ReceiveLong(string text)
    {
        var earlier = _longReports;
        var received = new TaskCompletionSource();
        _longReports = received.Task;
        try
        {
            var report = await Task.Run(() => Read(text));
            await earlier;
            if (report is not null && !_disposed && !_failed) Receive(report);
        }
        finally { received.SetResult(); }
    }

    private static PageReport? Read(string text)
    {
        try
        {
            var root = JsonElement.Parse(text);
            // Read only where it is asked for: the note's own text stays text.
            if (root.ValueKind != JsonValueKind.Object || JsonObject.Create(root) is not { } message) return null;
            if (ScribDoc.Text(message["type"]) != PageMessage.Snapshot || !root.TryGetProperty("doc", out var doc) || doc.ValueKind != JsonValueKind.Object) return new(message, null, []);
            var content = ScribDoc.Serialize(doc);
            var files = ScribDocFiles.MayHave(content) ? ScribDocFiles.FileNames(JsonObject.Create(doc)!) : [];
            return new(message, new WebEditorSnapshot((long)(ScribDoc.Number(message["version"]) ?? 0), content, files.Count > 0, message["pictureLayout"] as JsonArray), files);
        }
        // Thrown on from a long report it would end the app, with every open note. The page keeps
        // its text, and whoever waits for the report gives up when its time is over.
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            CrashLog.Append("WebEditorReport", error);
            return null;
        }
    }

    private void Receive(PageReport report, CoreWebView2WebMessageReceivedEventArgs? e = null)
    {
        var message = report.Message;
        if (ScribDoc.Integer(message["replyTo"]) is { } id && _pending.Remove(id, out var reply))
        {
            NoteEditorWindow.OpeningStage?.Invoke("browser reply received");
            reply.TrySetResult(report);
            return;
        }

        if (ScribDoc.Text(message["type"]) != PageMessage.Ready && ScribDoc.Integer(message["documentGeneration"]) is { } documentGeneration
            && documentGeneration != DocumentGeneration) return;

        switch (ScribDoc.Text(message["type"]))
        {
            case PageMessage.DropFiles:
                var paths = e?.AdditionalObjects.OfType<CoreWebView2File>().Select(f => f.Path).ToArray() ?? [];
                var generation = DocumentGeneration;
                AfterMessage(() => { if (generation == DocumentGeneration) FilesDropped?.Invoke(paths, ScribDoc.Integer(message["at"])); });
                break;
            case PageMessage.Ready:
                _ready?.TrySetResult();
                break;
            case PageMessage.Changed:
                Version = (long)(ScribDoc.Number(message["version"]) ?? Version);
                DocumentChanged?.Invoke(Version);
                break;
            case PageMessage.Snapshot:
                Accept(report);
                break;
            case PageMessage.Selection when message["state"] is JsonObject state:
                SelectionStateChanged?.Invoke(state);
                break;
            case PageMessage.ContextMenu:
                // The page's client coordinates are this surface's DIPs (the view fills it).
                AfterMessage(() => ContextMenuRequested?.Invoke(new Point(ScribDoc.Number(message["x"]) ?? 0, ScribDoc.Number(message["y"]) ?? 0), message));
                break;
            case PageMessage.Counts:
                CountsReceived?.Invoke(ScribDoc.Integer(message["words"]) ?? 0, ScribDoc.Integer(message["characters"]) ?? 0, ScribDoc.Integer(message["lines"]) ?? 1);
                break;
            case PageMessage.Shortcut when ScribDoc.Text(message["key"]) is { } key:
                AfterMessage(() => ShortcutInvoked?.Invoke(key));
                break;
            case PageMessage.Link when ScribDoc.Text(message["href"]) is { } href:
                AfterMessage(() => LinkActivated?.Invoke(href));
                break;
            default:
                MessageReceived?.Invoke(message);
                break;
        }
    }

    /// <summary>
    /// Runs a user action (a shortcut, a menu, a link) after this message's handler returns.
    /// WebView2 delivers no further message while one is being handled, so an action that waits
    /// for the page (Ctrl+S flushes the document first) would otherwise wait for nothing and save
    /// the previous snapshot.
    /// </summary>
    private void AfterMessage(Action action)
    {
        var generation = DocumentGeneration;
        Dispatcher.BeginInvoke(() => { if (!_disposed && !_failed && generation == DocumentGeneration) action(); }, System.Windows.Threading.DispatcherPriority.Input);
    }

    private void Accept(PageReport report)
    {
        if (report.Snapshot is not { } snapshot) return;
        RetainMedia(report.Files);
        Version = Math.Max(Version, snapshot.Version);
        // A long report can finish after a newer, shorter one.
        if (snapshot.Version < Mirror?.Version) return;
        Mirror = snapshot;
        SnapshotAccepted?.Invoke(Mirror);
        NoteEditorWindow.OpeningStage?.Invoke("snapshot processed");
    }

    private void ReportFailure(bool unresponsive)
    {
        if (_disposed || _failed) return;
        _failed = true;
        _ready?.TrySetException(new System.IO.IOException("The note editor stopped responding."));
        foreach (var pending in _pending.Values) pending.TrySetException(new System.IO.IOException("The note editor stopped responding."));
        _pending.Clear(); _queued.Clear();
        Dispatcher.BeginInvoke(() => { if (!_disposed) Failed?.Invoke(unresponsive); });
    }
}

/// <summary>A window's current pixels, drawn by Windows itself, including browser content.</summary>
internal static class WindowPicture
{
    /// <summary>True when every sampled pixel has one color: nothing has been drawn yet.</summary>
    internal static bool IsBlank(BitmapSource picture)
    {
        var width = picture.PixelWidth;
        var row = new int[width];
        int? first = null;
        for (var y = picture.PixelHeight / 8; y < picture.PixelHeight; y += Math.Max(1, picture.PixelHeight / 8))
        {
            picture.CopyPixels(new Int32Rect(0, y, width, 1), row, width * 4, 0);
            foreach (var pixel in row)
            {
                first ??= pixel;
                if (pixel != first) return false;
            }
        }
        return true;
    }

    private const uint RenderFullContent = 2;

    internal static BitmapSource? Take(IntPtr window)
    {
        if (!GetWindowRect(window, out var bounds) || bounds.Right <= bounds.Left || bounds.Bottom <= bounds.Top) return null;
        var screen = GetDC(IntPtr.Zero);
        var memory = CreateCompatibleDC(screen);
        var bitmap = CreateCompatibleBitmap(screen, bounds.Right - bounds.Left, bounds.Bottom - bounds.Top);
        var previous = SelectObject(memory, bitmap);
        try
        {
            if (!PrintWindow(window, memory, RenderFullContent)) return null;
            var picture = System.Windows.Interop.Imaging.CreateBitmapSourceFromHBitmap(bitmap, IntPtr.Zero, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            picture.Freeze();
            return picture;
        }
        finally
        {
            SelectObject(memory, previous);
            DeleteObject(bitmap);
            DeleteDC(memory);
            ReleaseDC(IntPtr.Zero, screen);
        }
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct Rect32 { public int Left, Top, Right, Bottom; }
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr window, out Rect32 rect);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern bool PrintWindow(IntPtr window, IntPtr dc, uint flags);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr window);
    [System.Runtime.InteropServices.DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr window, IntPtr dc);
    [System.Runtime.InteropServices.DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [System.Runtime.InteropServices.DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleBitmap(IntPtr dc, int width, int height);
    [System.Runtime.InteropServices.DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr item);
    [System.Runtime.InteropServices.DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr item);
    [System.Runtime.InteropServices.DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
}
