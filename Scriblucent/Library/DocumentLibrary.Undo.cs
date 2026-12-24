using System.IO;
using Scriblucent.Localization;
using Scriblucent.Services;

namespace Scriblucent.Library;

/// <summary>
/// Every change as a step that can be taken back and made again, whether it was made on the
/// dashboard or in the side panel. Each library has steps of its own: Ctrl+Z among the quizzes never
/// changes a note out of sight.
/// </summary>
public sealed partial class DocumentLibrary<TDocument, TItem>
{
    /// <summary>Where a document stands, and what these changes touch of it.</summary>
    private readonly record struct Place(Guid Id, string Title, Guid? Group, bool Pinned, DateTime Modified, bool Trashed, DateTime? DeletedAt)
    {
        internal static Place Of(TItem item) => item.Document is var d ? new(d.Id, d.Title, d.GroupId, d.IsPinned, d.LastModified, d.IsDeleted, d.DeletedAt) : default;
        internal void Put(TDocument d) => (d.Title, d.GroupId, d.IsPinned, d.LastModified, d.IsDeleted, d.DeletedAt) = (Title, Group, Pinned, Modified, Trashed, DeletedAt);
        /// <summary>A date alone is no change: saving a document's content moves it.</summary>
        internal bool Same(Place other) => this with { Modified = other.Modified, DeletedAt = other.DeletedAt } == other;
    }

    private sealed record GroupState(string Name, int NameVersion, string Color, int? SortOrder);

    /// <summary>The documents, and the order, sort, groups and favorites around them. The order, sort
    /// and favorites are null where a change left them alone.</summary>
    private sealed record Layout(IReadOnlyList<Place> Items, IReadOnlyList<Guid>? Order, string? Sort, IReadOnlyDictionary<Guid, GroupState?> Groups, IReadOnlyList<Guid>? Favorites);
    private sealed record Difference(Layout Before, Layout After)
    {
        internal bool Empty => Before is { Items.Count: 0, Order: null, Sort: null, Groups.Count: 0, Favorites: null };
    }

    private readonly UndoHistory _history = new();
    public bool Undo() => _history.Undo();
    public bool Redo() => _history.Redo();

    // ---- What a change changed ----------------------------------------------------------------------------

    private Layout Capture()
    {
        // As saving does: or a change that only saved would seem to have moved something.
        ReconcileOrder();
        return new([.. _items.Concat(_trash).Select(Place.Of)], _order.Ids, _sections.Sort,
            _groupData.Values.ToDictionary(g => g.GroupId, g => (GroupState?)new GroupState(g.Name, g.NameVersion, g.BackgroundColor, g.SortOrder)), [.. List.FavoriteOrder]);
    }

    /// <summary>Only what differs, on each side. What was not there before (a copy) stands in the
    /// trash on that side: that is where undo puts it, and where redo takes it from.</summary>
    private static Difference Compare(Layout before, Layout after)
    {
        var was = before.Items.ToDictionary(place => place.Id);
        var old = new List<Place>(); var now = new List<Place>();
        foreach (var place in after.Items)
        {
            var from = was.TryGetValue(place.Id, out var known) ? known : place with { Trashed = true, DeletedAt = null };
            if (from.Same(place)) continue;
            old.Add(from); now.Add(place);
        }
        var order = !before.Order!.SequenceEqual(after.Order!); var sort = before.Sort != after.Sort; var favorites = !before.Favorites!.SequenceEqual(after.Favorites!);
        var groups = before.Groups.Keys.Union(after.Groups.Keys).Where(id => before.Groups.GetValueOrDefault(id) != after.Groups.GetValueOrDefault(id)).ToArray();
        Layout Side(Layout side, List<Place> items) => new(items, order ? side.Order : null, sort ? side.Sort : null,
            groups.ToDictionary(id => id, id => side.Groups.GetValueOrDefault(id)), favorites ? side.Favorites : null);
        return new(Side(before, old), Side(after, now));
    }

    private void Record(Difference made)
    {
        _history.Settle();
        if (made.Empty) return;
        _history.Record(() => Replay(made, made.Before, made.After), () => Replay(made, made.After, made.Before));
        var gone = made.Before.Items.Zip(made.After.Items).Where(pair => !pair.First.Trashed && pair.Second.Trashed).Select(pair => pair.Second.Title).ToList();
        if (gone.Count > 0) _host.MovedToTrash(new(gone.Count == 1 ? gone[0] : LocalizationService.Count(_kind.CountFormatKey, gone.Count), _history));
    }

    /// <summary>A change its dashboard makes its own way, as one step.</summary>
    private T Take<T>(Func<T> change)
    {
        if (_history.Within) return change();
        var before = Capture();
        var result = _history.AsOne(change);
        Record(Compare(before, Capture()));
        return result;
    }
    private void Take(Action change) => Take(() => { change(); return true; });

    /// <summary>The same for a change in two parts with the cards' motion between them.</summary>
    private (Action Commit, Action React) TakeInTwo(Action commit, Action react)
    {
        Layout? before = null;
        _history.Await();
        return (() => { before = Capture(); commit(); }, () =>
        {
            react();
            if (before is not { } from) return;
            before = null;
            Record(Compare(from, Capture()));
        });
    }

    /// <summary>A change from the side panel: one step, saved at once, or not made at all
    /// (<see cref="IOException"/>). False when it changed nothing.</summary>
    private bool Change(Action change, bool show = false)
    {
        if (_history.Within) { change(); return true; }
        var before = Capture();
        _history.AsOne(() => { change(); return true; });
        var made = Compare(before, Capture());
        if (made.Empty) return false;
        SaveOr(() => { Put(made.Before, made.After); Show(made); });
        if (show) Show(made); else Check(force: true);
        Record(made);
        return true;
    }

