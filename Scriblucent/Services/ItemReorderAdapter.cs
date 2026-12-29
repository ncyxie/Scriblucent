namespace Scriblucent.Services;

internal sealed class ItemReorderAdapter(
    object owner,
    string kind,
    Func<object, IReadOnlyList<object>> draggedItems,
    Func<IReadOnlyList<object>, object, bool> canDrop,
    Func<IReadOnlyList<object>, object, bool, bool> move,
    Func<bool>? enabled = null,
    Func<IReadOnlyList<object>, object, bool?>? canNest = null,
    Func<IReadOnlyList<object>, object, bool>? nest = null)
{
    public object Owner { get; } = owner;
    public string Kind { get; } = kind;
    public bool IsEnabled => enabled?.Invoke() ?? true;
    public IReadOnlyList<object> DraggedItems(object item) => draggedItems(item);
    public bool CanDrop(ItemReorderAdapter source, IReadOnlyList<object> items, object anchor) => IsEnabled
        && source.IsEnabled && ReferenceEquals(Owner, source.Owner) && Kind == source.Kind && canDrop(items, anchor);
    public bool Move(IReadOnlyList<object> items, object anchor, bool after) => IsEnabled && move(items, anchor, after);
    /// <summary>Whether an item's middle takes these: into it, or into a group with it. Null where it has no such place: then
    /// the whole of it stands for the places beside it.</summary>
    public bool? CanNest(IReadOnlyList<object> items, object target) => IsEnabled && canNest is not null ? canNest(items, target) : null;
    public bool Nest(IReadOnlyList<object> items, object target) => IsEnabled && nest?.Invoke(items, target) == true;
}
