using System.Collections.Specialized;
using System.Windows.Threading;
using Scriblucent.Animations;
using Scriblucent.Models;
using Scriblucent.Services;

namespace Scriblucent.Library;

/// <summary>Documents added, copied, deleted, restored, marked and scheduled.</summary>
public sealed partial class DocumentLibrary<TDocument, TItem>
{
    /// <summary>How many cards at most leave one by one; more go at once.</summary>
    private const int AnimatedLeavers = 8;

    private bool MayRemove(IEnumerable<ILibraryItem> items)
        => _host.EditorRemovalGuard?.Invoke([.. items.Select(item => new EditorDocumentKey(Kind, item.Document.Id))]) != false;

    // ---- Adding ------------------------------------------------------------------------------------------

    /// <summary>A document into the library, or over the one it has by that id.</summary>
    public TItem AddOrUpdate(TDocument document, bool persist = true)
    {
        _kind.Tidy(document);
        if (Find(document.Id) is { } known)
        {
            _kind.Put(known.Document, document);
            known.NotifyChanged();
            ReorderItems();
            DropSmallGroups();
            RebuildGroups();
            RefreshTags();
            ApplyFilters();
            if (persist) Save();
            NotifyChanged();
            RefreshRecent();
            return known;
        }

        var item = _kind.CreateItem(document);
        if (_items.Count == 0)
        {
            _items.Add(item);
            OnPropertyChanged(nameof(HasItems));
            if (!document.GroupId.HasValue && Matches(item)) NotifyHasUngroupedChanged();
            if (persist) Save();
            _host.MotionHost?.PlayDashboardContentReveal(Scope);
        }
        else
        {
            _host.MotionHost?.PrepareMutation(Scope);
            _host.MotionHost?.PrepareItemAdd(Scope, document.Id);
            _items.Add(item);
            if (document.GroupId.HasValue) RebuildGroups();
            else if (Matches(item)) NotifyHasUngroupedChanged();
            if (persist) Save();
            _host.MotionHost?.CompleteItemAdd(Scope, document.Id);
        }
        QueueReaction();
        return item;
    }

    ILibraryItem IDocumentLibrary.AddNew() => AddOrUpdate(_kind.New(), persist: false);

    /// <summary>Documents from files, saved once for all of them.</summary>
    public void AddImported(IReadOnlyList<TDocument> documents)
    {
        if (documents.Count == 0) return;
        foreach (var document in documents) _kind.Tidy(document);
        if (_items.Count > 0) { AddMany(documents); return; }
        foreach (var document in documents) _items.Add(_kind.CreateItem(document));
        OnPropertyChanged(nameof(HasItems));
        Save();
        _host.MotionHost?.PlayDashboardContentReveal(Scope);
        RebuildGroups();
        Settle();
    }

    private void AddMany(IReadOnlyList<TDocument> documents) => Quietly(() =>
    {
        _host.MotionHost?.BeginBatchMutation(Scope);
        foreach (var document in documents)
        {
            _host.MotionHost?.RegisterBatchItemAdd(Scope, document.Id);
            _items.Add(_kind.CreateItem(document));
        }
        Save();
        // Now, so that the cards coming in have a place to; once they are in, not again: that would
        // make them anew.
        RebuildGroups();
        if (_host.MotionHost is { } motion) motion.CompleteBatchAdd(Scope, [.. documents.Select(document => document.Id)], Settle);
        else Settle();
    });

    /// <summary>After many came in, their groups already shown.</summary>
    private void Settle()
    {
        ReorderItems();
        DropSmallGroups();
        RefreshTags();
        ApplyFilters(rebuildGroups: false);
        NotifyChanged();
        RefreshRecent();
    }

    public void Duplicate(TItem item) => Take(() =>
    {
        var copy = _kind.Copy(item.Document);
        _order.PlaceCopies([item.Document.Id], [copy.Id]);
        AddOrUpdate(copy);
    });

    private void DuplicateMany(IReadOnlyList<TItem> items) => Take(() =>
    {
        if (items.Count == 0) return;
        var copies = items.Select(item => _kind.Copy(item.Document)).ToList();
        foreach (var copy in copies) _kind.Tidy(copy);
        _order.PlaceCopies(items.Select(item => item.Document.Id), copies.Select(copy => copy.Id));
        AddMany(copies);
    });

