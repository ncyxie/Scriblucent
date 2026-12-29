using Scriblucent.Services;

namespace Scriblucent.Library;

/// <summary>The items chosen together on its dashboard, and what is done to all of them at once.</summary>
public sealed partial class DocumentLibrary<TDocument, TItem>
{
    private readonly Dictionary<Guid, TItem> _selected = new();

    IReadOnlyCollection<ILibraryItem> IDocumentLibrary.Selected => _selected.Values;
    bool IDocumentLibrary.IsSelected(Guid id) => _selected.ContainsKey(id);

    /// <summary>In the order they are in, not the one they were chosen in.</summary>
    private List<TItem> Chosen() => _selected.Count == 0 ? [] : _items.Where(item => _selected.ContainsKey(item.Document.Id)).ToList();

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
            var grouped = Groups.SelectMany(group => group.Items).Where(item => Matches((TItem)item));
            var ungrouped = View.Cast<ILibraryItem>();
            return GroupsFirst ? grouped.Concat(ungrouped) : ungrouped.Concat(grouped);
        }
    }

    void IDocumentLibrary.DeleteSelected()
    {
        var items = Chosen();
        if (items.Count == 0 || !MayRemove(items)) return;
        foreach (var item in items) Select(item, false);
        DeleteMany(items);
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
        foreach (var item in items.Where(item => item.Document.GroupId != group)) Change(item, document => document.GroupId = group);
        AfterGrouping();
    }

    /// <summary>Whether items dropped on this one make a group with it. Not while groups are hidden: they would vanish.</summary>
    public bool CanGroupWith(IReadOnlyList<ILibraryItem> moving, ILibraryItem target) => IsGroupsVisible && moving.Count > 0
        && !moving.Contains(target) && moving.Append(target).All(item => item is TItem mine && _items.Contains(mine))
        && (target.Document.GroupId is not { } group || moving.Any(item => item.Document.GroupId != group));

    /// <summary>Into its group, or into a new one with it.</summary>
    public bool GroupWith(IReadOnlyList<ILibraryItem> moving, ILibraryItem target) => CanGroupWith(moving, target) && Take(() =>
    {
        PutTogether(moving.Append(target).Cast<TItem>(), target.Document.GroupId ?? Guid.NewGuid());
        return true;
    });

    void IDocumentLibrary.UngroupSelected() => Take(() =>
    {
        foreach (var item in Chosen()) Change(item, document => document.GroupId = null);
        AfterGrouping();
    });

    private void AfterGrouping()
    {
        DropSmallGroups();
        RebuildGroups();
        Save();
        RefreshAll();
    }

    void IDocumentLibrary.PinSelected(bool pinned) => Take(() =>
    {
        var items = Chosen().Where(item => item.Document.IsPinned != pinned).ToList();
        if (items.Count == 0) return;
        foreach (var item in items) Change(item, document => document.IsPinned = pinned);
        ReorderItems();
        RebuildGroups();
        RefreshAll();
        Save();
    });

    /// <summary>How many got a tag they did not have.</summary>
    int IDocumentLibrary.TagSelected(IReadOnlyList<string> tags)
    {
        var changed = 0;
        foreach (var item in Chosen())
        {
            var missing = tags.Except(item.Document.Tags, StringComparer.OrdinalIgnoreCase).ToList();
            if (missing.Count == 0) continue;
            Change(item, document => document.Tags.AddRange(missing));
            changed++;
        }
        if (changed == 0) return 0;
        Save();
        RefreshAll();
        return changed;
    }

    /// <summary>New titles for items, saved, or none of them.</summary>
    bool IDocumentLibrary.Rename(IReadOnlyList<RenameChange> titles) => titles.Count > 0 && !titles.Any(title => string.IsNullOrWhiteSpace(title.After)) && Take(() =>
    {
        var names = titles.ToDictionary(title => title.Id, title => title.After.Trim());
        var items = _items.Where(item => names.ContainsKey(item.Document.Id)).Select(item => (Item: item, item.Document.Title, item.Document.LastModified)).ToList();
        if (items.Count != names.Count) return false;
        var now = DateTime.Now;
        foreach (var (item, _, _) in items) (item.Document.Title, item.Document.LastModified) = (names[item.Document.Id], now);
        void Show()
        {
            foreach (var (item, _, _) in items) item.NotifyTitleChanged();
            ReorderItems();
            RefreshAll();
            RefreshRecent();
            _host.RefreshCalendarScheduledNotes();
        }
        SaveOr(() =>
        {
            foreach (var (item, title, modified) in items)
                if (item.Document.Title == names[item.Document.Id]) (item.Document.Title, item.Document.LastModified) = (title, modified);
            Show();
            _host.TitlesChanged(Kind, [.. items.Select(item => new RenameChange(item.Item.Document.Id, names[item.Item.Document.Id], item.Item.Document.Title))]);
        });
        Show();
        return true;
    });

    private static void Change(TItem item, Action<TDocument> change)
    {
        change(item.Document);
        item.Document.LastModified = DateTime.Now;
        item.NotifyChanged();
    }

    private void RefreshAll()
    {
        RefreshTags();
        ApplyFilters();
        NotifyChanged();
    }
}
