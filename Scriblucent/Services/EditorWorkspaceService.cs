using System.Windows;
using System.Windows.Threading;
using Scriblucent.Models;
using Scriblucent.ViewModels;
using Scriblucent.Views;
using Scriblucent.Library;
using Scriblucent.Localization;

namespace Scriblucent.Services;

/// <summary>One non-modal document workspace per dashboard; typed editors retain their state.</summary>
public sealed class EditorWorkspaceService
{
    private readonly Window _owner;
    private readonly MainViewModel _viewModel;
    private readonly Action<Guid> _openNote;
    private MainViewModel ViewModel => _viewModel;
    private EditorWorkspaceWindow? _window;
    public EditorWorkspaceService(MainWindow owner)
        : this(owner, (MainViewModel)owner.DataContext, id => owner.OpenNoteById((MainViewModel)owner.DataContext, id)) { }
    internal EditorWorkspaceService(Window owner, MainViewModel viewModel, Action<Guid>? openNote = null)
    {
        _owner = owner;
        _viewModel = viewModel;
        _openNote = openNote ?? (_ => { });
    }
    public async void ShowPageNavigator(Guid? revealNoteId = null)
    {
        ViewModel.EnsureEditorStoreLoaded(EditorDocumentKind.Note);
        var window=EnsureWindow(); Present(window);
        while (!ViewModel.IsNotesDashboardReady && !ViewModel.NotesEditorLoadFailed && !window.IsCloseApproved) await Task.Delay(30);
        if (!window.IsCloseApproved && !ViewModel.NotesEditorLoadFailed) window.ShowPageNavigator(revealNoteId);
    }
    public EditorWorkspaceWindow? Window => _window;

    /// <summary>Saves what the open documents hold, and waits for it; false when one could not be saved.</summary>
    internal bool SaveOpen() => _window is not { } window || window.Sessions.ToArray().All(window.SaveNow);

    internal DocumentExportSnapshot CaptureExportSnapshot(EditorDocumentKey key)
    {
        _owner.Dispatcher.VerifyAccess();
        object saved = ViewModel.LibraryOf(key.Kind) is { } library ? library.Items.First(item => item.Document.Id == key.Id).Document
            : ViewModel.Notes.First(note => note.Document.Id == key.Id).Document;
        var editor = _window?.Sessions.FirstOrDefault(session => session.Key == key)?.Editor;
        return CaptureExportSnapshot(saved, editor);
    }

    internal async Task<IReadOnlyList<DocumentExportSnapshot>> CaptureExportSnapshotsAsync(IReadOnlyList<EditorDocumentKey> keys, CancellationToken token)
    {
        _owner.Dispatcher.VerifyAccess(); token.ThrowIfCancellationRequested();
        var wanted = keys.ToHashSet(); var kinds = keys.Select(key => key.Kind).ToHashSet();
        var sources = new Dictionary<EditorDocumentKey, object>();
        void Add(EditorDocumentKind kind, Guid id, object document)
        { var key = new EditorDocumentKey(kind, id); if (wanted.Contains(key)) sources[key] = document; }
        // Index once: exporting a large selection must not rescan the library for each ID.
        if (kinds.Contains(EditorDocumentKind.Note)) foreach (var item in ViewModel.Notes) Add(EditorDocumentKind.Note, item.Document.Id, item.Document);
        foreach (var library in ViewModel.Libraries)
            if (kinds.Contains(library.Kind)) foreach (var item in library.Items) Add(library.Kind, item.Document.Id, item.Document);
        var editors = _window?.Sessions.ToDictionary(session => session.Key, session => session.Editor) ?? new();
        var snapshots = new List<DocumentExportSnapshot>(keys.Count);
        var slice = System.Diagnostics.Stopwatch.StartNew();
        foreach (var key in keys)
        {
            token.ThrowIfCancellationRequested();
            if (!sources.TryGetValue(key, out var saved)) throw new InvalidOperationException(LocalizationService.GetString("SelectionExportEmpty"));
            snapshots.Add(CaptureExportSnapshot(saved, editors.GetValueOrDefault(key)));
            if (slice.ElapsedMilliseconds >= 4) { await Dispatcher.Yield(DispatcherPriority.Background); slice.Restart(); }
        }
        token.ThrowIfCancellationRequested(); return snapshots;
    }

