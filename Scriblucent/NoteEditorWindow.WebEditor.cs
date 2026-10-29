using System.Diagnostics;
using System.IO;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Scriblucent.Animations;
using Scriblucent.Controls;
using Scriblucent.Models;
using Scriblucent.Services;
using Scriblucent.Services.WebEditor;

namespace Scriblucent;

/// <summary>
/// The WebView2 text surface (see <see cref="WebEditorSurface"/>). It replaces the RichTextBox
/// in the editor surface row while the window's title, tags, toolbars and save flow stay as
/// they are; toolbar commands are posted to the page and the page's reports drive the dirty
/// state, counter and saves. Notes it cannot show without loss yet keep the RichTextBox.
/// </summary>
public partial class NoteEditorWindow
{
    private const int WebEditorFlushTimeoutMs = 1000;
    private WebEditorSurface? _webEditor;
    // A legacy plain-text note shown in the web editor stays stored as it was until it is edited.
    private bool _webDocumentWasLegacy;
    private bool _isFlushingWebEditor;
    private bool _isWebEditorLoading;
    private long _lastSeenWebVersion;

    internal bool UsesWebEditor => _webEditor is not null;
    internal WebEditorSurface? WebEditor => _webEditor;

    internal static bool WebEditorRequested =>
        Environment.GetEnvironmentVariable("SCRIBLUCENT_WEB_EDITOR") == "1" || AppSettingsService.Load().UseWebEditor;

    /// <summary>The note as a web editor document, or null when only the RichTextBox can show
    /// it without loss (rich RichTextBox content until the converter lands).</summary>
    internal static JsonObject? WebEditorDocumentFor(NoteDocument document)
    {
        if (ScribDoc.IsScribDoc(document)) return ScribDoc.Parse(document.Content);
        var content = document.Content ?? string.Empty;
        if (content.Length == 0) return ScribDoc.Empty();
        return IsRichTextBoxEncoded(content) ? null : ScribDoc.FromPlainText(content);
    }

    /// <summary>The same test <see cref="LoadFromDocument"/> uses: Base64 of RTF or a XamlPackage.</summary>
    private static bool IsRichTextBoxEncoded(string content)
    {
        try
        {
            var bytes = Convert.FromBase64String(content);
            return bytes.Length >= 5 && (System.Text.Encoding.ASCII.GetString(bytes, 0, 5).StartsWith("{\\rtf", StringComparison.Ordinal)
                || bytes[0] == 0x50 && bytes[1] == 0x4B);
        }
        catch (FormatException)
        {
            return false;
        }
    }

    /// <summary>Shows the note in the web editor when it is enabled and can show this note.
    /// Returns false to keep the RichTextBox path.</summary>
    private bool TryBeginWebEditorLoad(NoteDocument document)
    {
        if (!WebEditorRequested || !WebEditorHost.IsRuntimeAvailable() || WebEditorDocumentFor(document) is not { } doc)
            return false;

        EnterWebEditorSurface();
        _webDocumentWasLegacy = !ScribDoc.IsScribDoc(document);
        _ = LoadWebEditorAsync(doc);
        return true;
    }

    private void EnterWebEditorSurface()
    {
        if (_webEditor is not null) return;
        _webEditor = new WebEditorSurface
        {
            // Inside the rounded editor border: the view is a window and cannot be clipped to the
            // corners, so it stays clear of them. The page's padding restores the text inset.
            Margin = new Thickness(WebEditorInset)
        };
        _webEditor.DocumentChanged += OnWebEditorChanged;
        _webEditor.SnapshotAccepted += snapshot =>
        {
            OnWebEditorChanged(snapshot.Version);
            UpdateCounter();
        };
        _webEditor.ShortcutInvoked += OnWebEditorShortcut;
        _webEditor.LinkActivated += OnWebEditorLink;
        _webEditor.MessageReceived += OnWebEditorMessage;
        EditorSurface.Children.Add(_webEditor);
        foreach (var layer in EditorSurface.Children.OfType<UIElement>().Where(child => !ReferenceEquals(child, _webEditor)))
            layer.Visibility = Visibility.Collapsed;
        EditorMirrorVerticalScrollBar.Visibility = Visibility.Collapsed;
        EditorMirrorHorizontalScrollBar.Visibility = Visibility.Collapsed;
        EditorScrollbarCorner.Visibility = Visibility.Collapsed;
        // The view ignores WPF opacity and transforms, so the editor row sits out of the tab
        // entrance motion instead of half-following it.
        if (EditorSurface.Parent is FrameworkElement { Parent: Border editorBorder })
            WindowMotion.SetRole(editorBorder, WindowMotionRole.Chrome);
    }

    private const double WebEditorInset = 5;
    private const double WebEditorTextLeft = 22.8;
    private const double WebEditorTextTop = 13.2;

