using System;
using System.Windows;
using Scriblucent.Services;
using Scriblucent.Animations;

namespace Scriblucent.Views;

public partial class FlashcardsPreviewWindow
{
    private Window? _workspaceOwner;
    private Action<Action<bool>?>? _workspaceSave;
    private Action? _workspaceClose;
    private bool _workspaceDisposed;
    private bool _workspacePausedCompletion;
    private Window WorkspaceOwner => _workspaceOwner ?? this;
    public string WorkspaceTitle => EditorTitle;
    private static readonly Library.FlashcardKind Kind = new();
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
        root.PreviewKeyDown += FlashcardsPreviewWindow_PreviewKeyDown;

        return root;
    }
    public void CommitWorkspaceEdits(bool exact = false) => EditorHosting.CommitBindings(ContentRoot);
    public void SetWorkspaceActive(bool active)
    {
        if (!active && ShellWindowChrome.IsFullscreenSuspended(WorkspaceOwner))
            ShellWindowChrome.ResumeFromFullscreen(WorkspaceOwner);
        if (!active)
        {
            CloseFlashcardHint();
            _audioPlayer?.Stop();
            _workspacePausedCompletion |= _studyCompletionTimer is not null;
            CancelStudyCompletionTimer();
            StudyCelebration.Stop(CelebrationOverlay);
        }
        else
        {
            UpdateStudyModeFullscreenButton();
            if (_workspacePausedCompletion && _isStudyMode && _studyCompletionDialogShown) ShowStudyCompletionDialog();
            _workspacePausedCompletion = false;
        }
    }
    public void DisposeWorkspaceEditor()
    {
        if (_workspaceDisposed) return;
        CloseFlashcardHint();
        _workspaceDisposed = true;
        FlashcardsItemsControl.ReleaseScrollTiles();
        foreach (var item in _items)
            Scriblucent.Rendering.SkiaCardTileCache.Forget(item, Scriblucent.Rendering.SkiaTileRenderers.FlashcardGridCard);
        if (WorkspaceOwner is not EditorWorkspaceWindow { IsCloseApproved: true }
            && ShellWindowChrome.IsFullscreenSuspended(WorkspaceOwner))
            ShellWindowChrome.ResumeFromFullscreen(WorkspaceOwner);
        _audioPlayer?.Stop();
        CancelStudyCompletionTimer();
        StudyCelebration.Stop(CelebrationOverlay);
        _workspaceSave = null;
        _workspaceClose = null;
        _searchFilterDebounceTimer?.Stop();
        Close(); // Unshown controller has no content/motion root; Closed releases its subscriptions.
        _workspaceOwner = null;
    }
}