    private DocumentExportSnapshot CaptureExportSnapshot(object saved, IHostedDocumentEditor? editor)
    {
        editor?.CommitWorkspaceEdits();
        object document = editor switch
        {
            NoteEditorWindow note => note.CaptureExportDocument((NoteDocument)saved),
            FlashcardsPreviewWindow cards => cards.ToDocument((FlashcardSetDocument)saved),
            QuizPreviewWindow quiz => quiz.ToDocument((QuizDocument)saved),
            MindMapPreviewWindow map => map.CaptureExportDocument((MindMapDocument)saved),
            _ => saved
        };
        return DocumentExportSnapshot.Capture(document) with { NoteMediaDirectory = ViewModel.NotesMediaPath };
    }

    /// <summary>A quiz as its open tab holds it, which saves over what the library has, and what to call when its attempts changed; null when it is not open.</summary>
    internal (QuizDocument Quiz, Action Changed)? OpenQuiz(Guid id)
        => (_window?.Sessions.FirstOrDefault(session => session.Key == new EditorDocumentKey(EditorDocumentKind.Quiz, id))?.Editor as QuizPreviewWindow)?.Taken;

    internal string CurrentTitle(EditorDocumentKey key, string fallback) => _window?.Sessions.FirstOrDefault(session => session.Key == key)?.Editor.WorkspaceTitle ?? fallback;
    internal void ApplyRenamedTitles(EditorDocumentKind kind, IReadOnlyList<RenameChange> changes)
    {
        if (_window is null) return;
        var names = changes.ToDictionary(change => change.Id, change => change.After);
        foreach (var session in _window.Sessions.Where(session => session.Key.Kind == kind && names.ContainsKey(session.Key.Id)))
        {
            var clean = !session.Editor.WorkspaceDirty;
            var title = (System.Windows.Controls.TextBox)session.Content.FindName("TitleTextBox");
            title.Text = names[session.Key.Id]; title.GetBindingExpression(System.Windows.Controls.TextBox.TextProperty)?.UpdateSource();
            // A clean editor has no other changes to acknowledge. Dirty editors keep every
            // pending edit and their save marker; renaming never implicitly saves their content.
            if (clean) session.Editor.CaptureSaved()();
        }
    }

    private static readonly TimeSpan LongestWaitForContent = TimeSpan.FromMilliseconds(400);

    private EditorWorkspaceWindow EnsureWindow()
    {
        if (_window is not null && !_window.IsCloseApproved) return _window;
        var window = new EditorWorkspaceWindow { Owner = _owner, DataContext = ViewModel };
        window.CreateRequested += kind => Create(kind);
        window.Closed += (_, _) => { if (ReferenceEquals(_window, window)) _window = null; _owner.Activate(); };
        _window = window;
        ViewModel.EditorRemovalGuard = keys => _window?.PrepareDocumentRemoval(keys) ?? true;
        return window;
    }

    /// <summary>An open document comes to the front; asked for behind, it stays where it is.</summary>
    private bool AlreadyOpen(EditorWorkspaceWindow window, EditorDocumentKey key, bool background)
    {
        if (background ? !window.Sessions.Any(session => session.Key == key) : !window.FocusDocument(key)) return false;
        Present(window, background);
        return true;
    }

    private async void Present(EditorWorkspaceWindow window, bool background = false)
    {
        if (background && window.IsVisible) return;
        if (!window.IsVisible)
        {
            // Windows animates the opening from what the window shows at first, so the note comes first.
            await Task.WhenAny(window.ContentReady, Task.Delay(LongestWaitForContent));
            if (window.IsCloseApproved) return;
            window.Show();
        }
        if (window.WindowState == WindowState.Minimized) window.WindowState = WindowState.Normal;
        window.Activate();
    }

    public void OpenNote(NoteCardViewModel note)
    {
        NoteEditorWindow.OpeningStage?.Invoke("workspace opening");
        if (note.Document.Id == Guid.Empty) note.Document.Id = Guid.NewGuid();
        var window = EnsureWindow();
        NoteEditorWindow.OpeningStage?.Invoke("workspace shell ready");
        window.OpenOrFocusNote(note, ViewModel);
        NoteEditorWindow.OpeningStage?.Invoke("workspace session ready");
        Present(window);
        NoteEditorWindow.OpeningStage?.Invoke("workspace presented");
    }

    /// <summary>A note in a new tab behind the one in front (the window shown if it was not).</summary>
    public void OpenNoteInBackground(NoteCardViewModel note)
    {
        if (note.Document.Id == Guid.Empty) note.Document.Id = Guid.NewGuid();
        var window = EnsureWindow();
        window.OpenOrFocusNote(note, ViewModel, background: true);
        Present(window, background: true);
    }

