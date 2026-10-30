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
using Scriblucent.Localization;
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
    // Started at the end of LoadFromDocument, once the note's font, size and wrap are applied.
    private JsonObject? _pendingWebDocument;
    private (int Words, int Characters, int Lines) _webCounts = (0, 0, 1);
    private JsonObject? _webToolbarState;
    private long _lastSeenWebVersion;

    internal bool UsesWebEditor => _webEditor is not null;
    internal WebEditorSurface? WebEditor => _webEditor;

    /// <summary>The setting, unless SCRIBLUCENT_WEB_EDITOR forces it ("1" on, "0" off: probes of
    /// the RichTextBox editor keep testing that editor).</summary>
    internal static bool WebEditorRequested => Environment.GetEnvironmentVariable("SCRIBLUCENT_WEB_EDITOR") switch
    {
        "1" => true,
        "0" => false,
        _ => AppSettingsService.Load().UseWebEditor
    };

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
        _pendingWebDocument = doc;
        return true;
    }

    private void StartPendingWebEditorLoad()
    {
        if (_pendingWebDocument is not { } doc) return;
        _pendingWebDocument = null;
        _ = LoadWebEditorAsync(doc);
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
        _webEditor.SnapshotAccepted += snapshot => OnWebEditorChanged(snapshot.Version);
        _webEditor.CountsReceived += (words, characters, lines) =>
        {
            _webCounts = (words, characters, lines);
            UpdateCounter();
        };
        _webEditor.SelectionStateChanged += ApplyWebToolbarState;
        _webEditor.ContextMenuRequested += ShowWebEditorContextMenu;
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
            ShowWebEditorFallback(doc);
        }
        finally
        {
            _isWebEditorLoading = false;
        }
        SyncWebLineSpacing();
        MarkCurrentStateSaved();
        if (_workspaceActive || _workspaceOwner is null)
            surface.Focus();
    }

    /// <summary>The note's line spacing is that of its first paragraph with one (as
    /// TrySyncLineSpacingFromDocument reads it); a note without any keeps the preference.</summary>
    private void SyncWebLineSpacing()
    {
        var doc = ScribDoc.Parse(_webEditor?.Mirror?.Content);
        double? found = null;
        void Visit(JsonNode? node)
        {
            if (found is not null || node is not JsonObject obj) return;
            if (ScribDoc.Text(obj["type"]) == "paragraph" && ScribDoc.Number(obj["attrs"]?["lineHeight"]) is { } value and > 0)
            {
                found = value;
                return;
            }
            foreach (var child in (obj["content"] as JsonArray) ?? []) Visit(child);
        }
        Visit(doc);
        if (found is not { } multiplier) return;
        _lineSpacingMultiplier = NormalizeLineSpacingMultiplier(multiplier);
        SyncLineSpacingSelectorFromPreference();
        PostWebEditorOptions();
    }

    /// <summary>The browser could not start: the note is shown read-only in the RichTextBox
    /// instead of a blank page. Saving keeps its stored text (the page reported none), so only
    /// the title and tags can change until it reopens.</summary>
    private void ShowWebEditorFallback(JsonObject doc)
    {
        if (_webEditor is null) return;
        _webEditor.Visibility = Visibility.Collapsed;
        var flow = ScribDocFlowBuilder.Build(doc, ContentTextBox.FontFamily, ContentTextBox.FontSize, _lineSpacingMultiplier);
        using (var stream = new MemoryStream())
        {
            new TextRange(flow.ContentStart, flow.ContentEnd).Save(stream, DataFormats.XamlPackage);
            stream.Position = 0;
            new TextRange(ContentTextBox.Document.ContentStart, ContentTextBox.Document.ContentEnd).Load(stream, DataFormats.XamlPackage);
        }
        ContentTextBox.IsReadOnly = true;
        ContentTextBox.Visibility = Visibility.Visible;
        ShowStatusIndicator(LocalizationService.GetString("WebEditorStartFailed"));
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
            ["indentSize"] = _indentSize,
            ["lineSpacingMultiplier"] = _lineSpacingMultiplier,
            ["fontLines"] = WebFontLines(PreferredFontFamilyOptions.Append(GetPrimaryFontFamily(ContentTextBox.FontFamily.Source))),
            ["indentSpaceCount"] = ResolveEditorIndentSpaceCount(),
            ["autoFormat"] = AppSettingsService.Load().AutoFormatLists,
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

    /// <summary>Each font's own line height as a multiple of its size, as WPF lays it out, so
    /// the page's line spacing matches the old editor's.</summary>
    private static JsonObject WebFontLines(IEnumerable<string> families)
    {
        var map = new JsonObject();
        foreach (var family in families.Where(name => !string.IsNullOrWhiteSpace(name)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try { map[family] = new FontFamily(family).LineSpacing; }
            catch (ArgumentException) { }
        }
        return map;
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

    /// <summary>The counter line from the page's last count (same rules as the old counter).</summary>
    private string WebEditorCounterText()
        => string.Format(LocalizationService.GetString("EditorCounterFormat"), _webCounts.Words, _webCounts.Characters, _webCounts.Lines);

    private void OnWebEditorLink(string href)
    {
        if (!Uri.TryCreate(href, UriKind.Absolute, out var uri)) return;
        if (uri.Scheme is "http" or "https" or "mailto" || string.Equals(uri.Scheme, InternalNoteLinkScheme, StringComparison.OrdinalIgnoreCase))
            ActivateHyperlink(new Hyperlink { NavigateUri = uri });
    }

    /// <summary>Keys pressed in the page that belong to the window: the workspace (save, close,
    /// switch tab), find, and paste, which runs the app's paste rules. Dispatched by name: the
    /// keyboard state WPF sees while the page has focus is not reliable.</summary>
    private void OnWebEditorShortcut(string name)
    {
        if (_workspaceOwner is EditorWorkspaceWindow workspace && workspace.HandleEditorShortcut(name))
            return;
        switch (name)
        {
            case "ctrl+f":
                OpenFindBar(focusReplace: false);
                break;
            case "ctrl+h":
                OpenFindBar(focusReplace: true);
                break;
            case "f3" or "shift+f3" when !string.IsNullOrWhiteSpace(_lastSearchQuery):
                var result = name == "shift+f3"
                    ? PerformFindPrevious(_lastSearchQuery!, _lastFindMatchCase, _lastFindWholeWord, _lastFindWrapAround)
                    : PerformFindNext(_lastSearchQuery!, _lastFindMatchCase, _lastFindWholeWord, _lastFindWrapAround);
                if (_findBarOpen) ApplyFindStatus(result);
                break;
            case "escape" when _findBarOpen:
                CloseFindBar();
                break;
            case "ctrl+v" or "shift+insert":
                PasteIntoWebEditor(null);
                break;
        }
    }

    private void OnWebEditorMessage(JsonObject message)
    {
        switch (ScribDoc.Text(message["type"]))
        {
            case "zoom" when ScribDoc.Number(message["delta"]) is { } delta:
                _zoomLevel = Math.Round(_zoomLevel + Math.Sign(delta) * 0.1, 1);
                ApplyZoom();
                break;
            case "fontLines" when message["families"] is JsonArray families:
                _webEditor?.Post(new JsonObject
                {
                    ["type"] = "options",
                    ["options"] = new JsonObject { ["fontLines"] = WebFontLines(families.Select(family => ScribDoc.Text(family) ?? string.Empty)) }
                });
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

    private bool WebStateFlag(string name) => ScribDoc.Flag(_webToolbarState?[name]) == true;

    /// <summary>The toolbar from the page's selection state: what UpdateFormattingToolbarState,
    /// SyncFontSelectorsFromSelection and UpdateTableToolsState read from the RichTextBox.</summary>
    private void ApplyWebToolbarState(JsonObject state)
    {
        _webToolbarState = state;
        if (ListRemoveButton is null) return;
        // Pictures arrive with the image work; until then the text tools are always available.
        FontToolsGroup.IsEnabled = TextToolsGroup.IsEnabled = SpacingToolsGroup.IsEnabled = true;
        ListCreationToolsGroup.IsEnabled = IndentStepToolsGroup.IsEnabled = true;
        SetEditorToolButtonActive(BoldButton, WebStateFlag("bold"));
        SetEditorToolButtonActive(ItalicButton, WebStateFlag("italic"));
        SetEditorToolButtonActive(UnderlineButton, WebStateFlag("underline"));
        SetEditorToolButtonActive(StrikethroughButton, WebStateFlag("strike"));
        UndoButton.IsEnabled = WebStateFlag("canUndo");
        RedoButton.IsEnabled = WebStateFlag("canRedo");
        EditorToolbarReveal.SetVisible(ClearFormattingSlot, WebStateFlag("hasFormatting"));
        var list = ScribDoc.Text(state["list"]);
        var hasList = list is not null;
        ListRemoveButton.IsEnabled = ListDecreaseIndentButton.IsEnabled = ListIncreaseIndentButton.IsEnabled = hasList;
        EditorToolbarReveal.SetVisible(ListActionsSlot, hasList);
        SetEditorToolButtonActive(BulletListButton, list == "bulletList");
        SetEditorToolButtonActive(NumberedListButton, list == "orderedList");
        SetEditorToolButtonActive(ChecklistButton, list == "taskList");
        SyncFontSelectorsFromSelection();
        UpdateTableToolsState();
    }

    /// <summary>The selection's font and size as the toolbar shows them; unset means the note's own.</summary>
    private EditorTypographyState WebTypography()
    {
        var family = ScribDoc.Text(_webToolbarState?["fontFamily"]) is { Length: > 0 } chosen
            ? chosen
            : GetPrimaryFontFamily(ContentTextBox.FontFamily?.Source);
        var size = ScribDoc.Text(_webToolbarState?["fontSize"]) is { } css
            && double.TryParse(css.Replace("px", string.Empty, StringComparison.OrdinalIgnoreCase), System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var parsed)
            ? NormalizeEditorFontSize(parsed)
            : NormalizeEditorFontSize(ContentTextBox.FontSize);
        return new EditorTypographyState(family, size, WebStateFlag("mixedFontFamily"), WebStateFlag("mixedFontSize"));
    }

    /// <summary>In an empty note a font choice sets the note's own font, as before; otherwise it
    /// formats the selection (or is held at the caret for the next characters).</summary>
    private void ApplyWebFontFamily(string fontName)
    {
        if (WebStateFlag("docEmpty"))
        {
            ContentTextBox.FontFamily = CreateEditorFontFamily(fontName);
            PostWebEditorOptions();
            UpdateEditedIndicator();
        }
        else
        {
            TryWebEditorCommand("fontFamily", new JsonObject { ["value"] = GetPrimaryFontFamily(fontName) });
        }
        UpdateFontButtonText();
    }

    private void ApplyWebFontSize(double size)
    {
        if (WebStateFlag("docEmpty"))
        {
            ContentTextBox.FontSize = size;
            PostWebEditorOptions();
            UpdateEditedIndicator();
        }
        else
        {
            TryWebEditorCommand("fontSize", new JsonObject { ["value"] = size });
        }
        UpdateFontButtonText();
    }

    /// <summary>Text colour and highlight with the same colours the old editor applied
    /// (highlight translucent per theme); clearing returns to the theme's text and no highlight.</summary>
    private void ApplyWebSelectionColor(DependencyProperty property, Color? color)
    {
        var name = property == TextElement.BackgroundProperty ? "highlight" : "color";
        var value = color is null ? null : (ResolveSelectionColorBrush(property, color) as SolidColorBrush)?.Color;
        TryWebEditorCommand(name, new JsonObject { ["value"] = value is { } css ? Css(css) : null });
    }

    /// <summary>The note's text replaced in the page as one undoable step (history restore,
    /// opening a file, clearing). Content still in the RichTextBox's rich format keeps its text
    /// until the converter takes over its formatting.</summary>
    private void ApplyWebEditorContent(string? content, string? format)
    {
        JsonObject? doc;
        if (string.IsNullOrEmpty(content)) doc = null;
        else if (format == ScribDoc.Format) doc = ScribDoc.Parse(content);
        else if (IsRichTextBoxEncoded(content))
        {
            var flow = LoadFlowDocumentFromStoredContent(content);
            doc = ScribDoc.FromPlainText(flow is null ? string.Empty : new TextRange(flow.ContentStart, flow.ContentEnd).Text.TrimEnd('\r', '\n'));
        }
        else doc = ScribDoc.FromPlainText(content);
        TryWebEditorCommand("replaceDocument", new JsonObject { ["doc"] = doc });
    }

    /// <summary>The page's current note as a FlowDocument, for print and RTF export.</summary>
    private FlowDocument WebEditorFlowDocument()
    {
        FlushWebEditor();
        return ScribDocFlowBuilder.Build(ScribDoc.Parse(_webEditor?.Mirror?.Content), ContentTextBox.FontFamily, ContentTextBox.FontSize, _lineSpacingMultiplier);
    }

    private string WebEditorExportText()
    {
        FlushWebEditor();
        return ScribDocText.Export(ScribDoc.Parse(_webEditor?.Mirror?.Content));
    }

    private string WebEditorAiText()
    {
        FlushWebEditor();
        return _webEditor?.Mirror?.AiText ?? string.Empty;
    }

    private static IDataObject? TryGetClipboard()
    {
        try { return Clipboard.GetDataObject(); }
        catch (System.Runtime.InteropServices.ExternalException) { return null; }
    }

    /// <summary>Ctrl+V, Shift+Insert and the menu's paste items: the old editor's paste rules
    /// (photo, rich or plain text, the default paste mode, U+FFFC removed) applied to the page.</summary>
    private void PasteIntoWebEditor(EditorPasteMode? mode)
    {
        if (_webEditor is null || TryGetClipboard() is not { } clipboard) return;
        var data = SanitizePasteDataObject(clipboard);
        switch (EditorPaste.Resolve(mode ?? AppSettingsService.Load().DefaultPasteMode, data))
        {
            case EditorPaste.PasteAction.Image:
                ShowStatusIndicator(LocalizationService.GetString("WebEditorPhotoPasteSoon"));
                return;
            case EditorPaste.PasteAction.RichFragment when ClipboardHtml.Fragment(data.GetData(DataFormats.Html) as string) is { Length: > 0 } html:
                _webEditor.Command("paste", new JsonObject { ["html"] = html });
                return;
        }
        var text = data.GetData(DataFormats.UnicodeText) as string ?? data.GetData(DataFormats.Text) as string;
        if (!string.IsNullOrEmpty(text))
            _webEditor.Command("paste", new JsonObject { ["text"] = text });
    }

    /// <summary>Copy and cut from the context menu. The page cannot write the clipboard for a
    /// request that is not a key press, so it hands over the selection's text and HTML. Cut
    /// removes the selection only once the clipboard holds it.</summary>
    private async Task CopyFromWebEditorAsync(bool cut)
    {
        if (_webEditor is null) return;
        var reply = await _webEditor.RequestAsync("copySelection", new JsonObject());
        var text = ScribDoc.Text(reply["text"]) ?? string.Empty;
        var html = ScribDoc.Text(reply["html"]) ?? string.Empty;
        if (text.Length == 0 && html.Length == 0) return;
        var data = new DataObject();
        data.SetText(text, TextDataFormat.UnicodeText);
        if (html.Length > 0) data.SetData(DataFormats.Html, ClipboardHtml.Wrap(html));
        try
        {
            Clipboard.SetDataObject(data, copy: true);
        }
        catch (System.Runtime.InteropServices.ExternalException error)
        {
            CrashLog.Append("WebEditorCopy", error);
            return;
        }
        if (cut) TryWebEditorCommand("deleteSelection");
    }

    /// <summary>The editor's context menu, built as the RichTextBox's menu was (same items,
    /// styles and strings) and placed at the pointer within the surface.</summary>
    private void ShowWebEditorContextMenu(Point at, JsonObject info)
    {
        if (_webEditor is null) return;
        var empty = ScribDoc.Flag(info["empty"]) != false;
        var menu = new ContextMenu
        {
            PlacementTarget = _webEditor,
            Placement = System.Windows.Controls.Primitives.PlacementMode.Relative,
            HorizontalOffset = at.X,
            VerticalOffset = at.Y
        };
        void Item(string key, string gesture, bool enabled, Action action)
        {
            var item = new MenuItem { Header = LocalizationService.GetString(key), InputGestureText = gesture, IsEnabled = enabled };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }
        var clipboard = TryGetClipboard();
        var canPaste = clipboard is not null && (clipboard.GetDataPresent(DataFormats.UnicodeText) || clipboard.GetDataPresent(DataFormats.Text)
            || clipboard.GetDataPresent(DataFormats.Html) || EditorPaste.IsPhoto(clipboard));
        Item("Cut", "Ctrl+X", !empty, () => _ = CopyFromWebEditorAsync(cut: true));
        Item("Copy", "Ctrl+C", !empty, () => _ = CopyFromWebEditorAsync(cut: false));
        Item("Paste", "Ctrl+V", canPaste, () => PasteIntoWebEditor(null));
        if (clipboard is not null && EditorPaste.OffersTextPasteChoices(clipboard))
        {
            Item("PasteKeepFormatting", string.Empty, true, () => PasteIntoWebEditor(EditorPasteMode.KeepFormatting));
            Item("PasteAsText", string.Empty, true, () => PasteIntoWebEditor(EditorPasteMode.TextOnly));
        }
        menu.Items.Add(new Separator());
        Item("SelectAll", "Ctrl+A", true, () => TryWebEditorCommand("selectAll"));
        menu.Closed += (_, _) => _webEditor?.Focus();
        menu.IsOpen = true;
        menu.Focus();
    }
}
