using System.Diagnostics;
using System.IO;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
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
/// The note editing surface, commands and confirmed document snapshots.
/// </summary>
public partial class NoteEditorWindow
{
    // Verification tools may observe opening phases; normal use records nothing.
    internal static Action<string>? OpeningStage { get; set; }
    /// <summary>How long a save waits for the page's document: a second, and one more for every
    /// million characters, so a long note is not given up on a slow computer.</summary>
    private static int WebEditorFlushTimeoutMs(WebEditorSurface surface) => 1000 + (surface.Mirror?.Content.Length ?? 0) / 1000;
    private WebEditorSurface? _webEditor;
    // A converted legacy note shown in the web editor stays stored as it was until it is edited.
    private bool _webDocumentWasLegacy;
    // The owner chose to open an old note with simplified formatting; a retry reads it the same way.
    private bool _webDocumentSimplified;
    private string? _webContentBaseline;
    private string? _webContentBeforePictureConversion;
    private bool _protectedWebContent;
    private bool _isFlushingWebEditor;
    private bool _isWebEditorLoading;
    private bool _openingLongNote;
    private Task? _webEditorLoad;
    private bool _webOptionsPending;
    // Started at the end of LoadFromDocument, once the note's font, size and wrap are applied.
    private JsonObject? _pendingWebDocument;
    private IReadOnlyList<NoteImageAttachment> _openingWebMedia = [];
    private (int Words, int Characters, int Lines) _webCounts = (0, 0, 1);
    private JsonObject? _webToolbarState;
    private long _lastSeenWebVersion;

    internal WebEditorSurface? WebEditor => _webEditor;
    internal bool WebEditorDocumentReady => !_isWebEditorLoading && _pendingWebDocument is null
        && _webEditor is { IsReady: true, Mirror: not null };

    private void TryBeginWebEditorLoad(NoteDocument document)
    {
        _openingLongNote = ScribDoc.IsLong(document);
        _protectedWebContent = false;
        _webEditorFailed = false;
        _webContentBaseline = null;
        _webContentBeforePictureConversion = null;
        _webToolbarState = null;
        RecoveryPanel.Visibility = Visibility.Collapsed;
        SetContentToolsEnabled(true);
        _webDocumentSimplified = false;
        if (_openingLongNote)
        {
            _webDocumentWasLegacy = false;
            EnterWebEditorSurface();
            _webEditor!.IsLongDocument = true;
            _webEditor.Visibility = Visibility.Visible;
            return;
        }
        if (AcceptContent(document, NoteContentReader.Read(document)) is { } doc) BeginWebEditorLoad(document, doc.Document!, doc.Media);
    }

    /// <summary>
    /// Opens a long note after its window: reading its file and checking its text takes longer than
    /// the window itself, so that happens on another thread while the window opens. A save or close
    /// meanwhile waits for this load, as for any other.
    /// </summary>
    private async Task OpenLongNoteAsync(NoteDocument document)
    {
        var openingFields = GetEditorSnapshot();
        _isWebEditorLoading = true;
        var surface = _webEditor!;
        NoteContentResult result;
        var opening = Task.Run(() =>
        {
            var text = document.Content;
            var hasFiles = ScribDocFiles.MayHave(text);
            // Pictures are placed against the whole note, so one with files shows when it is whole.
            return (Text: text, HasFiles: hasFiles, Start: hasFiles ? null : ScribDoc.Start(text));
        });
        var reading = Task.Run(async () => { await opening; return NoteContentReader.Read(document); });
        // Kept to the end with its text, which the note itself does not hold: nothing here reads the file again.
        (string Text, bool HasFiles, JsonObject? Start) opened = default;
        try { opened = await opening; }
        // The reading fails with it, and is reported below.
        catch (Exception error) when (error is not OutOfMemoryException) { }
        if (_isDisposed || !ReferenceEquals(_currentDocument, document)) return;
        if (opened.Start is { } start)
        {
            SyncWebLineSpacing(start);
            // A browser that does not start is reported by the load below.
            try
            {
                await StartWebEditorAsync(surface);
                if (_isDisposed || !ReferenceEquals(_currentDocument, document)) return;
                surface.ShowStart(start, WebEditorOptions());
                // The path above the text too: appearing later, it would push the text down.
                RefreshPageNavigation();
                await surface.PaintedAsync();
                if (_isDisposed || !ReferenceEquals(_currentDocument, document)) return;
                AttachWebEditor(surface);
            }
            catch (Exception error) when (error is not OutOfMemoryException) { CrashLog.Append("WebEditorStart", error); }
        }
        // Without a start to show, the window does not wait for the note.
        else _readyToShow.TrySetResult();
        try { result = await reading; }
        catch (Exception error)
        {
            CrashLog.Append("NoteEditorLoad", error);
            result = new(NoteContentStatus.Unreadable, null, "scribdoc-content");
        }
        if (_isDisposed || !ReferenceEquals(_currentDocument, document)) return;
        if (AcceptContent(document, result) is not { Document: { } doc })
        {
            _isWebEditorLoading = false;
            WebEditorSpare.ReleaseParking(surface);
            _readyToShow.TrySetResult();
            return;
        }
        _openingWebMedia = document.Images;
        SyncWebLineSpacing(doc);
        // Most long notes name no file; those are not searched for any.
        await LoadWebEditorAsync(doc, openingFields, opened.HasFiles);
        GC.KeepAlive(opened.Text);
    }