    public void OpenFlashcards(FlashcardSetDocument document, bool draft = false, bool background = false)
    {
        if (document.Id == Guid.Empty) document.Id = Guid.NewGuid();
        ViewModel.EnsureEditorStoreLoaded(EditorDocumentKind.Flashcards);
        var window = EnsureWindow();
        var key = new EditorDocumentKey(EditorDocumentKind.Flashcards, document.Id);
        if (AlreadyOpen(window, key, background)) return;
        var working = EditorHosting.Clone(document);
        var editor = new FlashcardsPreviewWindow(working.Cards,
            NoteLinks(),
            working.AiModelDisplayName, working.Title, working.Tags, working.SetNames, working.StudySession,
            working.SourceNoteId, working.FlipDelayMilliseconds,
            working.StudyDueCardsOnly, isTagsPanelOpen: working.IsEditorTagsPanelOpen,
            aiReviewNoticeDismissed: working.AiReviewNoticeDismissed);
        editor.AiReviewNoticeDismissedPersistRequested += (_, _) => KeepReviewNoticeDismissed(ViewModel.FlashcardSets, key.Id);
        editor.Log = (ViewModel.StudyLog, key.Id);
        Open(window, key, editor, draft, background, () => editor.ToDocument(ViewModel.FlashcardSets.Find(key.Id)?.Document ?? working));
    }

    public void OpenQuiz(QuizDocument document, bool draft = false, bool background = false)
    {
        if (document.Id == Guid.Empty) document.Id = Guid.NewGuid();
        ViewModel.EnsureEditorStoreLoaded(EditorDocumentKind.Quiz);
        var window = EnsureWindow();
        var key = new EditorDocumentKey(EditorDocumentKind.Quiz, document.Id);
        if (AlreadyOpen(window, key, background)) return;
        var working = EditorHosting.Clone(document);
        Action? save = null;
        var editor = new QuizPreviewWindow(working, NoteLinks(), working.AiModelDisplayName, working.Title,
            requestImmediateSave: () => save?.Invoke());
        editor.AiReviewNoticeDismissedPersistRequested += (_, _) => KeepReviewNoticeDismissed(ViewModel.Quizzes, key.Id);
        save = Open(window, key, editor, draft, background, () => editor.ToDocument(ViewModel.Quizzes.Find(key.Id)?.Document ?? working));
    }

    public void OpenMindMap(MindMapDocument document, bool draft = false, bool background = false)
    {
        if (document.Id == Guid.Empty) document.Id = Guid.NewGuid();
        ViewModel.EnsureEditorStoreLoaded(EditorDocumentKind.MindMap);
        var window = EnsureWindow();
        var key = new EditorDocumentKey(EditorDocumentKind.MindMap, document.Id);
        if (AlreadyOpen(window, key, background)) return;
        var working = EditorHosting.Clone(document);
        var editor = new MindMapPreviewWindow(working.Root,
            NoteLinks(),
            working.AiModelDisplayName, working.Title, working.Tags, working.LayoutMode, working.UseManualPositions,
            working.SourceNoteId,
            isTagsPanelOpen: working.IsEditorTagsPanelOpen, aiReviewNoticeDismissed: working.AiReviewNoticeDismissed);
        editor.AiReviewNoticeDismissedPersistRequested += (_, _) => KeepReviewNoticeDismissed(ViewModel.MindMaps, key.Id);
        Open(window, key, editor, draft, background, () => editor.CaptureExportDocument(ViewModel.MindMaps.Find(key.Id)?.Document ?? working));
    }

    /// <summary>A new set, opened in front at once, that AI fills from a note.</summary>
    internal void MakeSet(AI.StudyKind kind, AI.AiModel model, Guid note, string title, List<string> tags, string text)
    {
        var run = new AI.StudyRun(kind, model, note, Guid.NewGuid(), text);
        switch (kind)
        {
            case AI.StudyKind.Cards: OpenFlashcards(new FlashcardSetDocument { Id = run.Set, Title = title, Tags = tags, SourceNoteId = note }); break;
            case AI.StudyKind.Quiz: OpenQuiz(new QuizDocument { Id = run.Set, Title = title, Tags = tags, SourceNoteId = note }); break;
            default: OpenMindMap(new MindMapDocument { Id = run.Set, Title = title, Tags = tags, SourceNoteId = note, LayoutMode = "Downward", Root = new MindMapNode { Text = title } }); break;
        }
        ((Controls.IStudySetEditor)_window!.Sessions.First(session => session.Key == KeyOf(run)).Editor).Fill(run);
    }

