using System.Collections;
using Scriblucent.Library;
using Scriblucent.Localization;
using Scriblucent.Services;

namespace Scriblucent.ViewModels;

internal readonly record struct TrashItemEntry(
    EditorDocumentKind Kind,
    Guid Id,
    string Title,
    DateTime? DeletedAtUtc,
    ILibraryItem Source,
    bool IsUnder = false);

/// <summary>
/// A read-only IList so WPF can virtualize a very large Trash list without constructing a
/// TrashItemViewModel for every row. Filtered views share the same row objects and identity.
/// </summary>
internal sealed class LazyTrashItemList : IList, IReadOnlyList<TrashItemViewModel>
{
    private sealed class SharedState
    {
        public required TrashItemEntry[] Entries;
        public required TrashItemViewModel?[] Items;
        public required int RetentionDays;
        public Func<Guid, (string Place, int Subpages)>? Describe;
        public bool HasUnder;
        public Dictionary<TrashItemViewModel, int> CreatedIndices { get; } = new();
    }

    private readonly SharedState _shared;
    private readonly int[]? _indices;
    private readonly int[]? _reverseIndices;

    /// <param name="describe">Where a page was, and how many pages are in the trash with it.</param>
    public LazyTrashItemList(TrashItemEntry[] entries, int retentionDays, Func<Guid, (string Place, int Subpages)>? describe = null)
    {
        _shared = new SharedState
        {
            Entries = entries,
            Items = new TrashItemViewModel?[entries.Length],
            RetentionDays = retentionDays,
            Describe = describe,
            HasUnder = Array.Exists(entries, entry => entry.IsUnder)
        };
    }

    private LazyTrashItemList(SharedState shared, int[] indices, int[] reverseIndices)
    {
        _shared = shared;
        _indices = indices;
        _reverseIndices = reverseIndices;
    }

    public int Count => _indices?.Length ?? _shared.Entries.Length;
    internal int CreatedItemCount => _shared.CreatedIndices.Count;

    internal int IndexOfId(Guid id)
    {
        for (int index = 0; index < Count; index++)
            if (_shared.Entries[_indices is null ? index : _indices[index]].Id == id) return index;
        return -1;
    }

    internal IEnumerable<ILibraryItem> EnumerateSources()
    {
        for (var i = 0; i < Count; i++)
            yield return _shared.Entries[_indices is null ? i : _indices[i]].Source;
    }

    public TrashItemViewModel this[int index]
    {
        get
        {
            if ((uint)index >= (uint)Count)
                throw new ArgumentOutOfRangeException(nameof(index));

            var sourceIndex = _indices is null ? index : _indices[index];
            if (_shared.Items[sourceIndex] is { } item)
                return item;

            var entry = _shared.Entries[sourceIndex];
            var (place, subpages) = Described(entry);
            item = new TrashItemViewModel(entry.Kind, entry.Id, entry.Title,
                entry.DeletedAtUtc, entry.Source, _shared.RetentionDays, place, subpages);
            _shared.Items[sourceIndex] = item;
            _shared.CreatedIndices[item] = sourceIndex;
            return item;
        }
    }

    private (string Place, int Subpages) Described(TrashItemEntry entry)
        => entry.Kind == EditorDocumentKind.Note && _shared.Describe is { } describe ? describe(entry.Id) : ("", 0);

    /// <summary>Whether the trash still holds just these: then its rows stay, and only their words are renewed.</summary>
    internal bool Renew(TrashItemEntry[] entries, Func<Guid, (string Place, int Subpages)> describe)
    {
        if (!_shared.Entries.AsSpan().SequenceEqual(entries)) return false;
        _shared.Describe = describe;
        foreach (var (item, index) in _shared.CreatedIndices)
        {
            var (place, subpages) = Described(_shared.Entries[index]);
            item.Renew(place, subpages);
        }
        return true;
    }

    /// <summary>The same rows of the same trash.</summary>
    internal bool Shows(LazyTrashItemList other)
        => ReferenceEquals(_shared, other._shared) && (_indices is null ? other._indices is null : other._indices is not null && _indices.AsSpan().SequenceEqual(other._indices));

    /// <summary>The list as shown. A page under another in the trash stands for itself only when
    /// searched for; otherwise the page above it stands for both.</summary>
    public LazyTrashItemList Filter(EditorDocumentKind? kind, string? query)
    {
        if (kind is null && string.IsNullOrWhiteSpace(query) && !_shared.HasUnder)
            return this;

        var search = query?.Trim() ?? string.Empty;
        var names = search.Length == 0 ? new() : DocumentKinds.All.ToDictionary(name => name, name => LocalizationService.GetString(name.NameKey()));
        var matches = new List<int>();
        for (var i = 0; i < _shared.Entries.Length; i++)
        {
            var entry = _shared.Entries[i];
            if (kind.HasValue && entry.Kind != kind.Value)
                continue;
            if (search.Length == 0 && entry.IsUnder)
                continue;
            if (search.Length > 0)
            {
                var title = string.IsNullOrWhiteSpace(entry.Title)
                    ? LocalizationService.GetString("Untitled") : entry.Title;
                if (!title.Contains(search, StringComparison.CurrentCultureIgnoreCase)
                    && !names[entry.Kind].Contains(search, StringComparison.CurrentCultureIgnoreCase))
                    continue;
            }
            matches.Add(i);
        }

        var indices = matches.ToArray();
        var reverseIndices = new int[_shared.Entries.Length];
        Array.Fill(reverseIndices, -1);
        for (var i = 0; i < indices.Length; i++)
            reverseIndices[indices[i]] = i;
        return new LazyTrashItemList(_shared, indices, reverseIndices);
    }

    public LazyTrashItemList ExcludeSources(IReadOnlySet<object> excluded)
    {
        if (excluded.Count == 0)
            return this;

        var matches = new List<int>(Count - Math.Min(Count, excluded.Count));
        for (var i = 0; i < Count; i++)
        {
            var sourceIndex = _indices is null ? i : _indices[i];
            if (!excluded.Contains(_shared.Entries[sourceIndex].Source))
                matches.Add(sourceIndex);
        }

        var indices = matches.ToArray();
        var reverseIndices = new int[_shared.Entries.Length];
        Array.Fill(reverseIndices, -1);
        for (var i = 0; i < indices.Length; i++)
            reverseIndices[indices[i]] = i;
        return new LazyTrashItemList(_shared, indices, reverseIndices);
    }

    public int IndexOf(object? value)
    {
        if (value is not TrashItemViewModel item
            || !_shared.CreatedIndices.TryGetValue(item, out var sourceIndex))
            return -1;
        return _reverseIndices is null ? sourceIndex : _reverseIndices[sourceIndex];
    }

    public bool Contains(object? value) => IndexOf(value) >= 0;

    public IEnumerator<TrashItemViewModel> GetEnumerator()
    {
        for (var i = 0; i < Count; i++)
            yield return this[i];
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    public void CopyTo(Array array, int index)
    {
        for (var i = 0; i < Count; i++)
            array.SetValue(this[i], index + i);
    }

    object? IList.this[int index]
    {
        get => this[index];
        set => throw new NotSupportedException();
    }

    public bool IsFixedSize => true;
    public bool IsReadOnly => true;
    public bool IsSynchronized => false;
    public object SyncRoot => this;
    public int Add(object? value) => throw new NotSupportedException();
    public void Clear() => throw new NotSupportedException();
    public void Insert(int index, object? value) => throw new NotSupportedException();
    public void Remove(object? value) => throw new NotSupportedException();
    public void RemoveAt(int index) => throw new NotSupportedException();
}
