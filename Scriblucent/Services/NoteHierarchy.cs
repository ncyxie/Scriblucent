using Scriblucent.Models;

namespace Scriblucent.Services;

/// <summary>Metadata-only index. Traversal is iterative so imported deep trees cannot exhaust the stack.</summary>
internal sealed class NoteHierarchy : ITreeIndex
{
    IEnumerable<ITreeItem> ITreeIndex.Items => Notes.Values;
    bool ITreeIndex.Contains(Guid id) => Notes.ContainsKey(id);
    ITreeItem? ITreeIndex.Find(Guid id) => Notes.GetValueOrDefault(id);
    IReadOnlyList<ITreeItem> ITreeIndex.Ancestors(Guid id) => Ancestors(id);
    IReadOnlyList<ITreeItem> ITreeIndex.AncestorTail(Guid id) => AncestorTail(id);
    bool ITreeIndex.CanMove(Guid id, Guid? parent) => CanMove(id, parent);

    internal readonly Dictionary<Guid, NoteDocument> Notes;
    private readonly Dictionary<Guid, List<NoteDocument>> _children;
    internal NoteHierarchy(IEnumerable<NoteDocument> notes)
    {
        Notes = notes.ToDictionary(n => n.Id);
        _children = Notes.Values.Where(n => n.ParentNoteId.HasValue)
            .GroupBy(n => n.ParentNoteId!.Value).ToDictionary(g => g.Key, g => g.ToList());
    }
    internal IReadOnlyList<NoteDocument> Children(Guid id) => _children.GetValueOrDefault(id) ?? [];
    internal List<NoteDocument> Branch(Guid id)
    {
        var result = new List<NoteDocument>(); var seen = new HashSet<Guid>(); var pending = new Stack<Guid>(); pending.Push(id);
        while (pending.TryPop(out var next))
        {
            if (!seen.Add(next) || !Notes.TryGetValue(next, out var note)) continue;
            result.Add(note);
            foreach (var child in Children(next).Reverse()) pending.Push(child.Id);
        }
        return result;
    }
    internal List<NoteDocument> AncestorTail(Guid id, int limit = 4)
    {
        var result = new List<NoteDocument>(); var seen = new HashSet<Guid> { id };
        while (result.Count < limit && Notes.TryGetValue(id,out var note) && note.ParentNoteId is Guid p && seen.Add(p) && Notes.TryGetValue(p,out var parent)) { result.Add(parent); id = p; }
        result.Reverse(); return result;
    }
    internal List<NoteDocument> Ancestors(Guid id)
    {
        var result = new List<NoteDocument>(); var seen = new HashSet<Guid> { id };
        while (Notes.TryGetValue(id, out var note) && note.ParentNoteId is Guid parent && seen.Add(parent) && Notes.TryGetValue(parent, out var ancestor))
        { result.Add(ancestor); id = parent; }
        result.Reverse(); return result;
    }
    internal bool CanMove(Guid id, Guid? parent) => Notes.ContainsKey(id)
        && (parent is null || Notes.TryGetValue(parent.Value, out var target) && !target.IsDeleted && !Branch(id).Any(n => n.Id == parent));
    internal static bool Repair(IEnumerable<NoteDocument> source)
    {
        var notes = source.ToDictionary(n => n.Id); var changed = false;
        foreach (var note in notes.Values)
            if (note.ParentNoteId is Guid parent && (!notes.TryGetValue(parent, out var p) || parent == note.Id || !note.IsDeleted && p.IsDeleted))
            { note.ParentNoteId = null; changed = true; }
        var done = new HashSet<Guid>();
        foreach (var start in notes.Values.OrderBy(n => n.Id))
        {
            var path = new HashSet<Guid>(); var current = start;
            while (!done.Contains(current.Id))
            {
                if (!path.Add(current.Id)) { current.ParentNoteId = null; changed = true; break; }
                if (current.ParentNoteId is not Guid parent || !notes.TryGetValue(parent, out current!)) break;
            }
            done.UnionWith(path);
        }
        var index = new NoteHierarchy(notes.Values);
        foreach (var root in notes.Values.Where(n => n.ParentNoteId is null))
            foreach (var child in index.Branch(root.Id))
                if (child.GroupId != root.GroupId) { child.GroupId = root.GroupId; changed = true; }
        return changed;
    }
}
