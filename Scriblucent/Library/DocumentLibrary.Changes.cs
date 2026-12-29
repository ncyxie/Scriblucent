using System.Collections.Specialized;
using System.Windows.Threading;
using Scriblucent.Animations;
using Scriblucent.Models;
using Scriblucent.Services;

namespace Scriblucent.Library;

/// <summary>Documents added, copied, deleted, restored, marked and scheduled.</summary>
public partial class DocumentLibrary<TDocument, TItem>
{
    /// <summary>How many cards at most leave one by one; more go at once.</summary>
    private const int AnimatedLeavers = 8;

    private protected bool MayRemove(IEnumerable<ILibraryItem> items)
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
            NotifyFirst();
            if (!document.GroupId.HasValue && Shows(item)) NotifyHasUngroupedChanged();
            if (persist) Save();
            _host.MotionHost?.PlayDashboardContentReveal(Scope);
        }
        else
        {
            var motion = Shows(item) ? _host.MotionHost : null;
            motion?.PrepareMutation(Scope);
            motion?.PrepareItemAdd(Scope, document.Id);
            _items.Add(item);
            if (document.GroupId.HasValue) RebuildGroups();
            else if (Shows(item)) NotifyHasUngroupedChanged();
            if (persist) Save();
            motion?.CompleteItemAdd(Scope, document.Id);
        }
        QueueReaction();
        return item;
    }

    /// <summary>The first to come: the dashboard shows its content at once, not a moment later with the rest.</summary>
    private void NotifyFirst()
    {
        OnPropertyChanged(nameof(HasItems));
        NotifyPresentationChanged();
    }

    ILibraryItem IDocumentLibrary.AddNew(Guid? group) => AddNew(group, persist: false);
    /// <summary>A new, empty one, as a step of its own: undo takes it back, not the change before it.</summary>
    internal TItem AddNew(Guid? group = null, bool persist = true)
    {
        var document = _kind.New();
        document.GroupId = group;
        return Take(() => AddOrUpdate(document, persist));
    }

    /// <summary>Documents from files, saved once for all of them.</summary>
    public virtual void AddImported(IReadOnlyList<TDocument> documents)
    {
        if (documents.Count == 0) return;
        foreach (var document in documents) _kind.Tidy(document);
        if (_items.Count > 0) { AddMany(documents); return; }
        foreach (var document in documents) _items.Add(_kind.CreateItem(document));
        NotifyFirst();
        Save();
        _host.MotionHost?.PlayDashboardContentReveal(Scope);
        RebuildGroups();
        Settle();
    }

    /// <summary>More cards than this come in without each being followed, but for the first and the last.</summary>
    private const int FollowedArrivals = 128;

    private protected void AddMany(IReadOnlyList<TDocument> documents) => Quietly(() =>
    {
        TItem[] items = [.. documents.Select(_kind.CreateItem)];
        Guid[] seen = [.. items.Where(Shows).Select(item => item.Document.Id)];
        if (seen.Length > FollowedArrivals) seen = [.. seen[..(FollowedArrivals / 2)], .. seen[^(FollowedArrivals / 2)..]];
        var motion = seen.Length > 0 ? _host.MotionHost : null;
        motion?.BeginBatchMutation(Scope);
        foreach (var id in seen) motion?.RegisterBatchItemAdd(Scope, id);
        _items.AddMany(items);
        Save();
        // Now, so that the cards coming in have a place to; once they are in, not again: that would
        // make them anew.
        RebuildGroups();
        if (motion is not null) motion.CompleteBatchAdd(Scope, seen, Settle);
        else Settle();
    });

    /// <summary>After many came in, their groups already shown.</summary>
    private void Settle()
    {
        DropSmallGroups();
        RefreshTags();
        ApplyFilters(rebuildGroups: false);
        NotifyChanged();
        RefreshRecent();
    }

    /// <summary>What copying these makes, each beside what it is a copy of.</summary>
    private protected virtual IReadOnlyList<(TDocument Original, TDocument Copy)> Copies(IReadOnlyList<TItem> items)
        => [.. items.Select(item => (item.Document, _kind.Copy(item.Document)))];

    public void Duplicate(TItem item) => DuplicateMany([item]);

    private void DuplicateMany(IReadOnlyList<TItem> items) => Take(() =>
    {
        var made = Copies(items);
        if (made.Count == 0) return;
        TDocument[] copies = [.. made.Select(pair => pair.Copy)];
        foreach (var copy in copies) _kind.Tidy(copy);
        // As with ChangeAll: they stand as what they are copies of.
        for (var i = 1; i < copies.Length; i++)
            (copies[i].LastModified, copies[i].CreatedAt) = (copies[0].LastModified.AddTicks(-i), copies[0].CreatedAt.AddTicks(-i));
        _order.PlaceCopies(made.Select(pair => pair.Original.Id), copies.Select(copy => copy.Id));
        if (copies.Length == 1) AddOrUpdate(copies[0]); else AddMany(copies);
    });

    /// <summary>What its editor holds, saved; or, when it cannot be, everything as it was.</summary>
    /// <param name="openedAt">See <see cref="DocumentHistory.Keeps"/>.</param>
    public virtual void CommitFromEditor(TDocument snapshot, Action<bool> done, DateTime? openedAt = null)
    {
        if (LoadFailed) { done(false); return; }
        _kind.Tidy(snapshot);
        // What replaces its content below replaces whole lists, never what is in them.
        var before = Find(snapshot.Id) is { } known ? EditorHosting.Copy(known.Document) : null;
        var state = before is null ? null : _kind.State(before);
        if (state is null || state != _kind.State(snapshot))
        {
            snapshot.LastModified = DateTime.Now;
            if (state is not null) KeepVersion(before!, snapshot, openedAt);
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

    /// <summary>These, and those among <paramref name="among"/> that go wherever they go: pages take the pages under them.</summary>
    private protected virtual IReadOnlyList<TItem> Whole(IReadOnlyCollection<TItem> items, IReadOnlyCollection<TItem> among) => [.. items];
    /// <summary>These in the trash, and those there that come back with them.</summary>
    private protected virtual IReadOnlyList<TItem> Returning(IReadOnlyCollection<TItem> items) => [.. items];

    private protected virtual void TakeFromTrash(IReadOnlyList<TItem> items)
    {
        _trash.RemoveMany(items);
        foreach (var item in items)
        {
            item.Document.IsDeleted = false;
            item.Document.DeletedAt = null;
        }
        _items.AddMany(items);
    }

    private void MoveToTrash(IReadOnlyList<TItem> items)
    {
        _items.RemoveMany(items);
        foreach (var item in items)
        {
            item.Document.IsDeleted = true;
            item.Document.DeletedAt = DateTime.UtcNow;
        }
        _trash.AddMany(items);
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
        var going = Whole([item], _items);
        if (!MayRemove(going)) return;
        if (_host.MotionHost is { } motion && going.Count == 1)
        {
            var (commit, react) = TakeInTwo(() => MoveToTrash(going), AfterRemoval);
            motion.RequestDelete(Scope, item.Document.Id, commit, react);
        }
        else DeleteNow(going);
    }

    void IDocumentLibrary.RequestDelete(ILibraryItem item) => RequestDelete((TItem)item);

    /// <summary>To the trash at once.</summary>
    public void Delete(TItem item)
    {
        var going = Whole([item], _items);
        if (MayRemove(going)) DeleteNow(going);
    }

    private void DeleteNow(IReadOnlyList<TItem> items) => Take(() =>
    {
        MoveToTrash(items);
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
        var whole = Returning(back);
        if (whole.Count == 1) TakeFromTrash(whole); else Quietly(() => TakeFromTrash(whole));
        AfterRemoval();
        _host.NotifyTrashChanged();
    });

    /// <summary>Gone for good: whoever calls has asked first.</summary>
    public void Purge(IReadOnlyCollection<ILibraryItem> items)
    {
        var count = _trash.Count;
        _trash.RemoveMany(Whole([.. items.OfType<TItem>()], _trash));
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
        if (!item.Document.IsPinned) { PutLastInFavorites([(TItem)item]); SavePagePreferences(); }
        item.Document.IsPinned = !item.Document.IsPinned;
        _host.CommitDashboardPinToggle(Scope, item, item.IsPinned, item.NotifyChanged, () => PlacePinned((TItem)item), () => Save());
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