    /// <summary>What was read, when the editor can show it; otherwise the note is shown protected.</summary>
    private NoteContentResult? AcceptContent(NoteDocument document, NoteContentResult result)
    {
        if (result.Document is null)
        {
            // Old notes the converter cannot read exactly can still be opened with simplified formatting.
            if (string.IsNullOrEmpty(document.ContentFormat) && result.Status == NoteContentStatus.Unsupported && result.Reason != LegacyNoteConverter.PicturesReason)
                ShowProtectedDocument("WebEditorLegacySimplifiable", simplify: true);
            else
                ShowProtectedDocument(result.Status == NoteContentStatus.Unreadable ? "WebEditorContentUnreadable" : "WebEditorContentUnsupported");
            return null;
        }
        return result;
    }

    private void BeginWebEditorLoad(NoteDocument document, JsonObject doc, IReadOnlyList<NoteImageAttachment>? media)
    {
        _webDocumentWasLegacy = !ScribDoc.IsScribDoc(document);
        _pendingWebDocument = doc;
        _openingWebMedia = media ?? document.Images;
        EnterWebEditorSurface();
        _webEditor!.IsLongDocument = false;
        // A read-only note shown before in this editor hid the view.
        _webEditor!.Visibility = Visibility.Visible;
    }

    private void StartPendingWebEditorLoad()
    {
        if (_openingLongNote)
        {
            _webEditorLoad = OpenLongNoteAsync(_currentDocument!);
            return;
        }
        if (_protectedWebContent || _pendingWebDocument is not { } doc) return;
        _pendingWebDocument = null;
        SyncWebLineSpacing(doc);
        _webEditorLoad = LoadWebEditorAsync(doc);
    }

    private void EnterWebEditorSurface()
    {
        if (_webEditor is not null) return;
        // The spare view has its page loaded already, so only the note's text is left to load.
        _webEditor = WebEditorSpare.Take();
        _webEditor.SetBackground(WebEditorBackground());
        // Inside the rounded editor border: the view is a window and cannot be clipped to the
        // corners, so it stays clear of them. The page's padding restores the text inset.
        _webEditor.Margin = new Thickness(WebEditorInset);
        EditorSurface.SizeChanged += (_, e) => WebEditorSpare.PageSize = e.NewSize;
        _webEditor.DocumentChanged += OnWebEditorChanged;
        _webEditor.SnapshotAccepted += snapshot =>
        {
            if (snapshot.Version == 0 && _webContentBeforePictureConversion is not null) _webContentBaseline = snapshot.Content;
            OnWebEditorChanged(snapshot.Version);
            if (_noteAudioSource is { } source && !snapshot.Content.Contains("\"src\":\"" + source + "\"", StringComparison.Ordinal)) { _noteAudio?.Stop(); _noteAudioSource = null; }
        };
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
        _webEditor.FilesDropped += OnWebFilesDropped;
        _webEditor.Failed += OnEditorFailed;
        // The caret, wheel and scrollbar animations follow the motion setting as it changes.
        Animations.MotionPolicy.Changed += OnWebMotionChanged;
        LocalizationService.CultureChanged += OnWebCultureChanged;
        RecoveryPanel.Visibility = Visibility.Collapsed;
        // The view ignores WPF opacity and transforms, so the editor row stays still with the
        // heading when a tab comes forward, instead of half-following it.
        if (EditorSurface.Parent is Border editorBorder)
            ArrivalGroups.SetRole(editorBorder, ArrivalRole.Heading);
    }

    private static readonly TimeSpan SpareAfterOpening = TimeSpan.FromMilliseconds(600);
    private const double WebEditorInset = 5;
    private const double WebEditorTextLeft = 22.8;
    private const double WebEditorTextTop = 13.2;

