using System.IO;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using Scriblucent.Controls;
using Scriblucent.Localization;
using Scriblucent.Models;
using Scriblucent.Services;
using Scriblucent.Services.WebEditor;

namespace Scriblucent;

public partial class NoteEditorWindow
{
    private bool _webEditorFailed;
    private bool _retryingEditor;
    private NoteOutputSnapshot? _recoverySnapshot;
    private bool _recoveryDirty;

    private void SetContentToolsEnabled(bool enabled)
    {
        FormattingToolbarRow.IsEnabled = StructureToolbarRow.IsEnabled = enabled;
        FontToolsGroup.IsEnabled = TextToolsGroup.IsEnabled = SpacingToolsGroup.IsEnabled = enabled;
        ListCreationToolsGroup.IsEnabled = IndentStepToolsGroup.IsEnabled = enabled;
        ClearContentButton.IsEnabled = enabled;
    }

    private void ShowProtectedDocument(string message, bool simplify = false)
    {
        _protectedWebContent = true;
        ShowRecovery(message, retry: false, simplify);
    }

    /// <summary>Opens a read-only old note with the formatting the editor cannot hold left out.
    /// Like any old note, it is stored as it was until it is edited.</summary>
    private void SimplifyNote_Click(object sender, RoutedEventArgs e)
    {
        if (!_protectedWebContent || _currentDocument is not { } note) return;
        var result = LegacyNoteConverter.Convert(note, simplify: true);
        if (result.Document is not { } doc)
        {
            RecoveryMessage.Text = LocalizationService.GetString("WebEditorSimplifyFailed");
            SimplifyNoteButton.Visibility = Visibility.Collapsed;
            return;
        }
        _protectedWebContent = false;
        _webDocumentSimplified = true;
        RecoveryPanel.Visibility = Visibility.Collapsed;
        RecoveryPreview.Content = null;
        SetContentToolsEnabled(true);
        BeginWebEditorLoad(note, doc, result.Media);
        StartPendingWebEditorLoad();
    }

    private void OnEditorFailed(bool unresponsive)
    {
        if (!_isDisposed) ShowEditorFailure(unresponsive ? "WebEditorUnresponsive" : "WebEditorProcessFailed");
    }

    private void ShowEditorFailure(string message)
    {
        if (_webEditorFailed || _isDisposed) return;
        _recoveryDirty = (_retryingEditor && _recoveryDirty) || HasUnsavedChanges();
        var mirror = _webEditor?.Mirror;
        var unconfirmed = mirror is not null && _webEditor!.Version > mirror.Version;
        if (mirror is not null && _currentDocument is { } current)
        {
            _recoverySnapshot?.Dispose();
            var note = EditorHosting.Clone(current);
            note.Content = mirror.Content; note.ContentFormat = ScribDoc.Format;
            note.Title = TitleTextBox.Text; note.Tags = ParseTags(TagsTextBox.Text);
            note.FontFamily = GetPrimaryFontFamily(_editorFontFamily.Source); note.FontSize = _editorFontSize;
            _recoverySnapshot = new NoteOutputSnapshot(note, WebEditorOptions(), WebEditorHost.MediaDirectory, mirror.PictureLayout);
        }
        _webEditorFailed = true;
        _webOutputCancellation?.Cancel();
        ShowRecovery(message, retry: true);
        if (unconfirmed || _recoveryDirty) RecoveryMessage.Text += "\n" + LocalizationService.GetString("WebEditorUnconfirmedChanges");
        ReportWorkspaceSaveFailure();
    }

    private void ShowRecovery(string message, bool retry, bool simplify = false)
    {
        if (_webEditor is not null) _webEditor.Visibility = Visibility.Collapsed;
        RecoveryMessage.Text = LocalizationService.GetString(message);
        RetryEditorButton.Visibility = retry ? Visibility.Visible : Visibility.Collapsed;
        SimplifyNoteButton.Visibility = simplify ? Visibility.Visible : Visibility.Collapsed;
        RecoveryPanel.Visibility = Visibility.Visible;
        SetContentToolsEnabled(false);
        RecoveryPreview.Content = null;
        var note = _recoverySnapshot?.Note ?? _currentDocument;
        if (note is null) return;
        if (ScribDoc.IsLong(note))
        {
            _ = PreviewLongNoteAsync(note.Content);
            return;
        }
        try
        {
            FlowDocument? flow = null;
            var read = NoteContentReader.Read(note);
            if (read.Document is { } doc)
                flow = ScribDocFlowBuilder.BuildPortable(doc, WebEditorHost.MediaDirectory, _editorFontFamily, _editorFontSize, _lineSpacingMultiplier, _indentSize);
            else if (string.IsNullOrEmpty(note.ContentFormat) && LegacyNoteConverter.TryDecode(note.Content, out var bytes, out var encoding))
                flow = LegacyNoteConverter.Load(bytes, encoding, string.IsNullOrWhiteSpace(note.FontFamily) ? "Calibri" : note.FontFamily, note.FontSize);
            if (flow is not null) ShowRecoveryText(flow);
        }
        catch (Exception error) when (error is not OutOfMemoryException) { CrashLog.Append("NoteRecoveryPreview", error); }
    }

