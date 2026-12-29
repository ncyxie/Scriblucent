using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows.Threading;
using Scriblucent.Services;

namespace Scriblucent.Library;

/// <summary>Its file: read once, a piece at a time so that the screen stays alive, and written whole.</summary>
public partial class DocumentLibrary<TDocument, TItem>
{
    private static readonly JsonSerializerOptions StoreOptions = new() { WriteIndented = false };

    private CancellationTokenSource? _loading;
    private protected bool _asked, _loaded, _stopped, _retrying;

    /// <summary>Asked for, and not all in yet: it must not be saved over, nor told of change by change.</summary>
    private protected bool Reading => _asked && !_loaded;

    public bool IsReady { get; private set; }
    public bool LoadFailed { get; private set; }
    public bool ShowsLoadFailure => LoadFailed && !_retrying;

    // ---- Reading ---------------------------------------------------------------------------------------

    public void Load()
    {
        if (_asked) return;
        _asked = true;
        _loading?.Cancel();
        var run = _loading = new CancellationTokenSource();
        if (_stopped) run.Cancel();
        var screen = Dispatcher.CurrentDispatcher;
        var folder = _host.LibraryFolder;
        Task.Run(() => ReadFile(folder), run.Token).ContinueWith(read => TakeLoaded(read, run, screen), TaskScheduler.Default);
    }

    private protected virtual LibraryFile<TDocument>? ReadFile(string folder) => LibraryFiles.Read(_kind, folder);

    public void RetryLoad()
    {
        if (!LoadFailed || _retrying) return;
        _retrying = true;
        _asked = false;
        Load();
    }

    /// <summary>The window is closing: nothing more is taken in.</summary>
    public void StopLoading()
    {
        _stopped = true;
        _loading?.Cancel();
        _loading = null;
    }

    private void TakeLoaded(Task<LibraryFile<TDocument>?> read, CancellationTokenSource run, Dispatcher screen)
    {
        _ = read.Exception; // Seen even when its window has closed.
        if (screen.HasShutdownStarted) { run.Dispose(); return; }
        screen.BeginInvoke(new Action(async () =>
        {
            bool Current() => !_stopped && !run.IsCancellationRequested && ReferenceEquals(_loading, run);
            try
            {
                if (!Current()) return;
                // It stays failed, and is not saved, until all of it is in.
                await Show(read.GetAwaiter().GetResult(), run.Token);
                if (!Current()) return;
                LoadFailed = _retrying = false;
                MarkReady();
            }
            catch (OperationCanceledException) when (run.IsCancellationRequested) { }
            catch (Exception error)
            {
                if (Current()) Fail(error);
            }
            finally
            {
                if (ReferenceEquals(_loading, run)) _loading = null;
                run.Dispose();
            }
        }), DispatcherPriority.Background);
    }

    private async Task Show(LibraryFile<TDocument>? file, CancellationToken stop)
    {
        _order.Set(file?.Order);
        var folder = _host.LibraryFolder;
        var made = await Task.Run(() =>
        {
            // Still this load's alone: making the cards and tidying touch no screen.
            TItem[] Make(IEnumerable<TDocument> documents, Action<TDocument>? mark = null) => documents.Where(document => document is not null).Select(document =>
            {
                stop.ThrowIfCancellationRequested();
                _kind.Migrate(document);
                _kind.Tidy(document);
                mark?.Invoke(document);
                return _kind.CreateItem(document);
            }).ToArray();

            // No file at all: a new library, which may have something to begin with.
            var starter = file is null ? _kind.Starter() : null;
            // An old file may keep deleted ones among the others.
            var listed = (file?.Items ?? (starter is null ? [] : [starter])).Where(document => document is not null).ToLookup(document => document.IsDeleted);
            var items = Make(listed[false]
                .OrderByDescending(document => document.IsPinned).ThenByDescending(document => document.LastModified)
                .ThenBy(document => document.Title, StringComparer.CurrentCultureIgnoreCase));
            var trash = Make([.. listed[true], .. file?.Trash ?? []], document => { document.IsDeleted = true; document.DeletedAt ??= DateTime.UtcNow; });
            var oldest = DateTime.UtcNow.AddDays(-LibraryFiles.TrashDays);
            var kept = trash.Where(item => item.Document.DeletedAt >= oldest).ToArray();
            var mended = _kind.Mend([.. items.Concat(kept).Select(item => item.Document)]);
            var versions = ReadVersions(_kind, folder, items.Concat(kept).Select(item => item.Document.Id).ToHashSet());
            return (Items: items, Trash: kept, Changed: kept.Length < trash.Length || mended || starter is not null, Versions: versions, Files: FilesNamed(_kind, items.Concat(kept), versions));
        }, stop);

        await Step(stop, () =>
        {
            LoadFailed = false;
            if (file?.Groups is { } groups)
            {
                _groupData.Clear();
                foreach (var group in groups) _groupData[group.GroupId] = group;
            }
            _items.ReplaceAll(made.Items);
            _trash.ReplaceAll(made.Trash);
            _versions = made.Versions;
        });
        await Step(stop, () =>
        {
            DropSmallGroups();
            RebuildGroups();
        });
        await Step(stop, () =>
        {
            _host.NotifyTrashChanged();
            RefreshTags();
            NotifyChanged();
            _host.RefreshCalendarScheduledNotes();
        });
        await Step(stop, () =>
        {
            _loaded = true;
            if (made.Changed || file is { Migrated: true }) Save(); else Writer.Loaded();
            // No library where one was expected: what it named may still be wanted when it comes back.
            if (file is not null) ClearUnused(made.Files);
        });
    }