    private async Task StartWebEditorAsync(WebEditorSurface surface)
    {
        await surface.InitializeAsync(WebEditorBackground()).WaitAsync(TimeSpan.FromSeconds(15));
        surface.SetBackground(WebEditorBackground());
    }

    /// <summary>The page comes into the window with its note drawn, so text and frame appear together.</summary>
    private void AttachWebEditor(WebEditorSurface surface)
    {
        if (surface.IsParked)
        {
            WebEditorSpare.ReleaseParking(surface);
            EditorSurface.Children.Add(surface);
            if (WindowMotion.IsCovered(GetDialogOwnerWindow())) _ = ((IWindowMotionParticipant)surface).FreezeAsync();
        }
        surface.SetActive(_workspaceActive || _workspaceOwner is null);
        _readyToShow.TrySetResult();
    }

    // Set once the note's text is in its place, or is not to be waited for.
    private readonly TaskCompletionSource _readyToShow = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public Task WorkspaceReady => _webEditorLoad is null ? Task.CompletedTask : _readyToShow.Task;

    /// <param name="openingFields">The window's fields when the note began to open, when that was earlier.</param>
    /// <param name="hasFiles">False only when <paramref name="doc"/> is known to name no picture or file.</param>
    private async Task LoadWebEditorAsync(JsonObject doc, string? openingFields = null, bool hasFiles = true)
    {
        var surface = _webEditor!;
        _isWebEditorLoading = true;
        _lastSeenWebVersion = 0;
        openingFields ??= GetEditorSnapshot();
        _webContentBeforePictureConversion = hasFiles && ScribDocImages.Nodes(doc).Any(n => ScribDoc.Text(n["attrs"]?["wrap"]) is "square" or "topBottom" or "inFront"
            && ScribDoc.Text(n["attrs"]?["positioning"]) == "canvas") ? _currentDocument?.Content : null;
        try
        {
            await StartWebEditorAsync(surface);
            if (_isDisposed) return;
            OpeningStage?.Invoke("browser initialized");
            var media = _openingWebMedia;
            if (media.Count > 0) surface.RetainMedia(doc);
            if (media.Count > 0) await Task.Run(() => ScribDocImages.Materialize(doc, media, WebEditorHost.MediaDirectory));
            var positions = _webDocumentWasLegacy ? new JsonArray((_currentDocument?.Images ?? []).Where(i => i.WrapMode != NoteImageWrapMode.Inline)
                .Select(i => (JsonNode)new JsonObject { ["id"] = i.Id.ToString(), ["x"] = i.Left, ["y"] = i.Top }).ToArray()) : null;
            var options = WebEditorOptions();
            _webOptionsPending = false;
            _webContentBaseline = (await surface.LoadAsync(doc, options, positions, hasFiles)).Content;
            OpeningStage?.Invoke("document baseline accepted");
            if (surface.IsParked) await surface.PaintedAsync();
            if (_isDisposed) return;
            AttachWebEditor(surface);
        }
        catch (Exception error)
        {
            if (!_isDisposed)
            {
                CrashLog.Append("WebEditorLoad", error);
                WebEditorSpare.ReleaseParking(surface);
                ShowEditorFailure("WebEditorStartFailed");
            }
        }
        finally
        {
            _isWebEditorLoading = false;
            _readyToShow.TrySetResult();
        }
        if (_isDisposed || _webEditorFailed) return;
        RefreshPageNavigation();
        if (_pendingBlock is { } block) NavigateToBlock(block);
        if (_webOptionsPending) PostWebEditorOptions();
        if (!_retryingEditor && GetEditorSnapshot() == openingFields) MarkCurrentStateSaved();
        else NotifyEdited();
        OnWebEditorChanged(surface.Version);
        // A long note takes long enough for its title to be typed meanwhile: that field keeps the keyboard.
        if (!_protectedWebContent && (_workspaceActive || _workspaceOwner is null)
            && !(_openingLongNote && RootGrid.IsKeyboardFocusWithin && Keyboard.FocusedElement is TextBoxBase))
            surface.Focus();
        OpeningStage?.Invoke("editor interactive");
        // The next spare view starts its own browser page: it waits until this window has settled.
        WebEditorSpare.Schedule(SpareAfterOpening);
    }

    /// <summary>The first explicitly spaced paragraph supplies the note's line spacing;
    /// a note without one keeps the preference.</summary>
    private void SyncWebLineSpacing(JsonObject doc)
    {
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
    }