    private static EditorDocumentKey KeyOf(AI.StudyRun run)
        => new(run.Kind switch { AI.StudyKind.Cards => EditorDocumentKind.Flashcards, AI.StudyKind.Quiz => EditorDocumentKind.Quiz, _ => EditorDocumentKind.MindMap }, run.Set);

    /// <summary>The set a run made: its tab, or the set from the library when that was closed.</summary>
    internal void ShowSet(AI.StudyRun run)
    {
        if (_window?.FocusDocument(KeyOf(run)) == true) Present(_window);
        else OpenItem(ViewModel.LibraryOf(KeyOf(run).Kind)!.Find(run.Set));
    }

    private Controls.NoteLinks NoteLinks() => new(
        id => ViewModel.Notes.FirstOrDefault(note => note.Document.Id == id)?.Document.Title,
        (id, place) => { _openNote(id); if (place is not null) OpenNote(id)?.NavigateToPlace(place); },
        (owner, linked) => Views.PageSearchDialog.ChooseNote(ViewModel, owner, linked),
        id => OpenNote(id) is { } open ? open.NoteAsMarkdown() : StoredNote(id) is { } note ? WebEditor.NoteContentReader.Markdown(note) : null,
        id => StoredNote(id) is not { } note ? null : OpenNote(id) is { } open
            ? (open.WorkspaceDirty ? default : note.LastModified, () => Task.FromResult<string?>(open.NoteAsMarkdown()))
            : (note.LastModified, () => WebEditor.NoteContentReader.MarkdownAsync(note)),
        id => StoredNote(id) is not { } note ? null : (OpenNote(id)?.NoteAsShown() ?? WebEditor.NoteContentReader.Read(note).Document) is { } page ? new(note, page) : null);

    private NoteEditorWindow? OpenNote(Guid id)
        => _window?.Sessions.FirstOrDefault(session => session.Key == new EditorDocumentKey(EditorDocumentKind.Note, id))?.Editor as NoteEditorWindow;

    private NoteDocument? StoredNote(Guid id) => ViewModel.Notes.FirstOrDefault(note => note.Document.Id == id)?.Document;

    /// <summary>The note that AI wrote it, closed in the editor, stays closed: at once, whatever else is unsaved there.</summary>
    private static void KeepReviewNoticeDismissed(IDocumentLibrary library, Guid id)
    {
        if (library.Find(id) is not { } saved) return;
        saved.Document.AiReviewNoticeDismissed = true;
        saved.Document.LastModified = DateTime.Now;
        library.Save();
        saved.NotifyChanged();
    }

    /// <summary>No change of the person's own: nothing is marked as edited. A set not saved yet takes it along then.</summary>
    private static void KeepNoteSeen(IDocumentLibrary library, Guid id, NoteSeen? seen)
    {
        if (library.Find(id) is not { } saved || saved.Document.NoteSeen == seen) return;
        saved.Document.NoteSeen = seen;
        library.Save();
    }

    /// <param name="document">What the editor holds, in a document of its own: where it stands (its group,
    /// its pin, its reminders) is read from the library, so that what the dashboard changed survives.</param>
    /// <returns>Saves it at once.</returns>
    private Action Open(EditorWorkspaceWindow window, EditorDocumentKey key, IHostedDocumentEditor editor, bool draft, bool background, Func<ILibraryDocument> document)
    {
        var library = ViewModel.LibraryOf(key.Kind)!;
        var news = ((Controls.IStudySetEditor)editor).News;
        news.Begin(library.Find(key.Id)?.Document.NoteSeen);
        news.Kept += seen => KeepNoteSeen(library, key.Id, seen);
        EditorSession? session = null;
        void Save(Action<bool>? done) { if (session is not null) window.StartSave(session, manual: true, done); }
        var content = editor.AttachToWorkspace(window, Save, () => window.CloseDocument(key));
        session = new EditorSession
        {
            Key = key, Editor = editor, Content = content, IsDraft = draft, LibraryReady = () => library.IsReady || library.LoadFailed,
            Save = (_, done) =>
            {
                var mark = session!.Capture();
                var held = document();
                held.NoteSeen = news.Seen;
                library.CommitFromEditor(held, saved => { if (saved) mark(); done(saved); }, session.OpenedAt);
            }
        };
        editor.OpenHistory = () => ShowHistory(window, library, session);
        ((Controls.IStudySetEditor)editor).Line.Set = news.Set = key.Id;
        window.AddSession(session, background: background);
        Present(window, background);
        return () => Save(null);
    }