    /// <summary>What its editor holds, saved; or, when it cannot be, everything as it was.</summary>
    /// <param name="openedAt">See <see cref="DocumentHistory.Keeps"/>.</param>
    public void CommitFromEditor(TDocument snapshot, Action<bool> done, DateTime? openedAt = null)
    {
        if (LoadFailed) { done(false); return; }
        _kind.Tidy(snapshot);
        // What replaces its content below replaces whole lists, never what is in them.
        var before = Find(snapshot.Id) is { } known ? EditorHosting.Copy(known.Document) : null;
        var state = before is null ? null : _kind.State(before);
        if (state is null || state != _kind.State(snapshot))
        {
            snapshot.LastModified = DateTime.Now;
            if (state is not null) KeepVersion(before!, state, snapshot, openedAt);
        }
        else snapshot.LastModified = before!.LastModified;
        var put = AddOrUpdate(snapshot, persist: false).Document;
        var (group, pinned, schedules) = (put.GroupId, put.IsPinned, put.Schedules);
        Save(saved =>
        {
            if (!saved && before is null) TakeOut([snapshot.Id]);
            else if (!saved && Find(snapshot.Id)?.Document is { } live)
            {
                // What the dashboard changed since stays as it is there now.
                if (live.GroupId != group) before!.GroupId = live.GroupId;
                if (live.IsPinned != pinned) before!.IsPinned = live.IsPinned;
                if (!ReferenceEquals(live.Schedules, schedules)) before!.Schedules = live.Schedules;
                AddOrUpdate(before!, persist: false);
            }
            done(saved);
        });
    }
    void IDocumentLibrary.CommitFromEditor(ILibraryDocument snapshot, Action<bool> done, DateTime? openedAt) => CommitFromEditor((TDocument)snapshot, done, openedAt);

    void IDocumentLibrary.TakeOut(IReadOnlyCollection<Guid> ids) => TakeOut(ids);
    private void TakeOut(IReadOnlyCollection<Guid> ids)
    {
        foreach (var item in _items.Where(item => ids.Contains(item.Document.Id)).ToList()) _items.Remove(item);
        RebuildGroups();
        RefreshTags();
        ApplyFilters();
        NotifyChanged();
        RefreshRecent();
    }

    // ---- A change to the list, seen a moment later ------------------------------------------------------------

    private DispatcherTimer? _reaction;
    private TItem? _added;
    private bool _onlyRemoved;

    private void OnItemsChanged(object? sender, NotifyCollectionChangedEventArgs change)
    {
        if (_quiet || Reading || change.Action == NotifyCollectionChangedAction.Reset) return;
        _added = change is { Action: NotifyCollectionChangedAction.Add, NewItems: [TItem only] } ? only : null;
        _onlyRemoved = change.Action == NotifyCollectionChangedAction.Remove;
        QueueReaction();
    }

