using Scriblucent.Services;

namespace Scriblucent.Library;

/// <summary>The items chosen together on its dashboard, and what is done to all of them at once.</summary>
public partial class DocumentLibrary<TDocument, TItem>
{
    private readonly Dictionary<Guid, TItem> _selected = new();

    IReadOnlyCollection<ILibraryItem> IDocumentLibrary.Selected => _selected.Values;
    bool IDocumentLibrary.IsSelected(Guid id) => _selected.ContainsKey(id);

    /// <summary>In the order they are in, not the one they were chosen in.</summary>
    private List<TItem> Chosen() => Named(_selected.Keys);

    void IDocumentLibrary.Select(ILibraryItem item, bool selected) => Select((TItem)item, selected);
    private void Select(TItem item, bool selected)
    {
        if (selected) _selected[item.Document.Id] = item; else _selected.Remove(item.Document.Id);
        item.IsSelectedInMassSelect = selected;
    }

    void IDocumentLibrary.ClearSelection()
    {
        foreach (var item in _selected.Values) item.IsSelectedInMassSelect = false;
        _selected.Clear();
    }

    /// <summary>Only what is still there stays chosen.</summary>
    void IDocumentLibrary.CheckSelection()
    {
        var chosen = _selected.Keys.ToHashSet();
        _selected.Clear();
        foreach (var item in _items)
        {
            item.IsSelectedInMassSelect = chosen.Contains(item.Document.Id);
            if (item.IsSelectedInMassSelect) _selected[item.Document.Id] = item;
        }
    }

    IEnumerable<ILibraryItem> IDocumentLibrary.Shown
    {
        get
        {
            var grouped = Groups.SelectMany(group => group.Items).Where(item => Shows((TItem)item));
            var ungrouped = View.Cast<ILibraryItem>();
            return GroupsFirst ? grouped.Concat(ungrouped) : ungrouped.Concat(grouped);
        }
    }

    void IDocumentLibrary.DeleteSelected()
    {
        var items = Chosen();
        var going = Whole(items, _items);
        if (items.Count == 0 || !MayRemove(going)) return;
        foreach (var item in items) Select(item, false);
        DeleteMany(going);
    }

    void IDocumentLibrary.DuplicateSelected() => DuplicateMany(Chosen());

    void IDocumentLibrary.GroupSelected()
    {
        var items = Chosen();
        if (items.Count < 2) return;
        var into = items.FirstOrDefault(item => item.Document.GroupId.HasValue)?.Document.GroupId ?? Guid.NewGuid();
        var moving = items.Where(item => item.Document.GroupId != into).ToList();
        if (moving.Count == 0) return;
        void Commit() => PutTogether(moving, into);
        if (_host.MotionHost is not { } motion) { Take(Commit); return; }
        _history.Await();
        motion.RequestItemMoveBatch(Scope, [.. moving.Select(item => item.Document.Id)], () => Take(Commit));
    }

    private void PutTogether(IEnumerable<TItem> items, Guid group)
    {
        EnsureGroup(group);
        ChangeAll(items.Where(item => item.Document.GroupId != group), item => PutInGroup(item, group));
        AfterGrouping();
    }

    /// <summary>Whether items dropped on this one make a group with it. Not while groups are hidden: they would vanish.</summary>
    public bool CanGroupWith(IReadOnlyList<ILibraryItem> moving, ILibraryItem target) => IsGroupsVisible && moving.Count > 0
        && !moving.Contains(target) && moving.Append(target).All(item => item is TItem mine && _items.Contains(mine))
        // A subpage a search has found, in no group, makes none: it would leave its page.
        && (target.Document.GroupId is { } group ? moving.Any(item => item.Document.GroupId != group) : target.Document.ParentNoteId is null);

    /// <summary>Into its group, or into a new one with it.</summary>
    public bool GroupWith(IReadOnlyList<ILibraryItem> moving, ILibraryItem target) => CanGroupWith(moving, target) && Take(() =>
    {
        PutTogether(moving.Prepend(target).Cast<TItem>(), target.Document.GroupId ?? Guid.NewGuid());
        return true;
    });

    void IDocumentLibrary.UngroupSelected() => Take(() =>
    {
        ChangeAll(Chosen(), item => PutInGroup(item, null));
        AfterGrouping();
    });

    private void AfterGrouping()
    {
        DropSmallGroups();
        RebuildGroups();
        Save();
        RefreshAll();
    }

    /// <summary>Tags as they are typed, with commas between. How many got one they did not have.</summary>
    public int Tag(IReadOnlyCollection<Guid> ids, string typed) => Take(() =>
    {
        var tags = typed.Split([',', ';', '|'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        List<string> Missing(TItem item) => tags.Except(item.Document.Tags, StringComparer.OrdinalIgnoreCase).ToList();
        var changed = ChangeAll(Named(ids).Where(item => Missing(item).Count > 0), item => item.Document.Tags = [.. item.Document.Tags, .. Missing(item)]);
        if (changed == 0) return 0;
        Save();
        RefreshAll();
        return changed;
    });

    bool IDocumentLibrary.Rename(IReadOnlyList<RenameChange> titles) => Rename(titles);
    /// <summary>New titles for items, saved, or none of them.</summary>
    internal bool Rename(IReadOnlyList<RenameChange> titles) => titles.Count > 0 && !titles.Any(title => string.IsNullOrWhiteSpace(title.After)) && Take(() =>
    {
        var names = titles.ToDictionary(title => title.Id, title => title.After.Trim());
        var items = _items.Where(item => names.ContainsKey(item.Document.Id)).Select(item => (Item: item, item.Document.Title, item.Document.LastModified)).ToList();
        if (items.Count != names.Count) return false;
        var now = DateTime.Now;
        foreach (var (item, _, _) in items) (item.Document.Title, item.Document.LastModified) = (names[item.Document.Id], now);
        void Show()
        {
            foreach (var (item, _, _) in items) item.NotifyTitleChanged();
            RefreshAll();
            RefreshRecent();
            _host.RefreshCalendarScheduledNotes();
            _host.TitlesChanged(Kind, [.. items.Select(item => new RenameChange(item.Item.Document.Id, item.Item.Document.Title, item.Item.Document.Title))]);
        }
        SaveOr(() =>
        {
            foreach (var (item, title, modified) in items)
                if (item.Document.Title == names[item.Document.Id]) (item.Document.Title, item.Document.LastModified) = (title, modified);
            Show();
        });
        Show();
        return true;
    });

    /// <summary>The same change to several, as they stand on the screen: the first is dated last, so that
    /// the last edited first leaves them in the order they were in. How many there were.</summary>
    private static int ChangeAll(IEnumerable<TItem> items, Action<TItem> change)
    {
        var (now, done) = (DateTime.Now, 0);
        foreach (var item in items)
        {
            change(item);
            item.Document.LastModified = now.AddTicks(-done++);
            item.NotifyChanged();
        }
        return done;
    }

    private void RefreshAll()
    {
        RefreshTags();
        ApplyFilters();
        NotifyChanged();
    }
}