    /// <summary>The versions of flashcards, a quiz or a mind map. The one chosen takes the place of what
    /// is open, which becomes a version itself.</summary>
    private void ShowHistory(EditorWorkspaceWindow window, IDocumentLibrary library, EditorSession session)
    {
        var id = session.Key.Id;
        // What was typed last belongs to the versions too.
        if (session.IsDirty && !window.SaveSession(session, manual: true)) return;
        if (EditHistoryWindow.Choose(window, library.Versions(id), version => Task.Run(() => library.Describe(version)), session.OpenedAt) is not { } version) return;
        var saved = false;
        library.BringBack(id, version, result => saved = result);
        library.FinishSaving(TimeSpan.FromSeconds(10));
        if (saved) window.Replace(session.Key, () => OpenItem(library.Find(id)));
        else ModernDialog.ShowError(window, LocalizationService.GetString("Error"), LocalizationService.GetString("VersionUnreadable"));
    }

    /// <summary>Any document of the library, as a dashboard (or the side panel) holds it.</summary>
    internal void OpenItem(object? item, bool background = false)
    {
        switch (item)
        {
            case NoteCardViewModel note when background: OpenNoteInBackground(note); break;
            case NoteCardViewModel note: OpenNote(note); break;
            case FlashcardSetViewModel set: OpenFlashcards(set.Document, background: background); break;
            case QuizViewModel quiz: OpenQuiz(quiz.Document, background: background); break;
            case MindMapViewModel map: OpenMindMap(map.Document, background: background); break;
        }
    }

    /// <param name="group">The group it is to be saved in.</param>
    public void Create(EditorDocumentKind kind, Guid? group = null)
    {
        switch (kind)
        {
            case EditorDocumentKind.Note:
                CreateNoteAndOpen(group);
                break;
            case EditorDocumentKind.Flashcards:
                var cards = NewDocumentDefaults.Flashcards(); cards.GroupId = group; OpenFlashcards(cards);
                break;
            case EditorDocumentKind.Quiz:
                var quiz = NewDocumentDefaults.Quiz(); quiz.GroupId = group; OpenQuiz(quiz);
                break;
            case EditorDocumentKind.MindMap:
                var map = NewDocumentDefaults.MindMap(); map.GroupId = group; OpenMindMap(map);
                break;
        }
    }

    private async void CreateNoteAndOpen(Guid? group)
    {
        // Startup can still be loading Notes while another dashboard/editor is already usable.
        // Creating before that read finishes could lose the new row when the library is applied.
        var window = EnsureWindow();
        var loaded = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var cancelled = false;
        void CheckLoaded()
        {
            if (ViewModel.NotesEditorLoadFailed) loaded.TrySetResult(false);
            else if (ViewModel.IsNotesDashboardReady) loaded.TrySetResult(true);
        }
        System.ComponentModel.PropertyChangedEventHandler changed = (_, _) => CheckLoaded();
        EventHandler closed = (_, _) => { cancelled = true; loaded.TrySetResult(false); };
        ViewModel.PropertyChanged += changed;
        _owner.Closed += closed;
        window.Closed += closed;
        try
        {
            ViewModel.EnsureEditorStoreLoaded(EditorDocumentKind.Note);
            CheckLoaded();
            if (!await loaded.Task)
            {
                if (!cancelled) ModernDialog.ShowError(window.IsVisible ? window : _owner, LocalizationService.GetString("NotesLoadFailedTitle"),
                    LocalizationService.GetString("WorkspaceCreateNoteFailed"));
                return;
            }
            if (!cancelled && !window.IsCloseApproved) OpenNote(ViewModel.CreateNoteForEditor(group));
        }
        catch (Exception exception)
        {
            if (!cancelled && !window.IsCloseApproved)
                ModernDialog.ShowError(window.IsVisible ? window : _owner, LocalizationService.GetString("Error"), exception.Message);
        }
        finally
        {
            ViewModel.PropertyChanged -= changed;
            _owner.Closed -= closed;
            window.Closed -= closed;
        }
    }
}