    private void QueueReaction()
    {
        if (_reaction is null)
        {
            _reaction = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(300) };
            _reaction.Tick += (_, _) => React();
        }
        _reaction.Stop();
        _reaction.Start();
    }

    private void React()
    {
        _reaction!.Stop();
        if (DashboardMotionEngine.ShouldDeferVirtualizationRefresh(Scope)) { QueueReaction(); return; }
        var (added, onlyRemoved) = (_added, _onlyRemoved);
        (_added, _onlyRemoved) = (null, false);
        if (onlyRemoved) { _host.RefreshActivityStats(); return; }
        if (added is not null)
        {
            if (added.Document.Tags is { Count: > 0 }) RefreshTags();
            RefreshRecent();
            _host.RefreshCalendarScheduledNotes();
        }
        else
        {
            RefreshTags();
            ApplyFilters();
        }
        NotifyChanged();
        _host.RefreshActivityStats();
        _host.EnsureMassSelectionConsistency();
    }

    // ---- Deleting --------------------------------------------------------------------------------------------

    private void PutInTrash(TItem item)
    {
        item.Document.IsDeleted = true;
        item.Document.DeletedAt = DateTime.UtcNow;
        _trash.Add(item);
    }

    private void TakeFromTrash(IReadOnlyCollection<TItem> items)
    {
        _trash.RemoveMany(items);
        foreach (var item in items)
        {
            item.Document.IsDeleted = false;
            item.Document.DeletedAt = null;
            _items.Add(item);
        }
    }

    private void MoveToTrash(IReadOnlyCollection<TItem> items)
    {
        _items.RemoveMany(items);
        foreach (var item in items) PutInTrash(item);
        _host.NotifyTrashChanged();
    }

    /// <summary>Items came or went: the rest follows, saved.</summary>
    private void AfterRemoval()
    {
        DropSmallGroups();
        RebuildGroups();
        Save();
        RefreshTags();
        NotifyChanged();
        RefreshRecent();
        _host.RefreshCalendarScheduledNotes();
        _host.EnsureMassSelectionConsistency();
    }

    /// <summary>To the trash, its card leaving first.</summary>
    public void RequestDelete(TItem item)
    {
        if (!MayRemove([item])) return;
        if (_host.MotionHost is { } motion)
        {
            var (commit, react) = TakeInTwo(() => MoveToTrash([item]), AfterRemoval);
            motion.RequestDelete(Scope, item.Document.Id, commit, react);
        }
        else DeleteNow(item);
    }

    void IDocumentLibrary.RequestDelete(ILibraryItem item) => RequestDelete((TItem)item);

    /// <summary>To the trash at once.</summary>
    public void Delete(TItem item)
    {
        if (MayRemove([item])) DeleteNow(item);
    }

    private void DeleteNow(TItem item) => Take(() =>
    {
        MoveToTrash([item]);
        AfterRemoval();
    });

    private void DeleteMany(IReadOnlyList<TItem> items)
    {
        var (commit, react) = TakeInTwo(() => MoveToTrash(items), AfterRemoval);
        if (_host.MotionHost is { } motion && items.Count <= AnimatedLeavers)
        {
            motion.RequestDeleteBatch(Scope, [.. items.Select(item => item.Document.Id)], commit, react);
            return;
        }
        _host.MotionHost?.PrepareMutation(Scope);
        commit();
        react();
        _host.MotionHost?.CompleteMutation(Scope);
    }

    public void RestoreFromTrash(IReadOnlyCollection<ILibraryItem> items) => Take(() =>
    {
        var there = _trash.ToHashSet();
        var back = items.OfType<TItem>().Where(there.Contains).ToList();
        if (back.Count == 0) return;
        if (back.Count == 1) TakeFromTrash(back); else Quietly(() => TakeFromTrash(back));
        AfterRemoval();
        _host.NotifyTrashChanged();
    });

    /// <summary>Gone for good: whoever calls has asked first.</summary>
    public void Purge(IReadOnlyCollection<ILibraryItem> items)
    {
        var count = _trash.Count;
        _trash.RemoveMany(items.OfType<TItem>().ToList());
        if (_trash.Count == count) return;
        Save();
        Sweep();
        _host.NotifyTrashChanged();
    }

    public bool EmptyTrash()
    {
        if (_trash.Count == 0) return false;
        _trash.Clear();
        Save();
        Sweep();
        return true;
    }

    // ---- Marks -------------------------------------------------------------------------------------------------

    public void TogglePin(ILibraryItem item) => Take(() =>
    {
        item.Document.IsPinned = !item.Document.IsPinned;
        _host.CommitDashboardPinToggle(Scope, item, item.IsPinned, item.NotifyChanged, SortItems, () => Save());
    });

    public void SetSchedules(ILibraryItem item, IEnumerable<NoteScheduleEntry>? schedules)
    {
        var next = ScheduleEntries.Normalize(schedules);
        if (ScheduleEntries.Same(ScheduleEntries.Normalize(item.Document.Schedules), next)) return;
        var had = item.HasSchedule;
        item.Document.Schedules = next;
        item.Document.LastModified = DateTime.Now;
        void Show()
        {
            _host.RefreshCalendarScheduledNotes();
            RefreshRecent();
        }
        if (had != next.Count > 0)
        {
            _host.CommitDashboardScheduleToggle(Scope, item, !had, item.NotifyChanged, Show, () => Save());
            return;
        }
        item.NotifyChanged();
        Show();
        Save();
    }
}
