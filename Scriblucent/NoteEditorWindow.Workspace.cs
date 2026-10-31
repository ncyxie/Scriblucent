using System;
using System.Windows;
using Scriblucent.Services;
using Scriblucent.Localization;
using Scriblucent.Models;

namespace Scriblucent;

public partial class NoteEditorWindow
{
    private Window? _workspaceOwner;
    private Func<bool>? _workspaceSave;
    private bool _workspaceActive;
    private NoteDocument? _workspaceInactiveSnapshot;
    private string? _workspaceCaptureFingerprint;
    public event Action? WorkspaceStateChanged;
    public string WorkspaceTitle => TitleTextBox.Text.Trim();
    public bool WorkspaceDirty => HasUnsavedChanges();
    public bool WorkspaceAutoSaveEligible => !_isLoadingDocument && _activeAiGenerationCount == 0 && !_floatingImages.HasActiveGestures && HasContentChanged();

    public FrameworkElement AttachToWorkspace(Window owner, Func<bool> save, Action close)
    {
        _workspaceOwner = owner;
        _workspaceSave = save;
        StopAutoSaveTimer();
        EnableTabMode();
        CloseRequested += _ => close();
        var root = (FrameworkElement)DetachEditorContentForHosting()!;
        root.DataContext = DataContext;
        root.Resources.MergedDictionaries.Add(Resources);
        if (NameScope.GetNameScope(this) is { } names) NameScope.SetNameScope(root, names);
        return root;
    }
    internal NoteDocument CaptureExportDocument(NoteDocument baseline)
    {
        CommitWorkspaceEdits();
        var snapshot = EditorHosting.Clone(baseline);
        SaveToDocument(snapshot);
        if (!UsesWebEditor && !_protectedWebContent)
            snapshot.Images = _floatingImages.BuildSelfContainedAttachments().ToList();
        snapshot.SearchablePreview = null;
        return snapshot;
    }
    public NoteDocument CaptureWorkspaceDocument()
    {
        var fingerprint = GetWorkspaceCaptureFingerprint();
        if (_workspaceInactiveSnapshot is not null && _workspaceCaptureFingerprint == fingerprint)
        {
            // A keystroke's version report may still be in flight when a save is clicked.
            if (!FlushWebEditor()) throw new System.IO.IOException(LocalizationService.GetString("WebEditorSnapshotUnavailable"));
            fingerprint = GetWorkspaceCaptureFingerprint();
            if (_workspaceCaptureFingerprint == fingerprint)
                return EditorHosting.Clone(_workspaceInactiveSnapshot);
        }
        _allowCloseWithoutPrompt = false;
        SaveToDocument(_currentDocument!);
        _workspaceInactiveSnapshot = EditorHosting.Clone(_currentDocument!);
        _workspaceCaptureFingerprint = GetWorkspaceCaptureFingerprint();
        return EditorHosting.Clone(_workspaceInactiveSnapshot);
    }
    private string GetWorkspaceCaptureFingerprint() => GetEditorSnapshot() + "|" + _isTagsPanelOpen + "|" + _currentDocument?.AiReviewNoticeDismissed;
    public void MarkWorkspaceSaved()
    {
        MarkCurrentStateSaved();
        ShowAutoSaveIndicator();
    }
    public void CommitWorkspaceEdits() => EditorHosting.CommitBindings(RootGrid);
    public bool ConfirmWorkspaceClose() => ConfirmCloseIfNeeded();
    public void SetWorkspaceActive(bool active)
    {
        if (_workspaceActive == active) return;
        if (!active && UsesWebEditor)
        {
            // The browser retains its document and undo state while unmounted. Unlike WPF,
            // it needs no mounted-flow snapshot: saving still flushes the exact current state.
            // Never block a tab change on a browser round trip, including an opening tab.
            _workspaceInactiveSnapshot = null;
            _workspaceCaptureFingerprint = null;
        }
        else if (!active)
        {
            if (!FlushWebEditor())
            {
                // Keep the live document, not an older retained snapshot, for the next save.
                _workspaceInactiveSnapshot = null;
                _workspaceCaptureFingerprint = null;
                _workspaceActive = false;
                _webEditor?.SetActive(false);
                ReportWorkspaceSaveFailure();
                return;
            }
            CommitWorkspaceEdits();
            // Capture while still mounted. Autosave can persist this retained snapshot without
            // asking an unloaded RichTextBox/wrap engine to measure its invisible document.
            try
            {
                _workspaceInactiveSnapshot = HasContentChanged() ? CaptureWorkspaceDocument() : EditorHosting.Clone(_currentDocument!);
            }
            catch (System.IO.IOException error)
            {
                _workspaceInactiveSnapshot = null;
                _workspaceCaptureFingerprint = null;
                CrashLog.Append("WebEditorTabCapture", error);
                ReportWorkspaceSaveFailure();
            }
        }
        _workspaceActive = active;
        _webEditor?.SetActive(active);
        if (active) UpdateEditedIndicator();
    }
    public void DisposeWorkspaceEditor()
    {
        DisposeHostedEditor();
        _workspaceSave = null;
        _workspaceOwner = null;
        _allowCloseWithoutPrompt = true;
        Scriblucent.Animations.WindowContentEnterHelper.AllowImmediateClose(this);
        Close();
    }
}
