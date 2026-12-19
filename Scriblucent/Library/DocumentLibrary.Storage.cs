using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows.Threading;
using Scriblucent.Services;

namespace Scriblucent.Library;

/// <summary>Its file: read once, a piece at a time so that the screen stays alive, and written whole.</summary>
public sealed partial class DocumentLibrary<TDocument, TItem>
{
    private static readonly JsonSerializerOptions StoreOptions = new() { WriteIndented = false };

    private CancellationTokenSource? _loading;
    private bool _asked, _loaded, _stopped, _retrying;
    private string? _savedSignature;

    /// <summary>Asked for, and not all in yet: it must not be saved over, nor told of change by change.</summary>
    private bool Reading => _asked && !_loaded;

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
        Task.Run(() => LibraryFiles.Read(_kind, folder), run.Token).ContinueWith(read => TakeLoaded(read, run, screen), TaskScheduler.Default);
    }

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

            var items = Make((file?.Items ?? []).Where(document => document is not null)
                .OrderByDescending(document => document.IsPinned).ThenByDescending(document => document.LastModified)
                .ThenBy(document => document.Title, StringComparer.CurrentCultureIgnoreCase));
            var trash = Make(file?.Trash ?? [], document => { document.IsDeleted = true; document.DeletedAt ??= DateTime.UtcNow; });
            var oldest = DateTime.UtcNow.AddDays(-LibraryFiles.TrashDays);
            var kept = trash.Where(item => item.Document.DeletedAt >= oldest).ToArray();
            return (Items: items, Trash: kept, Purged: kept.Length < trash.Length, Files: _kind.FilesNamedBy(items.Concat(kept).Select(item => item.Document)));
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
            if (made.Purged || file is { Migrated: true }) Save();
            else try { _savedSignature = Signature(); } catch { _savedSignature = null; }
            if (_host.IsOwnFolder && made.Files is { } files) _kind.SweepFiles(files);
        });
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

    private void Save() => TrySave();

    /// <summary>False when it could not be, or when it was never read: an unread library must not be
    /// written over.</summary>
    public bool TrySave()
    {
        if (Reading || LoadFailed) return false;
        try
        {
            // Nothing changed since the last time: the timer that saves now and then writes nothing.
            string? signature;
            try { signature = Signature(); } catch { signature = null; }
            if (signature is not null && signature == _savedSignature) return true;
            var store = _kind.MakeStore(new([.. Stored().Select(item => item.Document)], [.. _trash.Select(item => item.Document)],
                [.. GroupsInOrder.ThenBy(group => group.Name)], [.. _order.Ids]));
            Directory.CreateDirectory(_host.LibraryFolder);
            AtomicFileWriter.Write(Path.Combine(_host.LibraryFolder, _kind.FileName), stream => JsonSerializer.Serialize(stream, store, store.GetType(), StoreOptions));
            // Only what was written counts as saved.
            _savedSignature = signature;
            NotifyPanel();
            return true;
        }
        catch { return false; }
    }

    /// <summary>The order the file lists them in, whatever the screen's is.</summary>
    private IEnumerable<TItem> Stored() => _items.OrderByDescending(item => item.Document.IsPinned)
        .ThenByDescending(item => item.Document.LastModified).ThenBy(item => item.Title, StringComparer.CurrentCultureIgnoreCase);

    /// <summary>What tells two states of the library apart, cheaply.</summary>
    private string Signature()
    {
        ReconcileOrder();
        var text = new StringBuilder();
        foreach (var id in _order.Ids) text.Append(id).Append(';');
        foreach (var item in Stored())
        {
            var document = item.Document;
            text.Append(document.Id).Append('|').Append(document.LastModified.Ticks).Append('|').Append(item.Count).Append('|')
                .Append(document.IsPinned).Append('|').Append(document.GroupId).Append(';');
        }
        text.Append('T').Append(_trash.Count).Append(';');
        foreach (var item in _trash) text.Append(item.Document.Id).Append('|').Append(item.Document.LastModified.Ticks).Append(';');
        foreach (var group in GroupsInOrder.ThenBy(group => group.Name))
            text.Append(group.GroupId).Append('|').Append(group.Name).Append('|').Append(group.BackgroundColor).Append('|').Append(group.SortOrder).Append(';');
        return text.ToString();
    }

    /// <summary>Something went for good: so may the files only it named. Never from a test, whose
    /// library knows nothing of the person's own.</summary>
    private void Sweep()
    {
        if (_host.IsOwnFolder && _kind.FilesNamedBy(_items.Concat(_trash).Select(item => item.Document)) is { } files) _kind.SweepFiles(files);
    }
}
