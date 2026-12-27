using System;
using System.Windows;
using Scriblucent.Services;

namespace Scriblucent.Views;

public partial class QuizPreviewWindow
{
    private Window? _workspaceOwner;
    private bool _workspaceDisposed;
    private Window WorkspaceOwner => _workspaceOwner ?? this;
    public string WorkspaceTitle => EditorTitle;
    private static readonly Library.QuizKind Kind = new();
    private SavedState Saved => field ??= new(() => Kind.State(ToDocument()) + Bar.AreTagsOpen);
    public bool WorkspaceDirty => !_isInitializing && Saved.Differs;
    public bool WorkspaceCanSave => true;
    public Action CaptureSaved() => Saved.Capture();
    public event Action? WorkspaceStateChanged;

    public FrameworkElement AttachToWorkspace(Window owner, Action<Action<bool>?> save, Action close)
    {
        _workspaceOwner = owner;
        return EditorHosting.Detach(this, owner);
    }
    public void WorkspaceKeyDown(System.Windows.Input.KeyEventArgs e) => QuizPreviewWindow_PreviewKeyDown(this, e);
    public void CommitWorkspaceEdits(bool exact = false)
    {
        EditorHosting.CommitBindings(ContentRoot);
        KeepProgress();
    }
    public void SetWorkspaceActive(bool active)
    {
        if (!active && ShellWindowChrome.IsFullscreenSuspended(WorkspaceOwner))
            ShellWindowChrome.ResumeFromFullscreen(WorkspaceOwner);
        _note?.SetActive(active);
        if (active) Bar.News.Check();
    }
    public void DisposeWorkspaceEditor()
    {
        if (_workspaceDisposed) return;
        _workspaceDisposed = true;
        Bar.Ai.Leave();
        Bar.News.Leave();
        _note?.Leave();
        if (WorkspaceOwner is not EditorWorkspaceWindow { IsCloseApproved: true }
            && ShellWindowChrome.IsFullscreenSuspended(WorkspaceOwner))
            ShellWindowChrome.ResumeFromFullscreen(WorkspaceOwner);
        _taking?.Stop();
        foreach (var question in _questions) DetachQuestionChangeTracking(question);
        _questions.CollectionChanged -= Questions_CollectionChanged;

        Close(); // Unshown controller has no content/motion root; Closed releases its subscriptions.
        _workspaceOwner = null;
    }
}
