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
    private void MarkEditorContentChanged() { if (!_isLoadingDocument) { _editorChangeVersion++; NotifyEdited(); } }
    private void ThemeManager_ThemeChanged(object? sender, EventArgs e)
    {
        WindowThemeService.ApplyTheme(this, ThemeManager.CurrentTheme, rebuildFrame: true);
        PostWebEditorOptions(); UpdateRecoveryTheme(); UpdateEditorToolButtonStates();
    }
    private void NoteEditorWindow_Loaded(object sender, RoutedEventArgs e)
    {
        UiMotion.ConfigurePopupsForWindow(this);
    }
    private void ListRemoveButton_Click(object sender, RoutedEventArgs e) => SendWebEditorCommand(EditorCommand.RemoveList);
    private void ClearContent()
    {
        if (_protectedWebContent || _webEditorFailed) return;
        if (ModernDialog.ConfirmDanger(GetDialogOwnerWindow(), LocalizationService.GetString("ClearContentTitle"),
            LocalizationService.GetString("ClearContentPrompt"), LocalizationService.GetString("ClearContent")))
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
            Bar.TitleBox.Text = document.Title;
            Bar.SetTags(document.Tags);
            _indentSize = NormalizeIndentSize(document.IndentSize ?? settings.PreferredIndentSize);
            _isFullWidth = document.IsFullWidth;
            _lineSpacingMultiplier = NormalizeLineSpacingMultiplier(document.LineSpacing ?? settings.PreferredLineSpacing);
            _editorFontFamily = CreateEditorFontFamily(string.IsNullOrWhiteSpace(document.FontFamily) ? settings.PreferredFontFamily : document.FontFamily);
            _editorFontSize = NormalizeEditorFontSize(document.FontSize > 0 ? document.FontSize : settings.PreferredFontSize);
            SetFontPanelOpen(document.IsEditorFontPanelOpen ?? settings.IsEditorFontPanelOpen, animate: false, persist: false);
            Bar.ShowTags(document.IsEditorTagsPanelOpen ?? false, animate: false);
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
            NotifyEdited();
        }
    }

    private NoteDocument CreateExportNoteDocument(bool selfContained = true, bool flush = true)
    {
        if (_protectedWebContent && _currentDocument is { } original)
        {
            var copy = EditorHosting.Clone(original);
            copy.Title = Bar.TitleBox.Text; copy.Tags = [.. Bar.Tags]; copy.EditHistory = [];
            return copy;
        }
        if (flush && !FlushWebEditor() || _webEditor?.Mirror is not { } snapshot)
            throw new IOException(LocalizationService.GetString("WebEditorSnapshotUnavailable"));
        return new NoteDocument
        {
            Title = Bar.TitleBox.Text,
            Tags = [.. Bar.Tags],
            Content = snapshot.Content,
            ContentFormat = ScribDoc.Format,
            FontFamily = GetPrimaryFontFamily(_editorFontFamily.Source),
            FontSize = _editorFontSize,
            IndentSize = _indentSize,
            Images = ScribDocImages.Attachments(ScribDoc.Parse(snapshot.Content), WebEditorHost.MediaDirectory, selfContained: selfContained, layout: snapshot.PictureLayout),
            Attachments = ScribDocFiles.Attachments(ScribDoc.Parse(snapshot.Content)),
            IsFullWidth = _isFullWidth,
            LineSpacing = _currentDocument?.LineSpacing,
            IsEditorFontPanelOpen = _isFontPanelOpen,
            IsEditorTagsPanelOpen = Bar.AreTagsOpen,
            PreviewLayoutWidth = _currentDocument?.PreviewLayoutWidth,
            CreatedAt = _currentDocument?.CreatedAt ?? DateTime.UtcNow,
            LastModified = DateTime.Now
        };
    }

    private const string InternalNoteLinkScheme = "scriblucent-note";

    private const int DefaultInsertedTableRows = 3;

    private const int DefaultInsertedTableColumns = 3;

}
