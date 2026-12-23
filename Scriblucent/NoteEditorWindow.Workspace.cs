using System;
using System.Windows;
using Scriblucent.Services;
using Scriblucent.Localization;
using Scriblucent.Models;

namespace Scriblucent;

public partial class NoteEditorWindow
{
    private Window? _workspaceOwner;
    private Action<Action<bool>?>? _workspaceSave;
    private bool _workspaceActive;
    private NoteDocument? _workspaceInactiveSnapshot;
    private string? _workspaceCaptureFingerprint;
    public event Action? WorkspaceStateChanged;
    public string WorkspaceTitle => TitleTextBox.Text.Trim();
    public bool WorkspaceDirty => HasUnsavedChanges();
    public bool WorkspaceAutoSaveEligible => !_isLoadingDocument && !_webEditorFailed && _activeAiGenerationCount == 0 && HasContentChanged();

    public FrameworkElement AttachToWorkspace(Window owner, Action<Action<bool>?> save, Action close)
    {
        _workspaceOwner = owner;
        _workspaceSave = save;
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
        SaveToDocument(_currentDocument!);
        _workspaceInactiveSnapshot = EditorHosting.Clone(_currentDocument!);
        _workspaceCaptureFingerprint = GetWorkspaceCaptureFingerprint();
        return EditorHosting.Clone(_workspaceInactiveSnapshot);
    }
    private string GetWorkspaceCaptureFingerprint() => GetEditorSnapshot() + "|" + _isTagsPanelOpen + "|" + _currentDocument?.AiReviewNoticeDismissed;
    public Action CaptureSaved()
    {
        var (snapshot, tagsPanelOpen) = (GetEditorSnapshot(), _isTagsPanelOpen);
        return () =>
        {
            _lastSavedSnapshot = snapshot;
            _lastSavedTagsPanelOpen = tagsPanelOpen;
            UpdateEditedIndicator();
            ShowAutoSaveIndicator();
        };
    }
    public void CommitWorkspaceEdits() => EditorHosting.CommitBindings(RootGrid);
    public void SetWorkspaceActive(bool active)
    {
        if (_workspaceActive == active) return;
        if (!active)
        {
            // The browser retains its document and undo state while unmounted. Unlike WPF,
            // it needs no mounted-flow snapshot: saving still flushes the exact current state.
            // Never block a tab change on a browser round trip, including an opening tab.
            _workspaceInactiveSnapshot = null;
            _workspaceCaptureFingerprint = null;
        }
        _workspaceActive = active;
        if (!active) _noteAudio?.Stop();
        _webEditor?.SetActive(active);
        if (active) UpdateEditedIndicator();
    }
    public void DisposeWorkspaceEditor()
    {
        DisposeHostedEditor();
        _workspaceSave = null;
        _workspaceOwner = null;
        Close();
    }
}