    private async Task LoadWebEditorAsync(JsonObject doc)
    {
        var surface = _webEditor!;
        _isWebEditorLoading = true;
        _lastSeenWebVersion = 0;
        try
        {
            await surface.InitializeAsync(WebEditorBackground());
            await surface.LoadAsync(doc, WebEditorOptions());
        }
        catch (Exception error)
        {
            CrashLog.Append("WebEditorLoad", error);
        }
        finally
        {
            _isWebEditorLoading = false;
        }
        MarkCurrentStateSaved();
        UpdateCounter();
        if (_workspaceActive || _workspaceOwner is null)
            surface.Focus();
    }

    private Color WebEditorBackground()
        => (TryFindResource("RichTextBoxBackground") as SolidColorBrush)?.Color ?? Colors.White;

    private static string Css(Color color) => color.A == 255
        ? $"#{color.R:X2}{color.G:X2}{color.B:X2}"
        : $"rgba({color.R}, {color.G}, {color.B}, {(color.A / 255.0).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)})";

    private Color ResourceColor(string key, Color fallback) => TryFindResource(key) switch
    {
        SolidColorBrush brush => brush.Color,
        GradientBrush { GradientStops.Count: > 0 } gradient => gradient.GradientStops[gradient.GradientStops.Count / 2].Color,
        Color color => color,
        _ => fallback
    };

    private JsonObject WebEditorOptions()
    {
        var foreground = ResourceColor("RichTextBoxForeground", Colors.Black);
        var selection = ResourceColor("EditorSelectionBrush", Color.FromRgb(67, 92, 236));
        return new JsonObject
        {
            ["fontFamily"] = GetPrimaryFontFamily(ContentTextBox.FontFamily.Source),
            ["fontSize"] = ContentTextBox.FontSize,
            // The font's own line, as WPF lays it out (Chromium rounds the font metrics apart).
            ["lineSpacing"] = ContentTextBox.FontFamily.LineSpacing,
            ["wordWrap"] = _isWordWrapEnabled,
            ["zoom"] = _zoomLevel,
            ["reducedMotion"] = UiMotion.IsMotionDisabled,
            ["theme"] = new JsonObject
            {
                ["background"] = Css(WebEditorBackground()),
                ["foreground"] = Css(foreground),
                ["selection"] = Css(Color.FromArgb(82, selection.R, selection.G, selection.B)),
                ["link"] = Css(ResourceColor("AccentPrimary", Color.FromRgb(67, 92, 236))),
                ["scrollbar"] = Css(Color.FromArgb(72, foreground.R, foreground.G, foreground.B)),
                // Where the RichTextBox put the first glyph (measured on screen at 100% zoom).
                ["padding-x"] = $"{WebEditorTextLeft - WebEditorInset}px",
                ["padding-y"] = $"{WebEditorTextTop - WebEditorInset}px"
            }
        };
    }

    private void PostWebEditorOptions()
    {
        if (_webEditor is null) return;
        _webEditor.SetBackground(WebEditorBackground());
        _webEditor.Post(new JsonObject { ["type"] = "options", ["options"] = WebEditorOptions() });
    }

    /// <summary>A newer page version is an edit, whether it arrives as a change report or
    /// inside a document snapshot (a hidden tab's report can trail its snapshot).</summary>
    private void OnWebEditorChanged(long version)
    {
        if (_isWebEditorLoading || _isLoadingDocument || version <= _lastSeenWebVersion) return;
        _lastSeenWebVersion = version;
        if (_suppressEditedMarking) return;
        _editorChangeVersion++;
        UpdateEditedIndicator();
    }

    /// <summary>Brings the page's document into <see cref="WebEditorSurface.Mirror"/> before a
    /// synchronous save, close prompt or tab switch reads it. Always asks: the page's change
    /// report for the latest keystroke may still be on its way. The page answers through this
    /// thread's message loop, so the wait pumps it (as a modal dialog would) instead of blocking it.</summary>
    internal void FlushWebEditor()
    {
        if (_webEditor is not { IsReady: true } surface || _isFlushingWebEditor) return;
        _isFlushingWebEditor = true;
        try
        {
            var flush = surface.FlushAsync();
            var frame = new DispatcherFrame();
            var timeout = new DispatcherTimer(TimeSpan.FromMilliseconds(WebEditorFlushTimeoutMs), DispatcherPriority.Send,
                (_, _) => frame.Continue = false, Dispatcher);
            flush.ContinueWith(_ => frame.Continue = false, TaskScheduler.FromCurrentSynchronizationContext());
            if (!flush.IsCompleted) Dispatcher.PushFrame(frame);
            timeout.Stop();
            if (!flush.IsCompletedSuccessfully)
                CrashLog.Append("WebEditorFlush", new TimeoutException("The editor page did not report its document in time."));
        }
        finally
        {
            _isFlushingWebEditor = false;
        }
    }

