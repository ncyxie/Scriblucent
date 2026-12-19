namespace Scriblucent.Services;

/// <summary>What the side panel's tree shows of a document: a note, flashcards, a quiz or a mind map.</summary>
internal interface ITreeItem
{
    Guid Id { get; }
    string Title { get; }
    /// <summary>An AppIconKind name; null for a page without an icon of its own.</summary>
    string? Icon { get; }
    /// <summary>The page it is under (only pages have pages under them).</summary>
    Guid? ParentNoteId { get; }
    Guid? GroupId { get; }
    bool IsPinned { get; }
}

/// <summary>The documents of one kind by id, and where each stands.</summary>
internal interface ITreeIndex
{
    IEnumerable<ITreeItem> Items { get; }
    bool Contains(Guid id);
    ITreeItem? Find(Guid id);
    /// <summary>The pages above one, outermost first.</summary>
    IReadOnlyList<ITreeItem> Ancestors(Guid id);
    /// <summary>The nearest few above it (<see cref="NoteHierarchy.AncestorTail"/>).</summary>
    IReadOnlyList<ITreeItem> AncestorTail(Guid id);
    bool CanMove(Guid id, Guid? parent);
}

/// <summary>Documents that never stand under one another: flashcards, quizzes, mind maps.</summary>
internal sealed class FlatTreeIndex(IEnumerable<ITreeItem> items) : ITreeIndex
{
    private readonly Dictionary<Guid, ITreeItem> _items = items.ToDictionary(item => item.Id);
    public IEnumerable<ITreeItem> Items => _items.Values;
    public bool Contains(Guid id) => _items.ContainsKey(id);
    public ITreeItem? Find(Guid id) => _items.GetValueOrDefault(id);
    public IReadOnlyList<ITreeItem> Ancestors(Guid id) => [];
    public IReadOnlyList<ITreeItem> AncestorTail(Guid id) => [];
    public bool CanMove(Guid id, Guid? parent) => parent is null && _items.ContainsKey(id);
}