    /// <summary>A change already made and shown, saved; when it cannot be, it is put back, with the steps
    /// that could be undone before it, and that is told.</summary>
    private void SaveOr(Action putBack)
    {
        var steps = _history.Keep();
        Save(saved =>
        {
            if (saved) return;
            putBack();
            steps();
            _host.SaveFailed();
        });
    }

    // ---- Taking back, and making again -----------------------------------------------------------------------

    private UndoOutcome Replay(Difference step, Layout to, Layout from)
    {
        var live = _items.Select(item => item.Document.Id).ToHashSet();
        var trashed = _trash.Select(item => item.Document.Id).ToHashSet();
        if (to.Items.Any(place => !live.Contains(place.Id) && !trashed.Contains(place.Id))) return UndoOutcome.Gone;
        // Going to the trash: one open with changes is asked about first, and may stay. So does the step.
        var leaving = to.Items.Zip(from.Items).Where(pair => pair.First.Trashed && !pair.Second.Trashed && live.Contains(pair.First.Id))
            .Select(pair => new EditorDocumentKey(Kind, pair.First.Id)).ToArray();
        if (leaving.Length > 0 && _host.EditorRemovalGuard?.Invoke(leaving) == false) return UndoOutcome.Kept;
        Put(to, from);
        DropSmallGroups();
        SaveOr(() => { Put(from, to); Show(step); });
        Show(step);
        return UndoOutcome.Done;
    }

    /// <summary>Puts back what differs between two sides of a change, and nothing else: what was done
    /// to the same documents since (a title typed in its editor) stays.</summary>
    private void Put(Layout to, Layout from)
    {
        var live = _items.ToDictionary(item => item.Document.Id);
        var trash = _trash.ToDictionary(item => item.Document.Id);
        List<TItem> leaving = [], returning = [];
        foreach (var (place, left) in to.Items.Zip(from.Items))
        {
            var isLive = live.TryGetValue(place.Id, out var item);
            if (!isLive && !trash.TryGetValue(place.Id, out item)) continue;
            var now = Place.Of(item!);
            var next = now with
            {
                Title = place.Title != left.Title ? place.Title : now.Title,
                Group = place.Group != left.Group ? place.Group : now.Group,
                Pinned = place.Pinned != left.Pinned ? place.Pinned : now.Pinned,
            };
            // Its date goes back with it, unless it was edited since: then a new title dates it anew.
            next = next with { Modified = now.Modified == left.Modified ? place.Modified : next.Title != now.Title ? DateTime.Now : now.Modified };
            if (place.Trashed != left.Trashed && place.Trashed == isLive)
            {
                next = next with { Trashed = place.Trashed, DeletedAt = place.Trashed ? place.DeletedAt ?? DateTime.UtcNow : null };
                (place.Trashed ? leaving : returning).Add(item!);
            }
            next.Put(item!.Document);
        }
        if (leaving.Count + returning.Count > 0) Quietly(() =>
        {
            _items.RemoveMany(leaving); _trash.RemoveMany(returning);
            foreach (var item in leaving) _trash.Add(item);
            foreach (var item in returning) _items.Add(item);
        });
        if (to.Order is not null) _order.Set(to.Order);
        if (to.Sort is not null) _sections.Sort = to.Sort;
        foreach (var (id, group) in to.Groups)
            if (group is null) _groupData.Remove(id);
            else _groupData[id] = new()
            {
                GroupId = id, Name = group.Name, NameVersion = group.NameVersion, BackgroundColor = group.Color,
                // One still there keeps the place it has been given since.
                SortOrder = _groupData.GetValueOrDefault(id)?.SortOrder ?? group.SortOrder
            };
        if (to.Favorites is not null) List.FavoriteOrder = [.. to.Favorites];
    }

    /// <summary>Everything that shows the library, told of a change.</summary>
    private void Show(Difference made)
    {
        var touched = made.After.Items.Select(place => place.Id).ToHashSet();
        foreach (var item in _items.Where(item => touched.Contains(item.Document.Id))) item.NotifyChanged();
        // A group kept through the change is the same one on the dashboard: told its name and colour.
        foreach (var id in made.After.Groups.Keys)
            if (_groupData.TryGetValue(id, out var data) && Groups.FirstOrDefault(group => group.GroupId == id) is { } shown)
            {
                shown.Name = data.Name;
                shown.SetBackground(data.BackgroundColor);
            }
        _arranged++;
        SortItems();
        RefreshTags();
        ApplyFilters(rebuildGroups: false);
        ShowArrangement();
        NotifyChanged();
        _host.RefreshCalendarScheduledNotes();
        _host.EnsureMassSelectionConsistency();
        if (made.Before.Sort is not null) _host.SaveAppSettings();
        if (made.Before.Favorites is not null) SavePagePreferences();
        var pairs = made.Before.Items.Zip(made.After.Items).ToList();
        var titles = pairs.Where(pair => pair.First.Title != pair.Second.Title).Select(pair => Find(pair.First.Id)).OfType<TItem>()
            .Select(item => new RenameChange(item.Document.Id, item.Document.Title, item.Document.Title)).ToArray();
        if (titles.Length > 0) _host.TitlesChanged(Kind, titles);
        if (pairs.Any(pair => pair.First.Trashed != pair.Second.Trashed)) _host.NotifyTrashChanged();
        Check(force: true);
    }
}
