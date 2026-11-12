using System.IO;
using System.Windows;
using System.Windows.Media;
using Scriblucent.Animations;
using Scriblucent.Localization;
using Scriblucent.Models;
using Scriblucent.Services;
using Scriblucent.Services.WebEditor;

namespace Scriblucent;

public partial class NoteEditorWindow
{
    private FontFamily _editorFontFamily = CreateEditorFontFamily(DefaultEditorFontFamily);
    private double _editorFontSize = 14;
    private void UpdateCounter() => CounterText.Text = WebEditorCounterText();
    private void ScheduleSpellCheck() { if (!_isDisposed) ResetWebSpelling(); }
    private void ApplyEditorTextLayout() { PostWebEditorOptions(); UpdateEditorToolButtonStates(); }
    private void MarkEditorContentChanged() { if (!_isLoadingDocument) { _editorChangeVersion++; UpdateEditedIndicator(); } }
    private void ThemeManager_ThemeChanged(object? sender, EventArgs e)
    {
        WindowThemeService.ApplyTheme(this, ThemeManager.CurrentTheme, rebuildFrame: true);
        PostWebEditorOptions(); UpdateRecoveryTheme(); UpdateEditorToolButtonStates();
    }
    private void NoteEditorWindow_Loaded(object sender, RoutedEventArgs e)
    {
        UiMotion.ConfigurePopupsForWindow(this);
        if (!_isHostedInTab && ReferenceEquals(sender, this) && !_windowMotionRegistered)
        {
            WindowContentEnterHelper.AnimateOnLoaded(this, beforeFinalClose: PerformEditorCloseCleanup);
            _windowMotionRegistered = true;
        }
    }
    private void ListRemoveButton_Click(object sender, RoutedEventArgs e) => SendWebEditorCommand(EditorCommand.RemoveList);
    private void ClearContentButton_Click(object sender, RoutedEventArgs e)
    {
        if (_protectedWebContent || _webEditorFailed) return;
        if (ModernDialog.Show(GetDialogOwnerWindow(), LocalizationService.GetString("ClearContentTitle"),
            LocalizationService.GetString("ClearContentPrompt"), ModernDialogTone.Danger,
            LocalizationService.GetString("ClearContent"), LocalizationService.GetString("Cancel")) == ModernDialogResult.Primary)
            SendWebEditorCommand(EditorCommand.ReplaceDocument, new System.Text.Json.Nodes.JsonObject { ["doc"] = null });
    }

    public void LoadFromDocument(NoteDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        _noteAudio?.Stop(); _noteAudioSource = null;
        OpeningStage?.Invoke("native document load");
        _isLoadingDocument = true;
        _currentDocument = document;
        try
        {
            _sessionIgnoredWords.Clear();
            FindBar.ClearHighlights();
            var settings = AppSettingsService.Load();
            TitleTextBox.Text = document.Title;
            TagsTextBox.Text = string.Join(", ", document.Tags.Where(t => !string.IsNullOrWhiteSpace(t)).Select(t => t.Trim()));
            _indentSize = NormalizeIndentSize(document.IndentSize ?? settings.PreferredIndentSize);
            _isWordWrapEnabled = document.IsWordWrapEnabled ?? settings.IsEditorWordWrapEnabled;
            _lineSpacingMultiplier = NormalizeLineSpacingMultiplier(settings.PreferredLineSpacing);
            _editorFontFamily = CreateEditorFontFamily(string.IsNullOrWhiteSpace(document.FontFamily) ? settings.PreferredFontFamily : document.FontFamily);
            _editorFontSize = NormalizeEditorFontSize(document.FontSize > 0 ? document.FontSize : settings.PreferredFontSize);
            SyncIndentSizeSelectorFromPreference();
            SyncLineSpacingSelectorFromPreference();
            SetFontPanelOpen(document.IsEditorFontPanelOpen ?? settings.IsEditorFontPanelOpen, animate: false, persist: false);
            SetTagsPanelOpen(document.IsEditorTagsPanelOpen ?? false, animate: false, persist: false);
            ApplyAiReviewNoticeVisibility();
            SyncFontSelectorsFromSelection();
            UpdateFontButtonText();
            TryBeginWebEditorLoad(document);
            MarkCurrentStateSaved();
            StartPendingWebEditorLoad();
            OpeningStage?.Invoke("native document ready");
        }
        catch (Exception error)
        {
            CrashLog.Append("NoteEditorLoad", error);
            ShowProtectedDocument("WebEditorContentUnreadable");
        }
        finally
        {
            _isLoadingDocument = false;
            UpdateEditedIndicator();
        }
    }

    private NoteDocument CreateExportNoteDocument(bool selfContained = true, bool flush = true)
    {
        if (_protectedWebContent && _currentDocument is { } original)
        {
            var copy = EditorHosting.Clone(original);
            copy.Title = TitleTextBox.Text; copy.Tags = ParseTags(TagsTextBox.Text); copy.EditHistory = [];
            return copy;
        }
        if (flush && !FlushWebEditor() || _webEditor?.Mirror is not { } snapshot)
            throw new IOException(LocalizationService.GetString("WebEditorSnapshotUnavailable"));
        return new NoteDocument
        {
            Title = TitleTextBox.Text,
            Tags = ParseTags(TagsTextBox.Text),
            Content = snapshot.Content,
            ContentFormat = ScribDoc.Format,
            FontFamily = GetPrimaryFontFamily(_editorFontFamily.Source),
            FontSize = _editorFontSize,
            IndentSize = _indentSize,
            Images = ScribDocImages.Attachments(ScribDoc.Parse(snapshot.Content), WebEditorHost.MediaDirectory, selfContained: selfContained, layout: snapshot.PictureLayout),
            Attachments = ScribDocFiles.Attachments(ScribDoc.Parse(snapshot.Content)),
            IsWordWrapEnabled = _isWordWrapEnabled,
            IsEditorFontPanelOpen = _isFontPanelOpen,
            IsEditorTagsPanelOpen = _isTagsPanelOpen,
            PreviewLayoutWidth = _currentDocument?.PreviewLayoutWidth,
            CreatedAt = _currentDocument?.CreatedAt ?? DateTime.UtcNow,
            LastModified = DateTime.Now
        };
    }

    private const string InternalNoteLinkScheme = "scriblucent-note";

    private const int DefaultInsertedTableRows = 3;

    private const int DefaultInsertedTableColumns = 3;

}
