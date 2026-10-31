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
    // A converted legacy note shown in the web editor stays stored as it was until it is edited.
    private bool _webDocumentWasLegacy;
    private string? _webContentBaseline;
    private bool _protectedWebContent;
    private string? _readOnlyContentMessage;
    private JsonObject? _pendingReadOnlyDocument;
    private bool _isFlushingWebEditor;
    private bool _isWebEditorLoading;
    private Task? _webEditorLoad;
    // Started at the end of LoadFromDocument, once the note's font, size and wrap are applied.
    private JsonObject? _pendingWebDocument;
    private IReadOnlyList<NoteImageAttachment> _openingWebMedia = [];
    private (int Words, int Characters, int Lines) _webCounts = (0, 0, 1);
    private JsonObject? _webToolbarState;
    private long _lastSeenWebVersion;

    internal bool UsesWebEditor => _webEditor is not null;
    internal WebEditorSurface? WebEditor => _webEditor;
    internal bool WebEditorDocumentReady => !_isWebEditorLoading && _pendingWebDocument is null
        && _webEditor is { IsReady: true, Mirror: not null };

    /// <summary>The setting, unless SCRIBLUCENT_WEB_EDITOR forces it ("1" on, "0" off: probes of
    /// the RichTextBox editor keep testing that editor).</summary>
    internal static bool WebEditorRequested => Environment.GetEnvironmentVariable("SCRIBLUCENT_WEB_EDITOR") switch
    {
        "1" => true,
        "0" => false,
        _ => AppSettingsService.Load().UseWebEditor
    };

    /// <summary>The note as a web editor document, or null when only the RichTextBox can show
    /// it without loss.</summary>
    internal static JsonObject? WebEditorDocumentFor(NoteDocument document)
        => NoteContentReader.Read(document).Document;

    /// <summary>Shows the note in the web editor when it is enabled and can show this note.
    /// Returns false to keep the RichTextBox path.</summary>
    private bool TryBeginWebEditorLoad(NoteDocument document)
    {
        _protectedWebContent = false;
        _readOnlyContentMessage = null;
        _webContentBaseline = null;
        // Leave ordinary legacy notes on their old path when the web editor is disabled.
        if (!WebEditorRequested && string.IsNullOrEmpty(document.ContentFormat)) return false;
        var result = NoteContentReader.Read(document);
        if (result.Status == NoteContentStatus.NeedsLegacyEditor && string.IsNullOrEmpty(document.ContentFormat)) return false;
        var doc = result.Document;
        if (doc is null || !WebEditorRequested || !WebEditorHost.IsRuntimeAvailable())
        {
            _protectedWebContent = true;
            _readOnlyContentMessage = result.Status switch
            {
                NoteContentStatus.Unreadable => "WebEditorContentUnreadable",
                NoteContentStatus.NeedsLegacyEditor => "WebEditorContentUnsupported",
                _ => "WebEditorStartFailed"
            };
            _pendingReadOnlyDocument = doc ?? ScribDoc.Empty();
            return true;
        }

        EnterWebEditorSurface();
        _webDocumentWasLegacy = !ScribDoc.IsScribDoc(document);
        _pendingWebDocument = doc;
        _openingWebMedia = result.Media ?? document.Images;
        return true;
    }

    private void StartPendingWebEditorLoad()
    {
        if (_pendingReadOnlyDocument is { } readOnly)
        {
            _pendingReadOnlyDocument = null;
            ShowWebEditorFallback(readOnly);
            return;
        }
        if (_pendingWebDocument is not { } doc) return;
        _pendingWebDocument = null;
        _webEditorLoad = LoadWebEditorAsync(doc);
    }

    private void EnterWebEditorSurface()
    {
        if (_webEditor is not null) return;
        // The spare view has its page loaded already, so only the note's text is left to load.
        _webEditor = WebEditorSpare.Take() ?? new WebEditorSurface();
        _webEditor.SetBackground(WebEditorBackground());
        // Inside the rounded editor border: the view is a window and cannot be clipped to the
        // corners, so it stays clear of them. The page's padding restores the text inset.
        _webEditor.Margin = new Thickness(WebEditorInset);
        WebEditorSpare.Schedule(TimeSpan.FromSeconds(2));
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
        _webEditor.PicturesDropped += OnWebPicturesDropped;
        // The caret, wheel and scrollbar animations follow the motion setting as it changes.
        Animations.MotionPolicy.Changed += OnWebMotionChanged;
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
        var openingFields = GetEditorSnapshot();
        try
        {
            await surface.InitializeAsync(WebEditorBackground());
            surface.RetainMedia(doc);
            var media = _openingWebMedia;
            if (media.Count > 0) await Task.Run(() => ScribDocImages.Materialize(doc, media, WebEditorHost.MediaDirectory));
            var positions = _webDocumentWasLegacy ? new JsonArray((_currentDocument?.Images ?? []).Where(i => i.WrapMode != NoteImageWrapMode.Inline)
                .Select(i => (JsonNode)new JsonObject { ["id"] = i.Id.ToString(), ["x"] = i.Left, ["y"] = i.Top }).ToArray()) : null;
            _webContentBaseline = (await surface.LoadAsync(doc, WebEditorOptions(), positions)).Content;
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
        if (GetEditorSnapshot() == openingFields) MarkCurrentStateSaved();
        else UpdateEditedIndicator();
        OnWebEditorChanged(surface.Version);
        if (!_protectedWebContent && (_workspaceActive || _workspaceOwner is null))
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
        _protectedWebContent = true;
        if (_webEditor is not null) _webEditor.Visibility = Visibility.Collapsed;
        var flow = ScribDocFlowBuilder.Build(doc, ContentTextBox.FontFamily, ContentTextBox.FontSize, _lineSpacingMultiplier, _indentSize, WebEditorHost.MediaDirectory);
        using (var stream = new MemoryStream())
        {
            new TextRange(flow.ContentStart, flow.ContentEnd).Save(stream, DataFormats.XamlPackage);
            stream.Position = 0;
            var wasLoading = _isLoadingDocument;
            _isLoadingDocument = true;
            try { new TextRange(ContentTextBox.Document.ContentStart, ContentTextBox.Document.ContentEnd).Load(stream, DataFormats.XamlPackage); }
            finally { _isLoadingDocument = wasLoading; }
        }
        ContentTextBox.IsReadOnly = true;
        ContentTextBox.Visibility = Visibility.Visible;
        FormattingToolbarRow.IsEnabled = StructureToolbarRow.IsEnabled = false;
        FontToolsGroup.IsEnabled = TextToolsGroup.IsEnabled = SpacingToolsGroup.IsEnabled = false;
        ListCreationToolsGroup.IsEnabled = IndentStepToolsGroup.IsEnabled = false;
        ShowPersistentStatusIndicator(LocalizationService.GetString(_readOnlyContentMessage ?? "WebEditorStartFailed"));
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
        var actionForeground = ResourceColor("IconButtonForeground", foreground);
        var actionMaterial = Rendering.SurfaceMaterialPalette.Get(ResourceColor("ActionStripBackground", Color.FromRgb(228,232,242)),
            SurfaceMaterialKind.Neutral, TryFindResource("SurfaceMaterialIsDark") is true, actionForeground).Colors;
        var activeActionMaterial = Rendering.SurfaceMaterialPalette.Get(ResourceColor("EditorToolActiveBackground", Color.FromRgb(221,229,255)),
            SurfaceMaterialKind.Neutral, TryFindResource("SurfaceMaterialIsDark") is true, ResourceColor("EditorToolActiveForeground", selection)).Colors;
        return new JsonObject
        {
            ["fontFamily"] = GetPrimaryFontFamily(ContentTextBox.FontFamily.Source),
            ["fontSize"] = ContentTextBox.FontSize,
            ["indentSize"] = _indentSize,
            ["lastBulletStyle"] = WebListStyle(_lastBulletStyle),
            ["lastNumberStyle"] = WebListStyle(_lastNumberStyle),
            ["lineSpacingMultiplier"] = _lineSpacingMultiplier,
            ["fontLines"] = WebFontLines(PreferredFontFamilyOptions.Append(GetPrimaryFontFamily(ContentTextBox.FontFamily.Source))),
            ["indentSpaceCount"] = ResolveEditorIndentSpaceCount(),
            ["autoFormat"] = AppSettingsService.Load().AutoFormatLists,
            ["spellCheck"] = WebSpellingEnabled(),
            ["markdownShortcuts"] = AppSettingsService.Load().MarkdownShortcuts,
            ["verticalScrollbar"] = AppSettingsService.Load() is { EnableScrollbar: true, EnableVerticalScrollbar: true },
            ["horizontalScrollbar"] = AppSettingsService.Load() is { EnableScrollbar: true, EnableHorizontalScrollbar: true },
            ["pasteTextOnly"] = AppSettingsService.Load().DefaultPasteMode == EditorPasteMode.TextOnly,
            ["menuStrings"] = new JsonObject
            {
                ["imageMissing"] = LocalizationService.GetString("PictureUnavailable"),
                ["pictureActions"] = LocalizationService.GetString("PictureActions"),
                ["LockAspectRatio"] = LocalizationService.GetString("LockAspectRatio"),
                ["DeleteImage"] = LocalizationService.GetString("DeleteImage"),
                ["text"] = LocalizationService.GetString("SlashText"),
                ["heading1"] = LocalizationService.GetString("BlockStyleHeading1"),
                ["heading2"] = LocalizationService.GetString("BlockStyleHeading2"),
                ["heading3"] = LocalizationService.GetString("BlockStyleHeading3"),
                ["bullet"] = LocalizationService.GetString("SlashBulletedList"),
                ["number"] = LocalizationService.GetString("SlashNumberedList"),
                ["check"] = LocalizationService.GetString("Checklist"),
                ["quote"] = LocalizationService.GetString("BlockStyleQuote"),
                ["code"] = LocalizationService.GetString("BlockStyleCode"),
                ["divider"] = LocalizationService.GetString("SlashDivider"),
                ["link"] = LocalizationService.GetString("SlashLink"),
            },
            // The font's own line, as WPF lays it out (Chromium rounds the font metrics apart).
            ["lineSpacing"] = ContentTextBox.FontFamily.LineSpacing,
            ["wordWrap"] = _isWordWrapEnabled,
            ["zoom"] = _zoomLevel,
            ["reducedMotion"] = UiMotion.IsMotionDisabled,
            ["pointerLight"] = MotionPolicy.DecorativeMotion,
            ["theme"] = new JsonObject
            {
                ["background"] = Css(WebEditorBackground()),
                ["foreground"] = Css(foreground),
                // The old selection layer's opacity (0.40).
                ["selection"] = Css(Color.FromArgb(102, selection.R, selection.G, selection.B)),
                ["scroll-track"] = Css(ResourceColor("ScrollBarTrackBackground", Color.FromRgb(0xEB, 0xEB, 0xEF))),
                ["scroll-thumb"] = Css(ResourceColor("ScrollBarThumbBackground", Color.FromRgb(0x8F, 0x8F, 0x97))),
                ["scroll-thumb-hover"] = Css(ResourceColor("ScrollBarThumbHoverBackground", Color.FromRgb(0x73, 0x73, 0x7C))),
                ["scroll-thumb-pressed"] = Css(ResourceColor("ScrollBarThumbPressedBackground", Color.FromRgb(0x5E, 0x5E, 0x68))),
                ["link"] = Css(ResourceColor("AccentPrimary", Color.FromRgb(67, 92, 236))),
                ["rim-top"] = Css(ResourceColor("AccentRimTop", Color.FromRgb(133,151,255))),
                ["rim-body"] = Css(ResourceColor("AccentRimBody", Color.FromRgb(87,116,244))),
                ["rim-bottom"] = Css(ResourceColor("AccentRimBottom", Color.FromRgb(67,91,218))),
                ["handle-contrast"] = Css(ResourceColor("EditHandleContrast", Colors.White)),
                ["action-top"] = Css(actionMaterial.Top),
                ["action-body"] = Css(actionMaterial.Body),
                ["action-bottom"] = Css(actionMaterial.Bottom),
                ["action-edge"] = Css(actionMaterial.EdgeTop),
                ["action-foreground"] = Css(actionForeground),
                ["action-divider"] = Css(ResourceColor("ActionDividerBrush", Color.FromRgb(154,166,188))),
                ["action-pressed"] = Css(ResourceColor("IconButtonPressedBackground", Color.FromRgb(201,211,232))),
                ["action-active"] = Css(ResourceColor("EditorToolActiveForeground", selection)),
                ["action-active-top"] = Css(activeActionMaterial.Top),
                ["action-active-body"] = Css(activeActionMaterial.Body),
                ["action-active-bottom"] = Css(activeActionMaterial.Bottom),
                ["action-active-edge"] = Css(ResourceColor("EditorToolActiveBorder", Color.FromRgb(90,106,184))),
                ["action-light"] = Css(TryFindResource("CommandSurfaceLightColor") is Color commandLight ? commandLight : Color.FromArgb(28,67,92,236)),
                ["danger"] = Css(ResourceColor("AccentDangerSubtleForeground", Color.FromRgb(159,45,45))),
                ["table-border"] = Css(ResourceColor("IconButtonBorder", Color.FromRgb(0x88, 0x88, 0x98))),
                ["table-header"] = Css(Color.FromArgb(32, selection.R, selection.G, selection.B)),
                ["scrollbar"] = Css(Color.FromArgb(72, foreground.R, foreground.G, foreground.B)),
                // Quotes, code and the divider; the / menu like the app's menus.
                ["text-secondary"] = Css(ResourceColor("TextColorSecondary", Color.FromRgb(0x5C, 0x5C, 0x5C))),
                ["code-background"] = Css(Color.FromArgb(0x1A, foreground.R, foreground.G, foreground.B)),
                ["rule"] = Css(Color.FromArgb(0x55, foreground.R, foreground.G, foreground.B)),
                ["menu-background"] = Css(ResourceColor("CardBackground", Colors.White)),
                ["menu-foreground"] = Css(ResourceColor("TextColor", foreground)),
                ["menu-border"] = Css(ResourceColor("PopupBorder", Color.FromRgb(0xD0, 0xD0, 0xDC))),
                ["menu-hover"] = Css(ResourceColor("IconButtonHoverBackground", Color.FromRgb(0xD7, 0xDE, 0xF0))),
                ["find-match"] = Css(ResourceColor("EditorFindMatchBackground", Color.FromRgb(0xFE, 0xF3, 0xC7))),
                ["find-active"] = Css(ResourceColor("EditorFindActiveMatchBackground", Color.FromRgb(0xFB, 0xBF, 0x24))),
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
        // Edits move the matches: the bar searches again shortly after, as it did before.
        if (_findBarOpen) ScheduleFindHighlights();
    }

    /// <summary>Brings the page's document into <see cref="WebEditorSurface.Mirror"/> before a
    /// synchronous save, close prompt or tab switch reads it. Always asks: the page's change
    /// report for the latest keystroke may still be on its way. The page answers through this
    /// thread's message loop, so the wait pumps it (as a modal dialog would) instead of blocking it.</summary>
    internal bool FlushWebEditor()
    {
        if (_protectedWebContent || _webEditor is null) return true;
        if (_isFlushingWebEditor) return false;
        _isFlushingWebEditor = true;
        try
        {
            // A prepared page can report content before the load continuation finishes.
            // Saving during opening waits for that baseline instead of rejecting a ready page.
            if (_webEditorLoad is { } load && !WaitForWebEditorTask(load, 15000)) return false;
            if (_protectedWebContent) return true;
            if (_webEditor is not { IsReady: true } surface) return false;
            return WaitForWebEditorTask(surface.FlushAsync(), WebEditorFlushTimeoutMs);
        }
        finally
        {
            _isFlushingWebEditor = false;
        }
    }

    private bool WaitForWebEditorTask(Task task, int timeoutMs)
    {
        if (!task.IsCompleted)
        {
            var frame = new DispatcherFrame();
            var timeout = new DispatcherTimer(TimeSpan.FromMilliseconds(timeoutMs), DispatcherPriority.Send,
                (_, _) => frame.Continue = false, Dispatcher);
            task.ContinueWith(_ => frame.Continue = false, TaskScheduler.FromCurrentSynchronizationContext());
            Dispatcher.PushFrame(frame);
            timeout.Stop();
        }
        if (task.IsCompletedSuccessfully) return true;
        CrashLog.Append("WebEditorFlush", task.Exception?.GetBaseException()
            ?? new TimeoutException("The editor page did not report its document in time."));
        return false;
    }

    /// <summary>The web editor half of <see cref="SaveToDocumentCore"/>: the page's document,
    /// with the window's own fields saved exactly as the RichTextBox path saves them.</summary>
    private void SaveWebEditorDocument(NoteDocument document)
    {
        if (!FlushWebEditor()) throw new IOException(LocalizationService.GetString("WebEditorSnapshotUnavailable"));
        var previousContent = document.Content ?? string.Empty;
        var previousFormat = document.ContentFormat;
        var snapshot = _protectedWebContent ? null : _webEditor?.Mirror;
        var newFontFamily = _protectedWebContent ? document.FontFamily : GetPrimaryFontFamily(ContentTextBox.FontFamily.Source);
        var newFontSize = _protectedWebContent ? document.FontSize : ContentTextBox.FontSize;
        var typographyChanged = document.FontFamily != newFontFamily || !document.FontSize.Equals(newFontSize);
        string newContent;
        string? newFormat;
        if (snapshot is null || (_webDocumentWasLegacy && previousFormat != ScribDoc.Format && snapshot.Content == _webContentBaseline && !typographyChanged))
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
        var contentChanged = !string.Equals(previousContent, newContent, StringComparison.Ordinal) || previousFormat != newFormat;
        if (contentChanged)
        {
            AppendEditHistoryVersion(document, previousContent, previousFormat);
            if (previousFormat != ScribDoc.Format && newFormat == ScribDoc.Format)
                document.SourceContentHash ??= NoteContentReader.Hash(previousContent);
        }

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
        if (newFormat == ScribDoc.Format && snapshot is not null)
            document.Images = ScribDocImages.Attachments(ScribDoc.Parse(snapshot.Content), WebEditorHost.MediaDirectory, layout: snapshot.PictureLayout);
        document.FontFamily = newFontFamily;
        document.FontSize = newFontSize;
        document.IndentSize = _indentSize;
        document.IsEditorFontPanelOpen = _isFontPanelOpen;
        document.IsEditorTagsPanelOpen = _isTagsPanelOpen;
        document.IsWordWrapEnabled = _isWordWrapEnabled;
        if (_webEditor is { ActualWidth: > 100 })
            document.PreviewLayoutWidth = _webEditor.ActualWidth - 2 * (WebEditorTextLeft - WebEditorInset);
        if (!_protectedWebContent)
        {
            document.CardPreview = NotePreviewService.Build(document);
            document.SearchablePreview = null;
        }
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
                _ = WebFindStepAsync(_lastSearchQuery!, _lastFindMatchCase, _lastFindWholeWord, _lastFindWrapAround, name == "shift+f3" ? -1 : 1);
                break;
            case "escape" when _findBarOpen:
                CloseFindBar();
                break;
            case "ctrl+v" or "shift+insert":
                PasteIntoWebEditor(null);
                break;
            case "ctrl+c" or "ctrl+insert":
                _ = CopyFromWebEditorAsync(cut: false);
                break;
            case "ctrl+x" or "shift+delete":
                _ = CopyFromWebEditorAsync(cut: true);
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
            case "imageAction":
                _ = WebPictureActionAsync(ScribDoc.Text(message["action"]) ?? "", ScribDoc.Text(message["id"]));
                break;
            case "slashLink":
                _ = EditWebLinkAsync(existing: false);
                break;
            case "spellCheck":
                _ = CheckWebSpellingAsync(message);
                break;
            case "invalid":
                CrashLog.Append("WebEditorContent", new InvalidDataException(ScribDoc.Text(message["error"]) ?? "Invalid editor content."));
                break;
        }
    }

    /// <summary>Formatting buttons act on the page when the web editor shows the note.</summary>
    private bool TryWebEditorCommand(string name, JsonObject? args = null)
    {
        if (_protectedWebContent) return true;
        if (_webEditor is null) return false;
        if (_isWebEditorLoading) return true;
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
        UpdateWebPictureToolbar();
        FontToolsGroup.IsEnabled = TextToolsGroup.IsEnabled = SpacingToolsGroup.IsEnabled = WebSelectedPicture is null;
        ListCreationToolsGroup.IsEnabled = IndentStepToolsGroup.IsEnabled = WebSelectedPicture is null;
        SetEditorToolButtonActive(BoldButton, WebStateFlag("bold"));
        SetEditorToolButtonActive(ItalicButton, WebStateFlag("italic"));
        SetEditorToolButtonActive(UnderlineButton, WebStateFlag("underline"));
        SetEditorToolButtonActive(StrikethroughButton, WebStateFlag("strike"));
        UndoButton.IsEnabled = WebStateFlag("canUndo");
        RedoButton.IsEnabled = WebStateFlag("canRedo");
        EditorToolbarReveal.SetVisible(ClearFormattingSlot, WebStateFlag("hasFormatting"));
        // Named styles: the box shows the selection's style (none when it is mixed).
        StyleToolsGroup.Visibility = InsertDividerButton.Visibility = Visibility.Visible;
        SyncStyleBox(ScribDoc.Text(state["blockType"]));
        // The list buttons, as UpdateFormattingToolbarState shows them for the old editor.
        var hasList = WebStateFlag("hasList");
        var listStyle = ScribDoc.Text(state["listStyle"]);
        ListRemoveButton.IsEnabled = ListDecreaseIndentButton.IsEnabled = hasList;
        ListIncreaseIndentButton.IsEnabled = hasList && WebStateFlag("canIndent");
        EditorToolbarReveal.SetVisible(ListActionsSlot, hasList);
        SetEditorToolButtonActive(BulletListButton, listStyle is "disc" or "circle" or "square");
        SetEditorToolButtonActive(NumberedListButton, listStyle is "decimal" or "lowerAlpha" or "upperAlpha" or "lowerRoman" or "upperRoman");
        SetEditorToolButtonActive(ChecklistButton, listStyle == "check");
        var mixed = WebStateFlag("mixedList") ? LocalizationService.GetString("ListMixedStyles") : string.Empty;
        foreach (var (button, key) in new[] { (BulletListButton, "BulletListStyle"), (NumberedListButton, "NumberedListStyle"), (ChecklistButton, "Checklist") })
        {
            System.Windows.Automation.AutomationProperties.SetItemStatus(button, mixed);
            button.ToolTip = LocalizationService.GetString(key) + (mixed.Length > 0 ? " — " + mixed : string.Empty);
        }
        UpdateNumberingMenuState();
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
    /// opening a file, clearing). Unsupported legacy content leaves the current note unchanged.</summary>
    private bool ApplyWebEditorContent(string? content, string? format, IReadOnlyList<NoteImageAttachment>? images = null)
    {
        if (_isWebEditorLoading || _webEditor is not { IsReady: true, Mirror: not null })
        {
            ShowStatusIndicator(LocalizationService.GetString("WebEditorStillOpening"));
            return false;
        }
        var result = NoteContentReader.Read(new NoteDocument { Content = content ?? "", ContentFormat = format,
            FontFamily = ContentTextBox.FontFamily.Source, FontSize = ContentTextBox.FontSize, IndentSize = _indentSize, Images = images?.ToList() ?? [] });
        if (_protectedWebContent || result.Document is null)
        {
            ShowStatusIndicator(LocalizationService.GetString("WebEditorUnsupportedReplacement"));
            return false;
        }
        _webEditor!.RetainMedia(result.Document);
        if (result.Media is not null || images is not null) ScribDocImages.Materialize(result.Document, result.Media ?? images!, WebEditorHost.MediaDirectory);
        TryWebEditorCommand("replaceDocument", new JsonObject { ["doc"] = result.Document });
        return true;
    }

    /// <summary>The page's current note as a FlowDocument, for print and RTF export.</summary>
    private FlowDocument WebEditorFlowDocument()
    {
        if (!FlushWebEditor()) throw new IOException(LocalizationService.GetString("WebEditorSnapshotUnavailable"));
        var doc = _protectedWebContent ? NoteContentReader.Read(_currentDocument!).Document
            : ScribDoc.Parse(_webEditor?.Mirror?.Content);
        if (doc is null) throw new InvalidDataException(LocalizationService.GetString("WebEditorContentUnreadable"));
        return ScribDocFlowBuilder.Build(doc, ContentTextBox.FontFamily, ContentTextBox.FontSize, _lineSpacingMultiplier, _indentSize);
    }

    private string WebEditorExportText()
    {
        if (!FlushWebEditor()) throw new IOException(LocalizationService.GetString("WebEditorSnapshotUnavailable"));
        if (_protectedWebContent) return ProtectedWebEditorText();
        return ScribDocText.Export(ScribDoc.Parse(_webEditor?.Mirror?.Content));
    }

    private string WebEditorAiText()
    {
        if (!FlushWebEditor()) throw new IOException(LocalizationService.GetString("WebEditorSnapshotUnavailable"));
        if (_protectedWebContent) return ProtectedWebEditorText();
        return _webEditor?.Mirror?.AiText ?? string.Empty;
    }

    private string ProtectedWebEditorText() => NoteContentReader.Plain(_currentDocument?.Content, _currentDocument?.ContentFormat)
        ?? throw new InvalidDataException(LocalizationService.GetString("WebEditorContentUnreadable"));

    private static IDataObject? TryGetClipboard()
    {
        try { return Clipboard.GetDataObject(); }
        catch (System.Runtime.InteropServices.ExternalException) { return null; }
    }

    /// <summary>Ctrl+V, Shift+Insert and the menu's paste items: the old editor's paste rules
    /// (photo, rich or plain text, the default paste mode, U+FFFC removed) applied to the page.</summary>
    private void PasteIntoWebEditor(EditorPasteMode? mode)
    {
        if (_protectedWebContent || _webEditor is null || TryGetClipboard() is not { } clipboard) return;
        if (clipboard.GetDataPresent(PictureClipboardFormat)) { _ = PasteWebPictureAsync(clipboard); return; }
        if (clipboard.GetDataPresent(EditorTables.ClipboardGridFormat) && !EditorTables.TryReadGrid(clipboard, out _)) return;
        // Read the custom format before sanitizing: it contains quoted tabs and newlines.
        if (WebStateFlag("inTable") && ScribDoc.Flag(_webToolbarState?["table"]?["rectangular"]) == true
            && EditorTables.TryReadGrid(clipboard, out var grid))
        {
            _webEditor.Command("pasteGrid", new JsonObject { ["grid"] = JsonSerializerGrid(grid) });
            return;
        }
        var data = SanitizePasteDataObject(clipboard);
        var action = EditorPaste.Resolve(mode ?? AppSettingsService.Load().DefaultPasteMode, data);
        if (action == EditorPaste.PasteAction.RichFragment && data.GetData(DataFormats.Rtf) is string imageRtf && imageRtf.Contains("\\pict", StringComparison.Ordinal))
        { _ = PasteWebRtfAsync(imageRtf); return; }
        switch (action)
        {
            case EditorPaste.PasteAction.Image:
                _ = PasteWebPictureAsync(data);
                return;
            case EditorPaste.PasteAction.RichFragment when ClipboardHtml.Fragment(data.GetData(DataFormats.Html) as string) is { Length: > 0 } html:
                _webEditor.Command("paste", new JsonObject { ["html"] = html });
                return;
            case EditorPaste.PasteAction.RichFragment when data.GetData(DataFormats.Rtf) is string rtf:
                var result = LegacyNoteConverter.Convert(new NoteDocument
                {
                    Content = Convert.ToBase64String(System.Text.Encoding.ASCII.GetBytes(rtf)),
                    FontFamily = GetPrimaryFontFamily(ContentTextBox.FontFamily.Source), FontSize = ContentTextBox.FontSize
                });
                if (result.Document is { } doc) _webEditor.Command("pasteDocument", new JsonObject { ["doc"] = doc });
                else ShowStatusIndicator(LocalizationService.GetString("WebEditorContentUnsupported"));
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
        if (_webEditor is not { } surface) return;
        var generation = surface.DocumentGeneration;
        var reply = await surface.RequestAsync("copySelection", new JsonObject());
        if (!ReferenceEquals(_webEditor, surface) || generation != surface.DocumentGeneration) return;
        if (ScribDoc.Text(reply["image"]?["mediaId"]) is { } imageId) { await WebPictureActionAsync(cut ? "cut" : "copy", imageId); return; }
        var text = ScribDoc.Text(reply["text"]) ?? string.Empty;
        var html = ScribDoc.Text(reply["html"]) ?? string.Empty;
        if (text.Length == 0 && html.Length == 0) return;
        try { html = await EmbedWebClipboardPicturesAsync(html); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        { CrashLog.Append("WebEditorCopyPicture", error); return; }
        if (!ReferenceEquals(_webEditor, surface) || generation != surface.DocumentGeneration) return;
        var data = new DataObject();
        data.SetText(text, TextDataFormat.UnicodeText);
        if (html.Length > 0) data.SetData(DataFormats.Html, ClipboardHtml.Wrap(html));
        if (ScribDoc.Text(reply["grid"]) is { } grid) data.SetData(EditorTables.ClipboardGridFormat, grid);
        try
        {
            Clipboard.SetDataObject(data, copy: true);
        }
        catch (System.Runtime.InteropServices.ExternalException error)
        {
            CrashLog.Append("WebEditorCopy", error);
            return;
        }
        if (cut) TryWebEditorCommand("cutSelection", new JsonObject
        {
            ["version"] = reply["version"]?.DeepClone(), ["selection"] = reply["selection"]?.DeepClone()
        });
    }

    private void OnWebMotionChanged()
    {
        if (_isDisposed) { Animations.MotionPolicy.Changed -= OnWebMotionChanged; return; }
        Dispatcher.BeginInvoke(PostWebEditorOptions);
    }

    private bool _isSyncingStyleBox;

    private void SyncStyleBox(string? blockType)
    {
        _isSyncingStyleBox = true;
        try
        {
            StyleBox.SelectedItem = StyleBox.Items.OfType<ComboBoxItem>().FirstOrDefault(item => (string?)item.Tag == blockType);
        }
        finally
        {
            _isSyncingStyleBox = false;
        }
    }

    private void StyleBox_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_isSyncingStyleBox || StyleBox.SelectedItem is not ComboBoxItem { Tag: string type }) return;
        TryWebEditorCommand("setBlockType", new JsonObject { ["value"] = type });
    }

    private void InsertDividerButton_Click(object sender, RoutedEventArgs e) => TryWebEditorCommand("insertDivider");

    private int _webFindGeneration;
    /// <summary>What the last Replace replaced: the count after the edit keeps saying so.</summary>
    private int _webFindReplaced;

    private static JsonObject WebFindQuery(string query, bool matchCase, bool wholeWord)
        => new() { ["query"] = query, ["matchCase"] = matchCase, ["wholeWord"] = wholeWord };

    /// <summary>The bar's live count: the page searches and highlights; the latest search wins.</summary>
    private async Task RefreshWebFindAsync()
    {
        if (_webEditor is not { IsReady: true } surface) return;
        var generation = ++_webFindGeneration;
        var query = FindQueryBox.Text ?? string.Empty;
        if (query.Length == 0)
        {
            TryWebEditorCommand("findClear");
            FindStatusText.Text = LocalizationService.GetString("FindReplaceEnterSearch");
            return;
        }
        var reply = await surface.RequestAsync("find", WebFindQuery(query, FindMatchCaseToggle.IsChecked == true, FindWholeWordToggle.IsChecked == true));
        if (generation != _webFindGeneration || !_findBarOpen) return;
        ApplyFindStatus(new FindReplaceResult(false, ScribDoc.Integer(reply["count"]) ?? 0, -1, false, _webFindReplaced));
    }

    /// <summary>Next or previous match (the buttons, Enter, F3). With the bar closed nothing is
    /// highlighted and the status stays as it is, as before.</summary>
    private async Task WebFindStepAsync(string query, bool matchCase, bool wholeWord, bool wrap, int direction)
    {
        if (_webEditor is not { IsReady: true } surface || string.IsNullOrEmpty(query)) return;
        ++_webFindGeneration;
        _webFindReplaced = 0;
        var payload = WebFindQuery(query, matchCase, wholeWord);
        payload["direction"] = direction;
        payload["wrap"] = wrap;
        payload["highlight"] = _findBarOpen;
        var reply = await surface.RequestAsync("findStep", payload);
        if (!_findBarOpen) return;
        ApplyFindStatus(new FindReplaceResult(ScribDoc.Flag(reply["found"]) == true, ScribDoc.Integer(reply["count"]) ?? 0,
            ScribDoc.Integer(reply["index"]) ?? -1, ScribDoc.Flag(reply["wrapped"]) == true, 0));
    }

    /// <summary>Replace (only a selected match, not moving on) or Replace all (one undo step).</summary>
    private async Task WebReplaceAsync(bool all)
    {
        if (_webEditor is not { IsReady: true } surface) return;
        ++_webFindGeneration;
        var payload = WebFindQuery(FindQueryBox.Text, FindMatchCaseToggle.IsChecked == true, FindWholeWordToggle.IsChecked == true);
        payload["text"] = FindReplacementBox.Text ?? string.Empty;
        var replaced = ScribDoc.Integer((await surface.RequestAsync(all ? "replaceAll" : "replaceMatch", payload))["replaced"]) ?? 0;
        if (!all && replaced == 0) return;
        _webFindReplaced = replaced;
        var remaining = ScribDoc.Integer((await surface.RequestAsync("find", WebFindQuery(FindQueryBox.Text, FindMatchCaseToggle.IsChecked == true, FindWholeWordToggle.IsChecked == true)))["count"]) ?? 0;
        if (_findBarOpen) ApplyFindStatus(new FindReplaceResult(false, all ? 0 : remaining, -1, false, replaced));
        if (all) surface.Focus();
        UpdateFindBarButtons();
    }

    /// <summary>The link dialog for the web editor: a new link from the selected text (the full
    /// text, as the old editor's selection.Text), or the link at the caret, selected whole.</summary>
    private async Task EditWebLinkAsync(bool existing)
    {
        if (_webEditor is not { IsReady: true } surface) return;
        Uri? current = null;
        string text;
        if (existing)
        {
            var link = await surface.RequestAsync("selectLink", new JsonObject());
            text = ScribDoc.Text(link["text"]) ?? string.Empty;
            if (ScribDoc.Text(link["href"]) is { Length: > 0 } href && Uri.TryCreate(href, UriKind.Absolute, out var uri)) current = uri;
        }
        else
        {
            text = ScribDoc.Text((await surface.RequestAsync("selectionText", new JsonObject()))["text"]) ?? string.Empty;
        }
        var dialog = new Scriblucent.Views.InsertHyperlinkDialog(text, ResolveNoteLinkOptions(), current) { Owner = GetDialogOwnerWindow() };
        if (dialog.ShowDialog() == true && dialog.ResultUri is { } result)
            TryWebEditorCommand("setLink", new JsonObject { ["href"] = result.OriginalString, ["label"] = dialog.LinkText });
        else
            surface.Focus();
    }

    /// <summary>Open, edit, copy and remove for the link under the pointer (new: the old editor
    /// only opened links with Ctrl+click).</summary>
    private void AddWebLinkMenuItems(ContextMenu menu, string href)
    {
        void Item(string key, Action action)
        {
            var item = new MenuItem { Header = LocalizationService.GetString(key) };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
        }
        menu.Items.Add(new Separator());
        Item("LinkOpen", () => OnWebEditorLink(href));
        Item("LinkEdit", () => _ = EditWebLinkAsync(existing: true));
        Item("LinkCopyAddress", () => { try { Clipboard.SetText(href); } catch (System.Runtime.InteropServices.ExternalException) { } });
        Item("LinkRemove", () => TryWebEditorCommand("removeLink"));
    }

    private bool WebSpellingEnabled() => _isSpellCheckEnabled && !string.IsNullOrEmpty(AppSettingsService.Load().SpellCheckLanguageKey);

    private void ResetWebSpelling()
        => _webEditor?.Post(new JsonObject { ["type"] = "spellReset", ["enabled"] = WebSpellingEnabled() });

    /// <summary>Checks the paragraphs the page sends with the same dictionary, custom words and
    /// words ignored in this note as before, off the UI thread, and sends the spans back.</summary>
    private async Task CheckWebSpellingAsync(JsonObject message)
    {
        if (_webEditor is not { } surface || message["blocks"] is not JsonArray blocks) return;
        var settings = AppSettingsService.Load();
        var dictionary = WebSpellingEnabled()
            ? await SpellCheckDictionaryService.GetOrLoadWordListAsync(settings.SpellCheckLanguageKey)
            : null;
        var items = blocks.OfType<JsonObject>().Select(block => (Key: ScribDoc.Integer(block["key"]) ?? 0, Text: ScribDoc.Text(block["text"]) ?? string.Empty)).ToList();
        var ignored = new HashSet<string>(settings.SpellCheckCustomWords ?? [], StringComparer.OrdinalIgnoreCase);
        ignored.UnionWith(_sessionIgnoredWords);
        var results = await Task.Run(() => items
            .Select(item => (item.Key, Spans: SpellCheckService.FindMisspelledWordSpans(item.Text, dictionary, ignored)))
            .ToList());
        if (_isDisposed) return;
        surface.Post(new JsonObject
        {
            ["type"] = "spellResults",
            ["generation"] = message["generation"]?.DeepClone(),
            ["results"] = new JsonArray(results.Select(result => (JsonNode)new JsonObject
            {
                ["key"] = result.Key,
                ["spans"] = new JsonArray(result.Spans.SelectMany(span => new JsonNode?[] { span.Start, span.Length }).ToArray())
            }).ToArray())
        });
    }

    /// <summary>
    /// The editor's context menu, as the old one was built: over a misspelling the spelling menu
    /// (suggestions, Ignore, Add to Dictionary); otherwise the undo items for an ignored or added
    /// word, Cut, Copy, Paste and its variants, Select All, the list items and the link items.
    /// </summary>
    private void ShowWebEditorContextMenu(Point at, JsonObject info)
        => OpenWebEditorMenu(at, info, _webEditor, System.Windows.Controls.Primitives.PlacementMode.Relative);

    private void OpenWebEditorMenu(Point at, JsonObject info, UIElement? target, System.Windows.Controls.Primitives.PlacementMode placement)
    {
        if (_webEditor is null) return;
        var menu = new ContextMenu();
        if (TryFindResource(typeof(ContextMenu)) is Style style) menu.Style = style;
        MenuItem Item(string header, string gesture, bool enabled, Action action, bool localized = true)
        {
            var item = new MenuItem { Header = localized ? LocalizationService.GetString(header) : header, InputGestureText = gesture, IsEnabled = enabled };
            item.Click += (_, _) => action();
            menu.Items.Add(item);
            return item;
        }

        if (!AddWebPictureMenu(menu, info))
        {
            if (info["misspelled"] is JsonObject misspelled && ScribDoc.Text(misspelled["word"]) is { Length: > 0 } misspelledWord)
            {
                var settings = AppSettingsService.Load();
                // A word is only marked once the dictionary is loaded, so this is its cached copy.
                var dictionary = string.IsNullOrEmpty(settings.SpellCheckLanguageKey)
                    ? null
                    : SpellCheckDictionaryService.GetOrLoadWordListAsync(settings.SpellCheckLanguageKey).GetAwaiter().GetResult();
                var suggestions = SpellCheckService.GetSuggestions(misspelledWord, dictionary);
                if (suggestions.Count == 0)
                    Item("SpellCheckNoSuggestions", string.Empty, false, () => { });
                foreach (var suggestion in suggestions)
                {
                    Item(suggestion, string.Empty, true, () => TryWebEditorCommand("replaceRange", new JsonObject
                    {
                        ["from"] = misspelled["from"]?.DeepClone(), ["to"] = misspelled["to"]?.DeepClone(), ["text"] = suggestion
                    }), localized: false);
                }
                menu.Items.Add(new Separator());
                Item("SpellCheckIgnore", string.Empty, true, () => IgnoreMisspelledWordForSession(misspelledWord));
                Item("SpellCheckAddToDictionary", string.Empty, true, () => AddWordToCustomDictionary(misspelledWord));
            }
            else
            {
                if (ScribDoc.Text((info["word"] as JsonObject)?["word"]) is { Length: > 0 } word)
                {
                    var reversals = menu.Items.Count;
                    if (_sessionIgnoredWords.Contains(word))
                        Item("SpellCheckUnignoreWord", string.Empty, true, () => { _sessionIgnoredWords.Remove(word); ScheduleSpellCheck(); });
                    if ((AppSettingsService.Load().SpellCheckCustomWords ?? []).Contains(word, StringComparer.OrdinalIgnoreCase))
                        Item("SpellCheckRemoveCustomWord", string.Empty, true, () =>
                        {
                            var settings = AppSettingsService.Load();
                            settings.SpellCheckCustomWords.RemoveAll(custom => string.Equals(custom, word, StringComparison.OrdinalIgnoreCase));
                            AppSettingsService.Save(settings);
                            RefreshOpenSpellCheckEditors();
                        });
                    if (menu.Items.Count > reversals) menu.Items.Add(new Separator());
                }

                if (info["table"] is JsonObject table) AddWebTableMenu(menu, table);
                var empty = ScribDoc.Flag(info["empty"]) != false;
                var clipboard = TryGetClipboard();
                var canPaste = clipboard is not null && (clipboard.GetDataPresent(DataFormats.UnicodeText) || clipboard.GetDataPresent(DataFormats.Text)
                    || clipboard.GetDataPresent(DataFormats.Html) || clipboard.GetDataPresent(DataFormats.Rtf) || EditorPaste.IsPhoto(clipboard));
                Item("Cut", "Ctrl+X", !empty, () => _ = CopyFromWebEditorAsync(cut: true));
                Item("Copy", "Ctrl+C", !empty, () => _ = CopyFromWebEditorAsync(cut: false));
                Item("Paste", "Ctrl+V", canPaste, () => PasteIntoWebEditor(null));
                if (clipboard is not null && EditorPaste.OffersTextPasteChoices(clipboard))
                {
                    Item("PasteKeepFormatting", string.Empty, true, () => PasteIntoWebEditor(EditorPasteMode.KeepFormatting));
                    Item("PasteAsText", string.Empty, true, () => PasteIntoWebEditor(EditorPasteMode.TextOnly));
                }
                if (clipboard is not null && EditorPaste.IsPhoto(clipboard))
                    Item("PasteAsPhoto", string.Empty, true, () => PasteIntoWebEditor(null));
                if (clipboard is not null && EditorTables.TryReadGrid(clipboard, out _))
                    Item("TablePasteAsTable", string.Empty, true, PasteWebTable);
                menu.Items.Add(new Separator());
                Item("SelectAll", "Ctrl+A", true, () => TryWebEditorCommand("selectAll"));

                // The list items (NoteEditorWindow.Lists.cs), for the selection's lists.
                if (WebStateFlag("hasList"))
                {
                    menu.Items.Add(new Separator());
                    if (WebStateFlag("allChecklist"))
                        Item("ListToggleCheckbox", string.Empty, true, () => TryWebEditorCommand("toggleCheckbox"));
                    if (WebStateFlag("numbered"))
                    {
                        Item("ListRestartNumbering", string.Empty, WebStateFlag("canRestart"), () => TryWebEditorCommand("restartNumbering"));
                        Item("ListContinueNumbering", string.Empty, WebStateFlag("canContinue"), () => TryWebEditorCommand("continueNumbering"));
                        Item("ListSetStartingValue", string.Empty, ScribDoc.Integer(_webToolbarState?["currentNumber"]) is not null, ShowListStartingValue);
                    }
                    Item("ListRemove", string.Empty, true, () => TryWebEditorCommand("removeList"));
                }
                if (ScribDoc.Text(info["linkHref"]) is { Length: > 0 } linkHref)
                    AddWebLinkMenuItems(menu, linkHref);
            }
        }
        // The point is added to the style's own offsets, which take back its shadow margin.
        menu.HorizontalOffset += at.X;
        menu.VerticalOffset += at.Y;
        menu.Closed += (_, _) => _webEditor?.Focus();
        UiMotion.OpenContextMenu(menu, target ?? _webEditor, placement);
        menu.Focus();
    }
}
