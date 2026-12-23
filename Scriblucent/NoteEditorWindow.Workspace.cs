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
    public bool WorkspaceCanSave => !_isLoadingDocument && !_webEditorFailed && (WebEditorDocumentReady || _protectedWebContent && !_isWebEditorLoading);
    /// <summary>When the editing began whose first state the History keeps (UTC); null keeps each.</summary>
    internal DateTime? VersionsSince { get; set; }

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
    public NoteDocument CaptureWorkspaceDocument(bool exact = true)
    {
        var fingerprint = GetWorkspaceCaptureFingerprint();
        if (_workspaceInactiveSnapshot is not null && _workspaceCaptureFingerprint == fingerprint)
        {
            // A keystroke's version report may still be in flight when a save is clicked.
            if (!FlushWebEditor(exact)) throw new System.IO.IOException(LocalizationService.GetString("WebEditorSnapshotUnavailable"));
            fingerprint = GetWorkspaceCaptureFingerprint();
            if (_workspaceCaptureFingerprint == fingerprint)
                return EditorHosting.Clone(_workspaceInactiveSnapshot);
        }
        SaveToDocument(_currentDocument!, exact);
        _workspaceInactiveSnapshot = EditorHosting.Clone(_currentDocument!);
        _workspaceCaptureFingerprint = GetWorkspaceCaptureFingerprint();
        return EditorHosting.Clone(_workspaceInactiveSnapshot);
    }
    private string GetWorkspaceCaptureFingerprint() => GetEditorSnapshot() + "|" + _currentDocument?.AiReviewNoticeDismissed;
    public Action CaptureSaved() => Saved.Capture();
    public void CommitWorkspaceEdits(bool exact = false)
    {
        EditorHosting.CommitBindings(RootGrid);
        // A note still opening has not been typed into; one whose page fails keeps what it reported.
        if (exact && WebEditorDocumentReady) FlushWebEditor();
    }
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
    }
    public void DisposeWorkspaceEditor()
    {
        DisposeHostedEditor();
        _workspaceSave = null;
        _workspaceOwner = null;
        Close();
    }
}