    private FlowDocumentScrollViewer ShowRecoveryText(FlowDocument flow)
    {
        var viewer = new FlowDocumentScrollViewer { Document = flow, IsToolBarVisible = false, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        Behaviors.RoundedClipBehavior.SetCornerRadius(viewer, (CornerRadius)FindResource("Radius.Control"));
        Behaviors.RoundedClipBehavior.SetIsEnabled(viewer, true);
        viewer.AddHandler(Hyperlink.RequestNavigateEvent, new System.Windows.Navigation.RequestNavigateEventHandler((_, e) => { e.Handled = true; OnWebEditorLink(e.Uri.OriginalString); }));
        RecoveryPreview.Content = viewer;
        UpdateRecoveryTheme();
        return viewer;
    }

    /// <summary>A long note's text is read on another thread and laid out as far as it is scrolled:
    /// all of it at once would stop the window for seconds, just when the editor has failed. What is
    /// done to the whole text (select all or to its end, find, print) gets the whole of it first.</summary>
    private async Task PreviewLongNoteAsync(string content)
    {
        try
        {
            var flow = new FlowDocument { FontFamily = _editorFontFamily, FontSize = _editorFontSize };
            var viewer = ShowRecoveryText(flow);
            var parts = await Task.Run(() => ScribDoc.TryParse(content, out var doc) ? ScribDocFlowBuilder.PortableParts(doc!) : []);
            // Retrying, another failure or another note puts something else there.
            if (_isDisposed || !ReferenceEquals(RecoveryPreview.Content, viewer)) return;
            var shown = 0;
            void Add(int count)
            {
                for (var end = Math.Min(parts.Count, shown + count); shown < end; shown++)
                    ScribDocFlowBuilder.AddPart(flow, parts[shown], WebEditorHost.MediaDirectory, _editorFontFamily, _editorFontSize, _lineSpacingMultiplier, _indentSize);
            }
            // Added text makes the scrolled area taller, which comes here again until enough is ahead.
            viewer.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler((_, e) =>
            {
                if (e.ExtentHeight - e.VerticalOffset - e.ViewportHeight < 2 * e.ViewportHeight) Add(2);
            }));
            CommandManager.AddPreviewExecutedHandler(viewer, (_, e) =>
            {
                if (e.Command == ApplicationCommands.SelectAll || e.Command == EditingCommands.SelectToDocumentEnd
                    || e.Command == ApplicationCommands.Find || e.Command == ApplicationCommands.Print) Add(parts.Count);
            });
            Add(2);
        }
        catch (Exception error) when (error is not OutOfMemoryException) { CrashLog.Append("NoteRecoveryPreview", error); }
    }

    private void UpdateRecoveryTheme()
    {
        if (RecoveryPreview.Content is FlowDocumentScrollViewer viewer)
        {
            viewer.Background = Brushes.Transparent;
            viewer.Document.Foreground = TryFindResource("NoteSurfaceForeground") as Brush ?? Brushes.Black;
            viewer.Document.PagePadding = new Thickness(6);
        }
    }

    private async void RetryEditor_Click(object sender, RoutedEventArgs e)
    {
        if (_retryingEditor || !_webEditorFailed || _currentDocument is null) return;
        _retryingEditor = true;
        _recoveryDirty |= HasUnsavedChanges();
        RetryEditorButton.IsEnabled = false;
        try
        {
            var note = _recoverySnapshot?.Note ?? _currentDocument;
            var read = _webDocumentSimplified && !ScribDoc.IsScribDoc(note) ? LegacyNoteConverter.Convert(note, simplify: true)
                : ScribDoc.IsLong(note) ? await Task.Run(() => NoteContentReader.Read(note)) : NoteContentReader.Read(note);
            if (_isDisposed || read.Document is not { } doc) return;
            if (_webEditor is { } old)
            {
                WebEditorSpare.ReleaseParking(old);
                EditorSurface.Children.Remove(old);
                old.Dispose();
                _webEditor = null;
                Animations.MotionPolicy.Changed -= OnWebMotionChanged;
            }
            _webEditorFailed = false;
            _webToolbarState = null;
            _openingWebMedia = read.Media ?? note.Images;
            _webDocumentWasLegacy = !ScribDoc.IsScribDoc(note);
            EnterWebEditorSurface();
            _webEditor!.IsLongDocument = ScribDoc.IsLong(note);
            SyncWebLineSpacing(doc);
            _webEditorLoad = LoadWebEditorAsync(doc);
            await _webEditorLoad;
            if (_webEditorFailed || _isDisposed) return;
            RecoveryPanel.Visibility = Visibility.Collapsed;
            RecoveryPreview.Content = null;
            SetContentToolsEnabled(true);
            if (_recoveryDirty) { _editorChangeVersion++; UpdateEditedIndicator(); }
            _recoverySnapshot?.Dispose(); _recoverySnapshot = null;
        }
        catch (Exception error) { CrashLog.Append("NoteEditorRetry", error); ShowEditorFailure("WebEditorStartFailed"); }
        finally { _retryingEditor = false; RetryEditorButton.IsEnabled = true; }
    }

    private async void ExportRecovery_Click(object sender, RoutedEventArgs e)
    {
        if (_currentDocument is null || !TryChooseExportPath("ExportNotePackageDialogFilter", ".scribnote", out var path)) return;
        try
        {
            var note = EditorHosting.Clone(_recoverySnapshot?.Note ?? _currentDocument);
            note.Title = TitleTextBox.Text; note.Tags = ParseTags(TagsTextBox.Text);
            await Task.Run(() => NoteFileService.SaveNotePackage(path, note, WebEditorHost.MediaDirectory));
            ShowStatusIndicator(LocalizationService.GetString("ExportComplete"));
        }
        catch (Exception error) { CrashLog.Append("NoteRecoveryExport", error); ShowStatusIndicator(LocalizationService.GetString("ExportError")); }
    }
}
