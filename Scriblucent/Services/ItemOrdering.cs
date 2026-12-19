namespace Scriblucent.Services;

/// <summary>Identity-based insertion shared by filtered lists, dashboards and editors.</summary>
internal static class ItemOrdering
{
    public static List<T> Move<T>(IEnumerable<T> source, IReadOnlySet<T> moving, T anchor, bool after) where T : notnull
    {
        var original = source.ToList();
        if (moving.Count == 0 || moving.Contains(anchor) || !original.Contains(anchor)) return original;
        var block = original.Where(moving.Contains).ToList();
        if (block.Count != moving.Count) return original;
        var result = original.Where(item => !moving.Contains(item)).ToList();
        result.InsertRange(result.IndexOf(anchor) + (after ? 1 : 0), block);
        return result;
    }
}

/// <summary>Local arrangement metadata, independent of document modification dates.</summary>
internal sealed class ManualItemOrder
{
    private List<Guid> _ids = [];
    private readonly Dictionary<Guid, int> _positions = [];
    public IReadOnlyList<Guid> Ids => _ids;
    public IReadOnlyDictionary<Guid, int> Positions => _positions;
    public bool HasOrder => _ids.Count != 0;
    public int Position(Guid id) => _positions.GetValueOrDefault(id, -1);
    public void Set(IEnumerable<Guid>? ids)
    {
        _ids = ids?.Where(id => id != Guid.Empty).Distinct().ToList() ?? [];
        _positions.Clear();
        for (int i = 0; i < _ids.Count; i++) _positions[_ids[i]] = i;
    }
    public void Reconcile(IEnumerable<Guid> liveAndTrashed)
    {
        if (!HasOrder) return;
        var current = liveAndTrashed.Distinct().ToList();
        var retained = current.ToHashSet();
        var missing = current.Where(id => !_positions.ContainsKey(id)).ToList();
        if (missing.Count == 0 && _ids.All(retained.Contains)) return;
        missing.AddRange(_ids.Where(retained.Contains));
        Set(missing);
    }
    /// <summary>A copy stands after its original.</summary>
    public void PlaceCopies(IEnumerable<Guid> originals, IEnumerable<Guid> copies)
    {
        if (!HasOrder) return;
        var pairs = originals.Zip(copies).ToDictionary(pair => pair.First, pair => pair.Second);
        Set(_ids.SelectMany(id => pairs.TryGetValue(id, out var copy) ? new[] { id, copy } : [id]));
    }
    public bool Move(IReadOnlySet<Guid> moving, Guid anchor, bool after)
    {
        var result = ItemOrdering.Move(_ids, moving, anchor, after);
        if (result.SequenceEqual(_ids)) return false;
        Set(result); return true;
    }

    /// <summary>Puts items beside another where a person dropped them, in an order that is then
    /// manual: until now it was whatever <paramref name="shown"/> is in, hidden items and all. False
    /// when that changes nothing, and nothing was done.</summary>
    public bool Place(IReadOnlyList<OrderedItem> shown, IReadOnlyList<Guid> liveAndTrashed, IReadOnlySet<Guid> moving, Guid anchor, bool after, bool manual)
    {
        var place = shown.First(item => item.Id == anchor);
        var stays = shown.All(item => !moving.Contains(item.Id) || item.Group == place.Group);
        var beside = shown.Where(item => item.Group == place.Group && item.Pinned == place.Pinned).Select(item => item.Id).ToList();
        if (stays && ItemOrdering.Move(beside, moving, anchor, after).SequenceEqual(beside)) return false;
        if (!manual || !HasOrder)
        {
            var live = shown.Select(item => item.Id).ToList();
            Set(live.Concat(liveAndTrashed.Except(live)));
        }
        else Reconcile(liveAndTrashed);
        return Move(moving, anchor, after) || !stays;
    }
}

internal readonly record struct OrderedItem(Guid Id, Guid? Group, bool Pinned);
