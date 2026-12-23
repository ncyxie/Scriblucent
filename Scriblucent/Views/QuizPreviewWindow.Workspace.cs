using System;
using System.Windows;
using Scriblucent.Services;

namespace Scriblucent.Views;

public partial class QuizPreviewWindow
{
    private Window? _workspaceOwner;
    private Action<Action<bool>?>? _workspaceSave;
    private Action? _workspaceClose;
    private bool _workspaceDisposed;
    private Window WorkspaceOwner => _workspaceOwner ?? this;
    public string WorkspaceTitle => EditorTitle;
    private static readonly Library.QuizKind Kind = new();
    private SavedState Saved => field ??= new(() => Kind.State(ToDocument()) + _isTagsPanelOpen);
    public bool WorkspaceDirty => !_isInitializing && Saved.Differs;
    public bool WorkspaceCanSave => true;
    public Action CaptureSaved() => Saved.Capture();
    public event Action? WorkspaceStateChanged;

    public FrameworkElement AttachToWorkspace(Window owner, Action<Action<bool>?> save, Action close)
    {
        _workspaceOwner = owner;
        _workspaceSave = save;
        _workspaceClose = close;
        var root = EditorHosting.Detach(this, owner);
        root.PreviewKeyDown += QuizPreviewWindow_PreviewKeyDown;

        return root;
    }
    public void CommitWorkspaceEdits(bool exact = false) => EditorHosting.CommitBindings(ContentRoot);
    public void SetWorkspaceActive(bool active)
    {
        if (!active && ShellWindowChrome.IsFullscreenSuspended(WorkspaceOwner))
            ShellWindowChrome.ResumeFromFullscreen(WorkspaceOwner);

    }
    public void DisposeWorkspaceEditor()
    {
        if (_workspaceDisposed) return;
        _workspaceDisposed = true;
        if (WorkspaceOwner is not EditorWorkspaceWindow { IsCloseApproved: true }
            && ShellWindowChrome.IsFullscreenSuspended(WorkspaceOwner))
            ShellWindowChrome.ResumeFromFullscreen(WorkspaceOwner);
        _workspaceSave = null;
        _workspaceClose = null;
        foreach (var question in _questions) DetachQuestionChangeTracking(question);
        _questions.CollectionChanged -= Questions_CollectionChanged;

        Close(); // Unshown controller has no content/motion root; Closed releases its subscriptions.
        _workspaceOwner = null;
    }
}