    /// <summary>Clears the files of its own that nothing in it names, once it is read. Never from a
    /// test, whose library knows nothing of the person's own.</summary>
    private protected virtual void ClearUnused(IReadOnlyList<string>? named)
    {
        if (!_host.IsOwnFolder) return;
        if (named is not null) _kind.SweepFiles(named);
        SweepVersionTexts();
    }

    private static Task Step(CancellationToken stop, Action step) => Dispatcher.CurrentDispatcher.InvokeAsync(() =>
    {
        stop.ThrowIfCancellationRequested();
        step();
    }, DispatcherPriority.Background, stop).Task;

    private void MarkReady()
    {
        if (IsReady) return;
        IsReady = true;
        NotifyPanel();
        _host.LibraryReady(Kind);
    }

    private void Fail(Exception error)
    {
        _loaded = IsReady = _retrying = false;
        LoadFailed = true;
        _host.LibraryLoadFailed(Kind, error);
    }

    // ---- Writing -----------------------------------------------------------------------------------------

    private LibraryWriter? _writer;
    private LibraryWriter Writer => _writer ??= new(CaptureStore, Written);
    public bool IsSaving => _writer?.Busy == true;
    public bool FinishSaving(TimeSpan limit) => _writer?.Finish(limit) != false;

    /// <summary>Saves the library on another thread. Nothing is written when nothing changed.</summary>
    /// <param name="done">Told later whether it was saved.</param>
    public void Save(Action<bool>? done = null)
    {
        ReconcileOrder();
        Writer.Save(done);
        NotifyPanel();
    }

    /// <summary>The library as it stands now, already as the file's bytes: its documents go on changing
    /// while another thread writes them.</summary>
    private LibraryContent? CaptureStore()
        // An unread library must not be written over.
        => Reading || LoadFailed ? null : Capture(Path.Combine(_host.LibraryFolder, _kind.FileName));

    private protected virtual LibraryContent Capture(string path)
    {
        var store = MakeStore([.. Stored().Select(item => item.Document)], [.. _trash.Select(item => item.Document)]);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(store, store.GetType(), StoreOptions);
        return new(path, stream => stream.Write(bytes), CaptureVersions());
    }

    private protected object MakeStore(List<TDocument> items, List<TDocument> trash)
        => _kind.MakeStore(new(items, trash, [.. GroupsInOrder.ThenBy(group => group.Name).Select(EditorHosting.Copy)], [.. _order.Ids]));

    /// <summary>A write was made, or could not be.</summary>
    private protected virtual void Written(bool made) { }

    /// <summary>The order the file lists them in, whatever the screen's is.</summary>
    private IEnumerable<TItem> Stored() => _items.OrderByDescending(item => item.Document.IsPinned)
        .ThenByDescending(item => item.Document.LastModified).ThenBy(item => item.Title, StringComparer.CurrentCultureIgnoreCase);

    /// <summary>Something went for good: so may the files only it named. Never from a test, whose
    /// library knows nothing of the person's own.</summary>
    private protected virtual void Sweep()
    {
        ForgetVersions();
        if (_host.IsOwnFolder && FilesNamed(_kind, _items.Concat(_trash), _versions) is { } files) _kind.SweepFiles(files);
    }
}