    private Color WebEditorBackground()
        => (TryFindResource("NoteSurfaceBackground") as SolidColorBrush)?.Color ?? Colors.White;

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
        var foreground = ResourceColor("NoteSurfaceForeground", Colors.Black);
        var selection = ResourceColor("EditorSelectionBrush", Color.FromRgb(67, 92, 236));
        var actionForeground = ResourceColor("IconButtonForeground", foreground);
        var actionMaterial = Rendering.SurfaceMaterialPalette.Get(ResourceColor("ActionStripBackground", Color.FromRgb(228,232,242)),
            SurfaceMaterialKind.Neutral, TryFindResource("SurfaceMaterialIsDark") is true, actionForeground).Colors;
        var activeActionMaterial = Rendering.SurfaceMaterialPalette.Get(ResourceColor("EditorToolActiveBackground", Color.FromRgb(221,229,255)),
            SurfaceMaterialKind.Neutral, TryFindResource("SurfaceMaterialIsDark") is true, ResourceColor("EditorToolActiveForeground", selection)).Colors;
        return new JsonObject
        {
            ["noteId"] = _currentDocument?.Id.ToString(),
            ["audioVolume"] = AppSettingsService.Load().FlashcardAudioVolumePercent,
            ["fontFamily"] = GetPrimaryFontFamily(_editorFontFamily.Source),
            ["fontSize"] = _editorFontSize,
            ["indentSize"] = _indentSize,
            ["lastBulletStyle"] = WebListStyle(_lastBulletStyle),
            ["lastNumberStyle"] = WebListStyle(_lastNumberStyle),
            ["lineSpacingMultiplier"] = _lineSpacingMultiplier,
            ["fontLines"] = WebFontLines(PreferredFontFamilyOptions.Append(GetPrimaryFontFamily(_editorFontFamily.Source))),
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
                ["heading4"] = LocalizationService.GetString("BlockStyleHeading4"),
                ["heading5"] = LocalizationService.GetString("BlockStyleHeading5"),
                ["heading6"] = LocalizationService.GetString("BlockStyleHeading6"),
                ["bullet"] = LocalizationService.GetString("SlashBulletedList"),
                ["number"] = LocalizationService.GetString("SlashNumberedList"),
                ["check"] = LocalizationService.GetString("Checklist"),
                ["quote"] = LocalizationService.GetString("BlockStyleQuote"),
                ["code"] = LocalizationService.GetString("BlockStyleCode"),
                ["callout"] = LocalizationService.GetString("SlashCallout"),
                ["formula"] = LocalizationService.GetString("SlashFormula"),
                ["inlineFormula"] = LocalizationService.GetString("SlashInlineFormula"),
                ["calloutKind"] = LocalizationService.GetString("CalloutKindTip"),
                ["formulaEmpty"] = LocalizationService.GetString("FormulaEmpty"),
                ["formulaPlaceholder"] = LocalizationService.GetString("FormulaPlaceholder"),
                ["callout_note"] = LocalizationService.GetString("Callout_note"),
                ["callout_abstract"] = LocalizationService.GetString("Callout_abstract"),
                ["callout_info"] = LocalizationService.GetString("Callout_info"),
                ["callout_todo"] = LocalizationService.GetString("Callout_todo"),
                ["callout_tip"] = LocalizationService.GetString("Callout_tip"),
                ["callout_success"] = LocalizationService.GetString("Callout_success"),
                ["callout_question"] = LocalizationService.GetString("Callout_question"),
                ["callout_warning"] = LocalizationService.GetString("Callout_warning"),
                ["callout_failure"] = LocalizationService.GetString("Callout_failure"),
                ["callout_danger"] = LocalizationService.GetString("Callout_danger"),
                ["callout_bug"] = LocalizationService.GetString("Callout_bug"),
                ["callout_example"] = LocalizationService.GetString("Callout_example"),
                ["callout_quote"] = LocalizationService.GetString("Callout_quote"),
                ["divider"] = LocalizationService.GetString("SlashDivider"),
                ["link"] = LocalizationService.GetString("SlashLink"),
                ["toggle"] = LocalizationService.GetString("NoteToggleSection"),
                ["toggleHeading1"] = LocalizationService.GetString("NoteToggleHeading1"),
                ["toggleHeading2"] = LocalizationService.GetString("NoteToggleHeading2"),
                ["toggleHeading3"] = LocalizationService.GetString("NoteToggleHeading3"),
                ["columns"] = LocalizationService.GetString("NoteColumns"),
                ["blockOptions"] = LocalizationService.GetString("NoteBlockOptions"),
                ["attachment"] = LocalizationService.GetString("NoteAttachFile"),
                ["expandSection"] = LocalizationService.GetString("NoteExpandSection"),
                ["collapseSection"] = LocalizationService.GetString("NoteCollapseSection"),
                ["unwrapSection"] = LocalizationService.GetString("NoteRemoveSection"),
                ["sectionStyle"] = LocalizationService.GetString("NoteSectionStyle"),
                ["addColumn"] = LocalizationService.GetString("NoteAddColumn"),
                ["flattenColumns"] = LocalizationService.GetString("NoteStackColumns"),
                ["resizeColumns"] = LocalizationService.GetString("NoteResizeColumns"),
                ["resizeColumnLayout"] = LocalizationService.GetString("NoteResizeColumnLayout"),
                ["fitColumns"] = LocalizationService.GetString("NoteFitColumns"),
                ["moveColumnLeft"] = LocalizationService.GetString("NoteMoveColumnLeft"),
                ["moveColumnRight"] = LocalizationService.GetString("NoteMoveColumnRight"),
                ["removeColumn"] = LocalizationService.GetString("NoteRemoveColumn"),
                ["preview"] = LocalizationService.GetString("NotePreview"),
                ["saveCopy"] = LocalizationService.GetString("NoteSaveCopy"),
                ["openExternal"] = LocalizationService.GetString("NoteOpenExternal"),
                ["play"] = LocalizationService.GetString("NotePlay"),
                ["pause"] = LocalizationService.GetString("NotePause"),
                ["restart"] = LocalizationService.GetString("NoteRestart"),
                ["volume"] = LocalizationService.GetString("NoteVolume"),
                ["emoji"] = LocalizationService.GetString("NoteEmoji"),
                ["calloutImage"] = LocalizationService.GetString("NoteCalloutImage"),
                ["calloutTint"] = LocalizationService.GetString("NoteCalloutTint"),
                ["calloutTitleColor"] = LocalizationService.GetString("NoteCalloutTitleColor"),
                ["resetStyle"] = LocalizationService.GetString("NoteResetStyle"),
                ["previousPage"] = LocalizationService.GetString("NotePreviousPage"),
                ["nextPage"] = LocalizationService.GetString("NoteNextPage"),
                ["zoomOut"] = LocalizationService.GetString("NoteZoomOut"),
                ["zoomIn"] = LocalizationService.GetString("NoteZoomIn"),
                ["attachmentUnavailable"] = LocalizationService.GetString("NoteAttachmentUnavailable"),
                ["attachmentCannotPlay"] = LocalizationService.GetString("NoteAttachmentCannotPlay"),
            },
            // The font's own line, as WPF lays it out (Chromium rounds the font metrics apart).
            ["lineSpacing"] = _editorFontFamily.LineSpacing,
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
        if (_webEditor is null || _protectedWebContent || _webEditorFailed || _webEditor.IsDisposed)
        {
            _webOptionsPending = false;
            return;
        }
        if (_isLoadingDocument || _isWebEditorLoading)
        {
            _webOptionsPending = true;
            return;
        }
        _webOptionsPending = false;
        _webEditor.SetBackground(WebEditorBackground());
        _webEditor.Post(new JsonObject { ["type"] = HostMessage.Options, ["options"] = WebEditorOptions() });
    }

    private void OnWebCultureChanged(object? sender, EventArgs e) => PostWebEditorOptions();

    /// <summary>A newer page version is an edit, whether it arrives as a change report or
    /// inside a document snapshot (a hidden tab's report can trail its snapshot).</summary>
    private void OnWebEditorChanged(long version)
    {
        if (_isDisposed || _webEditorFailed || _protectedWebContent || _isWebEditorLoading || _isLoadingDocument || version <= _lastSeenWebVersion) return;
        _lastSeenWebVersion = version;
        _editorChangeVersion++;
        NotifyEdited();
        // Edits move the matches: the bar searches again shortly after.
        FindBar.DocumentChanged();
    }

    /// <summary>Brings the page's document into <see cref="WebEditorSurface.Mirror"/> before a
    /// synchronous save, close prompt or tab switch reads it. Always asks: the page's change
    /// report for the latest keystroke may still be on its way. The page answers through this
    /// thread's message loop, so the wait pumps it (as a modal dialog would) instead of blocking it.</summary>
    /// <param name="exact">False when the document the page reported by itself will do: a keystroke
    /// whose report is still on its way is an edit of its own, saved after it.</param>
    internal bool FlushWebEditor(bool exact = true)
    {
        if (_webEditorFailed) return false;
        if (_protectedWebContent) return true;
        if (!exact && !_isWebEditorLoading && _webEditor is { IsReady: true, Mirror: { } mirror } page && mirror.Version == page.Version) return true;
        if (_webEditor is null) return false;
        if (_isFlushingWebEditor) return false;
        _isFlushingWebEditor = true;
        try
        {
            // A prepared page can report content before the load continuation finishes.
            // Saving during opening waits for that baseline instead of rejecting a ready page.
            if (_webEditorLoad is { } load && !WaitForWebEditorTask(load, 15000)) return false;
            if (_protectedWebContent) return true;
            if (_webEditor is not { IsReady: true } surface) return false;
            return WaitForWebEditorTask(surface.FlushAsync(), WebEditorFlushTimeoutMs(surface));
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

    /// <summary>Persist confirmed page content together with the window's fields.</summary>
    private void SaveWebEditorDocument(NoteDocument document, bool exact)
    {
        if (!FlushWebEditor(exact)) throw new IOException(LocalizationService.GetString("WebEditorSnapshotUnavailable"));
        var snapshot = _protectedWebContent ? null : _webEditor?.Mirror;
        var newFontFamily = _protectedWebContent ? document.FontFamily : GetPrimaryFontFamily(_editorFontFamily.Source);
        var newFontSize = _protectedWebContent ? document.FontSize : _editorFontSize;
        var typographyChanged = document.FontFamily != newFontFamily || !document.FontSize.Equals(newFontSize);
        var (newContent, newFormat) = NoteContentSave.Resolve(document, snapshot?.Content, _webContentBaseline, _webDocumentWasLegacy, typographyChanged, _webContentBeforePictureConversion);
        var changed = NoteContentSave.Apply(document, newContent, newFormat, TitleTextBox.Text, ParseTags(TagsTextBox.Text), VersionsSince)
            || !string.Equals(document.FontFamily ?? string.Empty, newFontFamily, StringComparison.Ordinal)
            || !document.FontSize.Equals(newFontSize)
            || document.IndentSize is not double storedIndent || Math.Abs(storedIndent - _indentSize) >= 0.1;
        if (changed)
            document.LastModified = DateTime.Now;

        if (newFormat == ScribDoc.Format && snapshot is not null)
        {
            var files = snapshot.HasFiles ? ScribDoc.Parse(snapshot.Content) : null;
            document.Images = files is null ? [] : ScribDocImages.Attachments(files, WebEditorHost.MediaDirectory, layout: snapshot.PictureLayout);
            document.Attachments = files is null ? [] : ScribDocFiles.Attachments(files);
        }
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
        if (FindBar.HandleShortcut(name)) return;
        switch (name)
        {
            case "ctrl+v" or "shift+insert":
                PasteIntoWebEditor(null);
                break;
            case "ctrl+c" or "ctrl+insert":
                _ = CopyFromWebEditorAsync(cut: false);
                break;
            case "ctrl+x" or "shift+delete":
                _ = CopyFromWebEditorAsync(cut: true);
                break;
            case "ctrl+k:link" when !_protectedWebContent:
                _ = EditWebLinkAsync(existing: false);
                break;
        }
    }

    private void OnWebEditorMessage(JsonObject message)
    {
        switch (ScribDoc.Text(message["type"]))
        {
            case PageMessage.NoteAction: _ = HandleNoteActionAsync(message); break;
            case PageMessage.BlockLink when ScribDoc.Text(message["href"]) is { } href:
                try { Clipboard.SetText(href); } catch (System.Runtime.InteropServices.ExternalException error) { CrashLog.Append("CopyBlockLink", error); }
                break;
            case PageMessage.BlockMissing: ShowStatusIndicator(LocalizationService.GetString("NoteBlockMissing")); break;
            case PageMessage.Zoom when ScribDoc.Number(message["delta"]) is { } delta:
                _zoomLevel = Math.Round(_zoomLevel + Math.Sign(delta) * 0.1, 1);
                ApplyZoom();
                break;
            case PageMessage.FontLines when message["families"] is JsonArray families:
                _webEditor?.Post(new JsonObject
                {
                    ["type"] = HostMessage.Options,
                    ["options"] = new JsonObject { ["fontLines"] = WebFontLines(families.Select(family => ScribDoc.Text(family) ?? string.Empty)) }
                });
                break;
            case PageMessage.ImageAction:
                _ = WebPictureActionAsync(ScribDoc.Text(message["action"]) ?? "", ScribDoc.Text(message["id"]));
                break;
            case PageMessage.SlashLink:
                _ = EditWebLinkAsync(existing: false);
                break;
            case PageMessage.SpellCheck:
                _ = CheckWebSpellingAsync(message);
                break;
            case PageMessage.Invalid:
                CrashLog.Append("WebEditorContent", new InvalidDataException(ScribDoc.Text(message["error"]) ?? "Invalid editor content."));
                break;
            // The protocol lists keep both sides in step; this only happens if they were bypassed.
            case PageMessage.UnknownCommand:
                CrashLog.Append("WebEditorCommand", new InvalidOperationException("The editor page does not know the command " + ScribDoc.Text(message["name"]) + "."));
                break;
        }
    }

    /// <summary>Formatting buttons act on the page when the web editor shows the note.</summary>
    private void SendWebEditorCommand(string name, JsonObject? args = null)
    {
        if (_protectedWebContent || _webEditorFailed || _isWebEditorLoading && _webEditor?.KeepsCommands != true) return;
        _webEditor?.Command(name, args);
    }

    private bool WebStateFlag(string name) => ScribDoc.Flag(_webToolbarState?[name]) == true;

    /// <summary>Selection state drives formatting and contextual tool groups.</summary>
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
        // A selected picture has no text or list to act on: only its own tools show.
        EditorToolbarReveal.SetVisible(ClearFormattingSlot, WebStateFlag("hasFormatting") && WebSelectedPicture is null);
        // Named styles: the box shows the selection's style (none when it is mixed).
        StyleToolsGroup.Visibility = InsertDividerButton.Visibility = Visibility.Visible;
        SyncStyleBox(ScribDoc.Text(state["blockType"]));
        // The list buttons reflect the selection's lists.
        var hasList = WebStateFlag("hasList");
        var listStyle = ScribDoc.Text(state["listStyle"]);
        ListRemoveButton.IsEnabled = ListDecreaseIndentButton.IsEnabled = hasList;
        ListIncreaseIndentButton.IsEnabled = hasList && WebStateFlag("canIndent");
        EditorToolbarReveal.SetVisible(ListActionsSlot, hasList && WebSelectedPicture is null);
        UpdateSelectionToolsGroup();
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
            : GetPrimaryFontFamily(_editorFontFamily?.Source);
        var size = ScribDoc.Text(_webToolbarState?["fontSize"]) is { } css
            && double.TryParse(css.Replace("px", string.Empty, StringComparison.OrdinalIgnoreCase), System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out var parsed)
            ? NormalizeEditorFontSize(parsed)
            : NormalizeEditorFontSize(_editorFontSize);
        return new EditorTypographyState(family, size, WebStateFlag("mixedFontFamily"), WebStateFlag("mixedFontSize"));
    }

    /// <summary>In an empty note a font choice sets the note's own font, as before; otherwise it
    /// formats the selection (or is held at the caret for the next characters).</summary>
    private void ApplyWebFontFamily(string fontName)
    {
        if (WebStateFlag("docEmpty"))
        {
            _editorFontFamily = CreateEditorFontFamily(fontName);
            PostWebEditorOptions();
            NotifyEdited();
        }
        else
        {
            SendWebEditorCommand(EditorCommand.FontFamily, new JsonObject { ["value"] = GetPrimaryFontFamily(fontName) });
        }
        UpdateFontButtonText();
    }

    private void ApplyWebFontSize(double size)
    {
        if (WebStateFlag("docEmpty"))
        {
            _editorFontSize = size;
            PostWebEditorOptions();
            NotifyEdited();
        }
        else
        {
            SendWebEditorCommand(EditorCommand.FontSize, new JsonObject { ["value"] = size });
        }
        UpdateFontButtonText();
    }

    /// <summary>Text colour and highlight with the same colours the old editor applied
    /// (highlight translucent per theme); clearing returns to the theme's text and no highlight.</summary>
    private void ApplyWebSelectionColor(DependencyProperty property, Color? color)
    {
        var name = property == TextElement.BackgroundProperty ? EditorCommand.Highlight : EditorCommand.Color;
        var value = color is null ? null : (ResolveSelectionColorBrush(property, color) as SolidColorBrush)?.Color;
        SendWebEditorCommand(name, new JsonObject { ["value"] = value is { } css ? Css(css) : null });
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
            FontFamily = _editorFontFamily.Source, FontSize = _editorFontSize, IndentSize = _indentSize, Images = images?.ToList() ?? [] });
        if (_protectedWebContent || result.Document is null)
        {
            ShowStatusIndicator(LocalizationService.GetString("WebEditorUnsupportedReplacement"));
            return false;
        }
        _webEditor!.RetainMedia(result.Document);
        if (result.Media is not null || images is not null) ScribDocImages.Materialize(result.Document, result.Media ?? images!, WebEditorHost.MediaDirectory);
        SendWebEditorCommand(EditorCommand.ReplaceDocument, new JsonObject { ["doc"] = result.Document });
        return true;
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
        SendWebEditorCommand(EditorCommand.SetBlockType, new JsonObject { ["value"] = type });
    }

    private void InsertDividerButton_Click(object sender, RoutedEventArgs e) => SendWebEditorCommand(EditorCommand.InsertDivider);

    /// <summary>The link dialog for the web editor: a new link from the selected text (the full
    /// text, as the old editor's selection.Text), or the link at the caret, selected whole.</summary>
    private async Task EditWebLinkAsync(bool existing)
    {
        if (_webEditor is not { IsReady: true } surface) return;
        Uri? current = null;
        string text;
        if (existing)
        {
            var link = await surface.RequestAsync(HostMessage.SelectLink, new JsonObject());
            text = ScribDoc.Text(link["text"]) ?? string.Empty;
            if (ScribDoc.Text(link["href"]) is { Length: > 0 } href && Uri.TryCreate(href, UriKind.Absolute, out var uri)) current = uri;
        }
        else
        {
            text = ScribDoc.Text((await surface.RequestAsync(HostMessage.SelectionText, new JsonObject()))["text"]) ?? string.Empty;
        }
        var dialog = new Scriblucent.Views.InsertHyperlinkDialog(text, ResolveNoteLinkOptions(), current) { Owner = GetDialogOwnerWindow() };
        if (dialog.ShowDialog() == true && dialog.ResultUri is { } result)
            SendWebEditorCommand(EditorCommand.SetLink, new JsonObject { ["href"] = result.OriginalString, ["label"] = dialog.LinkText });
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
        Item("LinkRemove", () => SendWebEditorCommand(EditorCommand.RemoveLink));
    }

    private bool WebSpellingEnabled() => _isSpellCheckEnabled && !string.IsNullOrEmpty(AppSettingsService.Load().SpellCheckLanguageKey);

    private void ResetWebSpelling()
        => _webEditor?.Post(new JsonObject { ["type"] = HostMessage.SpellReset, ["enabled"] = WebSpellingEnabled() });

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
            ["type"] = HostMessage.SpellResults,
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
                    Item(suggestion, string.Empty, true, () => SendWebEditorCommand(EditorCommand.ReplaceRange, new JsonObject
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

                if (info["formula"] is JsonObject formula)
                {
                    Item(ScribDoc.Flag(formula["block"]) == true ? "FormulaToInline" : "FormulaToDisplay", string.Empty, ScribDoc.Flag(formula["canChange"]) == true,
                        () => SendWebEditorCommand(EditorCommand.SwitchFormula));
                    menu.Items.Add(new Separator());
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
                if (clipboard is not null && NoteTableData.TryReadGrid(clipboard, out _))
                    Item("TablePasteAsTable", string.Empty, true, PasteWebTable);
                menu.Items.Add(new Separator());
                Item("SelectAll", "Ctrl+A", true, () => SendWebEditorCommand(EditorCommand.SelectAll));
                menu.Items.Add(new Separator());
                Item("NoteCopyBlockLink", string.Empty, true, () => SendWebEditorCommand(EditorCommand.BlockLink));

                // The list items (NoteEditorWindow.Lists.cs), for the selection's lists.
                if (WebStateFlag("hasList"))
                {
                    menu.Items.Add(new Separator());
                    if (WebStateFlag("allChecklist"))
                        Item("ListToggleCheckbox", string.Empty, true, () => SendWebEditorCommand(EditorCommand.ToggleCheckbox));
                    if (WebStateFlag("numbered"))
                    {
                        Item("ListRestartNumbering", string.Empty, WebStateFlag("canRestart"), () => SendWebEditorCommand(EditorCommand.RestartNumbering));
                        Item("ListContinueNumbering", string.Empty, WebStateFlag("canContinue"), () => SendWebEditorCommand(EditorCommand.ContinueNumbering));
                        Item("ListSetStartingValue", string.Empty, ScribDoc.Integer(_webToolbarState?["currentNumber"]) is not null, ShowListStartingValue);
                    }
                    Item("ListRemove", string.Empty, true, () => SendWebEditorCommand(EditorCommand.RemoveList));
                }
                if (ScribDoc.Text(info["linkHref"]) is { Length: > 0 } linkHref)
                    AddWebLinkMenuItems(menu, linkHref);
            }
        }
        menu.Items.Add(new Separator());
        menu.Items.Add(BuildNoteInsertMenu());
        // The point is added to the style's own offsets, which take back its shadow margin.
        menu.HorizontalOffset += at.X;
        menu.VerticalOffset += at.Y;
        menu.Closed += (_, _) => _webEditor?.Focus();
        UiMotion.OpenContextMenu(menu, target ?? _webEditor, placement);
        menu.Focus();
    }

    /// <summary>The counter line from the page's last count (same rules as the old counter).</summary>
    private string WebEditorCounterText()
        => string.Format(LocalizationService.GetString("EditorCounterFormat"), _webCounts.Words, _webCounts.Characters, _webCounts.Lines);

}