    /// <summary>The web editor half of <see cref="SaveToDocumentCore"/>: the page's document,
    /// with the window's own fields saved exactly as the RichTextBox path saves them.</summary>
    private void SaveWebEditorDocument(NoteDocument document)
    {
        FlushWebEditor();
        var previousContent = document.Content ?? string.Empty;
        var previousFormat = document.ContentFormat;
        var snapshot = _webEditor!.Mirror;
        string newContent;
        string? newFormat;
        if (snapshot is null || (_webDocumentWasLegacy && snapshot.Version == 0))
        {
            // Opening a note never converts it: it is stored as it was until it is edited.
            newContent = previousContent;
            newFormat = previousFormat;
        }
        else
        {
            newContent = snapshot.Content;
            newFormat = ScribDoc.Format;
        }

        var newTitle = TitleTextBox.Text;
        var newTags = ParseTags(TagsTextBox.Text);
        var newFontFamily = GetPrimaryFontFamily(ContentTextBox.FontFamily.Source);
        var newFontSize = ContentTextBox.FontSize;
        var contentChanged = !string.Equals(previousContent, newContent, StringComparison.Ordinal) || previousFormat != newFormat;
        if (contentChanged)
            AppendEditHistoryVersion(document, previousContent, previousFormat);

        var changed = contentChanged
            || !string.Equals(document.Title ?? string.Empty, newTitle, StringComparison.Ordinal)
            || !AreTagListsEqual(document.Tags ?? [], newTags)
            || !string.Equals(document.FontFamily ?? string.Empty, newFontFamily, StringComparison.Ordinal)
            || !document.FontSize.Equals(newFontSize)
            || document.IndentSize is not double storedIndent || Math.Abs(storedIndent - _indentSize) >= 0.1;
        if (changed)
            document.LastModified = DateTime.Now;

        document.Title = newTitle;
        document.Tags = newTags;
        document.Content = newContent;
        document.ContentFormat = newFormat;
        document.FontFamily = newFontFamily;
        document.FontSize = newFontSize;
        document.IndentSize = _indentSize;
        document.IsEditorFontPanelOpen = _isFontPanelOpen;
        document.IsEditorTagsPanelOpen = _isTagsPanelOpen;
        document.IsWordWrapEnabled = _isWordWrapEnabled;
        if (_webEditor.ActualWidth > 100)
            document.PreviewLayoutWidth = _webEditor.ActualWidth - 2 * (WebEditorTextLeft - WebEditorInset);
        document.CardPreview = NotePreviewService.Build(document);
        document.SearchablePreview = null;
    }

    /// <summary>Words, characters and lines of the page's last reported document.</summary>
    private string WebEditorCounterText() => _webEditor?.Mirror?.PlainText ?? string.Empty;

    private void OnWebEditorLink(string href)
    {
        if (!Uri.TryCreate(href, UriKind.Absolute, out var uri)) return;
        if (uri.Scheme is "http" or "https" or "mailto" || string.Equals(uri.Scheme, InternalNoteLinkScheme, StringComparison.OrdinalIgnoreCase))
            ActivateHyperlink(new Hyperlink { NavigateUri = uri });
    }

    /// <summary>Keys pressed in the page that belong to the window (save, close tab, find…)
    /// are raised on the surface, so the window and workspace handle them as their own.</summary>
    private void OnWebEditorShortcut(string name)
    {
        var key = name.Split('+')[^1] switch
        {
            "tab" => Key.Tab,
            "f3" => Key.F3,
            "escape" => Key.Escape,
            { Length: 1 } letter when char.IsLetter(letter[0]) => Key.A + (char.ToUpperInvariant(letter[0]) - 'A'),
            _ => Key.None
        };
        if (key == Key.None || _webEditor is null || PresentationSource.FromVisual(_webEditor) is not { } source) return;
        var preview = new KeyEventArgs(Keyboard.PrimaryDevice, source, Environment.TickCount, key) { RoutedEvent = Keyboard.PreviewKeyDownEvent };
        _webEditor.RaiseEvent(preview);
        if (!preview.Handled)
            _webEditor.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, Environment.TickCount, key) { RoutedEvent = Keyboard.KeyDownEvent });
    }

    private void OnWebEditorMessage(JsonObject message)
    {
        switch (ScribDoc.Text(message["type"]))
        {
            case "zoom" when ScribDoc.Number(message["delta"]) is { } delta:
                _zoomLevel = Math.Round(_zoomLevel + Math.Sign(delta) * 0.1, 1);
                ApplyZoom();
                break;
            case "invalid":
                CrashLog.Append("WebEditorContent", new InvalidDataException(ScribDoc.Text(message["error"]) ?? "Invalid editor content."));
                break;
        }
    }

    /// <summary>Formatting buttons act on the page when the web editor shows the note.</summary>
    private bool TryWebEditorCommand(string name, JsonObject? args = null)
    {
        if (_webEditor is null) return false;
        _webEditor.Command(name, args);
        return true;
    }
}
